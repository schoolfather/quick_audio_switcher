using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using QuickAudioSwitcher.Core;
using QuickAudioSwitcher.Core.Interop;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using QuickAudioSwitcher.Core.Services.Ui;

namespace QuickAudioSwitcher.ViewModels
{
    public partial class FlyoutViewModel
    {
        private string? _selectedChatMixGameKey;
        private string? _selectedChatMixVoiceKey;
        private bool _hasChatMixDuplicateWarning;

        public string? SelectedChatMixGameKey
        {
            get => _selectedChatMixGameKey;
            set
            {
                if (SetProperty(ref _selectedChatMixGameKey, value))
                {
                    ApplyChatMixPair();
                }
            }
        }

        public string? SelectedChatMixVoiceKey
        {
            get => _selectedChatMixVoiceKey;
            set
            {
                if (SetProperty(ref _selectedChatMixVoiceKey, value))
                {
                    ApplyChatMixPair();
                }
            }
        }

        public bool HasChatMixDuplicateWarning
        {
            get => _hasChatMixDuplicateWarning;
            private set => SetProperty(ref _hasChatMixDuplicateWarning, value);
        }

        public void EnsureChatMixPairSuggested()
        {
            if (_chatMixEngine is not ChatMixEngine engine) return;
            if (!string.IsNullOrWhiteSpace(_selectedChatMixGameKey) || !string.IsNullOrWhiteSpace(_selectedChatMixVoiceKey)) return;
            var (g, v) = engine.SuggestSessionPair();
            _selectedChatMixGameKey = g;
            _selectedChatMixVoiceKey = v;
            OnPropertyChanged(nameof(SelectedChatMixGameKey));
            OnPropertyChanged(nameof(SelectedChatMixVoiceKey));
            ApplyChatMixPair();
        }

        private void ApplyChatMixPair()
        {
            if (_chatMixEngine is not ChatMixEngine engine) return;
            bool ok = engine.SetSessionPair(_selectedChatMixGameKey, _selectedChatMixVoiceKey);
            HasChatMixDuplicateWarning = !ok;
            if (ok && _settings != null)
            {
                _settings.ChatMix.SelectedGameSessionKey = _selectedChatMixGameKey;
                _settings.ChatMix.SelectedVoiceSessionKey = _selectedChatMixVoiceKey;
            }
        }

        public bool IsCompactMode
        {
            get => _isCompactMode;
            set
            {
                if (SetProperty(ref _isCompactMode, value))
                {
                    OnPropertyChanged(nameof(CompactModeIcon));
                    OnPropertyChanged(nameof(CompactModeSymbol));
                    OnPropertyChanged(nameof(CompactModeTooltip));
                    OnPropertyChanged(nameof(ShowApplicationsSection));
                    OnPropertyChanged(nameof(ShowDevicesTabContent));
                    OnPropertyChanged(nameof(ShowProfilesInFlyout));
                    OnPropertyChanged(nameof(IsDevicesTabActive));
                    OnPropertyChanged(nameof(IsMixerTabActive));
                    OnPropertyChanged(nameof(IsFocusTabActive));
                    OnPropertyChanged(nameof(IsChatMixTabActive));
                    OnPropertyChanged(nameof(PopupWindowWidth));
                    if (_settings != null)
                    {
                        _settings.General.IsFlyoutCompactMode = value;
                    }
                }
            }
        }

        public bool ShowApplicationsSection => !IsCompactMode;
        public bool ShowProfilesInFlyout => !IsCompactMode && HasProfiles;
        public string CompactModeIcon => IsCompactMode ? "↕️" : "↔️";
        public Wpf.Ui.Controls.SymbolRegular CompactModeSymbol => IsCompactMode ? Wpf.Ui.Controls.SymbolRegular.ArrowMaximize24 : Wpf.Ui.Controls.SymbolRegular.ArrowMinimize24;
        public string CompactModeTooltip => Loc.Get(IsCompactMode ? "Flyout_ExpandTooltip" : "Flyout_CompactTooltip");

        public bool HasChatMix => _chatMixEngine != null;

        public float ChatMixBalance
        {
            get => _cachedChatMixBalance;
            set
            {
                if (Math.Abs(_cachedChatMixBalance - value) <= 0.0001f) return;
                if (!EnsureFlyoutProFeature(ProFeature.ChatMix, "Pro_FeatureChatMix"))
                {
                    NotifyChatMixProperties();
                    return;
                }

                _cachedChatMixBalance = value;
                if (_settings != null)
                {
                    LocalFunnelMetrics.RecordChatMixAdjusted(_settings);
                }
                NotifyChatMixProperties();

                if (_chatMixEngine == null || _disposed) return;

                if (_applyVolumeSynchronously)
                {
                    try { _chatMixEngine.SetBalance(value); }
                    catch (Exception ex) { DiagnosticLogger.Instance.LogSwallowed(ex); }
                    return;
                }

                _chatMixWriter.Enqueue(0, value);
            }
        }

        public int ChatMixGamePercent => (int)Math.Round(ChatMixEngine.CalculateScales(_cachedChatMixBalance).GameScale * 100f);

        public int ChatMixChatPercent => (int)Math.Round(ChatMixEngine.CalculateScales(_cachedChatMixBalance).ChatScale * 100f);

        public string ChatMixText => $"🎮 {ChatMixGamePercent}% · {ChatMixChatPercent}% 🎧";

        public void ResetChatMix()
        {
            ChatMixBalance = 0.0f;
        }

        private void NotifyChatMixProperties()
        {
            OnPropertyChanged(nameof(ChatMixBalance));
            OnPropertyChanged(nameof(ChatMixGamePercent));
            OnPropertyChanged(nameof(ChatMixChatPercent));
            OnPropertyChanged(nameof(ChatMixText));
            OnPropertyChanged(nameof(ChatMixRatioText));
        }
    }
}
