using System;
using System.Globalization;

namespace QuickAudioSwitcher.Core
{
    /// <summary>
    /// Localization hook for the few user-visible strings produced inside Core (which cannot reference the
    /// app's resources). The app sets <see cref="Resolver"/> to its localizer at startup; without it
    /// (tests, CLI fast path) the English fallback is used.
    /// </summary>
    public static class CoreText
    {
        public static Func<string, string?>? Resolver { get; set; }

        public static string Get(string key, string englishFallback)
        {
            try
            {
                var value = Resolver?.Invoke(key);
                return string.IsNullOrEmpty(value) || value == key ? englishFallback : value;
            }
            catch (Exception)
            {
                return englishFallback;
            }
        }

        /// <summary>
        /// Truncates a string by Unicode grapheme clusters (never splitting Vietnamese combining diacritics or surrogate pairs).
        /// </summary>
        public static string TruncateGraphemes(string? text, int maxGraphemes, string ellipsis = "…")
        {
            if (string.IsNullOrEmpty(text) || maxGraphemes <= 0) return string.Empty;
            var info = new StringInfo(text);
            int total = info.LengthInTextElements;
            if (total <= maxGraphemes) return text;
            int take = Math.Max(1, maxGraphemes - (string.IsNullOrEmpty(ellipsis) ? 0 : 1));
            return info.SubstringByTextElements(0, take) + ellipsis;
        }
    }
}
