using System;
using System.Collections.Generic;
using Skypro.Core.Common;
using Skypro.Core.Native;

namespace Skypro.Core.Vhid
{
    public interface IInterceptionTransport : IDisposable
    {
        bool IsOpen { get; }
        string Description { get; }
        bool IsKeyboard(int device);
        bool IsMouse(int device);
        string GetHardwareId(int device);
        bool SendKey(int device, InterceptionKeyStroke stroke);
        bool SendMouse(int device, InterceptionMouseStroke stroke);
    }

    internal sealed class NativeInterceptionTransport : IInterceptionTransport
    {
        private InterceptionNative _native;
        private IntPtr _context;

        public bool IsOpen
        {
            get { return _native != null && _context != IntPtr.Zero; }
        }

        public string Description { get; private set; }

        public bool TryOpen(string explicitDllPath, out string error)
        {
            Dispose();
            InterceptionNative native = InterceptionNative.TryLoad(explicitDllPath);
            if (native == null)
            {
                error = "interception.dll not found";
                return false;
            }
            IntPtr ctx = native.CreateContext();
            if (ctx == IntPtr.Zero)
            {
                native.Dispose();
                error = "Interception kernel driver not active (install signed driver and reboot)";
                return false;
            }
            _native = native;
            _context = ctx;
            Description = native.LoadedPath;
            error = null;
            return true;
        }

        public bool IsKeyboard(int device)
        {
            return IsOpen && _native.IsKeyboard(device);
        }

        public bool IsMouse(int device)
        {
            return IsOpen && _native.IsMouse(device);
        }

        public string GetHardwareId(int device)
        {
            return IsOpen ? _native.GetHardwareId(_context, device) : string.Empty;
        }

        public bool SendKey(int device, InterceptionKeyStroke stroke)
        {
            return IsOpen && _native.SendKey(_context, device, ref stroke) > 0;
        }

        public bool SendMouse(int device, InterceptionMouseStroke stroke)
        {
            return IsOpen && _native.SendMouse(_context, device, ref stroke) > 0;
        }

        public void Dispose()
        {
            if (_native != null)
            {
                if (_context != IntPtr.Zero)
                {
                    _native.DestroyContext(_context);
                    _context = IntPtr.Zero;
                }
                _native.Dispose();
                _native = null;
            }
            Description = null;
        }
    }

    // Kernel filter driver backend using Microsoft WHQL-signed Interception (keyboard.sys / mouse.sys).
    // No test signing or Secure Boot disable required.
    public sealed class InterceptionBackend : IVhidBackend
    {
        private readonly object _lock = new object();
        private readonly string _explicitDllPath;
        private readonly IInterceptionTransport _injectedTransport;
        private IInterceptionTransport _transport;
        private int _kbdDevice;
        private int _mouseDevice;
        private uint _lastButtons;
        private byte _lastModifiers;
        private readonly HashSet<ushort> _pressedKeys = new HashSet<ushort>();
        private string _detail = "not initialized";

        public VhidBackendKind Kind
        {
            get { return VhidBackendKind.Interception; }
        }

        public InterceptionBackend() : this((string)null)
        {
        }

        public InterceptionBackend(string explicitDllPath)
        {
            _explicitDllPath = explicitDllPath;
        }

        public InterceptionBackend(IInterceptionTransport injectedTransport)
        {
            _injectedTransport = injectedTransport;
        }

        public bool Initialize()
        {
            lock (_lock)
            {
                DisposeUnlocked();

                IInterceptionTransport transport;
                if (_injectedTransport != null)
                {
                    transport = _injectedTransport;
                    if (!transport.IsOpen)
                    {
                        _detail = "injected Interception transport is closed";
                        return false;
                    }
                }
                else
                {
                    NativeInterceptionTransport native = new NativeInterceptionTransport();
                    string error;
                    if (!native.TryOpen(_explicitDllPath, out error))
                    {
                        _detail = error;
                        return false;
                    }
                    transport = native;
                }

                int kbdDev = 0;
                int mouseDev = 0;
                for (int d = 1; d <= InterceptionConstants.MaxDevice; d++)
                {
                    if (kbdDev == 0 && transport.IsKeyboard(d))
                    {
                        if (!string.IsNullOrEmpty(transport.GetHardwareId(d)))
                        {
                            kbdDev = d;
                        }
                    }
                    else if (mouseDev == 0 && transport.IsMouse(d))
                    {
                        if (!string.IsNullOrEmpty(transport.GetHardwareId(d)))
                        {
                            mouseDev = d;
                        }
                    }
                }

                if (kbdDev == 0) kbdDev = 1;
                if (mouseDev == 0) mouseDev = InterceptionConstants.MaxKeyboard + 1;

                _transport = transport;
                _kbdDevice = kbdDev;
                _mouseDevice = mouseDev;
                _detail = string.Format("Interception loaded ({0}), kbd={1}, mouse={2}", transport.Description, kbdDev, mouseDev);
                return true;
            }
        }

