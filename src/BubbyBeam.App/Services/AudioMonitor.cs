using BubbyBeam.Core.Audio;
using NAudio.Wave;

namespace BubbyBeam.App.Services;

/// <summary>
/// Music sync: listens to what the PC is playing (WASAPI loopback of the default speakers — no microphone) and turns it
/// into smoothed bass / mid / treble / beat levels. Runs only while a music-reactive light or effect is shown.
/// Audio is analysed in memory block by block and immediately dropped: nothing is recorded, saved or sent anywhere.
/// </summary>
public static class AudioMonitor
{
    private static readonly object Gate = new();
    private static WasapiLoopbackCapture? _capture;
    private static SpectrumAnalyzer? _analyzer;
    private static long _lastDataTicks;
    private static float[] _mono = new float[4096];

    /// <summary>Tests can feed their own levels instead of the real speakers.</summary>
    internal static Func<AudioLevels>? TestLevels;

    public static bool IsRunning { get { lock (Gate) return _capture != null; } }

    /// <summary>Plain-language state for the UI / diagnostics.</summary>
    public static string Status { get; private set; } = "Off";

    /// <summary>Current levels (all zero when nothing plays or the monitor is off).</summary>
    public static AudioLevels Levels
    {
        get
        {
            if (TestLevels != null) return TestLevels();
            lock (Gate)
            {
                if (_analyzer == null) return default;
                // Loopback sends no data while nothing plays: let the lights fall back.
                if (Environment.TickCount64 - _lastDataTicks > 150) { _analyzer.Decay(); _lastDataTicks = Environment.TickCount64 - 100; }
                return _analyzer.Levels;
            }
        }
    }

    /// <summary>Starts or stops listening. Failures (no audio device) are logged and shown, never thrown.</summary>
    public static void SetWanted(bool wanted)
    {
        lock (Gate)
        {
            if (wanted == (_capture != null)) return;
            if (!wanted) { StopLocked(); return; }
            try
            {
                var cap = new WasapiLoopbackCapture();
                var fmt = cap.WaveFormat;
                _analyzer = new SpectrumAnalyzer(fmt.SampleRate);
                cap.DataAvailable += (_, e) => OnData(e.Buffer, e.BytesRecorded, fmt);
                cap.RecordingStopped += (_, e) => { if (e.Exception != null) { Log.Warn("Music sync stopped: " + e.Exception.Message); Status = "Stopped: " + e.Exception.Message; } };
                cap.StartRecording();
                _capture = cap;
                Status = $"Listening to the PC's sound ({fmt.SampleRate} Hz)";
                Log.Info("Music sync on (audio loopback, analysed in memory only).");
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                Log.Warn("Music sync could not start: " + ex.Message);
                Status = "No sound device found — music-reactive lights stay still.";
                _capture = null; _analyzer = null;
            }
        }
    }

    private static void StopLocked()
    {
        try { _capture?.StopRecording(); } catch (InvalidOperationException) { }
        _capture?.Dispose();
        _capture = null; _analyzer = null;
        Status = "Off";
        Log.Info("Music sync off.");
    }

    private static void OnData(byte[] buffer, int bytes, WaveFormat fmt)
    {
        // Shared-mode loopback always delivers 32-bit float samples (the Windows mix format).
        if (fmt.BitsPerSample != 32 || fmt.Encoding is not (WaveFormatEncoding.IeeeFloat or WaveFormatEncoding.Extensible)) return;
        int ch = Math.Max(1, fmt.Channels);
        int frames = bytes / 4 / ch;
        if (_mono.Length < frames) _mono = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float s = 0;
            for (int c = 0; c < ch; c++) s += BitConverter.ToSingle(buffer, (i * ch + c) * 4);
            _mono[i] = s / ch;
        }
        lock (Gate)
        {
            if (_analyzer == null) return;
            _analyzer.Add(_mono.AsSpan(0, frames));
            _lastDataTicks = Environment.TickCount64;
        }
    }
}
