using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using Skypro.Core.Common;
using Skypro.Core.Native;
using Skypro.Core.Vhid;

namespace Skypro.Core.Input
{
    public enum InputMode
    {
        Off = 0,
        KernelVhid = 2
    }

    // Real-time WH_MOUSE_LL + WH_KEYBOARD_LL relay engine (Windows counterpart to sd_event_tap.m + sd_hid_relay.m).
    // Strictly follows "No False Kills" and avoids LowLevelHooksTimeout detachment:
    //   - Both hooks install atomically or both roll back immediately.
    //   - Hook callbacks NEVER perform blocking Named Pipe I/O; synthetic events enqueue into RelayQueue
    //     and are delivered asynchronously by a dedicated worker thread.
    //   - Arbitrary-distance cursor jumps use MonitorFromPoint + CursorStep 1-px micro-step pre-positioning.
    //   - Physical events always take the lock-free fast path (CallNextHookEx).
    //   - Physical click or Esc immediately bumps the relay epoch and enqueues a ResetAll barrier.
    //   - System media/volume/brightness keys & IME VK_PACKET always pass through untouched.
    public sealed class InputRelayEngine : IDisposable
    {
        private readonly VhidBridgeClient _vhidClient;
        private readonly Action<string> _log;
        private readonly RelayQueue _queue = new RelayQueue(RelayQueue.DefaultCapacity);

        private Thread _hookThread;
        private Thread _workerThread;
        private uint _hookThreadId;
        private readonly ManualResetEvent _readyEvent = new ManualResetEvent(false);
        private volatile bool _running;
        private int _hooksReady;
        private int _inputMode = (int)InputMode.Off;
        private int _prerequisitesReady;

        private IntPtr _mouseHook;
        private IntPtr _keyboardHook;
        private Win32Native.LowLevelHookProc _mouseProc;
        private Win32Native.LowLevelHookProc _keyboardProc;

        // Worker-local virtual HID state
        private uint _virtualButtons;
        private byte _virtualModifiers;
        private readonly HashSet<ushort> _virtualKeys = new HashSet<ushort>();
        private int _lastCursorX;
        private int _lastCursorY;
        private bool _hasLastCursor;

        // Telemetry
        private long _vhidRelayCount;
        private long _vhidMouseMoveCount;
        private long _unicodePassthroughCount;
        private long _physicalFastPathCount;
        private long _lastActivityTick;
        private int _virtualHeldFlag;

        public bool HooksReady
        {
            get { return Volatile.Read(ref _hooksReady) != 0; }
        }

        public InputMode Mode
        {
            get { return (InputMode)Volatile.Read(ref _inputMode); }
            set { Interlocked.Exchange(ref _inputMode, (int)value); }
        }

        public bool PrerequisitesReady
        {
            get { return Volatile.Read(ref _prerequisitesReady) != 0; }
            set { Interlocked.Exchange(ref _prerequisitesReady, value ? 1 : 0); }
        }

        public RelayQueue Queue
        {
            get { return _queue; }
        }

        public long VhidRelayCount { get { return Interlocked.Read(ref _vhidRelayCount); } }
        public long VhidMouseMoveCount { get { return Interlocked.Read(ref _vhidMouseMoveCount); } }
        public long UnicodePassthroughCount { get { return Interlocked.Read(ref _unicodePassthroughCount); } }
        public long PhysicalFastPathCount { get { return Interlocked.Read(ref _physicalFastPathCount); } }
        public long LastActivityTick { get { return Interlocked.Read(ref _lastActivityTick); } }

        public InputRelayEngine(VhidBridgeClient vhidClient, Action<string> log)
        {
            _vhidClient = vhidClient;
            _log = log;
        }

