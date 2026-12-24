using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Skypro.Core.Control;
using Skypro.Core.Input;
using Skypro.Core.Native;

namespace Skypro.Tester
{
    public sealed class TesterForm : Form
    {
        private readonly int _parentPid;
        private readonly CheckBox _wdaCheck;
        private readonly Label _affinityLabel;
        private readonly Label _bannerLabel;
        private readonly ClickCanvas _canvas;
        private readonly ListView _logList;
        private readonly System.Windows.Forms.Timer _parentWatchTimer;

        private Thread _hookThread;
        private uint _hookThreadId;
        private volatile bool _running = true;
        private IntPtr _mouseHook;
        private IntPtr _kbdHook;
        private Win32Native.LowLevelHookProc _mouseProc;
        private Win32Native.LowLevelHookProc _kbdProc;

        private long _lastMouseDeviceHandle;
        private long _lastKbdDeviceHandle;
        private int _markerSeq;

        public TesterForm(int parentPid)
        {
            _parentPid = parentPid;

            Text = "Skypro Tester — Anti-Capture & HID Source Verification";
            Width = 860;
            Height = 600;
            MinimumSize = new Size(720, 480);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 22, 30);
            ForeColor = Color.FromArgb(232, 238, 248);

            Panel topBar = new Panel();
            topBar.Dock = DockStyle.Top;
            topBar.Height = 46;
            topBar.BackColor = Color.FromArgb(25, 31, 42);
            topBar.Padding = new Padding(12, 8, 12, 8);
            Controls.Add(topBar);

            _wdaCheck = new CheckBox();
            _wdaCheck.Text = "WDA_EXCLUDEFROMCAPTURE (0x11)";
            _wdaCheck.Checked = true;
            _wdaCheck.AutoSize = true;
            _wdaCheck.ForeColor = Color.FromArgb(220, 230, 248);
            _wdaCheck.Location = new Point(12, 12);
            _wdaCheck.CheckedChanged += delegate { ApplyAffinity(); };
            topBar.Controls.Add(_wdaCheck);

            _affinityLabel = new Label();
            _affinityLabel.AutoSize = true;
            _affinityLabel.ForeColor = Color.FromArgb(120, 210, 160);
            _affinityLabel.Font = new Font("Consolas", 9f);
            _affinityLabel.Location = new Point(265, 14);
            topBar.Controls.Add(_affinityLabel);

            Button synthBtn = new Button();
            synthBtn.Text = "Trigger Synthetic Click";
            synthBtn.FlatStyle = FlatStyle.Flat;
            synthBtn.BackColor = Color.FromArgb(46, 108, 230);
            synthBtn.ForeColor = Color.White;
            synthBtn.Bounds = new Rectangle(580, 9, 160, 28);
            synthBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            synthBtn.Click += delegate
            {
                Point center = _canvas.PointToScreen(new Point(_canvas.Width / 2, _canvas.Height / 2));
                ControlPipeServer.PostSyntheticLeftClick(center.X, center.Y);
            };
            topBar.Controls.Add(synthBtn);

            Button clearBtn = new Button();
            clearBtn.Text = "Clear";
            clearBtn.FlatStyle = FlatStyle.Flat;
            clearBtn.BackColor = Color.FromArgb(52, 60, 76);
            clearBtn.ForeColor = Color.White;
            clearBtn.Bounds = new Rectangle(750, 9, 80, 28);
            clearBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            clearBtn.Click += delegate
            {
                _canvas.ClearMarkers();
                _logList.Items.Clear();
                _markerSeq = 0;
                _bannerLabel.Text = "Waiting for mouse / keyboard input...";
                _bannerLabel.BackColor = Color.FromArgb(28, 38, 56);
            };
            topBar.Controls.Add(clearBtn);

            _bannerLabel = new Label();
            _bannerLabel.Dock = DockStyle.Top;
            _bannerLabel.Height = 36;
            _bannerLabel.Text = "Waiting for mouse / keyboard input (click target canvas or press keys)...";
            _bannerLabel.TextAlign = ContentAlignment.MiddleLeft;
            _bannerLabel.Padding = new Padding(12, 0, 12, 0);
            _bannerLabel.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _bannerLabel.BackColor = Color.FromArgb(28, 38, 56);
            Controls.Add(_bannerLabel);

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterDistance = 240;
            Controls.Add(split);
            split.BringToFront();

