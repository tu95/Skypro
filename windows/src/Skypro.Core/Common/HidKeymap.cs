using System;
using System.Collections.Generic;

namespace Skypro.Core.Common
{
    public struct ScanCodeMapping
    {
        public ushort Code;
        public bool Extended;

        public ScanCodeMapping(ushort code, bool extended)
        {
            Code = code;
            Extended = extended;
        }
    }

    // Windows Virtual-Key <-> USB HID Usage Page 0x07 <-> AT Set 1 Scan Code mappings
    public static class HidKeymap
    {
        private static readonly Dictionary<ushort, ScanCodeMapping> HidToScanCode = BuildHidToScanCode();

        public static ushort VkToHidUsage(uint vkCode, bool extended)
        {
            // Letters A-Z -> 0x04..0x1D
            if (vkCode >= 0x41u && vkCode <= 0x5Au)
            {
                return (ushort)(0x04u + (vkCode - 0x41u));
            }
            // Top-row digits 1-9 -> 0x1E..0x26, 0 -> 0x27
            if (vkCode >= 0x31u && vkCode <= 0x39u)
            {
                return (ushort)(0x1Eu + (vkCode - 0x31u));
            }
            if (vkCode == 0x30u)
            {
                return 0x27;
            }
            // F1..F12 -> 0x3A..0x45
            if (vkCode >= 0x70u && vkCode <= 0x7Bu)
            {
                return (ushort)(0x3Au + (vkCode - 0x70u));
            }
            // F13..F24 -> 0x68..0x73
            if (vkCode >= 0x7Cu && vkCode <= 0x87u)
            {
                return (ushort)(0x68u + (vkCode - 0x7Cu));
            }

            switch (vkCode)
            {
                case 0x0D: return extended ? (ushort)0x58 : (ushort)0x28; // Return / Keypad Enter
                case 0x1B: return 0x29; // Escape
                case 0x08: return 0x2A; // Backspace
                case 0x09: return 0x2B; // Tab
                case 0x20: return 0x2C; // Space
                case 0xBD: return 0x2D; // -
                case 0xBB: return 0x2E; // =
                case 0xDB: return 0x2F; // [
                case 0xDD: return 0x30; // ]
                case 0xDC: return 0x31; // \
                case 0xBA: return 0x33; // ;
                case 0xDE: return 0x34; // '
                case 0xC0: return 0x35; // `
                case 0xBC: return 0x36; // ,
                case 0xBE: return 0x37; // .
                case 0xBF: return 0x38; // /
                case 0x14: return 0x39; // Caps Lock

                case 0x2C: return 0x46; // Print Screen
                case 0x91: return 0x47; // Scroll Lock
                case 0x13: return 0x48; // Pause
                case 0x2D: return 0x49; // Insert
                case 0x24: return 0x4A; // Home
                case 0x21: return 0x4B; // Page Up
                case 0x2E: return 0x4C; // Delete
                case 0x23: return 0x4D; // End
                case 0x22: return 0x4E; // Page Down
                case 0x27: return 0x4F; // Right
                case 0x25: return 0x50; // Left
                case 0x28: return 0x51; // Down
                case 0x26: return 0x52; // Up

                case 0x90: return 0x53; // Num Lock
                case 0x6F: return 0x54; // Numpad /
                case 0x6A: return 0x55; // Numpad *
                case 0x6D: return 0x56; // Numpad -
                case 0x6B: return 0x57; // Numpad +
                case 0x61: return 0x59; // Numpad 1
                case 0x62: return 0x5A; // Numpad 2
                case 0x63: return 0x5B; // Numpad 3
                case 0x64: return 0x5C; // Numpad 4
                case 0x65: return 0x5D; // Numpad 5
                case 0x66: return 0x5E; // Numpad 6
                case 0x67: return 0x5F; // Numpad 7
                case 0x68: return 0x60; // Numpad 8
                case 0x69: return 0x61; // Numpad 9
                case 0x60: return 0x62; // Numpad 0
                case 0x6E: return 0x63; // Numpad .

                case 0xA2: return 0xE0; // LControl
                case 0x11: return extended ? (ushort)0xE4 : (ushort)0xE0;
                case 0xA0: return 0xE1; // LShift
                case 0x10: return extended ? (ushort)0xE5 : (ushort)0xE1;
                case 0xA4: return 0xE2; // LAlt
                case 0x12: return extended ? (ushort)0xE6 : (ushort)0xE2;
                case 0x5B: return 0xE3; // LWin
                case 0xA3: return 0xE4; // RControl
                case 0xA1: return 0xE5; // RShift
                case 0xA5: return 0xE6; // RAlt
                case 0x5C: return 0xE7; // RWin

                default: return 0;
            }
        }