        public bool Start()
        {
            if (_running)
            {
                return HooksReady;
            }
            _running = true;
            _readyEvent.Reset();
            _queue.ResetOpen();

            _workerThread = new Thread(WorkerLoop);
            _workerThread.IsBackground = true;
            _workerThread.Priority = ThreadPriority.AboveNormal;
            _workerThread.Name = "Skypro.InputRelay.Worker";
            _workerThread.Start();

            _hookThread = new Thread(HookThreadMain);
            _hookThread.IsBackground = true;
            _hookThread.Priority = ThreadPriority.Highest;
            _hookThread.Name = "Skypro.InputRelay.Hooks";
            _hookThread.Start();

            _readyEvent.WaitOne(2000);
            return HooksReady;
        }

        public void Stop()
        {
            if (!_running)
            {
                return;
            }
            _running = false;
            _queue.EnqueueResetAll();
            _queue.Close();

            if (_hookThreadId != 0u)
            {
                Win32Native.PostThreadMessageW(_hookThreadId, Win32Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            if (_hookThread != null)
            {
                _hookThread.Join(1500);
                _hookThread = null;
            }
            if (_workerThread != null)
            {
                _workerThread.Join(1500);
                _workerThread = null;
            }

            Interlocked.Exchange(ref _hooksReady, 0);
            ClearWorkerState();
            if (_vhidClient != null)
            {
                _vhidClient.ResetAll();
            }
        }

        public void ResetVirtualState(bool notifyBridge)
        {
            bool hadState = Volatile.Read(ref _virtualHeldFlag) != 0;
            _queue.EnqueueResetAll();
            if (notifyBridge && hadState && !_running && _vhidClient != null)
            {
                _vhidClient.ResetAll();
            }
        }

        // Public enqueue helper allowing deterministic unit/integration testing without OS synthetic injection.
        public void EnqueueRelayItem(RelayItem item)
        {
            _queue.Enqueue(item);
        }

        private void HookThreadMain()
        {
            _hookThreadId = Win32Native.GetCurrentThreadId();
            Win32Native.SetThreadPriority(Win32Native.GetCurrentThread(), Win32Native.THREAD_PRIORITY_HIGHEST);

            _mouseProc = OnMouseHook;
            _keyboardProc = OnKeyboardHook;

            IntPtr hMod = Win32Native.GetModuleHandleW(null);
            _mouseHook = Win32Native.SetWindowsHookExW(Win32Native.WH_MOUSE_LL, _mouseProc, hMod, 0u);
            _keyboardHook = Win32Native.SetWindowsHookExW(Win32Native.WH_KEYBOARD_LL, _keyboardProc, hMod, 0u);

            if (_mouseHook == IntPtr.Zero || _keyboardHook == IntPtr.Zero)
            {
                if (_mouseHook != IntPtr.Zero)
                {
                    Win32Native.UnhookWindowsHookEx(_mouseHook);
                    _mouseHook = IntPtr.Zero;
                }
                if (_keyboardHook != IntPtr.Zero)
                {
                    Win32Native.UnhookWindowsHookEx(_keyboardHook);
                    _keyboardHook = IntPtr.Zero;
                }
                Interlocked.Exchange(ref _hooksReady, 0);
                if (_log != null)
                {
                    _log("input-relay: failed to install both WH_MOUSE_LL and WH_KEYBOARD_LL; rolled back");
                }
                _readyEvent.Set();
                return;
            }

            Interlocked.Exchange(ref _hooksReady, 1);
            if (_log != null)
            {
                _log("input-relay: WH_MOUSE_LL + WH_KEYBOARD_LL installed (async queue cap=" + RelayQueue.DefaultCapacity + ")");
            }
            _readyEvent.Set();

            Win32Native.MSG msg;
            while (_running && Win32Native.GetMessageW(out msg, IntPtr.Zero, 0u, 0u) > 0)
            {
                Win32Native.TranslateMessage(ref msg);
                Win32Native.DispatchMessageW(ref msg);
            }

            if (_mouseHook != IntPtr.Zero)
            {
                Win32Native.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
            if (_keyboardHook != IntPtr.Zero)
            {
                Win32Native.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
            Interlocked.Exchange(ref _hooksReady, 0);
            _hookThreadId = 0u;
            if (_log != null)
            {
                _log("input-relay: hooks uninstalled cleanly");
            }
        }

        private IntPtr OnMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
            {
                return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }

            Win32Native.MSLLHOOKSTRUCT info = (Win32Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                lParam, typeof(Win32Native.MSLLHOOKSTRUCT));
            int msg = wParam.ToInt32();
            bool injected = (info.flags & (Win32Native.LLMHF_INJECTED | Win32Native.LLMHF_LOWER_IL_INJECTED)) != 0u;

            if (!injected)
            {
                Interlocked.Increment(ref _physicalFastPathCount);
                Interlocked.Exchange(ref _lastActivityTick, Environment.TickCount);
                if (msg == Win32Native.WM_LBUTTONDOWN || msg == Win32Native.WM_RBUTTONDOWN || msg == Win32Native.WM_MBUTTONDOWN)
                {
                    if (Volatile.Read(ref _virtualHeldFlag) != 0)
                    {
                        _queue.EnqueueResetAll();
                    }
                }
                return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }

            if (Mode != InputMode.KernelVhid || !PrerequisitesReady || _vhidClient == null || !_vhidClient.IsCachedReady)
            {
                // Strict "No False Kills": never drop offline/unready input.
                return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }

            RelayItem item;
            if (TryBuildMouseRelayItem(msg, info, out item))
            {
                _queue.Enqueue(item);
                return new IntPtr(1);
            }

            return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private static bool TryBuildMouseRelayItem(int msg, Win32Native.MSLLHOOKSTRUCT info, out RelayItem item)
        {
            item = new RelayItem();
            item.X = info.pt.X;
            item.Y = info.pt.Y;
            switch (msg)
            {
                case Win32Native.WM_MOUSEMOVE:
                    item.Kind = RelayItemKind.MouseMove;
                    return true;
                case Win32Native.WM_LBUTTONDOWN:
                    item.Kind = RelayItemKind.MouseButton; item.ButtonMask = HidButtonMask.Left; item.Down = true; return true;
                case Win32Native.WM_LBUTTONUP:
                    item.Kind = RelayItemKind.MouseButton; item.ButtonMask = HidButtonMask.Left; item.Down = false; return true;
                case Win32Native.WM_RBUTTONDOWN:
                    item.Kind = RelayItemKind.MouseButton; item.ButtonMask = HidButtonMask.Right; item.Down = true; return true;
                case Win32Native.WM_RBUTTONUP:
                    item.Kind = RelayItemKind.MouseButton; item.ButtonMask = HidButtonMask.Right; item.Down = false; return true;
                case Win32Native.WM_MBUTTONDOWN:
                    item.Kind = RelayItemKind.MouseButton; item.ButtonMask = HidButtonMask.Middle; item.Down = true; return true;
                case Win32Native.WM_MBUTTONUP:
                    item.Kind = RelayItemKind.MouseButton; item.ButtonMask = HidButtonMask.Middle; item.Down = false; return true;
                case Win32Native.WM_MOUSEWHEEL:
                    item.Kind = RelayItemKind.MouseWheel;
                    item.WheelDelta = ClampSByte(unchecked((short)((info.mouseData >> 16) & 0xFFFFu)) / 120);
                    return true;
                case Win32Native.WM_MOUSEHWHEEL:
                    item.Kind = RelayItemKind.MouseHWheel;
                    item.WheelDelta = ClampSByte(unchecked((short)((info.mouseData >> 16) & 0xFFFFu)) / 120);
                    return true;
                default:
                    return false;
            }
        }

        private IntPtr OnKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
            {
                return Win32Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }

            Win32Native.KBDLLHOOKSTRUCT info = (Win32Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(
                lParam, typeof(Win32Native.KBDLLHOOKSTRUCT));
            bool injected = (info.flags & (Win32Native.LLKHF_INJECTED | Win32Native.LLKHF_LOWER_IL_INJECTED)) != 0u;
            bool isUp = (info.flags & Win32Native.LLKHF_UP) != 0u;
            bool isExt = (info.flags & Win32Native.LLKHF_EXTENDED) != 0u;

            if (!injected)
            {
                Interlocked.Increment(ref _physicalFastPathCount);
                Interlocked.Exchange(ref _lastActivityTick, Environment.TickCount);
                if (!isUp && info.vkCode == (uint)Win32Native.VK_ESCAPE && Volatile.Read(ref _virtualHeldFlag) != 0)
                {
                    _queue.EnqueueResetAll();
                }
                return Win32Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }

            if (InputFilter.IsPassthroughSystemKey(info.vkCode))
            {
                if (info.vkCode == (uint)Win32Native.VK_PACKET)
                {
                    Interlocked.Increment(ref _unicodePassthroughCount);
                }
                return Win32Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }

            if (Mode != InputMode.KernelVhid || !PrerequisitesReady || _vhidClient == null || !_vhidClient.IsCachedReady)
            {
                return Win32Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }

            // Only swallow keys that actually have a valid USB HID mapping.
            if (HidKeymap.VkToModifierBit(info.vkCode) == 0 && HidKeymap.VkToHidUsage(info.vkCode, isExt) == 0)
            {
                return Win32Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }

            RelayItem item = new RelayItem();
            item.Kind = isUp ? RelayItemKind.KeyUp : RelayItemKind.KeyDown;
            item.VkCode = info.vkCode;
            item.Extended = isExt;
            _queue.Enqueue(item);
            return new IntPtr(1);
        }

        private void WorkerLoop()
        {
            while (true)
            {
                RelayItem item;
                if (!_queue.TryDequeue(100, out item))
                {
                    if (!_running)
                    {
                        break;
                    }
                    continue;
                }

                ProcessItem(item);
            }
        }

        private void ProcessItem(RelayItem item)
        {
            if (item.Kind == RelayItemKind.ResetAll)
            {
                if (!_queue.IsEpochCurrent(item.Generation))
                {
                    return;
                }
                ClearWorkerState();
                if (_vhidClient != null)
                {
                    _vhidClient.ResetAll();
                }
                return;
            }

            if (!_queue.IsEpochCurrent(item.Generation) || _vhidClient == null)
            {
                return;
            }

            switch (item.Kind)
            {
                case RelayItemKind.MouseMove:
                    DeliverCursorMoveAndStep(item.X, item.Y, _virtualButtons, item.Generation);
                    Interlocked.Increment(ref _vhidMouseMoveCount);
                    Interlocked.Increment(ref _vhidRelayCount);
                    break;

                case RelayItemKind.MouseButton:
                    if (item.Down) _virtualButtons |= item.ButtonMask;
                    else _virtualButtons &= ~item.ButtonMask;
                    UpdateHeldFlag();
                    DeliverCursorMoveAndStep(item.X, item.Y, _virtualButtons, item.Generation);
                    Interlocked.Increment(ref _vhidRelayCount);
                    break;

                case RelayItemKind.MouseWheel:
                    {
                        VhidPointingInput p = new VhidPointingInput();
                        p.Buttons = _virtualButtons;
                        p.VerticalWheel = item.WheelDelta;
                        if (_vhidClient.SendPointing(p))
                        {
                            Interlocked.Increment(ref _vhidRelayCount);
                        }
                        break;
                    }

                case RelayItemKind.MouseHWheel:
                    {
                        VhidPointingInput p = new VhidPointingInput();
                        p.Buttons = _virtualButtons;
                        p.HorizontalWheel = item.WheelDelta;
                        if (_vhidClient.SendPointing(p))
                        {
                            Interlocked.Increment(ref _vhidRelayCount);
                        }
                        break;
                    }

                case RelayItemKind.KeyDown:
                case RelayItemKind.KeyUp:
                    DeliverKey(item.VkCode, item.Extended, item.Kind == RelayItemKind.KeyDown);
                    break;
            }
        }

        private void DeliverCursorMoveAndStep(int tx, int ty, uint buttons, long generation)
        {
            if (!_queue.IsEpochCurrent(generation))
            {
                return;
            }

            if (!_hasLastCursor)
            {
                Win32Native.POINT cur;
                if (Win32Native.GetCursorPos(out cur))
                {
                    _lastCursorX = cur.X;
                    _lastCursorY = cur.Y;
                    _hasLastCursor = true;
                }
            }

            RectangleF bounds = GetMonitorBoundsAt(tx, ty);
            sbyte stepX, stepY;
            CursorStep.ChooseMicroStepInBounds(tx, ty, _lastCursorX, _lastCursorY, bounds, out stepX, out stepY);

            // Pre-position 1px inside the target monitor so a single genuine kernel VHID
            // relative report lands cleanly on (tx, ty) even across 1000+ px jumps or edges.
            Win32Native.SetCursorPos(tx - stepX, ty - stepY);
            _lastCursorX = tx;
            _lastCursorY = ty;

            VhidPointingInput p = new VhidPointingInput();
            p.Buttons = buttons;
            p.X = stepX;
            p.Y = stepY;
            _vhidClient.SendPointing(p);
        }

        private void DeliverKey(uint vkCode, bool extended, bool down)
        {
            byte modBit = HidKeymap.VkToModifierBit(vkCode);
            ushort usage = HidKeymap.VkToHidUsage(vkCode, extended);
            if (modBit == 0 && usage == 0)
            {
                return;
            }

            if (modBit != 0)
            {
                if (down) _virtualModifiers |= modBit;
                else _virtualModifiers &= (byte)(~modBit);
            }
            else
            {
                if (down) _virtualKeys.Add(usage);
                else _virtualKeys.Remove(usage);
            }
            UpdateHeldFlag();

            VhidKeyboardInput report = VhidKeyboardInput.CreateEmpty();
            report.Modifiers = _virtualModifiers;
            int idx = 0;
            foreach (ushort u in _virtualKeys)
            {
                if (idx >= VhidKeyboardInput.MaxKeys) break;
                report.Keys[idx++] = u;
            }
            if (_vhidClient.SendKeyboard(report))
            {
                Interlocked.Increment(ref _vhidRelayCount);
            }
        }

        private void ClearWorkerState()
        {
            _virtualButtons = 0;
            _virtualModifiers = 0;
            _virtualKeys.Clear();
            UpdateHeldFlag();
        }

        private void UpdateHeldFlag()
        {
            bool held = _virtualButtons != 0 || _virtualModifiers != 0 || _virtualKeys.Count > 0;
            Volatile.Write(ref _virtualHeldFlag, held ? 1 : 0);
        }

        private static RectangleF GetMonitorBoundsAt(int x, int y)
        {
            Win32Native.POINT pt = new Win32Native.POINT { X = x, Y = y };
            IntPtr hMon = Win32Native.MonitorFromPoint(pt, Win32Native.MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero)
            {
                Win32Native.MONITORINFO mi = new Win32Native.MONITORINFO();
                mi.cbSize = (uint)Marshal.SizeOf(typeof(Win32Native.MONITORINFO));
                if (Win32Native.GetMonitorInfoW(hMon, ref mi) && mi.rcMonitor.Width >= 2 && mi.rcMonitor.Height >= 2)
                {
                    return new RectangleF(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Width, mi.rcMonitor.Height);
                }
            }
            return new RectangleF(
                Win32Native.GetSystemMetrics(Win32Native.SM_XVIRTUALSCREEN),
                Win32Native.GetSystemMetrics(Win32Native.SM_YVIRTUALSCREEN),
                Math.Max(2, Win32Native.GetSystemMetrics(Win32Native.SM_CXVIRTUALSCREEN)),
                Math.Max(2, Win32Native.GetSystemMetrics(Win32Native.SM_CYVIRTUALSCREEN)));
        }

        private static sbyte ClampSByte(int value)
        {
            if (value > 127) return 127;
            if (value < -127) return -127;
            return (sbyte)value;
        }

        public void Dispose()
        {
            Stop();
            _readyEvent.Dispose();
        }
    }
}
