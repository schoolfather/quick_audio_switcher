using QuickAudioSwitcher.Services;
using QuickAudioSwitcher.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using QuickAudioSwitcher.Core.Models;
using QuickAudioSwitcher.Core.Services;
using System.Windows.Input;

namespace QuickAudioSwitcher.ViewModels
{
    public class KeyRecorderViewModel : ViewModelBase
    {
        private readonly Func<IEnumerable<HotkeyBinding>> _getAllActiveBindings;
        private readonly Action<HotkeyBinding?> _onBindingCommitted;

        private bool _isRecording;
        private string _displayString;
        private string? _conflictWarning;
        private HotkeyBinding? _currentBinding;
        private HotkeyStatus? _status;
        private readonly List<string> _pressedModifiers = [];

        public HotkeyStatus? Status
        {
            get => _status;
            set => SetProperty(ref _status, value);
        }

        public bool IsRecording
        {
            get => _isRecording;
            private set
            {
                if (SetProperty(ref _isRecording, value))
                {
                    OnPropertyChanged(nameof(StatusPrompt));
                }
            }
        }

        public string DisplayString
        {
            get => _displayString;
            private set => SetProperty(ref _displayString, value);
        }

        public string? ConflictWarning
        {
            get => _conflictWarning;
            private set
            {
                if (SetProperty(ref _conflictWarning, value))
                {
                    OnPropertyChanged(nameof(HasConflict));
                }
            }
        }

        public bool HasConflict => !string.IsNullOrEmpty(ConflictWarning);

        public string StatusPrompt => IsRecording ? Loc.Get("Hotkey_RecordingPrompt") : DisplayString;

        public HotkeyBinding? CurrentBinding
        {
            get => _currentBinding;
            set
            {
                if (SetProperty(ref _currentBinding, value))
                {
                    _displayString = value != null ? value.ToString() : Loc.Get("Hotkey_NotAssigned");
                    OnPropertyChanged(nameof(DisplayString));
                    OnPropertyChanged(nameof(StatusPrompt));
                    _onBindingCommitted?.Invoke(value);
                }
            }
        }

        public ICommand StartRecordingCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand CancelRecordingCommand { get; }

        public KeyRecorderViewModel(
            HotkeyBinding? initialBinding,
            Func<IEnumerable<HotkeyBinding>> getAllActiveBindings,
            Action<HotkeyBinding?> onBindingCommitted)
        {
            _currentBinding = initialBinding;
            _getAllActiveBindings = getAllActiveBindings;
            _onBindingCommitted = onBindingCommitted;
            _displayString = initialBinding != null ? initialBinding.ToString() : Loc.Get("Hotkey_NotAssigned");

            StartRecordingCommand = new RelayCommand(StartRecording);
            ClearCommand = new RelayCommand(Clear);
            CancelRecordingCommand = new RelayCommand(CancelRecording);
        }

        public void StartRecording()
        {
            IsRecording = true;
            _pressedModifiers.Clear();
            ConflictWarning = null;
        }

        public void PressModifier(string modifier)
        {
            if (!IsRecording) return;
            if (!_pressedModifiers.Contains(modifier, StringComparer.OrdinalIgnoreCase))
            {
                _pressedModifiers.Add(modifier);
            }
        }

        public void PressKey(string key)
        {
            if (!IsRecording) return;

            if (string.Equals(key, "Escape", StringComparison.OrdinalIgnoreCase))
            {
                CancelRecording();
                return;
            }

            var candidate = new HotkeyBinding(_pressedModifiers.ToList(), key, true);
            IsRecording = false;

            if (!HotkeyHelper.ValidateModifiers(key, _pressedModifiers, true, out var valError))
            {
                ConflictWarning = valError;
                _currentBinding = candidate;
                DisplayString = candidate.ToString();
                _onBindingCommitted(candidate);
                return;
            }

            if (HotkeyHelper.CheckConflict(candidate, _getAllActiveBindings(), out var conflictMsg))
            {
                ConflictWarning = conflictMsg;
            }
            else
            {
                ConflictWarning = null;
            }

            _currentBinding = candidate;
            DisplayString = candidate.ToString();
            _onBindingCommitted(candidate);
        }

        public void Clear()
        {
            _currentBinding = null;
            DisplayString = Loc.Get("Hotkey_NotAssigned");
            ConflictWarning = null;
            IsRecording = false;
            _onBindingCommitted(null);
        }

        public void CancelRecording()
        {
            IsRecording = false;
            _pressedModifiers.Clear();
            ConflictWarning = null;
        }
    }
}