            _canvas = new ClickCanvas();
            _canvas.Dock = DockStyle.Fill;
            split.Panel1.Controls.Add(_canvas);

            _logList = new ListView();
            _logList.Dock = DockStyle.Fill;
            _logList.View = View.Details;
            _logList.FullRowSelect = true;
            _logList.GridLines = true;
            _logList.BackColor = Color.FromArgb(14, 18, 25);
            _logList.ForeColor = Color.FromArgb(224, 232, 244);
            _logList.Columns.Add("Time", 95);
            _logList.Columns.Add("Event", 110);
            _logList.Columns.Add("Verdict", 125);
            _logList.Columns.Add("Injected", 75);
            _logList.Columns.Add("hDevice", 110);
            _logList.Columns.Add("extraInfo", 90);
            _logList.Columns.Add("Detail", 220);
            split.Panel2.Controls.Add(_logList);

            _parentWatchTimer = new System.Windows.Forms.Timer();
            _parentWatchTimer.Interval = 1000;
            _parentWatchTimer.Tick += delegate { CheckParentAlive(); };
            if (_parentPid > 0)
            {
                _parentWatchTimer.Start();
            }

            Shown += delegate
            {
                ApplyAffinity();
                RegisterRawInput();
                StartObserverHooks();
            };

            FormClosed += delegate
            {
                _running = false;
                _parentWatchTimer.Stop();
                if (_hookThreadId != 0u)
                {
                    Win32Native.PostThreadMessageW(_hookThreadId, Win32Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                }
                if (_hookThread != null)
                {
                    _hookThread.Join(1000);
                }
            };
        }

        private void ApplyAffinity()
        {
            uint desired = _wdaCheck.Checked ? Win32Native.WDA_EXCLUDEFROMCAPTURE : Win32Native.WDA_NONE;
            bool ok = Win32Native.SetWindowDisplayAffinity(Handle, desired);
            uint actual = 0u;
            Win32Native.GetWindowDisplayAffinity(Handle, out actual);
            _affinityLabel.Text = string.Format("Set={0} Actual=0x{1:X}", ok, actual);
            _affinityLabel.ForeColor = actual == Win32Native.WDA_EXCLUDEFROMCAPTURE
                ? Color.FromArgb(72, 214, 130)
                : Color.FromArgb(245, 196, 72);
        }

