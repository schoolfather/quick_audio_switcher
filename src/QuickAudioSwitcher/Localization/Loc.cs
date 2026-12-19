using System;
using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Threading;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Localization
{
    /// <summary>
    /// App-wide string lookup with live language switching.
    ///
    /// Strings live in Localization/Strings.resx (English, the default and fallback) and Strings.vi.resx.
    /// XAML binds through <see cref="TrExtension"/> (<c>{loc:Tr Key}</c>), code calls <see cref="Get"/> /
    /// <see cref="Format"/>. Changing <see cref="SetLanguage"/> re-renders every bound string immediately.
    /// </summary>
    public sealed class Loc : INotifyPropertyChanged
    {
        public const string System = "System";
        public const string English = "en-US";
        public const string Vietnamese = "vi-VN";
        public const string German = "de-DE";
        public const string PortugueseBrazil = "pt-BR";

        private static readonly ResourceManager Resources =
            new("QuickAudioSwitcher.Localization.Strings", typeof(Loc).Assembly);

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Generic.Dictionary<string, string>> _cultureCache = new();

        public static Loc Instance { get; } = new();

        private volatile System.Collections.Generic.Dictionary<string, string>? _activeMap;

        private CultureInfo _culture = CultureInfo.GetCultureInfo(English);

        public event PropertyChangedEventHandler? PropertyChanged;
        public event EventHandler? LanguageChanged;

        private Loc()
        {
            _activeMap = GetOrBuildMap(_culture);
        }

        private static System.Collections.Generic.Dictionary<string, string> GetOrBuildMap(CultureInfo culture)
        {
            return _cultureCache.GetOrAdd(culture.Name, _ =>
            {
                var map = new System.Collections.Generic.Dictionary<string, string>(1024, StringComparer.Ordinal);
                try
                {
                    var fallback = Resources.GetResourceSet(CultureInfo.GetCultureInfo(English), true, true);
                    if (fallback != null)
                    {
                        foreach (System.Collections.DictionaryEntry entry in fallback)
                        {
                            if (entry.Key is string k && entry.Value is string v)
                                map[k] = v;
                        }
                    }

                    if (!string.Equals(culture.Name, English, StringComparison.OrdinalIgnoreCase))
                    {
                        var specific = Resources.GetResourceSet(culture, true, true);
                        if (specific != null)
                        {
                            foreach (System.Collections.DictionaryEntry entry in specific)
                            {
                                if (entry.Key is string k && entry.Value is string v)
                                    map[k] = v;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Instance.LogSwallowed(ex);
                }
                return map;
            });
        }

        public CultureInfo Culture => _culture;

        /// <summary>Indexer used by XAML bindings: <c>Binding [Key]</c>.</summary>
        public string this[string key] => Get(key);

        /// <summary>
        /// Resolves a language setting ("en-US", "vi-VN", "de-DE", "pt-BR", or legacy "System") to a supported culture.
        /// Defaults to English ("en-US") when unset or unrecognized; "System" follows Windows display language.
        /// </summary>
        public static CultureInfo Resolve(string? setting)
        {
            if (string.IsNullOrWhiteSpace(setting))
                return CultureInfo.GetCultureInfo(English);

            string trimmed = setting.Trim();
            if (string.Equals(trimmed, Vietnamese, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "vi", StringComparison.OrdinalIgnoreCase))
                return CultureInfo.GetCultureInfo(Vietnamese);
            if (string.Equals(trimmed, German, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "de", StringComparison.OrdinalIgnoreCase))
                return CultureInfo.GetCultureInfo(German);
            if (string.Equals(trimmed, PortugueseBrazil, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "pt", StringComparison.OrdinalIgnoreCase))
                return CultureInfo.GetCultureInfo(PortugueseBrazil);
            if (string.Equals(trimmed, English, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "en", StringComparison.OrdinalIgnoreCase))
                return CultureInfo.GetCultureInfo(English);
            if (string.Equals(trimmed, System, StringComparison.OrdinalIgnoreCase))
            {
                string installed = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName;
                string current = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                if (string.Equals(installed, "vi", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(current, "vi", StringComparison.OrdinalIgnoreCase))
                    return CultureInfo.GetCultureInfo(Vietnamese);
                if (string.Equals(installed, "de", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(current, "de", StringComparison.OrdinalIgnoreCase))
                    return CultureInfo.GetCultureInfo(German);
                if (string.Equals(installed, "pt", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(current, "pt", StringComparison.OrdinalIgnoreCase))
                    return CultureInfo.GetCultureInfo(PortugueseBrazil);
                return CultureInfo.GetCultureInfo(English);
            }

            return CultureInfo.GetCultureInfo(English);
        }

        public void SetLanguage(string? setting)
        {
            var culture = Resolve(setting);
            if (Equals(culture, _culture) && Equals(Thread.CurrentThread.CurrentUICulture, culture)) return;

            _culture = culture;
            _activeMap = GetOrBuildMap(culture);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }

        public static string Get(string key)
        {
            try
            {
                var map = Instance._activeMap;
                if (map != null && map.TryGetValue(key, out var cached))
                    return cached;
                return Resources.GetString(key, Instance._culture) ?? Missing(key);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return Missing(key);
            }
        }

        public static string Format(string key, params object?[] args)
        {
            try
            {
                return string.Format(Instance._culture, Get(key), args);
            }
            catch (FormatException ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return Get(key);
            }
        }

        /// <summary>Binds a dependency property of a control created in code to a localized string (live updates).</summary>
        public static void Bind(global::System.Windows.DependencyObject target, global::System.Windows.DependencyProperty property, string key)
        {
            global::System.Windows.Data.BindingOperations.SetBinding(target, property,
                new global::System.Windows.Data.Binding($"[{key}]") { Source = Instance, Mode = global::System.Windows.Data.BindingMode.OneWay });
        }

        private static string Missing(string key)
        {
            DiagnosticLogger.Instance.LogWarning($"[Loc] Missing string: {key}");
            return key;
        }
    }
}