        public static byte VkToModifierBit(uint vkCode)
        {
            switch (vkCode)
            {
                case 0xA2: case 0x11: return HidModifierMask.LCtrl;
                case 0xA0: case 0x10: return HidModifierMask.LShift;
                case 0xA4: case 0x12: return HidModifierMask.LAlt;
                case 0x5B: return HidModifierMask.LGui;
                case 0xA3: return HidModifierMask.RCtrl;
                case 0xA1: return HidModifierMask.RShift;
                case 0xA5: return HidModifierMask.RAlt;
                case 0x5C: return HidModifierMask.RGui;
                default: return 0;
            }
        }

        public static byte ModifierMaskFromKeyState(bool lCtrl, bool lShift, bool lAlt, bool lGui,
                                                    bool rCtrl, bool rShift, bool rAlt, bool rGui)
        {
            byte m = 0;
            if (lCtrl) m |= HidModifierMask.LCtrl;
            if (lShift) m |= HidModifierMask.LShift;
            if (lAlt) m |= HidModifierMask.LAlt;
            if (lGui) m |= HidModifierMask.LGui;
            if (rCtrl) m |= HidModifierMask.RCtrl;
            if (rShift) m |= HidModifierMask.RShift;
            if (rAlt) m |= HidModifierMask.RAlt;
            if (rGui) m |= HidModifierMask.RGui;
            return m;
        }

        public static bool TryHidUsageToScanCode(ushort hidUsage, out ScanCodeMapping mapping)
        {
            return HidToScanCode.TryGetValue(hidUsage, out mapping);
        }

