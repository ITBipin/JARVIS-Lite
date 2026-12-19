using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using JarvisLite.Core.Commands;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;

namespace JarvisLite.App.ViewModels;

public sealed record AuditEventDisplayItem(
    string TimestampLocal,
    string CommandId,
    string Decision,
    string Outcome,
    string ErrorCategory,
    Brush DecisionBrush);

public sealed record ApprovedCommandDisplayItem(
    string Phrase,
    string Category,
    string Description);

public sealed class MainViewModel : ObservableObject
{
    private readonly IAssistantOrchestrator _orchestrator;
    private readonly IAuditLogger _auditLogger;
    private readonly WakeWordOptions _wakeWordOptions;
    private readonly DispatcherTimer _clockTimer;

    private string _currentTimeText = DateTime.Now.ToString("HH:mm:ss");
    private string _currentDateText = DateTime.Now.ToString("dddd, MMM d, yyyy");
    private string _assistantStateLabel = "Standby";
    private string _lastRecognizedCommand = "None yet";
    private string _assistantResponse = "Standby. Press Start Listening to activate microphone.";
    private string _manualCommandInput = string.Empty;
    private bool _isDashboardSelected = true;
    private bool _isSettingsSelected;

    private EngineStatus _micStatus;
    private EngineStatus _wakeWordStatus;
    private EngineStatus _speechStatus;
    private EngineStatus _ttsStatus;

    private static readonly SolidColorBrush GreenBrush = CreateFrozen("#22C55E");
    private static readonly SolidColorBrush GreyBrush = CreateFrozen("#64748B");
    private static readonly SolidColorBrush AmberBrush = CreateFrozen("#F59E0B");
    private static readonly SolidColorBrush RedBrush = CreateFrozen("#EF4444");

    public MainViewModel(
        IAssistantOrchestrator orchestrator,
        IAuditLogger auditLogger,
        SettingsViewModel settingsViewModel,
        WakeWordOptions wakeWordOptions)
    {
        _orchestrator = orchestrator;
        _auditLogger = auditLogger;
        _wakeWordOptions = wakeWordOptions;
        Settings = settingsViewModel;

        _micStatus = _orchestrator.MicrophoneStatus;
        _wakeWordStatus = _orchestrator.WakeWordStatus;
        _speechStatus = _orchestrator.SpeechRecognitionStatus;
        _ttsStatus = _orchestrator.TextToSpeechStatus;

        foreach (var cmd in CommandCatalog.AllAllowedCommands)
        {
            ApprovedCommands.Add(new ApprovedCommandDisplayItem(cmd.DisplayPhrase, cmd.Category, cmd.Description));
        }

        StartListeningCommand = new AsyncRelayCommand(StartListeningAsync, () => !_orchestrator.IsListening);
        StopListeningCommand = new AsyncRelayCommand(StopListeningAsync, () => _orchestrator.IsListening);
        PushToTalkCommand = new AsyncRelayCommand(PushToTalkAsync);
        EmergencyStopCommand = new AsyncRelayCommand(EmergencyStopAsync);
        SubmitManualCommand = new AsyncRelayCommand(ExecuteManualCommandAsync, () => !string.IsNullOrWhiteSpace(ManualCommandInput));
        RefreshAuditCommand = new AsyncRelayCommand(RefreshAuditEventsAsync);
        ExitCommand = new AsyncRelayCommand(ExitApplicationAsync);

        _orchestrator.StateChanged += OnOrchestratorStateChanged;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) =>
        {
            var now = DateTime.Now;
            CurrentTimeText = now.ToString("HH:mm:ss");
            CurrentDateText = now.ToString("dddd, MMM d, yyyy");
        };
        _clockTimer.Start();

