using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Audio;

public enum ReplayGainMode
{
    Off = 0,
    Track = 1,
    Album = 2
}

public enum CrossfeedMode
{
    Off = 0,
    Default = 1,
    Cmoy = 2,
    JanMeier = 3
}

public sealed record AudioSource
{
    public required string Uri { get; init; }
}

public interface IAudioBackend : IDisposable
{
    PlaybackStatus Status { get; }
    long PositionMs { get; }
    long DurationMs { get; }
    double Volume { get; }
    bool IsMuted { get; }

    event Action<PlaybackStatus>? PlaybackStateChanged;
    event Action<long, long>? PositionChanged;
    event Action<bool, string?>? TrackEnded; // (wasError, errorMessage)
    event Action<PlaybackTelemetry>? TelemetryUpdated;
    event Action<string>? BackendError;

    Task LoadAndPlayAsync(AudioSource source, CancellationToken cancellationToken = default);
    Task PreloadNextAsync(AudioSource source, CancellationToken cancellationToken = default);
    void ClearPreloadedNext();
    void Pause();
    void Resume();
    void Stop();
    void Seek(TimeSpan position);
    void SetVolume(double volume0To100, bool logarithmic = true);
    void SetMute(bool muted);
    void SetAudioDevice(string deviceId);
    void SetWasapiExclusive(bool exclusive);
    void SetReplayGain(ReplayGainMode mode, double preampDb, bool preventClipping);
    void SetGapless(bool enabled);
    void SetCrossfade(double seconds);
    void SetCrossfeed(CrossfeedMode mode);
    IReadOnlyList<AudioDeviceInfo> GetAudioDevices();
    string GetBackendVersion();
}
