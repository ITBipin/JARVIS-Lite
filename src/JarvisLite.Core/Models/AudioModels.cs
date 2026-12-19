namespace JarvisLite.Core.Models;

public sealed record AudioDeviceInfo(
    int DeviceIndex,
    string Name,
    int Channels,
    bool IsDefault);

public sealed class AudioChunkEventArgs : EventArgs
{
    public AudioChunkEventArgs(byte[] pcmData, int bytesRecorded, int sampleRate, int channels)
    {
        PcmData = pcmData ?? throw new ArgumentNullException(nameof(pcmData));
        BytesRecorded = bytesRecorded;
        SampleRate = sampleRate;
        Channels = channels;
    }

    /// <summary>
    /// Raw in-memory 16-bit signed little-endian PCM audio chunk. Never persisted to disk.
    /// </summary>
    public byte[] PcmData { get; }

    public int BytesRecorded { get; }

    public int SampleRate { get; }

    public int Channels { get; }

    /// <summary>
    /// Computes normalized RMS energy [0.0, 1.0] for silence detection without retaining audio.
    /// </summary>
    public double ComputeRmsEnergy()
    {
        int sampleCount = BytesRecorded / 2;
        if (sampleCount <= 0 || BytesRecorded > PcmData.Length)
        {
            return 0.0;
        }

        double sumSquares = 0.0;
        for (int i = 0; i + 1 < BytesRecorded; i += 2)
        {
            short sample = (short)(PcmData[i] | (PcmData[i + 1] << 8));
            double normalized = sample / 32768.0;
            sumSquares += normalized * normalized;
        }

        return Math.Sqrt(sumSquares / sampleCount);
    }
}

public sealed class AudioCaptureErrorEventArgs : EventArgs
{
    public AudioCaptureErrorEventArgs(string errorCategory, string message, bool isRecoverable)
    {
        ErrorCategory = errorCategory;
        Message = message;
        IsRecoverable = isRecoverable;
    }

    public string ErrorCategory { get; }

    public string Message { get; }

    public bool IsRecoverable { get; }
}
