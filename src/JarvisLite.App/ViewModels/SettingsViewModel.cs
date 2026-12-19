using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;

namespace JarvisLite.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly JarvisLiteOptions _options;
    private readonly IAudioCaptureService _audioCapture;
    private readonly ISettingsStore _settingsStore;
    private readonly IModelAvailabilityChecker _modelChecker;

    private AudioDeviceInfo? _selectedMicrophone;
    private double _detectionThreshold;
    private int _commandTimeoutSeconds;
    private int _listeningTimeoutSeconds;
    private string _languageMode = "Auto";
    private bool _useRestrictedGrammar;
    private bool _ttsEnabled;
    private int _ttsRate;
    private int _ttsVolume;
    private string _saveStatusMessage = string.Empty;
    private string _wakeWordModelStatus = string.Empty;
    private string _speechModelStatus = string.Empty;
    private string _hindiSpeechModelStatus = string.Empty;
    private string _pythonEnvStatus = string.Empty;
    private Brush _wakeWordModelBrush = Brushes.Gray;
    private Brush _speechModelBrush = Brushes.Gray;
    private Brush _hindiSpeechModelBrush = Brushes.Gray;
    private Brush _pythonEnvBrush = Brushes.Gray;

    public SettingsViewModel(
        JarvisLiteOptions options,
        IAudioCaptureService audioCapture,
        ISettingsStore settingsStore,
        IModelAvailabilityChecker modelChecker)
    {
        _options = options;
        _audioCapture = audioCapture;
        _settingsStore = settingsStore;
        _modelChecker = modelChecker;

        SaveCommand = new AsyncRelayCommand(SaveAsync);
        RefreshEnvironmentCommand = new RelayCommand(RefreshEnvironmentStatus);

        LoadFromOptions();
        RefreshEnvironmentStatus();
    }

    public ObservableCollection<AudioDeviceInfo> AvailableMicrophones { get; } = [];

    public IReadOnlyList<string> AvailableLanguageModes { get; } = ["Auto", "English", "Hindi"];

    public string LanguageMode
    {
        get => _languageMode;
        set => SetProperty(ref _languageMode, value is "English" or "Hindi" ? value : "Auto");
    }

    public AudioDeviceInfo? SelectedMicrophone
    {
        get => _selectedMicrophone;
        set => SetProperty(ref _selectedMicrophone, value);
    }

    public double DetectionThreshold
    {
        get => _detectionThreshold;
        set => SetProperty(ref _detectionThreshold, Math.Round(Math.Clamp(value, 0.1, 0.9), 2));
    }

    public int CommandTimeoutSeconds
    {
        get => _commandTimeoutSeconds;
        set => SetProperty(ref _commandTimeoutSeconds, Math.Clamp(value, 2, 30));
    }

    public int ListeningTimeoutSeconds
    {
        get => _listeningTimeoutSeconds;
        set => SetProperty(ref _listeningTimeoutSeconds, Math.Clamp(value, 15, 3600));
    }

    public bool UseRestrictedGrammar
    {
        get => _useRestrictedGrammar;
        set => SetProperty(ref _useRestrictedGrammar, value);
    }

    public bool TtsEnabled
    {
        get => _ttsEnabled;
        set => SetProperty(ref _ttsEnabled, value);
    }

    public int TtsRate
    {
        get => _ttsRate;
        set => SetProperty(ref _ttsRate, Math.Clamp(value, -10, 10));
    }

    public int TtsVolume
    {
        get => _ttsVolume;
        set => SetProperty(ref _ttsVolume, Math.Clamp(value, 0, 100));
    }

    public string SaveStatusMessage
    {
        get => _saveStatusMessage;
        private set => SetProperty(ref _saveStatusMessage, value);
    }

    public string WakeWordModelStatus
    {
        get => _wakeWordModelStatus;
        private set => SetProperty(ref _wakeWordModelStatus, value);
    }

    public string SpeechModelStatus
    {
        get => _speechModelStatus;
        private set => SetProperty(ref _speechModelStatus, value);
    }

    public string HindiSpeechModelStatus
    {
        get => _hindiSpeechModelStatus;
        private set => SetProperty(ref _hindiSpeechModelStatus, value);
    }

    public string PythonEnvStatus
    {
        get => _pythonEnvStatus;
        private set => SetProperty(ref _pythonEnvStatus, value);
    }

    public Brush WakeWordModelBrush
    {
        get => _wakeWordModelBrush;
        private set => SetProperty(ref _wakeWordModelBrush, value);
    }

    public Brush SpeechModelBrush
    {
        get => _speechModelBrush;
        private set => SetProperty(ref _speechModelBrush, value);
    }

    public Brush HindiSpeechModelBrush
    {
        get => _hindiSpeechModelBrush;
        private set => SetProperty(ref _hindiSpeechModelBrush, value);
    }

    public Brush PythonEnvBrush
    {
        get => _pythonEnvBrush;
        private set => SetProperty(ref _pythonEnvBrush, value);
    }

    // Locked privacy policy indicators (always enforced; cannot be disabled in UI).
    public bool LocalOnlyMode => true;
    public bool NetworkDisabled => true;
    public bool NoAudioRecording => true;
    public bool NoTranscriptLogging => true;

    public string WakeWordModelPath => _options.WakeWord.ModelPath;
    public string SpeechModelPath => _options.SpeechRecognition.ModelPath;
    public string HindiSpeechModelPath => _options.SpeechRecognition.HindiModelPath;

    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand RefreshEnvironmentCommand { get; }

    public void LoadFromOptions()
    {
        AvailableMicrophones.Clear();
        foreach (var device in _audioCapture.EnumerateInputDevices())
        {
            AvailableMicrophones.Add(device);
        }

        SelectedMicrophone = _options.Audio.DeviceIndex.HasValue
            ? AvailableMicrophones.FirstOrDefault(d => d.DeviceIndex == _options.Audio.DeviceIndex.Value)
                ?? AvailableMicrophones.FirstOrDefault(d => d.IsDefault)
                ?? AvailableMicrophones.FirstOrDefault()
            : AvailableMicrophones.FirstOrDefault(d => d.IsDefault)
                ?? AvailableMicrophones.FirstOrDefault();

        _detectionThreshold = _options.WakeWord.DetectionThreshold;
        _commandTimeoutSeconds = _options.SpeechRecognition.CommandTimeoutSeconds;
        _listeningTimeoutSeconds = _options.SpeechRecognition.ListeningTimeoutSeconds;
        _languageMode = _options.SpeechRecognition.LanguageMode is "English" or "Hindi" ? _options.SpeechRecognition.LanguageMode : "Auto";
        _useRestrictedGrammar = _options.SpeechRecognition.UseRestrictedGrammar;
        _ttsEnabled = _options.TextToSpeech.Enabled;
        _ttsRate = _options.TextToSpeech.Rate;
        _ttsVolume = _options.TextToSpeech.Volume;

        OnPropertyChanged(nameof(DetectionThreshold));
        OnPropertyChanged(nameof(CommandTimeoutSeconds));
        OnPropertyChanged(nameof(ListeningTimeoutSeconds));
        OnPropertyChanged(nameof(LanguageMode));
        OnPropertyChanged(nameof(UseRestrictedGrammar));
        OnPropertyChanged(nameof(TtsEnabled));
        OnPropertyChanged(nameof(TtsRate));
        OnPropertyChanged(nameof(TtsVolume));
    }

    public void RefreshEnvironmentStatus()
    {
        var report = _modelChecker.CheckModels();

        WakeWordModelStatus = report.WakeWordModel.StatusMessage;
        WakeWordModelBrush = report.WakeWordModel.Exists
            ? (report.WakeWordModel.IntegrityVerified ? CreateBrush("#22C55E") : CreateBrush("#F59E0B"))
            : CreateBrush("#EF4444");

        SpeechModelStatus = report.SpeechModel.StatusMessage;
        SpeechModelBrush = report.SpeechModel.Exists ? CreateBrush("#22C55E") : CreateBrush("#EF4444");

        HindiSpeechModelStatus = report.HindiSpeechModel.StatusMessage;
        HindiSpeechModelBrush = report.HindiSpeechModel.Exists ? CreateBrush("#22C55E") : CreateBrush("#EF4444");

        PythonEnvStatus = report.PythonEnvironmentMessage;
        PythonEnvBrush = report.PythonEnvironmentAvailable ? CreateBrush("#22C55E") : CreateBrush("#F59E0B");
    }

    private async Task SaveAsync()
    {
        try
        {
            if (SelectedMicrophone is not null)
            {
                _options.Audio.DeviceIndex = SelectedMicrophone.DeviceIndex;
                await _settingsStore.SetSettingAsync("Audio.DeviceIndex", SelectedMicrophone.DeviceIndex.ToString(CultureInfo.InvariantCulture));
            }

            _options.WakeWord.DetectionThreshold = DetectionThreshold;
            _options.SpeechRecognition.CommandTimeoutSeconds = CommandTimeoutSeconds;
            _options.SpeechRecognition.ListeningTimeoutSeconds = ListeningTimeoutSeconds;
            _options.SpeechRecognition.LanguageMode = LanguageMode;
            _options.SpeechRecognition.UseRestrictedGrammar = UseRestrictedGrammar;
            _options.TextToSpeech.Enabled = TtsEnabled;
            _options.TextToSpeech.Rate = TtsRate;
            _options.TextToSpeech.Volume = TtsVolume;

            await _settingsStore.SetSettingAsync("WakeWord.DetectionThreshold", DetectionThreshold.ToString("0.00", CultureInfo.InvariantCulture));
            await _settingsStore.SetSettingAsync("SpeechRecognition.CommandTimeoutSeconds", CommandTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
            await _settingsStore.SetSettingAsync("SpeechRecognition.ListeningTimeoutSeconds", ListeningTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
            await _settingsStore.SetSettingAsync("SpeechRecognition.LanguageMode", LanguageMode);
            await _settingsStore.SetSettingAsync("SpeechRecognition.UseRestrictedGrammar", UseRestrictedGrammar.ToString());
            await _settingsStore.SetSettingAsync("TextToSpeech.Enabled", TtsEnabled.ToString());
            await _settingsStore.SetSettingAsync("TextToSpeech.Rate", TtsRate.ToString(CultureInfo.InvariantCulture));
            await _settingsStore.SetSettingAsync("TextToSpeech.Volume", TtsVolume.ToString(CultureInfo.InvariantCulture));

            SaveStatusMessage = $"Settings saved locally at {DateTime.Now:HH:mm:ss}. Privacy locks remain enforced.";
        }
        catch (Exception ex)
        {
            SaveStatusMessage = $"Failed to save settings: {ex.Message}";
        }
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
