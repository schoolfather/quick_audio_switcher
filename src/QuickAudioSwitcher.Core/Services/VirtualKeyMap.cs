using System;
using System.Collections.Generic;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    /// <summary>
    /// Pure Win32 Virtual-Key (VK_*) bidirectional mapping shared between HotkeyHelper and GlobalHotkeyService.
    /// Zero WPF dependency (L-2). Guarantees round-trip consistency: NormalizeVirtualKey <-> TryParseKeyName / TryParseBinding.
    /// </summary>
    public static class VirtualKeyMap
    {
        private static readonly Dictionary<uint, string> VkToName = new();
        private static readonly Dictionary<string, uint> NameToVk = new(StringComparer.OrdinalIgnoreCase);

        static VirtualKeyMap()
        {
            // Letters A-Z (0x41 - 0x5A)
            for (uint vk = 0x41; vk <= 0x5A; vk++)
            {
                string name = ((char)vk).ToString();
                Register(vk, name);
            }

            // Top-row digits 0-9 (0x30 - 0x39)
            for (uint vk = 0x30; vk <= 0x39; vk++)
            {
                string name = ((char)vk).ToString();
                Register(vk, name, $"D{name}");
            }

            // NumPad 0-9 (0x60 - 0x69)
            for (uint i = 0; i <= 9; i++)
            {
                Register(0x60 + i, $"NumPad{i}");
            }

            // NumPad operators
            Register(0x6A, "Multiply");
            Register(0x6B, "Add");
            Register(0x6D, "Subtract");
            Register(0x6E, "Decimal");
            Register(0x6F, "Divide");

            // Function keys F1-F24 (0x70 - 0x87)
            for (uint i = 1; i <= 24; i++)
            {
                Register(0x70 + (i - 1), $"F{i}");
            }

            // Navigation & editing keys
            Register(0x08, "Back", "Backspace");
            Register(0x09, "Tab");
            Register(0x0D, "Enter", "Return");
            Register(0x13, "Pause");
            Register(0x14, "Capital", "Caps", "CapsLock");
            Register(0x1B, "Escape", "Esc");
            Register(0x20, "Space");
            Register(0x21, "PageUp", "Prior");
            Register(0x22, "PageDown", "Next");
            Register(0x23, "End");
            Register(0x24, "Home");
            Register(0x25, "Left");
            Register(0x26, "Up");
            Register(0x27, "Right");
            Register(0x28, "Down");
            Register(0x2C, "PrintScreen", "Snapshot");
            Register(0x2D, "Insert");
            Register(0x2E, "Delete");
            Register(0x90, "NumLock");
            Register(0x91, "Scroll");

            // Volume & Media keys
            Register(0xAD, "VolumeMute");
            Register(0xAE, "VolumeDown");
            Register(0xAF, "VolumeUp");
            Register(0xB0, "MediaNextTrack");
            Register(0xB1, "MediaPreviousTrack");
            Register(0xB2, "MediaStop");
            Register(0xB3, "MediaPlayPause");

            // OEM punctuation keys
            Register(0xBA, "OemSemicolon", "Oem1");
            Register(0xBB, "OemPlus");
            Register(0xBC, "OemComma");
            Register(0xBD, "OemMinus");
            Register(0xBE, "OemPeriod");
            Register(0xBF, "OemQuestion", "Oem2");
            Register(0xC0, "OemTilde", "Oem3");
            Register(0xDB, "OemOpenBrackets", "Oem4");
            Register(0xDC, "OemPipe", "Oem5");
            Register(0xDD, "OemCloseBrackets", "Oem6");
            Register(0xDE, "OemQuotes", "Oem7");
            Register(0xDF, "Oem8");
            Register(0xE2, "OemBackslash", "Oem102");
        }

        private static void Register(uint vk, string canonicalName, params string[] aliases)
        {
            VkToName[vk] = canonicalName;
            NameToVk[canonicalName] = vk;
            foreach (var alias in aliases)
            {
                NameToVk[alias] = vk;
            }
        }

        public static IReadOnlyDictionary<uint, string> CanonicalKeys => VkToName;

        public static string? NormalizeVirtualKey(uint vk)
        {
            return VkToName.TryGetValue(vk, out var name) ? name : null;
        }

        public static bool IsModifierVirtualKey(uint vk)
        {
            return vk is 0x10 or 0xA0 or 0xA1 // Shift, LShift, RShift
                      or 0x11 or 0xA2 or 0xA3 // Control, LCtrl, RCtrl
                      or 0x12 or 0xA4 or 0xA5 // Alt/Menu, LAlt, RAlt
                      or 0x5B or 0x5C;        // LWin, RWin
        }

        public static bool TryParseKeyName(string? keyName, out uint vk)
        {
            vk = 0;
            if (string.IsNullOrWhiteSpace(keyName)) return false;
            return NameToVk.TryGetValue(keyName.Trim(), out vk);
        }

        public static bool TryParseBinding(HotkeyBinding? binding, out uint modifiers, out uint vk)
        {
            modifiers = Win32Native.MOD_NOREPEAT;
            vk = 0;
            if (binding == null || string.IsNullOrWhiteSpace(binding.Key)) return false;

            if (binding.Modifiers != null)
            {
                foreach (var mod in binding.Modifiers)
                {
                    if (string.Equals(mod, "Win", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(mod, "Windows", StringComparison.OrdinalIgnoreCase))
                    {
                        modifiers |= Win32Native.MOD_WIN;
                    }
                    else if (string.Equals(mod, "Alt", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(mod, "Menu", StringComparison.OrdinalIgnoreCase))
                    {
                        modifiers |= Win32Native.MOD_ALT;
                    }
                    else if (string.Equals(mod, "Ctrl", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(mod, "Control", StringComparison.OrdinalIgnoreCase))
                    {
                        modifiers |= Win32Native.MOD_CONTROL;
                    }
                    else if (string.Equals(mod, "Shift", StringComparison.OrdinalIgnoreCase))
                    {
                        modifiers |= Win32Native.MOD_SHIFT;
                    }
                }
            }

            return TryParseKeyName(binding.Key, out vk);
        }
    }
}