        public VhidBackendStatus Probe()
        {
            lock (_lock)
            {
                VhidBackendStatus st = new VhidBackendStatus();
                st.Kind = VhidBackendKind.Interception;
                st.Detail = _detail;
                if (_transport != null && _transport.IsOpen)
                {
                    st.Connected = true;
                    st.DriverActivated = true;
                    st.DriverConnected = true;
                    st.VersionMismatch = false;
                    st.KbdReady = _kbdDevice > 0 && _transport.IsKeyboard(_kbdDevice);
                    st.PointingReady = _mouseDevice > 0 && _transport.IsMouse(_mouseDevice);
                }
                return st;
            }
        }

        public bool SendPointing(VhidPointingInput input)
        {
            lock (_lock)
            {
                if (_transport == null || !_transport.IsOpen || _mouseDevice <= 0)
                {
                    return false;
                }

                bool ok = true;
                uint changed = input.Buttons ^ _lastButtons;

                ushort btnState = 0;
                if ((changed & HidButtonMask.Left) != 0)
                {
                    btnState |= (input.Buttons & HidButtonMask.Left) != 0
                        ? InterceptionConstants.MouseLeftButtonDown
                        : InterceptionConstants.MouseLeftButtonUp;
                }
                if ((changed & HidButtonMask.Right) != 0)
                {
                    btnState |= (input.Buttons & HidButtonMask.Right) != 0
                        ? InterceptionConstants.MouseRightButtonDown
                        : InterceptionConstants.MouseRightButtonUp;
                }
                if ((changed & HidButtonMask.Middle) != 0)
                {
                    btnState |= (input.Buttons & HidButtonMask.Middle) != 0
                        ? InterceptionConstants.MouseMiddleButtonDown
                        : InterceptionConstants.MouseMiddleButtonUp;
                }

                if (btnState != 0 || input.X != 0 || input.Y != 0)
                {
                    InterceptionMouseStroke stroke = new InterceptionMouseStroke();
                    stroke.State = btnState;
                    stroke.Flags = InterceptionConstants.MouseMoveRelative;
                    stroke.X = input.X;
                    stroke.Y = input.Y;
                    if (!_transport.SendMouse(_mouseDevice, stroke))
                    {
                        ok = false;
                    }
                }

                if (input.VerticalWheel != 0)
                {
                    InterceptionMouseStroke wheel = new InterceptionMouseStroke();
                    wheel.State = InterceptionConstants.MouseWheel;
                    wheel.Rolling = (short)(input.VerticalWheel * 120);
                    if (!_transport.SendMouse(_mouseDevice, wheel))
                    {
                        ok = false;
                    }
                }

                if (input.HorizontalWheel != 0)
                {
                    InterceptionMouseStroke hwheel = new InterceptionMouseStroke();
                    hwheel.State = InterceptionConstants.MouseHWheel;
                    hwheel.Rolling = (short)(input.HorizontalWheel * 120);
                    if (!_transport.SendMouse(_mouseDevice, hwheel))
                    {
                        ok = false;
                    }
                }

                _lastButtons = input.Buttons;
                return ok;
            }
        }

