using System;
using System.Collections.Generic;
using System.Linq;
using QuickAudioSwitcher.Core.Models;

namespace QuickAudioSwitcher.Core.Services
{
    public static class HotkeyHelper
    {
        // Reserved Windows System Shortcuts that should never be registered
        public static readonly HashSet<string> ReservedSystemShortcuts = new(StringComparer.OrdinalIgnoreCase)
        {
            "Ctrl+Alt+Delete",
            "Win+L",
            "Win+D",
            "Win+E",
            "Win+R",
            "Win+X",
            "Win+Tab",
            "Alt+Tab",
            "Alt+F4",
            "Ctrl+Shift+Escape",
            "Ctrl+Shift+Esc"
        };

        public static string? NormalizeVirtualKey(int virtualKey)
        {
            if (virtualKey <= 0) return null;
            return VirtualKeyMap.NormalizeVirtualKey((uint)virtualKey);
        }

        public static bool IsModifierVirtualKey(int virtualKey)
        {
            if (virtualKey <= 0) return false;
            return VirtualKeyMap.IsModifierVirtualKey((uint)virtualKey);
        }

        public static List<string> ExtractModifiers(bool ctrl, bool alt, bool shift, bool win)
        {
            var list = new List<string>(4);
            if (ctrl) list.Add("Ctrl");
            if (alt) list.Add("Alt");
            if (shift) list.Add("Shift");
            if (win) list.Add("Win");
            return list;
        }

        public static bool IsFunctionKey(string key)
        {
            return !string.IsNullOrWhiteSpace(key) &&
                   key.StartsWith("F", StringComparison.OrdinalIgnoreCase) &&
                   int.TryParse(key.AsSpan(1), out int fNum) && fNum >= 1 && fNum <= 24;
        }

        public static bool IsMediaKey(string key)
        {
            return !string.IsNullOrWhiteSpace(key) &&
                   (key.StartsWith("Media", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("Volume", StringComparison.OrdinalIgnoreCase));
        }

        public static bool ValidateModifiers(string key, IReadOnlyList<string>? modifiers, bool allowNoModifierForFunctionKeys, out string? errorMessage)
        {
            errorMessage = null;

            bool isFunc = IsFunctionKey(key);
            bool isMedia = IsMediaKey(key);

            // Function keys & Media keys may exist without modifiers if allowed
            if ((isFunc || isMedia) && allowNoModifierForFunctionKeys)
            {
                return true;
            }

            // General keys require at least one modifier
            if (modifiers == null || modifiers.Count == 0)
            {
                errorMessage = CoreText.Get("Hotkey_NeedsModifier", "Letter and number keys need at least one modifier (Ctrl, Alt or Win).");
                return false;
            }

            // Shift alone is disallowed for general keys (interferes with normal typing/casing)
            if (modifiers.Count == 1 && string.Equals(modifiers[0], "Shift", StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = CoreText.Get("Hotkey_ShiftOnly", "Shift alone cannot be used as the modifier for a regular key.");
                return false;
            }

            return true;
        }

        public static bool CheckConflict(
            HotkeyBinding candidate,
            IEnumerable<HotkeyBinding>? existingBindings,
            out string? conflictMessage)
        {
            conflictMessage = null;

            if (string.IsNullOrWhiteSpace(candidate.Key))
            {
                return false;
            }

            string chordString = FormatChordJoined(candidate.Modifiers, candidate.Key);

            // 1. Check against Windows Reserved Shortcuts
            if (ReservedSystemShortcuts.Contains(chordString))
            {
                conflictMessage = string.Format(System.Globalization.CultureInfo.CurrentCulture, CoreText.Get("Hotkey_ConflictReserved", "Hotkey '{0}' conflicts with a Windows reserved shortcut."), chordString);
                return true;
            }

            // 2. Check against Existing QAS Hotkeys
            if (existingBindings != null)
            {
                foreach (var b in existingBindings)
                {
                    if (b == null || !b.Enabled) continue;

                    if (string.Equals(b.Key, candidate.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        var bMods = b.Modifiers ?? [];
                        var cMods = candidate.Modifiers ?? [];

                        bool modifiersMatch = bMods.Count == cMods.Count &&
                                              !bMods.Except(cMods, StringComparer.OrdinalIgnoreCase).Any();

                        if (modifiersMatch)
                        {
                            conflictMessage = string.Format(System.Globalization.CultureInfo.CurrentCulture, CoreText.Get("Hotkey_ConflictExisting", "Hotkey '{0}' conflicts with an existing assignment."), chordString);
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        public static string FormatChordJoined(IReadOnlyList<string>? modifiers, string key)
        {
            return modifiers != null && modifiers.Count > 0
                ? $"{string.Join("+", modifiers)}+{key}"
                : key;
        }

        public static string FormatChordDisplay(IReadOnlyList<string>? modifiers, string? key, string? emptyText = null)
        {
            if (string.IsNullOrEmpty(key))
            {
                return emptyText ?? CoreText.Get("HotkeyRec_001", "Not set");
            }

            if (modifiers == null || modifiers.Count == 0)
            {
                return key;
            }

            return $"{string.Join(" + ", modifiers)} + {key}";
        }

        public static bool AreChordsEqual(HotkeyBinding? a, HotkeyBinding? b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;

            if (!string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase))
                return false;

            var aMods = a.Modifiers ?? [];
            var bMods = b.Modifiers ?? [];

            return aMods.Count == bMods.Count &&
                   !aMods.Except(bMods, StringComparer.OrdinalIgnoreCase).Any();
        }
    }
}