        private void RegisterRawInput()
        {
            Win32Native.RAWINPUTDEVICE[] rids = new Win32Native.RAWINPUTDEVICE[2];
            rids[0].usUsagePage = 0x01;
            rids[0].usUsage = 0x02; // Mouse
            rids[0].dwFlags = Win32Native.RIDEV_INPUTSINK;
            rids[0].hwndTarget = Handle;

            rids[1].usUsagePage = 0x01;
            rids[1].usUsage = 0x06; // Keyboard
            rids[1].dwFlags = Win32Native.RIDEV_INPUTSINK;
            rids[1].hwndTarget = Handle;

            Win32Native.RegisterRawInputDevices(rids, (uint)rids.Length, (uint)Marshal.SizeOf(typeof(Win32Native.RAWINPUTDEVICE)));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32Native.WM_INPUT)
            {
                uint size = 0u;
                uint hdrSize = (uint)Marshal.SizeOf(typeof(Win32Native.RAWINPUTHEADER));
                Win32Native.GetRawInputData(m.LParam, Win32Native.RID_INPUT, IntPtr.Zero, ref size, hdrSize);
                if (size >= hdrSize && size <= 1024u)
                {
                    IntPtr buf = Marshal.AllocHGlobal((int)size);
                    try
                    {
                        if (Win32Native.GetRawInputData(m.LParam, Win32Native.RID_INPUT, buf, ref size, hdrSize) == size)
                        {
                            Win32Native.RAWINPUTHEADER hdr = (Win32Native.RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(Win32Native.RAWINPUTHEADER));
                            if (hdr.dwType == Win32Native.RIM_TYPEMOUSE)
                            {
                                Interlocked.Exchange(ref _lastMouseDeviceHandle, hdr.hDevice.ToInt64());
                            }
                            else if (hdr.dwType == Win32Native.RIM_TYPEKEYBOARD)
                            {
                                Interlocked.Exchange(ref _lastKbdDeviceHandle, hdr.hDevice.ToInt64());
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }
            }
            base.WndProc(ref m);
        }

        private void StartObserverHooks()
        {
            _hookThread = new Thread(delegate()
            {
                _hookThreadId = Win32Native.GetCurrentThreadId();
                _mouseProc = OnObserveMouse;
                _kbdProc = OnObserveKey;
                IntPtr mod = Win32Native.GetModuleHandleW(null);
                _mouseHook = Win32Native.SetWindowsHookExW(Win32Native.WH_MOUSE_LL, _mouseProc, mod, 0u);
                _kbdHook = Win32Native.SetWindowsHookExW(Win32Native.WH_KEYBOARD_LL, _kbdProc, mod, 0u);

                Win32Native.MSG msg;
                while (_running && Win32Native.GetMessageW(out msg, IntPtr.Zero, 0u, 0u) > 0)
                {
                    Win32Native.TranslateMessage(ref msg);
                    Win32Native.DispatchMessageW(ref msg);
                }

                if (_mouseHook != IntPtr.Zero) Win32Native.UnhookWindowsHookEx(_mouseHook);
                if (_kbdHook != IntPtr.Zero) Win32Native.UnhookWindowsHookEx(_kbdHook);
            });
            _hookThread.IsBackground = true;
            _hookThread.Start();
        }

        private IntPtr OnObserveMouse(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == Win32Native.WM_LBUTTONDOWN || msg == Win32Native.WM_RBUTTONDOWN || msg == Win32Native.WM_MBUTTONDOWN)
                {
                    Win32Native.MSLLHOOKSTRUCT info = (Win32Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(Win32Native.MSLLHOOKSTRUCT));
                    bool injected = (info.flags & Win32Native.LLMHF_INJECTED) != 0u;
                    bool lowerIl = (info.flags & Win32Native.LLMHF_LOWER_IL_INJECTED) != 0u;
                    long devHandle = Interlocked.Read(ref _lastMouseDeviceHandle);
                    long extra = unchecked((long)info.dwExtraInfo.ToUInt64());
                    string evName = msg == Win32Native.WM_LBUTTONDOWN ? "LButtonDown"
                        : (msg == Win32Native.WM_RBUTTONDOWN ? "RButtonDown" : "MButtonDown");
                    RecordEvent(evName, injected, lowerIl, devHandle, extra, true, info.pt.X, info.pt.Y);
                }
            }
            return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private IntPtr OnObserveKey(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == Win32Native.WM_KEYDOWN || msg == Win32Native.WM_SYSKEYDOWN)
                {
                    Win32Native.KBDLLHOOKSTRUCT info = (Win32Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(Win32Native.KBDLLHOOKSTRUCT));
                    bool injected = (info.flags & Win32Native.LLKHF_INJECTED) != 0u;
                    bool lowerIl = (info.flags & Win32Native.LLKHF_LOWER_IL_INJECTED) != 0u;
                    long devHandle = Interlocked.Read(ref _lastKbdDeviceHandle);
                    long extra = unchecked((long)info.dwExtraInfo.ToUInt64());
                    RecordEvent("KeyDown VK=0x" + info.vkCode.ToString("X"), injected, lowerIl, devHandle, extra, false, -1, -1);
                }
            }
            return Win32Native.CallNextHookEx(_kbdHook, nCode, wParam, lParam);
        }

        private void RecordEvent(string evName, bool injected, bool lowerIl, long hDevice, long extraInfo, bool isMouse, int sx, int sy)
        {
            if (!IsHandleCreated || IsDisposed)
            {
                return;
            }
            EventClassification cls = InputEventClassifier.Classify(injected, lowerIl, hDevice, extraInfo, true, string.Empty);
            string timeText = DateTime.Now.ToString("HH:mm:ss.fff");

            BeginInvoke(new Action(delegate
            {
                if (IsDisposed) return;

                Color color = VerdictColor(cls.Verdict);
                _bannerLabel.Text = timeText + " | " + evName + " | " + cls.SourceLabel + " | hDevice=" + InputEventClassifier.FormatHandle(hDevice);
                _bannerLabel.BackColor = BannerColor(cls.Verdict);

                ListViewItem item = new ListViewItem(timeText);
                item.SubItems.Add(evName);
                item.SubItems.Add(cls.SourceVerdict);
                item.SubItems.Add((injected || lowerIl) ? "YES" : "NO");
                item.SubItems.Add(InputEventClassifier.FormatHandle(hDevice));
                item.SubItems.Add(InputEventClassifier.FormatHandle(extraInfo));
                item.SubItems.Add(cls.SourceLabel);
                item.ForeColor = color;

                _logList.Items.Insert(0, item);
                while (_logList.Items.Count > 200)
                {
                    _logList.Items.RemoveAt(_logList.Items.Count - 1);
                }

                if (isMouse)
                {
                    Point local = _canvas.PointToClient(new Point(sx, sy));
                    if (_canvas.ClientRectangle.Contains(local))
                    {
                        _markerSeq++;
                        _canvas.AddMarker(local, color, _markerSeq);
                    }
                }
            }));
        }

