using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Audio;

public sealed class MockAudioBackend : IAudioBackend
{
    public PlaybackStatus Status { get; private set; } = PlaybackStatus.Stopped;
    public long PositionMs { get; private set; }
    public long DurationMs { get; private set; }
    public double Volume { get; private set; } = 80.0;
    public bool IsMuted { get; private set; }
    public AudioSource? LastLoadedSource { get; private set; }
    public AudioSource? PreloadedNextSource { get; private set; }
    public string ActiveDeviceId { get; private set; } = "auto";
    public bool WasapiExclusive { get; private set; }
    public ReplayGainMode ReplayGainMode { get; private set; } = ReplayGainMode.Off;
    public CrossfeedMode CrossfeedMode { get; private set; } = CrossfeedMode.Off;

    public event Action<PlaybackStatus>? PlaybackStateChanged;
    public event Action<long, long>? PositionChanged;
    public event Action<bool, string?>? TrackEnded;
    public event Action<PlaybackTelemetry>? TelemetryUpdated;
    public event Action<string>? BackendError;

    public Task LoadAndPlayAsync(AudioSource source, CancellationToken cancellationToken = default)
    {
        LastLoadedSource = source;
        PreloadedNextSource = null;
        PositionMs = 0;
        DurationMs = 180_000;
        Status = PlaybackStatus.Playing;
        PlaybackStateChanged?.Invoke(Status);
        TelemetryUpdated?.Invoke(new PlaybackTelemetry
        {
            Codec = "flac",
            FileFormat = "flac",
            BitrateKbps = 920,
            SampleRateHz = 44100,
            BitDepth = 16,
            Channels = 2
        });
        return Task.CompletedTask;
    }

    public Task PreloadNextAsync(AudioSource source, CancellationToken cancellationToken = default)
    {
        PreloadedNextSource = source;
        return Task.CompletedTask;
    }

    public void ClearPreloadedNext() => PreloadedNextSource = null;

    public void Pause()
    {
        Status = PlaybackStatus.Paused;
        PlaybackStateChanged?.Invoke(Status);
    }

    public void Resume()
    {
        Status = PlaybackStatus.Playing;
        PlaybackStateChanged?.Invoke(Status);
    }

    public void Stop()
    {
        Status = PlaybackStatus.Stopped;
        PositionMs = 0;
        DurationMs = 0;
        PlaybackStateChanged?.Invoke(Status);
    }

    public void Seek(TimeSpan position)
    {
        PositionMs = Math.Clamp((long)position.TotalMilliseconds, 0, DurationMs);
        PositionChanged?.Invoke(PositionMs, DurationMs);
    }

    public void SetVolume(double volume0To100, bool logarithmic = true) => Volume = Math.Clamp(volume0To100, 0, 100);
    public void SetMute(bool muted) => IsMuted = muted;
    public void SetAudioDevice(string deviceId) => ActiveDeviceId = deviceId;
    public void SetWasapiExclusive(bool exclusive) => WasapiExclusive = exclusive;
    public void SetReplayGain(ReplayGainMode mode, double preampDb, bool preventClipping) => ReplayGainMode = mode;
    public void SetGapless(bool enabled) { }
    public void SetCrossfade(double seconds) { }
    public void SetCrossfeed(CrossfeedMode mode) => CrossfeedMode = mode;

    public void SimulateTrackEnd(bool error = false, string? message = null)
    {
        if (error && message != null) BackendError?.Invoke(message);
        TrackEnded?.Invoke(error, message);
    }

    public IReadOnlyList<AudioDeviceInfo> GetAudioDevices() =>
        new[] { new AudioDeviceInfo { Id = "auto", Description = "Mock System Default" } };

    public string GetBackendVersion() => "MockAudioBackend 1.0";

    public void Dispose() { }
}
