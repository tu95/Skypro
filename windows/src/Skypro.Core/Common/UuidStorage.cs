using System;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

namespace Skypro.Core.Common
{
    public static class UuidStorage
    {
        public const string RegistryRoot = @"Software\Skypro";

        public static string ControlPipeUuid
        {
            get { return GetOrCreateUuid("ControlPipeUUID"); }
        }

        public static string BridgePipeUuid
        {
            get { return GetOrCreateUuid("BridgePipeUUID"); }
        }

        public static string LogDirUuid
        {
            get { return GetOrCreateUuid("LogDirUUID"); }
        }

        public static string LogFileUuid
        {
            get { return GetOrCreateUuid("LogFileUUID"); }
        }

        public static string DefaultControlPipeName
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("SKYPRO_CONTROL_PIPE");
                if (!string.IsNullOrEmpty(env) && env.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
                {
                    return env;
                }
                return @"\\.\pipe\skypro-" + ControlPipeUuid;
            }
        }

        public static string DefaultBridgePipeName
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("SKYPRO_BRIDGE_PIPE");
                if (!string.IsNullOrEmpty(env) && env.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
                {
                    return env;
                }
                return @"\\.\pipe\skypro-vhid-" + BridgePipeUuid;
            }
        }

        public static string LogFilePath
        {
            get
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string dir = Path.Combine(localAppData, "Skypro", LogDirUuid);
                return Path.Combine(dir, LogFileUuid + ".log");
            }
        }

        // Kernel-enforced DACL granting full access ONLY to LocalSystem and the current user SID.
        // If running inside an AppContainer/Lowbox token (e.g. sandboxed test runner), also grants
        // access to this process's own AppContainer package SID (never Everyone / Anonymous).
        public static string BuildCurrentUserPipeSddl()
        {
            WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string userSid = identity != null && identity.User != null
                ? identity.User.Value
                : "CO";
            string sddl = "D:(A;;FA;;;SY)(A;;FA;;;" + userSid + ")";
            string appContainerSid = GetCurrentAppContainerSid();
            if (!string.IsNullOrEmpty(appContainerSid))
            {
                sddl += "(A;;FA;;;" + appContainerSid + ")S:(ML;;NW;;;LW)";
            }
            return sddl;
        }

        private static string GetCurrentAppContainerSid()
        {
            IntPtr hToken = IntPtr.Zero;
            if (!Skypro.Core.Native.Win32Native.OpenProcessToken(
                System.Diagnostics.Process.GetCurrentProcess().Handle,
                Skypro.Core.Native.Win32Native.TOKEN_QUERY,
                out hToken))
            {
                return null;
            }
            IntPtr buf = IntPtr.Zero;
            try
            {
                uint needed = 0u;
                Skypro.Core.Native.Win32Native.GetTokenInformation(
                    hToken,
                    Skypro.Core.Native.Win32Native.TokenAppContainerSid,
                    IntPtr.Zero,
                    0u,
                    out needed);
                if (needed == 0u)
                {
                    return null;
                }
                buf = System.Runtime.InteropServices.Marshal.AllocHGlobal((int)needed);
                if (!Skypro.Core.Native.Win32Native.GetTokenInformation(
                    hToken,
                    Skypro.Core.Native.Win32Native.TokenAppContainerSid,
                    buf,
                    needed,
                    out needed))
                {
                    return null;
                }
                Skypro.Core.Native.Win32Native.TOKEN_APPCONTAINER_INFORMATION info =
                    (Skypro.Core.Native.Win32Native.TOKEN_APPCONTAINER_INFORMATION)
                    System.Runtime.InteropServices.Marshal.PtrToStructure(
                        buf,
                        typeof(Skypro.Core.Native.Win32Native.TOKEN_APPCONTAINER_INFORMATION));
                if (info.TokenAppContainer == IntPtr.Zero)
                {
                    return null;
                }
                IntPtr strPtr = IntPtr.Zero;
                if (!Skypro.Core.Native.Win32Native.ConvertSidToStringSidW(info.TokenAppContainer, out strPtr) || strPtr == IntPtr.Zero)
                {
                    return null;
                }
                try
                {
                    return System.Runtime.InteropServices.Marshal.PtrToStringUni(strPtr);
                }
                finally
                {
                    Skypro.Core.Native.Win32Native.LocalFree(strPtr);
                }
            }
            catch
            {
                return null;
            }
            finally
            {
                if (buf != IntPtr.Zero)
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
                }
                if (hToken != IntPtr.Zero)
                {
                    Skypro.Core.Native.Win32Native.CloseHandle(hToken);
                }
            }
        }

        public static void RecordActiveControlPipe(string pipeName)
        {
            SetRegistryString("ControlPipePath", pipeName ?? string.Empty);
        }

        public static void ClearActiveControlPipe()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryRoot, true))
                {
                    if (key != null)
                    {
                        key.DeleteValue("ControlPipePath", false);
                    }
                }
            }
            catch
            {
            }
        }

        public static bool LoadMirrorEnabled(bool defaultValue)
        {
            return LoadRegistryBool("MirrorEnabled", defaultValue);
        }

        public static void SaveMirrorEnabled(bool enabled)
        {
            SaveRegistryBool("MirrorEnabled", enabled);
        }

        public static int LoadInputMode(int defaultValue)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryRoot, false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("InputMode");
                        if (v is int)
                        {
                            return (int)v;
                        }
                    }
                }
            }
            catch
            {
            }
            return defaultValue;
        }

        public static void SaveInputMode(int mode)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryRoot))
                {
                    if (key != null)
                    {
                        key.SetValue("InputMode", mode, RegistryValueKind.DWord);
                    }
                }
            }
            catch
            {
            }
        }

        private static string GetOrCreateUuid(string valueName)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryRoot))
                {
                    if (key != null)
                    {
                        object existing = key.GetValue(valueName);
                        string s = existing as string;
                        if (!string.IsNullOrEmpty(s) && s.Length >= 16 && s.IndexOf('\\') < 0 && s.IndexOf('/') < 0)
                        {
                            return s;
                        }
                        string created = Guid.NewGuid().ToString("D").ToLowerInvariant();
                        key.SetValue(valueName, created, RegistryValueKind.String);
                        return created;
                    }
                }
            }
            catch
            {
            }
            return Guid.NewGuid().ToString("D").ToLowerInvariant();
        }

        private static bool LoadRegistryBool(string valueName, bool defaultValue)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryRoot, false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue(valueName);
                        if (v is int)
                        {
                            return ((int)v) != 0;
                        }
                    }
                }
            }
            catch
            {
            }
            return defaultValue;
        }

        private static void SaveRegistryBool(string valueName, bool val)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryRoot))
                {
                    if (key != null)
                    {
                        key.SetValue(valueName, val ? 1 : 0, RegistryValueKind.DWord);
                    }
                }
            }
            catch
            {
            }
        }

        private static void SetRegistryString(string valueName, string value)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryRoot))
                {
                    if (key != null)
                    {
                        key.SetValue(valueName, value, RegistryValueKind.String);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