        private static Color VerdictColor(EventVerdict v)
        {
            switch (v)
            {
                case EventVerdict.HardwarePass: return Color.FromArgb(90, 224, 140);
                case EventVerdict.SyntheticInjected: return Color.FromArgb(255, 118, 118);
                case EventVerdict.SuspiciousNoDevice: return Color.FromArgb(255, 178, 86);
                case EventVerdict.SuspiciousExtraInfo: return Color.FromArgb(250, 217, 90);
                default: return Color.FromArgb(174, 208, 250);
            }
        }

        private static Color BannerColor(EventVerdict v)
        {
            switch (v)
            {
                case EventVerdict.HardwarePass: return Color.FromArgb(20, 62, 36);
                case EventVerdict.SyntheticInjected: return Color.FromArgb(76, 24, 24);
                case EventVerdict.SuspiciousNoDevice: return Color.FromArgb(72, 46, 16);
                case EventVerdict.SuspiciousExtraInfo: return Color.FromArgb(66, 56, 18);
                default: return Color.FromArgb(28, 38, 56);
            }
        }

        private void CheckParentAlive()
        {
            if (_parentPid <= 0)
            {
                return;
            }
            try
            {
                Process p = Process.GetProcessById(_parentPid);
                if (p.HasExited)
                {
                    Close();
                }
            }
            catch
            {
                Close();
            }
        }

        private sealed class ClickCanvas : Control
        {
            private struct Marker
            {
                public Point Pt;
                public Color Color;
                public int Index;
            }

            private readonly List<Marker> _markers = new List<Marker>();

            public ClickCanvas()
            {
                DoubleBuffered = true;
                BackColor = Color.FromArgb(22, 28, 38);
            }

            public void AddMarker(Point pt, Color color, int index)
            {
                _markers.Add(new Marker { Pt = pt, Color = color, Index = index });
                if (_markers.Count > 50)
                {
                    _markers.RemoveAt(0);
                }
                Invalidate();
            }

            public void ClearMarkers()
            {
                _markers.Clear();
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen grid = new Pen(Color.FromArgb(34, 42, 56), 1f))
                {
                    for (int x = 0; x < Width; x += 32) e.Graphics.DrawLine(grid, x, 0, x, Height);
                    for (int y = 0; y < Height; y += 32) e.Graphics.DrawLine(grid, 0, y, Width, y);
                }

                string hint = "Click inside this target area to inspect Hardware HID vs Synthetic Injected events";
                SizeF sz = e.Graphics.MeasureString(hint, Font);
                using (Brush b = new SolidBrush(Color.FromArgb(128, 144, 170)))
                {
                    e.Graphics.DrawString(hint, Font, b, (Width - sz.Width) / 2f, (Height - sz.Height) / 2f);
                }

                for (int i = 0; i < _markers.Count; i++)
                {
                    Marker m = _markers[i];
                    Rectangle r = new Rectangle(m.Pt.X - 11, m.Pt.Y - 11, 22, 22);
                    using (Brush fill = new SolidBrush(Color.FromArgb(70, m.Color)))
                    using (Pen pen = new Pen(m.Color, 2f))
                    using (Brush txt = new SolidBrush(Color.White))
                    {
                        e.Graphics.FillEllipse(fill, r);
                        e.Graphics.DrawEllipse(pen, r);
                        string num = m.Index.ToString();
                        SizeF nsz = e.Graphics.MeasureString(num, Font);
                        e.Graphics.DrawString(num, Font, txt, m.Pt.X - nsz.Width / 2f, m.Pt.Y - nsz.Height / 2f);
                    }
                }
            }
        }
    }
}