        private static Dictionary<ushort, ScanCodeMapping> BuildHidToScanCode()
        {
            Dictionary<ushort, ScanCodeMapping> m = new Dictionary<ushort, ScanCodeMapping>();

            // Letters
            m[0x04] = new ScanCodeMapping(0x1E, false); // A
            m[0x05] = new ScanCodeMapping(0x30, false); // B
            m[0x06] = new ScanCodeMapping(0x2E, false); // C
            m[0x07] = new ScanCodeMapping(0x20, false); // D
            m[0x08] = new ScanCodeMapping(0x12, false); // E
            m[0x09] = new ScanCodeMapping(0x21, false); // F
            m[0x0A] = new ScanCodeMapping(0x22, false); // G
            m[0x0B] = new ScanCodeMapping(0x23, false); // H
            m[0x0C] = new ScanCodeMapping(0x17, false); // I
            m[0x0D] = new ScanCodeMapping(0x24, false); // J
            m[0x0E] = new ScanCodeMapping(0x25, false); // K
            m[0x0F] = new ScanCodeMapping(0x26, false); // L
            m[0x10] = new ScanCodeMapping(0x32, false); // M
            m[0x11] = new ScanCodeMapping(0x31, false); // N
            m[0x12] = new ScanCodeMapping(0x18, false); // O
            m[0x13] = new ScanCodeMapping(0x19, false); // P
            m[0x14] = new ScanCodeMapping(0x10, false); // Q
            m[0x15] = new ScanCodeMapping(0x13, false); // R
            m[0x16] = new ScanCodeMapping(0x1F, false); // S
            m[0x17] = new ScanCodeMapping(0x14, false); // T
            m[0x18] = new ScanCodeMapping(0x16, false); // U
            m[0x19] = new ScanCodeMapping(0x2F, false); // V
            m[0x1A] = new ScanCodeMapping(0x11, false); // W
            m[0x1B] = new ScanCodeMapping(0x2D, false); // X
            m[0x1C] = new ScanCodeMapping(0x15, false); // Y
            m[0x1D] = new ScanCodeMapping(0x2C, false); // Z

            // Digits
            m[0x1E] = new ScanCodeMapping(0x02, false); // 1
            m[0x1F] = new ScanCodeMapping(0x03, false); // 2
            m[0x20] = new ScanCodeMapping(0x04, false); // 3
            m[0x21] = new ScanCodeMapping(0x05, false); // 4
            m[0x22] = new ScanCodeMapping(0x06, false); // 5
            m[0x23] = new ScanCodeMapping(0x07, false); // 6
            m[0x24] = new ScanCodeMapping(0x08, false); // 7
            m[0x25] = new ScanCodeMapping(0x09, false); // 8
            m[0x26] = new ScanCodeMapping(0x0A, false); // 9
            m[0x27] = new ScanCodeMapping(0x0B, false); // 0

            // Controls & Punctuation
            m[0x28] = new ScanCodeMapping(0x1C, false); // Return
            m[0x29] = new ScanCodeMapping(0x01, false); // Escape
            m[0x2A] = new ScanCodeMapping(0x0E, false); // Backspace
            m[0x2B] = new ScanCodeMapping(0x0F, false); // Tab
            m[0x2C] = new ScanCodeMapping(0x39, false); // Space
            m[0x2D] = new ScanCodeMapping(0x0C, false); // -
            m[0x2E] = new ScanCodeMapping(0x0D, false); // =
            m[0x2F] = new ScanCodeMapping(0x1A, false); // [
            m[0x30] = new ScanCodeMapping(0x1B, false); // ]
            m[0x31] = new ScanCodeMapping(0x2B, false); // \
            m[0x33] = new ScanCodeMapping(0x27, false); // ;
            m[0x34] = new ScanCodeMapping(0x28, false); // '
            m[0x35] = new ScanCodeMapping(0x29, false); // `
            m[0x36] = new ScanCodeMapping(0x33, false); // ,
            m[0x37] = new ScanCodeMapping(0x34, false); // .
            m[0x38] = new ScanCodeMapping(0x35, false); // /
            m[0x39] = new ScanCodeMapping(0x3A, false); // Caps Lock

            // F1..F10 -> 0x3B..0x44, F11 -> 0x57, F12 -> 0x58
            for (ushort i = 0; i < 10; i++)
            {
                m[(ushort)(0x3A + i)] = new ScanCodeMapping((ushort)(0x3B + i), false);
            }
            m[0x44] = new ScanCodeMapping(0x57, false); // F11
            m[0x45] = new ScanCodeMapping(0x58, false); // F12

            // Navigation & Arrows (extended E0)
            m[0x49] = new ScanCodeMapping(0x52, true); // Insert
            m[0x4A] = new ScanCodeMapping(0x47, true); // Home
            m[0x4B] = new ScanCodeMapping(0x49, true); // Page Up
            m[0x4C] = new ScanCodeMapping(0x53, true); // Delete
            m[0x4D] = new ScanCodeMapping(0x4F, true); // End
            m[0x4E] = new ScanCodeMapping(0x51, true); // Page Down
            m[0x4F] = new ScanCodeMapping(0x4D, true); // Right
            m[0x50] = new ScanCodeMapping(0x4B, true); // Left
            m[0x51] = new ScanCodeMapping(0x50, true); // Down
            m[0x52] = new ScanCodeMapping(0x48, true); // Up

            // Numpad
            m[0x53] = new ScanCodeMapping(0x45, false); // NumLock
            m[0x54] = new ScanCodeMapping(0x35, true);  // Numpad /
            m[0x55] = new ScanCodeMapping(0x37, false); // Numpad *
            m[0x56] = new ScanCodeMapping(0x4A, false); // Numpad -
            m[0x57] = new ScanCodeMapping(0x4E, false); // Numpad +
            m[0x58] = new ScanCodeMapping(0x1C, true);  // Numpad Enter
            m[0x59] = new ScanCodeMapping(0x4F, false); // Numpad 1
            m[0x5A] = new ScanCodeMapping(0x50, false); // Numpad 2
            m[0x5B] = new ScanCodeMapping(0x51, false); // Numpad 3
            m[0x5C] = new ScanCodeMapping(0x4B, false); // Numpad 4
            m[0x5D] = new ScanCodeMapping(0x4C, false); // Numpad 5
            m[0x5E] = new ScanCodeMapping(0x4D, false); // Numpad 6
            m[0x5F] = new ScanCodeMapping(0x47, false); // Numpad 7
            m[0x60] = new ScanCodeMapping(0x48, false); // Numpad 8
            m[0x61] = new ScanCodeMapping(0x49, false); // Numpad 9
            m[0x62] = new ScanCodeMapping(0x52, false); // Numpad 0
            m[0x63] = new ScanCodeMapping(0x53, false); // Numpad .

            // Modifiers
            m[0xE0] = new ScanCodeMapping(0x1D, false); // LControl
            m[0xE1] = new ScanCodeMapping(0x2A, false); // LShift
            m[0xE2] = new ScanCodeMapping(0x38, false); // LAlt
            m[0xE3] = new ScanCodeMapping(0x5B, true);  // LGui
            m[0xE4] = new ScanCodeMapping(0x1D, true);  // RControl
            m[0xE5] = new ScanCodeMapping(0x36, false); // RShift
            m[0xE6] = new ScanCodeMapping(0x38, true);  // RAlt
            m[0xE7] = new ScanCodeMapping(0x5C, true);  // RGui

            return m;
        }
    }
}
