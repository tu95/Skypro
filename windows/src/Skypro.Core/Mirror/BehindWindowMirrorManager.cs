using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Skypro.Core.Native;

namespace Skypro.Core.Mirror
{
    public sealed class InspectedWindowInfo
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string Owner;
        public uint Affinity;
        public bool Protected;
        public Win32Native.RECT Bounds;
    }

    // Behind-window mirror manager (Windows counterpart to sd_mirror.m).
    // Zero DLL injection, zero hooking of target processes:
    //   1. Discovers visible top-level windows via EnumWindows + GetWindowDisplayAffinity.
    //   2. Creates click-through, non-activating, taskbar-hidden mirror windows (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW).
    //   3. Positions each mirror directly beneath its target using SetWindowPos(mirror, target, ...).
    //   4. Suppresses mirror briefly while target window is moving to prevent edge bleed.
    //   5. Tracks cross-process WDA_EXCLUDEFROMCAPTURE kernel-blocked frames transparently.
    public sealed class BehindWindowMirrorManager : IDisposable
    {
        private const int MaxTrackedWindows = 32;
        private readonly ICaptureSource _captureSource;
        private readonly Action<string> _log;
        private readonly uint _selfPid;

        private Thread _workerThread;
        private volatile bool _running;
        private int _enabled;
        private int _prerequisitesReady;

        private readonly object _lock = new object();
        private readonly Dictionary<IntPtr, MirrorWindowEntry> _mirrors = new Dictionary<IntPtr, MirrorWindowEntry>();
        private readonly HashSet<IntPtr> _ownMirrorHandles = new HashSet<IntPtr>();

        private int _mirrorWindowCount;
        private int _protectedWindowCount;
        private long _capturedFrames;
        private long _crossProcessWdaBlockedCount;

        public bool Enabled
        {
            get { return Volatile.Read(ref _enabled) != 0; }
            set
            {
                Interlocked.Exchange(ref _enabled, value ? 1 : 0);
                if (!value)
                {
                    ClearAllMirrors();
                }
            }
        }

        public bool PrerequisitesReady
        {
            get { return Volatile.Read(ref _prerequisitesReady) != 0; }
            set
            {
                Interlocked.Exchange(ref _prerequisitesReady, value ? 1 : 0);
                if (!value)
                {
                    ClearAllMirrors();
                }
            }
        }

        public int MirrorWindowCount { get { return Volatile.Read(ref _mirrorWindowCount); } }
        public int ProtectedWindowCount { get { return Volatile.Read(ref _protectedWindowCount); } }
        public long CapturedFrames { get { return Interlocked.Read(ref _capturedFrames); } }
        public long CrossProcessWdaBlockedCount { get { return Interlocked.Read(ref _crossProcessWdaBlockedCount); } }

        public BehindWindowMirrorManager(ICaptureSource captureSource, Action<string> log)
        {
            _captureSource = captureSource ?? new PrintWindowCaptureSource();
            _log = log;
            _selfPid = (uint)Process.GetCurrentProcess().Id;
        }

        public void Start()
        {
            if (_running)
            {
                return;
            }
            _running = true;
            _workerThread = new Thread(WorkerLoop);
            _workerThread.IsBackground = true;
            _workerThread.SetApartmentState(ApartmentState.STA);
            _workerThread.Name = "Skypro.Mirror.Worker";
            _workerThread.Start();
            if (_log != null)
            {
                _log("mirror: started with capture source=" + _captureSource.Name);
            }
        }

        public void Stop()
        {
            _running = false;
            if (_workerThread != null)
            {
                _workerThread.Join(1500);
                _workerThread = null;
            }
            ClearAllMirrors();
        }

        public List<InspectedWindowInfo> InspectVisibleWindows(int maxCount)
        {
            List<InspectedWindowInfo> result = new List<InspectedWindowInfo>();
            Win32Native.EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (result.Count >= maxCount)
                {
                    return false;
                }
                if (!Win32Native.IsWindowVisible(hwnd) || Win32Native.IsIconic(hwnd))
                {
                    return true;
                }
                lock (_lock)
                {
                    if (_ownMirrorHandles.Contains(hwnd))
                    {
                        return true;
                    }
                }
                uint pid = 0u;
                Win32Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == _selfPid)
                {
                    return true;
                }
                int cloaked = 0;
                Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DWMWA_CLOAKED, out cloaked, 4);
                if (cloaked != 0)
                {
                    return true;
                }

                Win32Native.RECT rect;
                if (!GetFrameBounds(hwnd, out rect) || rect.Width < 40 || rect.Height < 40)
                {
                    return true;
                }

                uint affinity = 0u;
                Win32Native.GetWindowDisplayAffinity(hwnd, out affinity);
                bool prot = (affinity == Win32Native.WDA_EXCLUDEFROMCAPTURE || affinity == Win32Native.WDA_MONITOR);

                InspectedWindowInfo info = new InspectedWindowInfo();
                info.Hwnd = hwnd;
                info.Pid = pid;
                info.Owner = GetWindowOwnerLabel(hwnd, pid);
                info.Affinity = affinity;
                info.Protected = prot;
                info.Bounds = rect;
                result.Add(info);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        public void ClearAllMirrors()
        {
            List<MirrorWindowEntry> toDispose = new List<MirrorWindowEntry>();
            lock (_lock)
            {
                foreach (MirrorWindowEntry entry in _mirrors.Values)
                {
                    toDispose.Add(entry);
                }
                _mirrors.Clear();
                _ownMirrorHandles.Clear();
            }
            for (int i = 0; i < toDispose.Count; i++)
            {
                try
                {
                    if (toDispose[i].Form != null)
                    {
                        MirrorOverlayForm f = toDispose[i].Form;
                        if (f.IsHandleCreated && f.InvokeRequired)
                        {
                            f.BeginInvoke(new Action(delegate { f.Close(); f.Dispose(); }));
                        }
                        else
                        {
                            f.Close();
                            f.Dispose();
                        }
                    }
                }
                catch
                {
                }
            }
            Interlocked.Exchange(ref _mirrorWindowCount, 0);
        }

        private void WorkerLoop()
        {
            while (_running)
            {
                Application.DoEvents();

                if (!Enabled || !PrerequisitesReady)
                {
                    bool hasMirrors;
                    lock (_lock)
                    {
                        hasMirrors = _mirrors.Count > 0;
                    }
                    if (hasMirrors)
                    {
                        ClearAllMirrors();
                    }
                    Thread.Sleep(250);
                    continue;
                }

                List<InspectedWindowInfo> windows = InspectVisibleWindows(MaxTrackedWindows);
                HashSet<IntPtr> activeProtected = new HashSet<IntPtr>();
                int protCount = 0;
                int visibleMirrors = 0;

                for (int i = 0; i < windows.Count; i++)
                {
                    InspectedWindowInfo w = windows[i];
                    if (!w.Protected)
                    {
                        continue;
                    }
                    protCount++;
                    activeProtected.Add(w.Hwnd);

                    MirrorWindowEntry entry;
                    lock (_lock)
                    {
                        _mirrors.TryGetValue(w.Hwnd, out entry);
                    }

                    if (entry == null)
                    {
                        MirrorOverlayForm form = new MirrorOverlayForm();
                        form.Show();
                        Win32Native.SetWindowDisplayAffinity(form.Handle, Win32Native.WDA_NONE);
                        entry = new MirrorWindowEntry();
                        entry.TargetHwnd = w.Hwnd;
                        entry.Form = form;
                        entry.LastBounds = w.Bounds;
                        lock (_lock)
                        {
                            _mirrors[w.Hwnd] = entry;
                            _ownMirrorHandles.Add(form.Handle);
                        }
                    }

                    bool moved = (w.Bounds.Left != entry.LastBounds.Left ||
                                  w.Bounds.Top != entry.LastBounds.Top ||
                                  w.Bounds.Width != entry.LastBounds.Width ||
                                  w.Bounds.Height != entry.LastBounds.Height);
                    if (moved)
                    {
                        // Hide briefly during drag/resize to prevent visual edge bleed.
                        Win32Native.ShowWindow(entry.Form.Handle, Win32Native.SW_HIDE);
                        entry.LastBounds = w.Bounds;
                        entry.LastMoveTick = Environment.TickCount;
                        continue;
                    }

                    int sinceMove = unchecked(Environment.TickCount - entry.LastMoveTick);
                    if (sinceMove < 120)
                    {
                        continue;
                    }

                    CaptureFrameResult cap = _captureSource.CaptureWindow(
                        w.Hwnd,
                        new Size(w.Bounds.Width, w.Bounds.Height),
                        w.Affinity);

                    if (cap.KernelBlockedBlank)
                    {
                        Interlocked.Increment(ref _crossProcessWdaBlockedCount);
                        Win32Native.ShowWindow(entry.Form.Handle, Win32Native.SW_HIDE);
                        continue;
                    }

                    if (cap.Succeeded && cap.Frame != null)
                    {
                        entry.Form.UpdateFrame(cap.Frame);
                        Win32Native.SetWindowPos(
                            entry.Form.Handle,
                            w.Hwnd,
                            w.Bounds.Left,
                            w.Bounds.Top,
                            w.Bounds.Width,
                            w.Bounds.Height,
                            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_NOOWNERZORDER | Win32Native.SWP_SHOWWINDOW);
                        Interlocked.Increment(ref _capturedFrames);
                        visibleMirrors++;
                    }
                }

                // Prune mirrors whose target windows disappeared or dropped protection.
                List<IntPtr> stale = new List<IntPtr>();
                lock (_lock)
                {
                    foreach (IntPtr key in _mirrors.Keys)
                    {
                        if (!activeProtected.Contains(key))
                        {
                            stale.Add(key);
                        }
                    }
                    for (int i = 0; i < stale.Count; i++)
                    {
                        MirrorWindowEntry removed = _mirrors[stale[i]];
                        _mirrors.Remove(stale[i]);
                        if (removed.Form != null)
                        {
                            _ownMirrorHandles.Remove(removed.Form.Handle);
                            removed.Form.Close();
                            removed.Form.Dispose();
                        }
                    }
                }

                Interlocked.Exchange(ref _protectedWindowCount, protCount);
                Interlocked.Exchange(ref _mirrorWindowCount, visibleMirrors);

                Thread.Sleep(visibleMirrors > 0 ? 66 : 250);
            }
        }

        private static bool GetFrameBounds(IntPtr hwnd, out Win32Native.RECT rect)
        {
            int hr = Win32Native.DwmGetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out rect,
                System.Runtime.InteropServices.Marshal.SizeOf(typeof(Win32Native.RECT)));
            if (hr == 0 && rect.Width > 0 && rect.Height > 0)
            {
                return true;
            }
            return Win32Native.GetWindowRect(hwnd, out rect);
        }

        private static string GetWindowOwnerLabel(IntPtr hwnd, uint pid)
        {
            StringBuilder title = new StringBuilder(128);
            Win32Native.GetWindowTextW(hwnd, title, title.Capacity);
            if (title.Length > 0)
            {
                return title.ToString();
            }
            string path = Win32Native.GetProcessImagePath(pid);
            if (!string.IsNullOrEmpty(path))
            {
                return System.IO.Path.GetFileNameWithoutExtension(path);
            }
            return "pid:" + pid;
        }

        public void Dispose()
        {
            Stop();
        }

        private sealed class MirrorWindowEntry
        {
            public IntPtr TargetHwnd;
            public MirrorOverlayForm Form;
            public Win32Native.RECT LastBounds;
            public int LastMoveTick;
        }

        private sealed class MirrorOverlayForm : Form
        {
            private Bitmap _currentFrame;

            public MirrorOverlayForm()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                DoubleBuffered = true;
                BackColor = Color.Black;
            }

            protected override bool ShowWithoutActivation
            {
                get { return true; }
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= (int)(Win32Native.WS_EX_LAYERED |
                                        Win32Native.WS_EX_TRANSPARENT |
                                        Win32Native.WS_EX_NOACTIVATE |
                                        Win32Native.WS_EX_TOOLWINDOW);
                    return cp;
                }
            }

            public void UpdateFrame(Bitmap next)
            {
                Bitmap old = _currentFrame;
                _currentFrame = next;
                if (old != null)
                {
                    old.Dispose();
                }
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (_currentFrame != null)
                {
                    e.Graphics.DrawImageUnscaled(_currentFrame, 0, 0);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _currentFrame != null)
                {
                    _currentFrame.Dispose();
                    _currentFrame = null;
                }
                base.Dispose(disposing);
            }
        }
    }
}
