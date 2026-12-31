using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace QuickAudioSwitcher.ViewModels
{
    public class ProfilesAndRulesTabViewModel : ViewModelBase
    {
        private readonly AppSettings _settings;
        private readonly IProfileManager _profileManager;
        private readonly IAutoSwitchRuleEngine _ruleEngine;
        private readonly IAudioDeviceService _deviceService;
        private readonly Action _onChangedCallback;
        private readonly Action<string> _showStatusCallback;

        public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];
        public ObservableCollection<RuleItemViewModel> Rules { get; } = [];

        public ProfileEditorViewModel ProfileEditor { get; }
        public RuleEditorViewModel RuleEditor { get; }

        private bool _isProfileEditorOpen;
        public bool IsProfileEditorOpen
        {
            get => _isProfileEditorOpen;
            set => SetProperty(ref _isProfileEditorOpen, value);
        }

        private bool _isRuleEditorOpen;
        public bool IsRuleEditorOpen
        {
            get => _isRuleEditorOpen;
            set => SetProperty(ref _isRuleEditorOpen, value);
        }

        private string? _editingProfileId;
        private string? _editingRuleId;

        // Commands
        public ICommand AddProfileCommand { get; }
        public ICommand EditProfileCommand { get; }
        public ICommand CloneProfileCommand { get; }
        public ICommand DeleteProfileCommand { get; }
        public ICommand TestActivateProfileCommand { get; }
        public ICommand SaveProfileEditorCommand { get; }
        public ICommand CancelProfileEditorCommand { get; }

        public ICommand AddRuleCommand { get; }
        public ICommand EditRuleCommand { get; }
        public ICommand CloneRuleCommand { get; }
        public ICommand PauseRulesCommand { get; }
        public ICommand ResumeRulesCommand { get; }
        public ICommand PreviewRuleCommand { get; }
        public ICommand LastRuleRunCommand { get; }
        public ICommand ExportProfilesCommand { get; }
        public ICommand ImportProfilesCommand { get; }

        private string _ruleStatus = "";
        public string RuleStatus
        {
            get => _ruleStatus;
            private set => SetProperty(ref _ruleStatus, value);
        }
        public ICommand DeleteRuleCommand { get; }
        public ICommand MoveRuleUpCommand { get; }
        public ICommand MoveRuleDownCommand { get; }
        public ICommand SaveRuleEditorCommand { get; }
        public ICommand CancelRuleEditorCommand { get; }

        public ProfilesAndRulesTabViewModel(
            AppSettings settings,
            IProfileManager profileManager,
            IAutoSwitchRuleEngine ruleEngine,
            IAudioDeviceService deviceService,
            Action onChangedCallback,
            Action<string> showStatusCallback)
        {
            _settings = settings;
            _profileManager = profileManager;
            _ruleEngine = ruleEngine;
            _deviceService = deviceService;
            _onChangedCallback = onChangedCallback;
            _showStatusCallback = showStatusCallback;

            ProfileEditor = new ProfileEditorViewModel(_deviceService);
            RuleEditor = new RuleEditorViewModel(_profileManager);

            // Profile Commands
            AddProfileCommand = new RelayCommand(OpenAddProfile);
            EditProfileCommand = new RelayCommand(param => OpenEditProfile(param as string));
            CloneProfileCommand = new RelayCommand(param => CloneProfile(param as string));
            DeleteProfileCommand = new RelayCommand(param => DeleteProfile(param as string));
            TestActivateProfileCommand = new AsyncRelayCommand(param => TestActivateProfileAsync(param as string));
            SaveProfileEditorCommand = new RelayCommand(SaveProfileEditor);
            CancelProfileEditorCommand = new RelayCommand(() => IsProfileEditorOpen = false);

            // Rule Commands
            AddRuleCommand = new RelayCommand(OpenAddRule);
            EditRuleCommand = new RelayCommand(param => OpenEditRule(param as string));
            CloneRuleCommand = new RelayCommand(param => CloneRule(param as string));
            DeleteRuleCommand = new RelayCommand(param => DeleteRule(param as string));
            MoveRuleUpCommand = new RelayCommand(param => MoveRule(param as string, -1));
            MoveRuleDownCommand = new RelayCommand(param => MoveRule(param as string, 1));
            SaveRuleEditorCommand = new RelayCommand(SaveRuleEditor);
            CancelRuleEditorCommand = new RelayCommand(() => IsRuleEditorOpen = false);

            PauseRulesCommand = new AsyncRelayCommand(async value =>
            {
                TimeSpan? duration = int.TryParse(value as string, out int minutes) ? TimeSpan.FromMinutes(minutes) : null;
                await Task.Run(() => _ruleEngine.PauseRules(duration));
                RuleStatus = duration.HasValue ? Loc.Format("Pro_RulesPausedFor", duration.Value.TotalMinutes) : Loc.Get("Pro_RulesPaused");
            });
            ResumeRulesCommand = new AsyncRelayCommand(async () =>
            {
                await Task.Run(_ruleEngine.ResumeRules);
                RuleStatus = Loc.Get("Pro_RulesResumed");
            });
            PreviewRuleCommand = new RelayCommand(() =>
            {
                var decision = _ruleEngine.PreviewRule();
                RuleStatus = decision == null ? Loc.Get("Pro_NoRuleMatch") :
                    Loc.Format(_ruleEngine.RulesPaused ? "Pro_RulePreviewPaused" : "Pro_RulePreview",
                        decision.RuleName, decision.Trigger, _profileManager.GetProfile(decision.ProfileId)?.Name ?? decision.ProfileId);
            });
            LastRuleRunCommand = new RelayCommand(value =>
            {
                var decision = value is string id ? _ruleEngine.LastRun(id) : null;
                RuleStatus = decision == null ? Loc.Get("Pro_NoRuleRun") : Loc.Format("Pro_RuleLastRun",
                    decision.RuleName, decision.Trigger, _profileManager.GetProfile(decision.ProfileId)?.Name ?? decision.ProfileId, decision.At);
            });
            ExportProfilesCommand = new AsyncRelayCommand(ExportProfilesAsync);
            ImportProfilesCommand = new AsyncRelayCommand(ImportProfilesAsync);

            RefreshProfiles();
            RefreshRules();
        }

        private async Task ExportProfilesAsync()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "qas-profiles-and-rules.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                string json = new ProfileRuleBundle(_profileManager.Profiles.ToList(), _ruleEngine.Rules.ToList()).Export();
                await System.IO.File.WriteAllTextAsync(dialog.FileName, json);
                RuleStatus = Loc.Get("Pro_ProfilesExported");
            }
            catch (Exception ex) { RuleStatus = Loc.Format("Pro_TransferError", ex.Message); }
        }

        private async Task ImportProfilesAsync()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var bundle = await Task.Run(async () =>
                {
                    if (new System.IO.FileInfo(dialog.FileName).Length > 4 * 1024 * 1024)
                        throw new System.IO.InvalidDataException("File exceeds 4 MB.");
                    return ProfileRuleBundle.Import(await System.IO.File.ReadAllTextAsync(dialog.FileName));
                });
                foreach (var profile in bundle.Profiles) _profileManager.AddProfile(profile);
                foreach (var rule in bundle.Rules) _ruleEngine.AddRule(rule);
                RefreshProfiles();
                RefreshRules();
                _onChangedCallback();
                RuleStatus = Loc.Format("Pro_ProfilesImported", bundle.Profiles.Count, bundle.Rules.Count);
            }
            catch (Exception ex) { RuleStatus = Loc.Format("Pro_TransferError", ex.Message); }
        }

        public void RefreshProfiles()
        {
            Profiles.Clear();
            var active = _profileManager.ActiveProfile;

            foreach (var p in _profileManager.Profiles)
            {
                bool isActive = active != null && string.Equals(active.Id, p.Id, StringComparison.OrdinalIgnoreCase);
                var vm = new ProfileItemViewModel(p, isActive);

                if (!string.IsNullOrEmpty(p.RenderDeviceId))
                {
                    var dev = _deviceService.GetActiveDevices(EDataFlow.eRender).FirstOrDefault(d => d.Id == p.RenderDeviceId);
                    vm.RenderDeviceName = dev?.DisplayName ?? dev?.Name ?? p.RenderDeviceId;
                }

                if (!string.IsNullOrEmpty(p.CaptureDeviceId))
                {
                    var dev = _deviceService.GetActiveDevices(EDataFlow.eCapture).FirstOrDefault(d => d.Id == p.CaptureDeviceId);
                    vm.CaptureDeviceName = dev?.DisplayName ?? dev?.Name ?? p.CaptureDeviceId;
                }

                Profiles.Add(vm);
            }
        }

        public void RefreshRules()
        {
            Rules.Clear();
            var sorted = _ruleEngine.Rules.OrderBy(r => r.Priority).ToList();

            foreach (var r in sorted)
            {
                var vm = new RuleItemViewModel(r);
                vm.TriggerDescription = r.TriggerType switch
                {
                    AutoSwitchTriggerType.ForegroundFocus => Loc.Format("SettingsVm_TriggerFocus", string.Join(", ", r.TargetProcesses)),
                    AutoSwitchTriggerType.GameMode => Loc.Format("SettingsVm_TriggerGame", string.Join(", ", r.TargetProcesses)),
                    AutoSwitchTriggerType.ProcessLaunch => Loc.Format("SettingsVm_TriggerLaunch", string.Join(", ", r.TargetProcesses)),
                    AutoSwitchTriggerType.MicActive => Loc.Get("SettingsVm_TriggerMic"),
                    AutoSwitchTriggerType.TimeOfDay => Loc.Format("SettingsVm_TriggerTime", r.Triggers.TimeStartHour, r.Triggers.TimeEndHour),
                    _ => Loc.Get("SettingsVm_TriggerAuto")
                };

                var prof = _profileManager.GetProfile(r.TargetProfileId);
                vm.ActionDescription = r.IsGameMode
                    ? Loc.Format("SettingsVm_GameAction", prof?.Name ?? r.TargetProfileId)
                    : Loc.Format("SettingsVm_RuleAction", prof?.Name ?? r.TargetProfileId, r.CooldownSeconds);
                Rules.Add(vm);
            }
        }

        private void OpenAddProfile()
        {
            _editingProfileId = null;
            var newProfile = new AudioProfile
            {
                Id = $"profile_{Guid.NewGuid():N}"[..18],
                Name = Loc.Format("SettingsVm_NewProfileName", Profiles.Count + 1),
                RenderDeviceId = _deviceService.GetDefaultDevice(EDataFlow.eRender)?.Id ?? "",
                CaptureDeviceId = _deviceService.GetDefaultDevice(EDataFlow.eCapture)?.Id ?? "",
                DefaultOutputVolume = 70,
                DefaultMicVolume = 90
            };
            ProfileEditor.LoadFromModel(newProfile);
            ProfileEditor.ErrorMessage = null;
            IsProfileEditorOpen = true;
        }

        private void OpenEditProfile(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            var prof = _profileManager.GetProfile(profileId);
            if (prof == null) return;

            _editingProfileId = prof.Id;
            ProfileEditor.LoadFromModel(prof);
            ProfileEditor.ErrorMessage = null;
            IsProfileEditorOpen = true;
        }

        private void CloneProfile(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            var source = _profileManager.GetProfile(profileId);
            if (source == null) return;

            var clone = new AudioProfile
            {
                Id = $"profile_{Guid.NewGuid():N}"[..18],
                Name = Loc.Format("SettingsVm_CopySuffix", source.Name),
                Icon = source.Icon,
                RenderDeviceId = source.RenderDeviceId,
                CaptureDeviceId = source.CaptureDeviceId,
                FallbackRenderDeviceId = source.FallbackRenderDeviceId,
                FallbackCaptureDeviceId = source.FallbackCaptureDeviceId,
                DefaultOutputVolume = source.DefaultOutputVolume,
                DefaultMicVolume = source.DefaultMicVolume,
                ForceMicUnmute = source.ForceMicUnmute,
                AppVolumeOverrides = new Dictionary<string, int>(source.AppVolumeOverrides),
                IsPlaybackMuted = source.IsPlaybackMuted,
                AppRoutingOverrides = new Dictionary<string, string>(source.AppRoutingOverrides),
                AppMuteOverrides = new Dictionary<string, bool>(source.AppMuteOverrides)
            };

            _profileManager.AddProfile(clone);
            RefreshProfiles();
            _onChangedCallback();
            _showStatusCallback(Loc.Format("SettingsVm_ProfileCloned", clone.Name));
        }

        private void DeleteProfile(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            if (_profileManager.Profiles.Count <= 1)
            {
                _showStatusCallback(Loc.Get("SettingsVm_CannotDeleteLastProfile"));
                return;
            }

            _profileManager.DeleteProfile(profileId);
            RefreshProfiles();
            _onChangedCallback();
            _showStatusCallback(Loc.Get("SettingsVm_ProfileDeleted"));
        }

        private async Task TestActivateProfileAsync(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            var sw = Stopwatch.StartNew();
            bool ok = await _profileManager.ActivateProfileAsync(profileId);
            sw.Stop();

            if (ok)
            {
                RefreshProfiles();
                _showStatusCallback(Loc.Format("SettingsVm_ProfileActivated", sw.ElapsedMilliseconds));
            }
            else
            {
                _showStatusCallback(Loc.Get("SettingsVm_ProfileActivateFailed"));
            }
        }

        private void SaveProfileEditor()
        {
            if (!ProfileEditor.Validate(out _)) return;

            if (_editingProfileId == null)
            {
                var newProfile = new AudioProfile
                {
                    Id = $"profile_{Guid.NewGuid():N}"[..18]
                };
                ProfileEditor.SaveToModel(newProfile);
                _profileManager.AddProfile(newProfile);
                _showStatusCallback(Loc.Get("SettingsVm_ProfileCreated"));
            }
            else
            {
                var existing = _profileManager.GetProfile(_editingProfileId);
                if (existing != null)
                {
                    ProfileEditor.SaveToModel(existing);
                    _profileManager.UpdateProfile(existing);
                    _showStatusCallback(Loc.Get("SettingsVm_ProfileUpdated"));
                }
            }

            IsProfileEditorOpen = false;
            RefreshProfiles();
            _onChangedCallback();
        }

        private void OpenAddRule()
        {
            var firstProf = _profileManager.Profiles.FirstOrDefault();
            if (firstProf == null)
            {
                _showStatusCallback(Loc.Get("SettingsVm_NeedProfileForRule"));
                return;
            }

            _editingRuleId = null;
            var newRule = new AutoSwitchRule
            {
                Id = $"rule_{Guid.NewGuid():N}"[..14],
                Name = Loc.Format("SettingsVm_NewRuleName", Rules.Count + 1),
                Priority = Rules.Count + 1,
                TargetProfileId = firstProf.Id,
                EnableCooldown = true,
                CooldownSeconds = 5.0
            };
            RuleEditor.RefreshProfiles();
            RuleEditor.LoadFromModel(newRule);
            RuleEditor.ErrorMessage = null;
            IsRuleEditorOpen = true;
        }

        private void OpenEditRule(string? ruleId)
        {
            if (string.IsNullOrWhiteSpace(ruleId)) return;
            var rule = _ruleEngine.Rules.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            if (rule == null) return;

            _editingRuleId = rule.Id;
            RuleEditor.RefreshProfiles();
            RuleEditor.LoadFromModel(rule);
            RuleEditor.ErrorMessage = null;
            IsRuleEditorOpen = true;
        }

        private void CloneRule(string? ruleId)
        {
            var source = _ruleEngine.Rules.FirstOrDefault(rule => rule.Id == ruleId);
            if (source == null) return;

            var clone = System.Text.Json.JsonSerializer.Deserialize<AutoSwitchRule>(
                System.Text.Json.JsonSerializer.Serialize(source))!;
            clone.Id = $"rule_{Guid.NewGuid():N}"[..14];
            clone.Name = Loc.Format("SettingsVm_CopySuffix", source.Name);
            clone.Enabled = false;
            _ruleEngine.AddRule(clone);
            RefreshRules();
            _onChangedCallback();
            OpenEditRule(clone.Id);
        }

        private void DeleteRule(string? ruleId)
        {
            if (string.IsNullOrWhiteSpace(ruleId)) return;
            _ruleEngine.RemoveRule(ruleId);
            RefreshRules();
            _onChangedCallback();
            _showStatusCallback(Loc.Get("SettingsVm_RuleDeleted"));
        }

        private void MoveRule(string? ruleId, int direction)
        {
            if (string.IsNullOrWhiteSpace(ruleId)) return;
            var list = _ruleEngine.Rules.OrderBy(r => r.Priority).ToList();
            int idx = list.FindIndex(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;

            int targetIdx = idx + direction;
            if (targetIdx < 0 || targetIdx >= list.Count) return;

            // Swap priorities
            int currentPriority = list[idx].Priority;
            int targetPriority = list[targetIdx].Priority;

            list[idx].Priority = targetPriority;
            list[targetIdx].Priority = currentPriority;

            RefreshRules();
            _onChangedCallback();
        }

        private void SaveRuleEditor()
        {
            if (!RuleEditor.Validate(out _)) return;

            if (_editingRuleId == null)
            {
                var newRule = new AutoSwitchRule
                {
                    Id = $"rule_{Guid.NewGuid():N}"[..14]
                };
                RuleEditor.SaveToModel(newRule);
                _ruleEngine.AddRule(newRule);
                _showStatusCallback(Loc.Get("SettingsVm_RuleCreated"));
            }
            else
            {
                var existing = _ruleEngine.Rules.FirstOrDefault(r => string.Equals(r.Id, _editingRuleId, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    RuleEditor.SaveToModel(existing);
                    _showStatusCallback(Loc.Get("SettingsVm_RuleUpdated"));
                }
            }

            IsRuleEditorOpen = false;
            RefreshRules();
            _onChangedCallback();
        }

        public void ApplyToModel(AppSettings settings)
        {
            settings.Profiles = _profileManager.Profiles.ToList();
            settings.AutoSwitchRules = _ruleEngine.Rules.ToList();
        }
    }
}
