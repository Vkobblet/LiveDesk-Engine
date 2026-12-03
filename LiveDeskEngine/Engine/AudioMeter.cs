using NAudio.Wave;

namespace LiveDeskEngine.Engine;

internal sealed class AudioMeter : IDisposable
{
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");
    private WasapiLoopbackCapture? capture;
    private double level;
    private long lastSample;
    private long nextAttempt;
    private int stopped;

    public double Level => Environment.TickCount64 - Interlocked.Read(ref lastSample) < 180
        ? Volatile.Read(ref level) : 0;

    public void Start()
    {
        if (capture is not null && Interlocked.Exchange(ref stopped, 0) != 0) Dispose();
        if (capture is not null || Environment.TickCount64 < nextAttempt) return;
        nextAttempt = Environment.TickCount64 + 2000;
        try
        {
            capture = new WasapiLoopbackCapture();
            capture.DataAvailable += Read;
            capture.RecordingStopped += OnStopped;
            capture.StartRecording();
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException or NAudio.MmException)
        {
            Dispose();
        }
    }

    private void OnStopped(object? sender, StoppedEventArgs e) => Interlocked.Exchange(ref stopped, 1);

    private void Read(object? sender, WaveInEventArgs args)
    {
        if (sender is not WasapiLoopbackCapture source) return;
        var format = source.WaveFormat;
        int size = format.BitsPerSample / 8;
        if (size is < 2 or > 4) return;
        bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat ||
            format is WaveFormatExtensible extensible && extensible.SubFormat == FloatSubFormat;
        double energy = 0;
        for (int index = 0; index + size <= args.BytesRecorded; index += size)
        {
            double value = size switch
            {
                2 => BitConverter.ToInt16(args.Buffer, index) / 32768.0,
                3 => (args.Buffer[index] | args.Buffer[index + 1] << 8 | (sbyte)args.Buffer[index + 2] << 16) / 8388608.0,
                _ when floating => BitConverter.ToSingle(args.Buffer, index),
                _ => BitConverter.ToInt32(args.Buffer, index) / 2147483648.0
            };
            if (double.IsFinite(value)) energy += value * value;
        }
        double rms = Math.Sqrt(energy / Math.Max(1, args.BytesRecorded / size));
        Volatile.Write(ref level, Math.Clamp(rms * 3, 0, 1));
        Interlocked.Exchange(ref lastSample, Environment.TickCount64);
    }

    public void Dispose()
    {
        if (capture is null) return;
        capture.DataAvailable -= Read;
        capture.RecordingStopped -= OnStopped;
        capture.Dispose();
        capture = null;
        Interlocked.Exchange(ref stopped, 0);
        Volatile.Write(ref level, 0);
        Interlocked.Exchange(ref lastSample, 0);
    }
}