        SyncFromOrchestrator();
    }

    public SettingsViewModel Settings { get; }

    public ObservableCollection<ApprovedCommandDisplayItem> ApprovedCommands { get; } = [];

    public ObservableCollection<AuditEventDisplayItem> RecentAuditEvents { get; } = [];

    public string CurrentTimeText
    {
        get => _currentTimeText;
        private set => SetProperty(ref _currentTimeText, value);
    }

    public string CurrentDateText
    {
        get => _currentDateText;
        private set => SetProperty(ref _currentDateText, value);
    }

    public string AssistantStateLabel
    {
        get => _assistantStateLabel;
        private set => SetProperty(ref _assistantStateLabel, value);
    }

    public string LastRecognizedCommand
    {
        get => _lastRecognizedCommand;
        private set => SetProperty(ref _lastRecognizedCommand, value);
    }

    public string AssistantResponse
    {
        get => _assistantResponse;
        private set => SetProperty(ref _assistantResponse, value);
    }

    public string ManualCommandInput
    {
        get => _manualCommandInput;
        set
        {
            if (SetProperty(ref _manualCommandInput, value))
            {
                SubmitManualCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsDashboardSelected
    {
        get => _isDashboardSelected;
        set
        {
            if (SetProperty(ref _isDashboardSelected, value) && value)
            {
                IsSettingsSelected = false;
            }
        }
    }

    public bool IsSettingsSelected
    {
        get => _isSettingsSelected;
        set
        {
            if (SetProperty(ref _isSettingsSelected, value) && value)
            {
                IsDashboardSelected = false;
                Settings.RefreshEnvironmentStatus();
            }
        }
    }

    public EngineStatus MicStatus
    {
        get => _micStatus;
        private set
        {
            if (SetProperty(ref _micStatus, value))
            {
                OnPropertyChanged(nameof(MicIndicatorBrush));
                OnPropertyChanged(nameof(MicHeaderText));
                OnPropertyChanged(nameof(MicHeaderBackground));
            }
        }
    }

    public EngineStatus WakeWordStatus
    {
        get => _wakeWordStatus;
        private set
        {
            if (SetProperty(ref _wakeWordStatus, value))
            {
                OnPropertyChanged(nameof(WakeWordIndicatorBrush));
            }
        }
    }

    public EngineStatus SpeechStatus
    {
        get => _speechStatus;
        private set
        {
            if (SetProperty(ref _speechStatus, value))
            {
                OnPropertyChanged(nameof(SpeechIndicatorBrush));
            }
        }
    }

    public EngineStatus TtsStatus
    {
        get => _ttsStatus;
        private set
        {
            if (SetProperty(ref _ttsStatus, value))
            {
                OnPropertyChanged(nameof(TtsIndicatorBrush));
            }
        }
    }

    public Brush MicIndicatorBrush => GetSeverityBrush(MicStatus.Severity);
    public Brush WakeWordIndicatorBrush => GetSeverityBrush(WakeWordStatus.Severity);
    public Brush SpeechIndicatorBrush => GetSeverityBrush(SpeechStatus.Severity);
    public Brush TtsIndicatorBrush => GetSeverityBrush(TtsStatus.Severity);

    public string MicHeaderText => MicStatus.IsActive ? "MIC ACTIVE (LOCAL)" : "MIC OFF";

    public Brush MicHeaderBackground => MicStatus.IsActive ? CreateFrozen("#14532D") : CreateFrozen("#1E293B");

    public AsyncRelayCommand StartListeningCommand { get; }
    public AsyncRelayCommand StopListeningCommand { get; }
    public AsyncRelayCommand PushToTalkCommand { get; }
    public AsyncRelayCommand EmergencyStopCommand { get; }
    public AsyncRelayCommand SubmitManualCommand { get; }
    public AsyncRelayCommand RefreshAuditCommand { get; }
    public AsyncRelayCommand ExitCommand { get; }

    public async Task LoadAsync()
    {
        SyncFromOrchestrator();
        await RefreshAuditEventsAsync();
    }

    private async Task StartListeningAsync()
    {
        await _orchestrator.StartListeningAsync();
        await RefreshAuditEventsAsync();
    }

    private async Task StopListeningAsync()
    {
        await _orchestrator.StopListeningAsync("Listening stopped by user.");
        await RefreshAuditEventsAsync();
    }

    private async Task PushToTalkAsync()
    {
        await _orchestrator.ListenForSingleCommandAsync();
        await RefreshAuditEventsAsync();
    }

    private async Task EmergencyStopAsync()
    {
        await _orchestrator.EmergencyStopAsync();
        await RefreshAuditEventsAsync();
    }

    private async Task ExecuteManualCommandAsync()
    {
        string text = ManualCommandInput;
        ManualCommandInput = string.Empty;
        await _orchestrator.ExecuteCommandTextAsync(text);
        await RefreshAuditEventsAsync();
    }

    private async Task RefreshAuditEventsAsync()
    {
        var events = await _auditLogger.GetRecentEventsAsync(40);
        Application.Current.Dispatcher.Invoke(() =>
        {
            RecentAuditEvents.Clear();
            foreach (var ev in events)
            {
                Brush brush = ev.SecurityDecision switch
                {
                    SecurityDecision.Allowed => GreenBrush,
                    SecurityDecision.Denied => RedBrush,
                    _ => AmberBrush
                };

                RecentAuditEvents.Add(new AuditEventDisplayItem(
                    ev.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"),
                    ev.CommandId,
                    ev.SecurityDecision.ToString(),
                    ev.ActionOutcome.ToString(),
                    ev.ErrorCategory,
                    brush));
            }
        });
    }

    private async Task ExitApplicationAsync()
    {
        _clockTimer.Stop();
        await _orchestrator.EmergencyStopAsync();
        Application.Current.Shutdown(0);
    }

    private void OnOrchestratorStateChanged(object? sender, EventArgs e)
    {
        if (Application.Current is null)
        {
            return;
        }

        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            SyncFromOrchestrator();
        });
    }

    private void SyncFromOrchestrator()
    {
        AssistantStateLabel = _orchestrator.CurrentState switch
        {
            AssistantState.Stopped => "Standby (Inactive)",
            AssistantState.Starting => "Starting Engines...",
            AssistantState.ListeningForWakeWord => $"Listening for \"{_wakeWordOptions.Phrase}\"",
            AssistantState.WakeWordDetected => "Wake Word Detected!",
            AssistantState.ListeningForCommand => "Listening for Command...",
            AssistantState.Recognizing => "Recognizing Locally...",
            AssistantState.Validating => "Validating Permission...",
            AssistantState.Executing => "Executing Approved Action...",
            AssistantState.Speaking => "Speaking (Local TTS)...",
            AssistantState.Error => "Action Required / Error",
            AssistantState.EmergencyStopped => "Emergency Stopped (MIC OFF)",
            _ => _orchestrator.CurrentState.ToString()
        };

        LastRecognizedCommand = _orchestrator.LastRecognizedDisplay;
        AssistantResponse = _orchestrator.LastAssistantResponse;
        MicStatus = _orchestrator.MicrophoneStatus;
        WakeWordStatus = _orchestrator.WakeWordStatus;
        SpeechStatus = _orchestrator.SpeechRecognitionStatus;
        TtsStatus = _orchestrator.TextToSpeechStatus;

        StartListeningCommand.RaiseCanExecuteChanged();
        StopListeningCommand.RaiseCanExecuteChanged();
    }

    private static Brush GetSeverityBrush(StatusSeverity severity) => severity switch
    {
        StatusSeverity.Active => GreenBrush,
        StatusSeverity.Warning => AmberBrush,
        StatusSeverity.Error => RedBrush,
        _ => GreyBrush
    };

    private static SolidColorBrush CreateFrozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
