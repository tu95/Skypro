using System;
using System.IO;

namespace Skypro.Core.Common
{
    // "No False Kills" filter matching src/common/sd_input_filter.h & COMPATIBILITY.md:
    // lets system media/volume/brightness keys and Windows IME processes pass through untouched.
    public static class InputFilter
    {
        public static bool IsPassthroughSystemKey(uint vkCode)
        {
            switch (vkCode)
            {
                case 0x5F: // VK_SLEEP
                case 0xAD: // VK_VOLUME_MUTE
                case 0xAE: // VK_VOLUME_DOWN
                case 0xAF: // VK_VOLUME_UP
                case 0xB0: // VK_MEDIA_NEXT_TRACK
                case 0xB1: // VK_MEDIA_PREV_TRACK
                case 0xB2: // VK_MEDIA_STOP
                case 0xB3: // VK_MEDIA_PLAY_PAUSE
                case 0xB4: // VK_LAUNCH_MAIL
                case 0xB5: // VK_LAUNCH_MEDIA_SELECT
                case 0xB6: // VK_LAUNCH_APP1
                case 0xB7: // VK_LAUNCH_APP2
                case 0xE7: // VK_PACKET (Unicode / IME injected text)
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsInputMethodProcessPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            string normalized = path.Replace('/', '\\');
            if (normalized.IndexOf("\\..\\", StringComparison.Ordinal) >= 0 ||
                normalized.EndsWith("\\..", StringComparison.Ordinal))
            {
                return false;
            }

            string lower = normalized.ToLowerInvariant();
            string fileName = Path.GetFileName(lower);
            bool isUnderWindowsSystem =
                lower.Contains("\\windows\\system32\\") ||
                lower.Contains("\\windows\\syswow64\\") ||
                lower.Contains("\\windows\\systemapps\\") ||
                lower.Contains("\\windows\\immersivecontrolpanel\\");

            if (!isUnderWindowsSystem)
            {
                return false;
            }

            return fileName == "chsime.exe" ||
                   fileName == "chtime.exe" ||
                   fileName == "imjpuex.exe" ||
                   fileName == "imkrtip.exe" ||
                   fileName == "textinputhost.exe" ||
                   fileName == "ctfmon.exe" ||
                   fileName == "tabtip.exe";
        }
    }
}