        public bool SendKeyboard(VhidKeyboardInput input)
        {
            lock (_lock)
            {
                if (_transport == null || !_transport.IsOpen || _kbdDevice <= 0)
                {
                    return false;
                }

                bool ok = true;

                byte modChanged = (byte)(input.Modifiers ^ _lastModifiers);
                if (modChanged != 0)
                {
                    for (int bit = 0; bit < 8; bit++)
                    {
                        byte mask = (byte)(1 << bit);
                        if ((modChanged & mask) == 0)
                        {
                            continue;
                        }
                        ushort hidUsage = (ushort)(0xE0 + bit);
                        bool down = (input.Modifiers & mask) != 0;
                        if (!SendHidKey(hidUsage, down))
                        {
                            ok = false;
                        }
                    }
                    _lastModifiers = input.Modifiers;
                }

                HashSet<ushort> nextKeys = new HashSet<ushort>();
                if (input.Keys != null)
                {
                    for (int i = 0; i < input.Keys.Length; i++)
                    {
                        if (input.Keys[i] != 0)
                        {
                            nextKeys.Add(input.Keys[i]);
                        }
                    }
                }

                List<ushort> toRelease = new List<ushort>();
                foreach (ushort prev in _pressedKeys)
                {
                    if (!nextKeys.Contains(prev))
                    {
                        toRelease.Add(prev);
                    }
                }
                for (int i = 0; i < toRelease.Count; i++)
                {
                    if (!SendHidKey(toRelease[i], false))
                    {
                        ok = false;
                    }
                    _pressedKeys.Remove(toRelease[i]);
                }

                foreach (ushort k in nextKeys)
                {
                    if (!_pressedKeys.Contains(k))
                    {
                        if (!SendHidKey(k, true))
                        {
                            ok = false;
                        }
                        _pressedKeys.Add(k);
                    }
                }

                return ok;
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                if (_transport == null || !_transport.IsOpen)
                {
                    _lastButtons = 0;
                    _lastModifiers = 0;
                    _pressedKeys.Clear();
                    return;
                }

                if (_lastButtons != 0 && _mouseDevice > 0)
                {
                    ushort releaseState = 0;
                    if ((_lastButtons & HidButtonMask.Left) != 0) releaseState |= InterceptionConstants.MouseLeftButtonUp;
                    if ((_lastButtons & HidButtonMask.Right) != 0) releaseState |= InterceptionConstants.MouseRightButtonUp;
                    if ((_lastButtons & HidButtonMask.Middle) != 0) releaseState |= InterceptionConstants.MouseMiddleButtonUp;
                    InterceptionMouseStroke stroke = new InterceptionMouseStroke();
                    stroke.State = releaseState;
                    _transport.SendMouse(_mouseDevice, stroke);
                    _lastButtons = 0;
                }

                if (_kbdDevice > 0)
                {
                    List<ushort> held = new List<ushort>(_pressedKeys);
                    for (int i = 0; i < held.Count; i++)
                    {
                        SendHidKey(held[i], false);
                    }
                    _pressedKeys.Clear();

                    if (_lastModifiers != 0)
                    {
                        for (int bit = 0; bit < 8; bit++)
                        {
                            byte mask = (byte)(1 << bit);
                            if ((_lastModifiers & mask) != 0)
                            {
                                SendHidKey((ushort)(0xE0 + bit), false);
                            }
                        }
                        _lastModifiers = 0;
                    }
                }
            }
        }

        private bool SendHidKey(ushort hidUsage, bool down)
        {
            ScanCodeMapping map;
            if (!HidKeymap.TryHidUsageToScanCode(hidUsage, out map))
            {
                return true;
            }
            InterceptionKeyStroke stroke = new InterceptionKeyStroke();
            stroke.Code = map.Code;
            stroke.State = down ? InterceptionConstants.KeyDown : InterceptionConstants.KeyUp;
            if (map.Extended)
            {
                stroke.State |= InterceptionConstants.KeyE0;
            }
            return _transport.SendKey(_kbdDevice, stroke);
        }

        private void DisposeUnlocked()
        {
            if (_transport != null)
            {
                if (_injectedTransport == null)
                {
                    _transport.Dispose();
                }
                _transport = null;
            }
            _kbdDevice = 0;
            _mouseDevice = 0;
            _lastButtons = 0;
            _lastModifiers = 0;
            _pressedKeys.Clear();
        }

        public void Dispose()
        {
            lock (_lock)
            {
                Reset();
                DisposeUnlocked();
            }
        }
    }
}
