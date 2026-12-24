using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Skypro.Core.Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct InterceptionKeyStroke
    {
        public ushort Code;
        public ushort State;
        public uint Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InterceptionMouseStroke
    {
        public ushort State;
        public ushort Flags;
        public short Rolling;
        public int X;
        public int Y;
        public uint Information;
    }

    public static class InterceptionConstants
    {
        public const int MaxKeyboard = 10;
        public const int MaxMouse = 10;
        public const int MaxDevice = MaxKeyboard + MaxMouse;

        // Key states
        public const ushort KeyDown = 0x00;
        public const ushort KeyUp = 0x01;
        public const ushort KeyE0 = 0x02;
        public const ushort KeyE1 = 0x04;

        // Mouse button states
        public const ushort MouseLeftButtonDown = 0x001;
        public const ushort MouseLeftButtonUp = 0x002;
        public const ushort MouseRightButtonDown = 0x004;
        public const ushort MouseRightButtonUp = 0x008;
        public const ushort MouseMiddleButtonDown = 0x010;
        public const ushort MouseMiddleButtonUp = 0x020;
        public const ushort MouseWheel = 0x400;
        public const ushort MouseHWheel = 0x800;

        // Mouse flags
        public const ushort MouseMoveRelative = 0x000;
        public const ushort MouseMoveAbsolute = 0x001;
    }

    public sealed class InterceptionNative : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr CreateContextDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DestroyContextDelegate(IntPtr context);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int IsDeviceDelegate(int device);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SendKeyDelegate(IntPtr context, int device, ref InterceptionKeyStroke stroke, uint nstroke);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SendMouseDelegate(IntPtr context, int device, ref InterceptionMouseStroke stroke, uint nstroke);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint GetHardwareIdDelegate(IntPtr context, int device, IntPtr buffer, uint bufferSize);

        private IntPtr _module;
        private CreateContextDelegate _createContext;
        private DestroyContextDelegate _destroyContext;
        private IsDeviceDelegate _isKeyboard;
        private IsDeviceDelegate _isMouse;
        private SendKeyDelegate _sendKey;
        private SendMouseDelegate _sendMouse;
        private GetHardwareIdDelegate _getHardwareId;

        public string LoadedPath { get; private set; }

        public bool IsLoaded
        {
            get { return _module != IntPtr.Zero; }
        }

        private InterceptionNative()
        {
        }

        public static InterceptionNative TryLoad(string explicitPath)
        {
            string[] candidates = BuildCandidatePaths(explicitPath);
            for (int i = 0; i < candidates.Length; i++)
            {
                string path = candidates[i];
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }
                if (Path.IsPathRooted(path) && !File.Exists(path))
                {
                    continue;
                }

                IntPtr mod = Win32Native.LoadLibraryW(path);
                if (mod == IntPtr.Zero)
                {
                    continue;
                }

                InterceptionNative wrapper = Bind(mod, path);
                if (wrapper != null)
                {
                    return wrapper;
                }
                Win32Native.FreeLibrary(mod);
            }
            return null;
        }

        private static string[] BuildCandidatePaths(string explicitPath)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            return new string[]
            {
                explicitPath,
                Path.Combine(baseDir, "interception.dll"),
                Path.Combine(baseDir, "driver", "interception.dll"),
                Path.Combine(progFiles, "Skypro", "driver", "interception.dll"),
                Path.Combine(sysDir, "interception.dll"),
                "interception.dll"
            };
        }

        private static InterceptionNative Bind(IntPtr mod, string path)
        {
            IntPtr pCreate = Win32Native.GetProcAddress(mod, "interception_create_context");
            IntPtr pDestroy = Win32Native.GetProcAddress(mod, "interception_destroy_context");
            IntPtr pIsKbd = Win32Native.GetProcAddress(mod, "interception_is_keyboard");
            IntPtr pIsMouse = Win32Native.GetProcAddress(mod, "interception_is_mouse");
            IntPtr pSend = Win32Native.GetProcAddress(mod, "interception_send");
            IntPtr pHwId = Win32Native.GetProcAddress(mod, "interception_get_hardware_id");

            if (pCreate == IntPtr.Zero || pDestroy == IntPtr.Zero ||
                pIsKbd == IntPtr.Zero || pIsMouse == IntPtr.Zero ||
                pSend == IntPtr.Zero || pHwId == IntPtr.Zero)
            {
                return null;
            }

            InterceptionNative n = new InterceptionNative();
            n._module = mod;
            n.LoadedPath = path;
            n._createContext = (CreateContextDelegate)Marshal.GetDelegateForFunctionPointer(pCreate, typeof(CreateContextDelegate));
            n._destroyContext = (DestroyContextDelegate)Marshal.GetDelegateForFunctionPointer(pDestroy, typeof(DestroyContextDelegate));
            n._isKeyboard = (IsDeviceDelegate)Marshal.GetDelegateForFunctionPointer(pIsKbd, typeof(IsDeviceDelegate));
            n._isMouse = (IsDeviceDelegate)Marshal.GetDelegateForFunctionPointer(pIsMouse, typeof(IsDeviceDelegate));
            n._sendKey = (SendKeyDelegate)Marshal.GetDelegateForFunctionPointer(pSend, typeof(SendKeyDelegate));
            n._sendMouse = (SendMouseDelegate)Marshal.GetDelegateForFunctionPointer(pSend, typeof(SendMouseDelegate));
            n._getHardwareId = (GetHardwareIdDelegate)Marshal.GetDelegateForFunctionPointer(pHwId, typeof(GetHardwareIdDelegate));
            return n;
        }

        public IntPtr CreateContext()
        {
            return _createContext != null ? _createContext() : IntPtr.Zero;
        }

        public void DestroyContext(IntPtr context)
        {
            if (_destroyContext != null && context != IntPtr.Zero)
            {
                _destroyContext(context);
            }
        }

        public bool IsKeyboard(int device)
        {
            return _isKeyboard != null && _isKeyboard(device) != 0;
        }

        public bool IsMouse(int device)
        {
            return _isMouse != null && _isMouse(device) != 0;
        }

        public int SendKey(IntPtr context, int device, ref InterceptionKeyStroke stroke)
        {
            return _sendKey != null ? _sendKey(context, device, ref stroke, 1u) : 0;
        }

        public int SendMouse(IntPtr context, int device, ref InterceptionMouseStroke stroke)
        {
            return _sendMouse != null ? _sendMouse(context, device, ref stroke, 1u) : 0;
        }

        public string GetHardwareId(IntPtr context, int device)
        {
            if (_getHardwareId == null || context == IntPtr.Zero)
            {
                return string.Empty;
            }
            const int byteLen = 512;
            IntPtr buf = Marshal.AllocHGlobal(byteLen);
            try
            {
                uint written = _getHardwareId(context, device, buf, byteLen);
                if (written == 0u)
                {
                    return string.Empty;
                }
                int chars = (int)(Math.Min(written, (uint)byteLen) / 2u);
                string s = Marshal.PtrToStringUni(buf, chars);
                int nul = s.IndexOf('\0');
                return nul >= 0 ? s.Substring(0, nul) : s;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        public void Dispose()
        {
            if (_module != IntPtr.Zero)
            {
                Win32Native.FreeLibrary(_module);
                _module = IntPtr.Zero;
                _createContext = null;
                _destroyContext = null;
                _isKeyboard = null;
                _isMouse = null;
                _sendKey = null;
                _sendMouse = null;
                _getHardwareId = null;
            }
        }
    }
}
