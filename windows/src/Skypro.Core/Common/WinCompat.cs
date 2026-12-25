using System;
using System.Runtime.InteropServices;
using Skypro.Core.Native;

namespace Skypro.Core.Common
{
    public struct WindowsVersionInfo
    {
        public uint Major;
        public uint Minor;
        public uint Build;
    }

    // Centralized Windows version detection & compatibility policy registry
    // (mirroring src/common/sd_macos_compat.h/.m).
    public static class WinCompat
    {
        private static readonly object InitLock = new object();
        private static bool _initialized;
        private static WindowsVersionInfo _cachedVersion;
        private static string _cachedSummary;

        public const uint MinExcludeFromCaptureBuild = 19041u; // Windows 10 2004
        public const uint MinWindows11Build = 22000u;          // Windows 11 21H2

        private static void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }
            lock (InitLock)
            {
                if (_initialized)
                {
                    return;
                }
                Win32Native.OSVERSIONINFOEXW info = new Win32Native.OSVERSIONINFOEXW();
                info.dwOSVersionInfoSize = (uint)Marshal.SizeOf(typeof(Win32Native.OSVERSIONINFOEXW));
                int status = Win32Native.RtlGetVersion(ref info);
                if (status == 0)
                {
                    _cachedVersion = new WindowsVersionInfo
                    {
                        Major = info.dwMajorVersion,
                        Minor = info.dwMinorVersion,
                        Build = info.dwBuildNumber
                    };
                }
                else
                {
                    Version fallback = Environment.OSVersion.Version;
                    _cachedVersion = new WindowsVersionInfo
                    {
                        Major = (uint)fallback.Major,
                        Minor = (uint)fallback.Minor,
                        Build = (uint)fallback.Build
                    };
                }

                _cachedSummary = BuildSummary(
                    _cachedVersion,
                    SupportsExcludeFromCaptureForBuild(_cachedVersion.Build),
                    CrossProcessWdaCaptureBlockedByKernel);
                _initialized = true;
            }
        }

        public static WindowsVersionInfo RuntimeVersion()
        {
            EnsureInitialized();
            return _cachedVersion;
        }

        public static bool IsAtLeastBuild(uint minBuild)
        {
            return RuntimeVersion().Build >= minBuild;
        }

        public static bool IsWindows11
        {
            get { return IsAtLeastBuild(MinWindows11Build); }
        }

        public static bool SupportsExcludeFromCapture
        {
            get { return SupportsExcludeFromCaptureForBuild(RuntimeVersion().Build); }
        }

        public static bool SupportsExcludeFromCaptureForBuild(uint build)
        {
            return build >= MinExcludeFromCaptureBuild;
        }

        // Documented Windows kernel boundary (verified on Windows 11 26300):
        // win32kfull.sys / DWM zeroes or blocks cross-process PrintWindow, WM_PRINT,
        // BitBlt(GetWindowDC), and DwmRegisterThumbnail frames for WDA_EXCLUDEFROMCAPTURE windows.
        // Skypro NEVER uses DLL injection or kernel patching to bypass this boundary.
        public static bool CrossProcessWdaCaptureBlockedByKernel
        {
            get { return true; }
        }

        public static string BuildSummary(WindowsVersionInfo v, bool wdaExcludeSupported, bool crossProcBlocked)
        {
            string osLabel = v.Build >= MinWindows11Build ? "Windows 11" : "Windows 10";
            return string.Format(
                "{0} {1}.{2}.{3} (wdaExclude=0x{4:X}, crossProcWdaBlocked={5}, noHook=1)",
                osLabel,
                v.Major,
                v.Minor,
                v.Build,
                wdaExcludeSupported ? Win32Native.WDA_EXCLUDEFROMCAPTURE : Win32Native.WDA_MONITOR,
                crossProcBlocked ? 1 : 0);
        }

        public static string Summary()
        {
            EnsureInitialized();
            return _cachedSummary;
        }
    }
}
