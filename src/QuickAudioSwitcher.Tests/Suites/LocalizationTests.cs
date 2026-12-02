using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Text.RegularExpressions;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Localization;
using QuickAudioSwitcher.Tests.Harness;

namespace QuickAudioSwitcher.Tests.Suites
{
    /// <summary>
    /// Guards against the v2.0 1-star review ("everything was in Vietnamese"):
    /// English must be the default, every string must exist in both languages,
    /// and no Vietnamese text may be hardcoded in UI source again.
    /// </summary>
    public class LocalizationTests : ITestSuite
    {
        public string Name => "LocalizationTests";
        public int Tier => 1;

        private static readonly Regex Vietnamese = new(
            "[àáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđĐÀÁẠẢÃÂẦẤẬẨẪĂẰẮẶẲẴÈÉẸẺẼÊỀẾỆỂỄÌÍỊỈĨÒÓỌỎÕÔỒỐỘỔỖƠỜỚỢỞỠÙÚỤỦŨƯỪỨỰỬỮỲÝỴỶỸ]");

        public void RegisterTests(TestRegistry registry)
        {
            registry.Add("Test_Loc_ResourceKeys_MatchBetweenEnglishAndVietnamese", Test_ResourceKeys_Match);
            registry.Add("Test_Loc_Resolve_ExplicitAndFallback", Test_Resolve);
            registry.Add("Test_Loc_SetLanguage_SwitchesStringsLive", Test_SetLanguage_SwitchesStrings);
            registry.Add("Test_Loc_DefaultSettings_UseSystemLanguage", Test_DefaultSettings_UseSystemLanguage);
            registry.Add("Test_Loc_Migration_V20VietnameseDefault_BecomesSystem", Test_Migration_V20Default);
            registry.Add("Test_Loc_Migration_IsIdempotent_AndKeepsExplicitChoiceAfterUpgrade", Test_Migration_Idempotent);
            registry.Add("Test_Loc_NoHardcodedVietnamese_InUiSource", Test_NoHardcodedVietnamese);
            registry.Add("Test_Loc_EveryReferencedKey_Exists", Test_EveryReferencedKeyExists);
        }

