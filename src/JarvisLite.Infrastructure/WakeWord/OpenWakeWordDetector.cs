using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using JarvisLite.Infrastructure.Windows;
using Microsoft.Extensions.Logging;

namespace JarvisLite.Infrastructure.WakeWord;

/// <summary>
/// Hosts the local openWakeWord Python worker process communicating strictly over anonymous
/// stdin/stdout pipes (NO TCP/UDP ports, NO loopback socket, NO network access).
/// Binary stdin framing: [uint8 type][uint32 LE length][payload], where:
///   type 0x01 = raw 16kHz PCM16 mono audio bytes
///   type 0x02 = UTF-8 JSON control command ({"cmd":"reset"} or {"cmd":"stop"})
/// Stdout framing: newline-delimited JSON status/detection events.
/// </summary>
public sealed class OpenWakeWordDetector : IWakeWordDetector
{
    private const byte FrameTypeAudio = 0x01;
    private const byte FrameTypeControl = 0x02;

    private readonly WakeWordOptions _options;
    private readonly AudioOptions _audioOptions;
    private readonly string _baseDirectory;
    private readonly IClock _clock;
    private readonly ILogger<OpenWakeWordDetector> _logger;

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Channel<OutboundFrame> _outboundChannel = Channel.CreateBounded<OutboundFrame>(
        new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

    private Process? _workerProcess;
    private CancellationTokenSource? _workerCts;
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private Task? _writerTask;
    private TaskCompletionSource<bool>? _readyTcs;
    private volatile bool _isRunning;
    private bool _disposed;

    public OpenWakeWordDetector(
        WakeWordOptions options,
        AudioOptions audioOptions,
        IClock clock,
        ILogger<OpenWakeWordDetector> logger,
        string? baseDirectory = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _audioOptions = audioOptions ?? throw new ArgumentNullException(nameof(audioOptions));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;

        RefreshAvailability();
    }

    public bool IsAvailable { get; private set; }

    public bool IsRunning => _isRunning;

    public string StatusMessage { get; private set; } = "Not initialized";

    public event EventHandler<WakeWordDetectedEventArgs>? WakeWordDetected;

    public event EventHandler<WakeWordStatusEventArgs>? StatusChanged;

    public void RefreshAvailability()
    {
        if (!_options.Enabled)
        {
            IsAvailable = false;
            StatusMessage = "Wake word detection is disabled in configuration.";
            return;
        }

        string pythonPath = ModelAvailabilityChecker.ResolvePath(_options.PythonExecutablePath, _baseDirectory);
        string scriptPath = ModelAvailabilityChecker.ResolvePath(_options.WorkerScriptPath, _baseDirectory);
        string modelPath = ModelAvailabilityChecker.ResolvePath(_options.ModelPath, _baseDirectory);

        if (!File.Exists(pythonPath))
        {
            IsAvailable = false;
            StatusMessage = $"Python venv not found at '{pythonPath}'. Run scripts/setup.ps1 to configure openWakeWord.";
            return;
        }

        if (!File.Exists(scriptPath))
        {
            IsAvailable = false;
            StatusMessage = $"Wake-word worker script not found at '{scriptPath}'.";
            return;
        }

        if (!File.Exists(modelPath))
        {
            IsAvailable = false;
            StatusMessage = $"Wake-word model not found at '{modelPath}'. Install the 'hey_jarvis' ONNX model (see models/README.md).";
            return;
        }

        if (!string.IsNullOrWhiteSpace(_options.ModelSha256))
        {
            string actual = ModelAvailabilityChecker.ComputeFileSha256(modelPath);
            if (!string.Equals(actual, _options.ModelSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                IsAvailable = false;
                StatusMessage = "Wake-word model SHA-256 verification failed. Refusing to load unverified model.";
                return;
            }
        }

        IsAvailable = true;
        StatusMessage = $"Ready (local openWakeWord model: {Path.GetFileName(modelPath)}).";
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_isRunning)
            {
                return;
            }

            RefreshAvailability();
            if (!IsAvailable)
            {
                RaiseStatus(false, false, StatusMessage, "WakeWordUnavailable");
                return;
            }

            string pythonPath = ModelAvailabilityChecker.ResolvePath(_options.PythonExecutablePath, _baseDirectory);
            string scriptPath = ModelAvailabilityChecker.ResolvePath(_options.WorkerScriptPath, _baseDirectory);
            string modelPath = ModelAvailabilityChecker.ResolvePath(_options.ModelPath, _baseDirectory);

            var startInfo = new ProcessStartInfo
            {
                FileName = pythonPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? _baseDirectory
            };

            // Strictly typed arguments passed via ArgumentList — never string concatenation.
            startInfo.ArgumentList.Add("-u");
            startInfo.ArgumentList.Add(scriptPath);
            startInfo.ArgumentList.Add("--model");
            startInfo.ArgumentList.Add(modelPath);
            startInfo.ArgumentList.Add("--threshold");
            startInfo.ArgumentList.Add(_options.DetectionThreshold.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--sample-rate");
            startInfo.ArgumentList.Add(_audioOptions.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--phrase");
            startInfo.ArgumentList.Add(_options.Phrase);

            // Signal offline mode to Python libraries.
            startInfo.Environment["HF_HUB_OFFLINE"] = "1";
            startInfo.Environment["TRANSFORMERS_OFFLINE"] = "1";
            startInfo.Environment["OPENWAKEWORD_OFFLINE"] = "1";
            startInfo.Environment["NO_PROXY"] = "*";

            _readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _workerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // Drain any stale queued audio frames.
            while (_outboundChannel.Reader.TryRead(out _)) { }

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.Exited += OnWorkerExited;

            try
            {
                if (!process.Start())
                {
                    process.Dispose();
                    StatusMessage = "Failed to launch local openWakeWord Python worker.";
                    RaiseStatus(false, false, StatusMessage, "WorkerLaunchFailed");
                    return;
                }
            }
            catch (Exception ex)
            {
                process.Dispose();
                StatusMessage = $"Could not start wake-word worker: {ex.Message}";
                _logger.LogError(ex, "Failed to start openWakeWord worker.");
                RaiseStatus(false, false, StatusMessage, "WorkerLaunchFailed");
                return;
            }

            _workerProcess = process;
            _stdoutTask = Task.Run(() => ReadStdoutLoopAsync(process, _workerCts.Token), CancellationToken.None);
            _stderrTask = Task.Run(() => ReadStderrLoopAsync(process, _workerCts.Token), CancellationToken.None);
            _writerTask = Task.Run(() => WriteStdinLoopAsync(process, _workerCts.Token), CancellationToken.None);

            using var startupTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startupTimeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.StartupTimeoutSeconds, 3, 60)));

            bool ready;
            try
            {
                ready = await _readyTcs.Task.WaitAsync(startupTimeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Wake-word worker timed out while loading the local model.";
                await StopProcessInternalAsync().ConfigureAwait(false);
                RaiseStatus(false, false, StatusMessage, "WorkerStartupTimeout");
                return;
            }

            if (!ready)
            {
                await StopProcessInternalAsync().ConfigureAwait(false);
                RaiseStatus(false, false, StatusMessage, "WorkerInitFailed");
                return;
            }

            _isRunning = true;
            StatusMessage = $"Active (local openWakeWord: \"{_options.Phrase}\").";
            RaiseStatus(true, true, StatusMessage);
            _logger.LogInformation("Local openWakeWord worker started for phrase '{Phrase}'.", _options.Phrase);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopProcessInternalAsync().ConfigureAwait(false);
            RefreshAvailability();
            RaiseStatus(false, IsAvailable, StatusMessage);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public Task ResetAsync(CancellationToken cancellationToken = default)
    {
        if (!_isRunning)
        {
            return Task.CompletedTask;
        }

        byte[] payload = Encoding.UTF8.GetBytes("{\"cmd\":\"reset\"}");
        _outboundChannel.Writer.TryWrite(new OutboundFrame(FrameTypeControl, payload));
        return Task.CompletedTask;
    }

    public void ProcessAudioChunk(byte[] pcmData, int bytesRecorded)
    {
        if (!_isRunning || bytesRecorded <= 0 || bytesRecorded > pcmData.Length)
        {
            return;
        }

        // Copy only active bytes in memory and enqueue non-blockingly so NAudio callback stays fast.
        byte[] copy = new byte[bytesRecorded];
        Buffer.BlockCopy(pcmData, 0, copy, 0, bytesRecorded);
        _outboundChannel.Writer.TryWrite(new OutboundFrame(FrameTypeAudio, copy));
    }

    private async Task WriteStdinLoopAsync(Process process, CancellationToken cancellationToken)
    {
        byte[] header = new byte[5];
        try
        {
            var baseStream = process.StandardInput.BaseStream;
            while (!cancellationToken.IsCancellationRequested && !process.HasExited)
            {
                if (!await _outboundChannel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                while (_outboundChannel.Reader.TryRead(out var frame))
                {
                    if (cancellationToken.IsCancellationRequested || process.HasExited)
                    {
                        break;
                    }

                    header[0] = frame.FrameType;
                    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1, 4), (uint)frame.Payload.Length);

                    await baseStream.WriteAsync(header.AsMemory(0, 5), cancellationToken).ConfigureAwait(false);
                    await baseStream.WriteAsync(frame.Payload.AsMemory(), cancellationToken).ConfigureAwait(false);
                    await baseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
        catch (IOException)
        {
            // Pipe closed when worker exited.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Wake-word stdin writer loop ended.");
        }
    }

    private async Task ReadStdoutLoopAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                HandleWorkerMessage(line);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Wake-word stdout reader loop ended.");
        }
        finally
        {
            _readyTcs?.TrySetResult(false);
        }
    }

    private async Task ReadStderrLoopAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line = await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                // Do not log sensitive info; stderr only carries worker diagnostic messages.
                _logger.LogDebug("openWakeWord worker stderr: {Line}", line);
            }
        }
        catch
        {
            // Expected during shutdown.
        }
    }

    private void HandleWorkerMessage(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            string? msgType = root.TryGetProperty("type", out var t) ? t.GetString() : null;

            switch (msgType)
            {
                case "ready":
                    StatusMessage = root.TryGetProperty("message", out var rm) && !string.IsNullOrWhiteSpace(rm.GetString())
                        ? rm.GetString()!
                        : "Wake-word worker ready.";
                    _readyTcs?.TrySetResult(true);
                    break;

                case "detected":
                    double score = root.TryGetProperty("score", out var sp) && sp.TryGetDouble(out double s) ? s : 1.0;
                    WakeWordDetected?.Invoke(this, new WakeWordDetectedEventArgs(_options.Phrase, score, _clock.UtcNow));
                    break;

                case "error":
                    string err = root.TryGetProperty("message", out var em) ? em.GetString() ?? "Unknown worker error." : "Unknown worker error.";
                    StatusMessage = err;
                    _logger.LogWarning("openWakeWord worker reported error: {Error}", err);
                    if (_readyTcs is not null && !_readyTcs.Task.IsCompleted)
                    {
                        _readyTcs.TrySetResult(false);
                    }
                    else
                    {
                        _isRunning = false;
                        RaiseStatus(false, false, err, "WorkerRuntimeError");
                    }
                    break;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "Ignored non-JSON output from wake-word worker.");
        }
    }

    private void OnWorkerExited(object? sender, EventArgs e)
    {
        bool wasRunning = _isRunning;
        _isRunning = false;
        _readyTcs?.TrySetResult(false);

        if (wasRunning && !_disposed)
        {
            StatusMessage = "Wake-word worker process exited unexpectedly.";
            RaiseStatus(false, false, StatusMessage, "WorkerExited");
        }
    }

    private async Task StopProcessInternalAsync()
    {
        _isRunning = false;

        try
        {
            byte[] stopPayload = Encoding.UTF8.GetBytes("{\"cmd\":\"stop\"}");
            _outboundChannel.Writer.TryWrite(new OutboundFrame(FrameTypeControl, stopPayload));
        }
        catch
        {
            // Ignore.
        }

        _workerCts?.Cancel();

        var process = _workerProcess;
        _workerProcess = null;

        if (process is not null)
        {
            process.Exited -= OnWorkerExited;
            try
            {
                if (!process.HasExited)
                {
                    using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error while terminating wake-word worker process.");
            }
            finally
            {
                process.Dispose();
            }
        }

        if (_writerTask is not null)
        {
            try { await _writerTask.ConfigureAwait(false); } catch { /* ignore */ }
            _writerTask = null;
        }

        if (_stdoutTask is not null)
        {
            try { await _stdoutTask.ConfigureAwait(false); } catch { /* ignore */ }
            _stdoutTask = null;
        }

        if (_stderrTask is not null)
        {
            try { await _stderrTask.ConfigureAwait(false); } catch { /* ignore */ }
            _stderrTask = null;
        }

        _workerCts?.Dispose();
        _workerCts = null;
    }

    private void RaiseStatus(bool isRunning, bool isAvailable, string message, string? errorCategory = null) =>
        StatusChanged?.Invoke(this, new WakeWordStatusEventArgs(isRunning, isAvailable, message, errorCategory));

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _lifecycleLock.Dispose();
    }

    private sealed record OutboundFrame(byte FrameType, byte[] Payload);
}
