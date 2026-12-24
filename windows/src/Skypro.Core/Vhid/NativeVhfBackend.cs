using System;
using Skypro.Core.Common;
using Skypro.Core.Native;

namespace Skypro.Core.Vhid
{
    // Native Windows Virtual HID Framework (vhf.sys) KMDF driver client scaffold.
    // Connects to \\.\SkyproVhid once the EV/WHQL-signed driver in windows/driver/ is installed.
    public sealed class NativeVhfBackend : IVhidBackend
    {
        public const string DevicePath = @"\\.\SkyproVhid";

        // CTL_CODE(FILE_DEVICE_UNKNOWN=0x22, fn, METHOD_BUFFERED=0, FILE_ANY_ACCESS=0)
        public const uint IoctlStatus = 0x00222000u;         // fn = 0x800
        public const uint IoctlSubmitPointing = 0x00222004u; // fn = 0x801
        public const uint IoctlSubmitKeyboard = 0x00222008u; // fn = 0x802
        public const uint IoctlReset = 0x0022200Cu;          // fn = 0x803

        private readonly object _lock = new object();
        private IntPtr _hDevice = Win32Native.INVALID_HANDLE_VALUE;
        private string _detail = "native VHF device not present";

        public VhidBackendKind Kind
        {
            get { return VhidBackendKind.NativeVhf; }
        }

        public bool Initialize()
        {
            lock (_lock)
            {
                CloseUnlocked();
                IntPtr h = Win32Native.CreateFileW(
                    DevicePath,
                    Win32Native.GENERIC_READ | Win32Native.GENERIC_WRITE,
                    0u,
                    IntPtr.Zero,
                    Win32Native.OPEN_EXISTING,
                    Win32Native.FILE_ATTRIBUTE_NORMAL,
                    IntPtr.Zero);

                if (h == Win32Native.INVALID_HANDLE_VALUE || h == IntPtr.Zero)
                {
                    _detail = @"native VHF driver (\\.\SkyproVhid) not installed";
                    return false;
                }

                _hDevice = h;
                _detail = "native VHF device opened";
                return true;
            }
        }

        public VhidBackendStatus Probe()
        {
            lock (_lock)
            {
                VhidBackendStatus st = new VhidBackendStatus();
                st.Kind = VhidBackendKind.NativeVhf;
                st.Detail = _detail;

                if (_hDevice == Win32Native.INVALID_HANDLE_VALUE || _hDevice == IntPtr.Zero)
                {
                    return st;
                }

                byte[] outBuf = new byte[8];
                uint returned = 0u;
                bool ok = Win32Native.DeviceIoControl(
                    _hDevice,
                    IoctlStatus,
                    null,
                    0u,
                    outBuf,
                    (uint)outBuf.Length,
                    out returned,
                    IntPtr.Zero);

                if (!ok || returned < 4u)
                {
                    st.Detail = "IOCTL_SKYPRO_VHID_STATUS failed";
                    return st;
                }

                st.Connected = true;
                st.DriverActivated = outBuf[0] != 0;
                st.DriverConnected = outBuf[1] != 0;
                st.KbdReady = outBuf[2] != 0;
                st.PointingReady = outBuf[3] != 0;
                st.VersionMismatch = false;
                return st;
            }
        }

        public bool SendPointing(VhidPointingInput input)
        {
            lock (_lock)
            {
                if (_hDevice == Win32Native.INVALID_HANDLE_VALUE || _hDevice == IntPtr.Zero)
                {
                    return false;
                }
                byte[] inBuf = new byte[VhidPointingInput.WireSize];
                input.WriteTo(inBuf, 0);
                uint returned = 0u;
                return Win32Native.DeviceIoControl(
                    _hDevice,
                    IoctlSubmitPointing,
                    inBuf,
                    (uint)inBuf.Length,
                    null,
                    0u,
                    out returned,
                    IntPtr.Zero);
            }
        }

        public bool SendKeyboard(VhidKeyboardInput input)
        {
            lock (_lock)
            {
                if (_hDevice == Win32Native.INVALID_HANDLE_VALUE || _hDevice == IntPtr.Zero)
                {
                    return false;
                }
                byte[] inBuf = new byte[VhidKeyboardInput.WireSize];
                input.WriteTo(inBuf, 0);
                uint returned = 0u;
                return Win32Native.DeviceIoControl(
                    _hDevice,
                    IoctlSubmitKeyboard,
                    inBuf,
                    (uint)inBuf.Length,
                    null,
                    0u,
                    out returned,
                    IntPtr.Zero);
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                if (_hDevice == Win32Native.INVALID_HANDLE_VALUE || _hDevice == IntPtr.Zero)
                {
                    return;
                }
                uint returned = 0u;
                Win32Native.DeviceIoControl(
                    _hDevice,
                    IoctlReset,
                    null,
                    0u,
                    null,
                    0u,
                    out returned,
                    IntPtr.Zero);
            }
        }

        private void CloseUnlocked()
        {
            if (_hDevice != Win32Native.INVALID_HANDLE_VALUE && _hDevice != IntPtr.Zero)
            {
                Win32Native.CloseHandle(_hDevice);
                _hDevice = Win32Native.INVALID_HANDLE_VALUE;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                Reset();
                CloseUnlocked();
            }
        }
    }
}