        private static string? FindRepoRoot()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "QuickAudioSwitcher.sln")))
            {
                dir = Path.GetDirectoryName(dir);
            }
            return dir;
        }

        private static readonly Regex KeyReference = new(
            @"\{loc:Tr\s+(?:Key=)?(?<k>[A-Za-z][A-Za-z0-9_]*)|Loc\.(?:Get|Format)\(\s*""(?<k>[A-Za-z][A-Za-z0-9_]*)""|Loc\.Bind\([^,]+,[^,]+,\s*""(?<k>[A-Za-z][A-Za-z0-9_]*)""|CoreText\.Get\(\s*""(?<k>[A-Za-z][A-Za-z0-9_]*)""|""(?<k>(?:SettingsVm|Common|Osd|Pro|Trial|Flyout|MicPill|Hotkey|Routing|Lang)_[A-Za-z0-9_]+)""");

        /// <summary>A typo in a key would silently show the raw key name in the UI.</summary>
        private static void Test_EveryReferencedKeyExists()
        {
            string? root = FindRepoRoot();
            if (root == null) return;

            var known = Keys(CultureInfo.InvariantCulture).ToHashSet(StringComparer.Ordinal);
            var missing = new System.Collections.Generic.SortedSet<string>(StringComparer.Ordinal);
            int references = 0;

            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
                         .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) &&
                                     !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                                     !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                                     !f.EndsWith("LocalizationTests.cs") &&
                                     // doc-comment examples live in the localizer itself
                                     !f.EndsWith("Loc.cs") && !f.EndsWith("TrExtension.cs")))
            {
                foreach (Match m in KeyReference.Matches(File.ReadAllText(file)))
                {
                    references++;
                    string key = m.Groups["k"].Value;
                    if (!known.Contains(key)) missing.Add($"{key} ({Path.GetFileName(file)})");
                }
            }

            Assert.IsTrue(references > 200, $"Key scan found only {references} references - regex broken?");
            Assert.IsTrue(missing.Count == 0, "Referenced but not defined in strings.json: " + string.Join(", ", missing));
        }

        private static ResourceManager Manager =>
            new("QuickAudioSwitcher.Localization.Strings", typeof(Loc).Assembly);

        private static string[] Keys(CultureInfo culture)
        {
            var set = Manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
                      ?? throw new InvalidOperationException($"No resource set for '{culture.Name}'");
            return set.Cast<DictionaryEntry>().Select(e => (string)e.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        }

        private static void Test_ResourceKeys_Match()
        {
            // Surface the real reason if the Vietnamese satellite cannot be loaded (e.g. Smart App Control
            // blocking an unsigned freshly built DLL: 0x800711C7) instead of a vague "no resource set".
            try
            {
                typeof(Loc).Assembly.GetSatelliteAssembly(CultureInfo.GetCultureInfo("vi"));
            }
            catch (Exception ex)
            {
                Assert.Fail($"Vietnamese satellite assembly failed to load: {ex.GetType().Name}: {ex.Message}");
            }

            var en = Keys(CultureInfo.InvariantCulture);
            var vi = Keys(CultureInfo.GetCultureInfo("vi"));
            Assert.IsTrue(en.Length > 100, $"Expected the English catalog to be loaded, got {en.Length} keys");
            var missingVi = en.Except(vi).ToArray();
            var extraVi = vi.Except(en).ToArray();
            Assert.IsTrue(missingVi.Length == 0, "Missing in vi: " + string.Join(", ", missingVi));
            Assert.IsTrue(extraVi.Length == 0, "Only in vi: " + string.Join(", ", extraVi));
        }

        private static void Test_Resolve()
        {
            Assert.AreEqual("en-US", Loc.Resolve("en-US").Name);
            Assert.AreEqual("vi-VN", Loc.Resolve("vi-VN").Name);
            var system = Loc.Resolve("System").Name;
            Assert.IsTrue(system is "en-US" or "vi-VN", $"System must resolve to a supported culture, got {system}");
            Assert.AreEqual(system, Loc.Resolve(null).Name, "Missing setting behaves like System");
        }

        private static void Test_SetLanguage_SwitchesStrings()
        {
            var previous = Loc.Instance.Culture.Name;
            try
            {
                Loc.Instance.SetLanguage(Loc.English);
                Assert.AreEqual("Not set", Loc.Get("Hotkey_NotAssigned"));
                Loc.Instance.SetLanguage(Loc.Vietnamese);
                Assert.AreEqual("Chưa gán", Loc.Get("Hotkey_NotAssigned"));
                Assert.AreEqual("Chưa gán", Loc.Instance["Hotkey_NotAssigned"], "XAML indexer must follow the language");
            }
            finally
            {
                Loc.Instance.SetLanguage(previous);
            }
        }

        private static void Test_DefaultSettings_UseSystemLanguage()
        {
            var s = new AppSettings();
            Assert.AreEqual("en-US", s.General.Language);
            Assert.AreEqual(SettingsMigrator.CurrentSchema, s.SchemaVersion);
            Assert.IsFalse(SettingsMigrator.Migrate(s), "Fresh settings need no migration");
        }

        private static void Test_Migration_V20Default()
        {
            var s = new AppSettings { SchemaVersion = 1 };
            s.General.Language = "vi-VN";
            Assert.IsTrue(SettingsMigrator.Migrate(s));
            Assert.AreEqual("System", s.General.Language);
            Assert.AreEqual(SettingsMigrator.CurrentSchema, s.SchemaVersion);
        }

        private static void Test_Migration_Idempotent()
        {
            var s = new AppSettings { SchemaVersion = 1 };
            s.General.Language = "en-US";
            SettingsMigrator.Migrate(s);
            Assert.AreEqual("en-US", s.General.Language, "An explicit English choice is kept");

            // A user who picks Vietnamese AFTER upgrading must keep it.
            s.General.Language = "vi-VN";
            Assert.IsFalse(SettingsMigrator.Migrate(s));
            Assert.AreEqual("vi-VN", s.General.Language);
        }

        private static void Test_NoHardcodedVietnamese()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "QuickAudioSwitcher.sln")))
            {
                dir = Path.GetDirectoryName(dir);
            }
            if (dir == null)
            {
                return; // not running from a source checkout
            }

            var offenders = new System.Collections.Generic.List<string>();
            foreach (var project in new[] { "QuickAudioSwitcher", "QuickAudioSwitcher.Core" })
            {
                foreach (var file in Directory.EnumerateFiles(Path.Combine(dir, "src", project), "*.*", SearchOption.AllDirectories)
                             .Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml"))
                             .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                                         !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
                {
                    int lineNo = 0;
                    bool inXmlComment = false;
                    foreach (var raw in File.ReadLines(file))
                    {
                        lineNo++;
                        string line = raw.Trim();
                        if (file.EndsWith(".xaml"))
                        {
                            if (inXmlComment) { if (line.Contains("-->")) inXmlComment = false; continue; }
                            if (line.StartsWith("<!--")) { inXmlComment = !line.Contains("-->"); continue; }
                            // Language names are shown in their own language on purpose.
                            if (line.Contains("Tag=\"vi-VN\"")) continue;
                        }
                        else
                        {
                            if (line.StartsWith("//") || line.StartsWith("*")) continue;
                            int comment = line.IndexOf("//", StringComparison.Ordinal);
                            if (comment >= 0 && !line.Substring(0, comment).Contains('"')) line = line.Substring(0, comment);
                        }

                        if (Vietnamese.IsMatch(line))
                        {
                            offenders.Add($"{Path.GetFileName(file)}:{lineNo}");
                        }
                    }
                }
            }

            Assert.IsTrue(offenders.Count == 0,
                "Hardcoded Vietnamese UI text (move it to Localization/strings.json): " + string.Join(", ", offenders.Take(20)));
        }
    }
}
