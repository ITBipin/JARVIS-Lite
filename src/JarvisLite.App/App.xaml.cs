using System.Windows;
using JarvisLite.App.ViewModels;
using JarvisLite.Core.Commands;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using JarvisLite.Core.Orchestration;
using JarvisLite.Core.Security;
using JarvisLite.Infrastructure.Audio;
using JarvisLite.Infrastructure.Logging;
using JarvisLite.Infrastructure.Persistence;
using JarvisLite.Infrastructure.SpeechRecognition;
using JarvisLite.Infrastructure.TextToSpeech;
using JarvisLite.Infrastructure.WakeWord;
using JarvisLite.Infrastructure.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JarvisLite.App;

public partial class App : Application
{
    private IHost? _host;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var builder = Host.CreateApplicationBuilder(e.Args);
            builder.Configuration.SetBasePath(AppContext.BaseDirectory);
            builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);

            var options = builder.Configuration
                .GetSection(JarvisLiteOptions.SectionName)
                .Get<JarvisLiteOptions>();

            if (options is null)
            {
                MessageBox.Show(
                    "Missing 'JarvisLite' section in appsettings.json. Application cannot start.",
                    "JARVIS Lite – Configuration Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            var validation = ConfigurationValidator.Validate(options);
            if (!validation.IsValid)
            {
                string message = "Startup blocked by configuration/privacy validation:\n\n" +
                                 string.Join("\n• ", validation.Errors.Prepend(string.Empty));
                MessageBox.Show(
                    message,
                    "JARVIS Lite – Security Policy Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            string logDir = ModelAvailabilityChecker.ResolvePath(options.AuditLogging.LogDirectory, AppContext.BaseDirectory);
            string dbPath = ModelAvailabilityChecker.ResolvePath(options.AuditLogging.DatabasePath, AppContext.BaseDirectory);

            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new RotatingFileLoggerProvider(logDir, options.AuditLogging));

            // Core singletons.
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton(options.WakeWord);
            builder.Services.AddSingleton(options.Audio);
            builder.Services.AddSingleton(options.SpeechRecognition);
            builder.Services.AddSingleton(options.TextToSpeech);
            builder.Services.AddSingleton(options.AuditLogging);

            builder.Services.AddSingleton<IClock, SystemClock>();
            builder.Services.AddSingleton<IExecutablePathValidator, ExecutablePathValidator>();
            builder.Services.AddSingleton<ICommandParser, CommandParser>();
            builder.Services.AddSingleton<IPermissionEngine, PermissionEngine>();
            builder.Services.AddSingleton<ICommandExecutor, CommandExecutor>();

            // Infrastructure services.
            builder.Services.AddSingleton<IModelAvailabilityChecker>(sp =>
                new ModelAvailabilityChecker(sp.GetRequiredService<JarvisLiteOptions>()));
            builder.Services.AddSingleton<SqliteAuditLogger>(sp =>
                new SqliteAuditLogger(
                    dbPath,
                    sp.GetRequiredService<AuditLoggingOptions>(),
                    sp.GetRequiredService<IClock>(),
                    sp.GetRequiredService<ILogger<SqliteAuditLogger>>()));
            builder.Services.AddSingleton<IAuditLogger>(sp => sp.GetRequiredService<SqliteAuditLogger>());
            builder.Services.AddSingleton<ISettingsStore>(sp =>
                new SqliteSettingsStore(
                    dbPath,
                    sp.GetRequiredService<IClock>(),
                    sp.GetRequiredService<ILogger<SqliteSettingsStore>>()));
            builder.Services.AddSingleton<IApplicationLauncher, WindowsApplicationLauncher>();
            builder.Services.AddSingleton<IAudioCaptureService, NAudioCaptureService>();
            builder.Services.AddSingleton<IActivationSoundPlayer, ActivationSoundPlayer>();
            builder.Services.AddSingleton<IWakeWordDetector>(sp =>
            {
                var wakeOpts = sp.GetRequiredService<WakeWordOptions>();
                if (string.Equals(wakeOpts.Engine, "OpenWakeWord", StringComparison.OrdinalIgnoreCase))
                {
                    return new OpenWakeWordDetector(
                        wakeOpts,
                        sp.GetRequiredService<AudioOptions>(),
                        sp.GetRequiredService<IClock>(),
                        sp.GetRequiredService<ILogger<OpenWakeWordDetector>>());
                }

                return new VoskWakeWordDetector(
                    wakeOpts,
                    sp.GetRequiredService<SpeechRecognitionOptions>(),
                    sp.GetRequiredService<AudioOptions>(),
                    sp.GetRequiredService<IClock>(),
                    sp.GetRequiredService<ILogger<VoskWakeWordDetector>>());
            });
            builder.Services.AddSingleton<ISpeechRecognitionService, VoskSpeechRecognitionService>();
            builder.Services.AddSingleton<ITextToSpeechService, WindowsSpeechSynthesizerService>();
            builder.Services.AddSingleton<IAssistantOrchestrator, AssistantOrchestrator>();

            // ViewModels & MainWindow.
            builder.Services.AddSingleton<SettingsViewModel>();
            builder.Services.AddSingleton<MainViewModel>();
            builder.Services.AddSingleton<MainWindow>();

            _host = builder.Build();
            await _host.StartAsync();

            // Initialize SQLite stores and apply safe persisted overrides.
            var settingsStore = _host.Services.GetRequiredService<ISettingsStore>();
            await settingsStore.InitializeAsync();
            await settingsStore.ApplySavedOverridesAsync(options);

            var auditLogger = _host.Services.GetRequiredService<SqliteAuditLogger>();
            await auditLogger.InitializeAsync();
            await auditLogger.PruneOldEventsAsync();

            // Initialize orchestrator (checks model availability WITHOUT starting microphone).
            var orchestrator = _host.Services.GetRequiredService<IAssistantOrchestrator>();
            await orchestrator.InitializeAsync();

            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();

            var vm = _host.Services.GetRequiredService<MainViewModel>();
            await vm.LoadAsync();
        }
        catch (Exception ex)
        {
            try
            {
                string errDir = System.IO.Path.Combine(AppContext.BaseDirectory, "logs");
                System.IO.Directory.CreateDirectory(errDir);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(errDir, "startup-error.log"),
                    $"{DateTimeOffset.UtcNow:O} {ex.GetType().FullName}: {ex.Message}{Environment.NewLine}{ex}{Environment.NewLine}");
            }
            catch
            {
                // Best-effort diagnostic only.
            }

            MessageBox.Show(
                $"JARVIS Lite failed to initialize:\n\n{ex.Message}",
                "JARVIS Lite – Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;

        try
        {
            if (_host is not null)
            {
                var orchestrator = _host.Services.GetService<IAssistantOrchestrator>();
                if (orchestrator is not null)
                {
                    await orchestrator.EmergencyStopAsync();
                    await orchestrator.DisposeAsync();
                }

                await _host.StopAsync(TimeSpan.FromSeconds(3));
                _host.Dispose();
            }
        }
        catch
        {
            // Swallow shutdown errors to guarantee process exit.
        }

        base.OnExit(e);
    }
}
