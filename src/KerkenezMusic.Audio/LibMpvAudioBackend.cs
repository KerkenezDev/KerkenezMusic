using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic.Audio;

public sealed class LibMpvAudioBackend : IAudioBackend
{
    private const ulong PropTimePos = 1;
    private const ulong PropDuration = 2;
    private const ulong PropPause = 3;
    private const ulong PropCoreIdle = 4;
    private const ulong PropAudioCodec = 5;
    private const ulong PropAudioBitrate = 6;
    private const ulong PropSampleRate = 7;
    private const ulong PropAudioFormat = 8;
    private const ulong PropChannels = 9;
    private const ulong PropFileFormat = 10;
    private const string CrossfeedFilterLabel = "@crossfeed";

    private readonly object _sync = new();
    private IntPtr _mpv;
    private Thread? _eventThread;
    private volatile bool _disposed;
    private volatile bool _suppressNextEndEvent;
    private volatile bool _hasPreloadedNext;
    private long _activeFileSizeBytes;
    private double _crossfadeSeconds;
    private string _codec = "";
    private string _fileFormat = "";
    private int _bitrateKbps;
    private int _sampleRateHz;
    private int _bitDepth;
    private int _channels;
    private long _lastPosEmitTick;
    private long _seekGuardUntilTick;
    private long _seekGuardTargetMs;
    private long _lastBitrateEmitTick;
    private int _lastEmittedBitrateKbps;

    public PlaybackStatus Status { get; private set; } = PlaybackStatus.Stopped;
    public long PositionMs { get; private set; }
    public long DurationMs { get; private set; }
    public double Volume { get; private set; } = 80.0;
    public bool IsMuted { get; private set; }
    public CrossfeedMode CrossfeedMode { get; private set; } = CrossfeedMode.Off;
    public string ActiveAudioFilters => _disposed || _mpv == IntPtr.Zero ? "" : (LibMpvInterop.GetPropertyString(_mpv, "af") ?? "");

    public event Action<PlaybackStatus>? PlaybackStateChanged;
    public event Action<long, long>? PositionChanged;
    public event Action<bool, string?>? TrackEnded;
    public event Action<PlaybackTelemetry>? TelemetryUpdated;
    public event Action<string>? BackendError;

    public LibMpvAudioBackend(string audioOutput = "wasapi")
    {
        InitializeMpv(string.IsNullOrWhiteSpace(audioOutput) ? "wasapi" : audioOutput);
    }

    private void InitializeMpv(string audioOutput)
    {
        LibMpvInterop.EnsureDllResolver();
        _mpv = LibMpvInterop.mpv_create();
        if (_mpv == IntPtr.Zero)
            throw new InvalidOperationException("Failed to create libmpv handle.");

        SetOption("vid", "no");
        SetOption("audio-display", "no");
        SetOption("vo", "null");
        SetOption("ao", audioOutput);
        SetOption("terminal", "no");
        SetOption("config", "no");
        SetOption("load-scripts", "no");
        SetOption("ytdl", "no");
        SetOption("cache", "yes");
        SetOption("demuxer-max-bytes", "16MiB");
        SetOption("demuxer-max-back-bytes", "4MiB");
        SetOption("gapless-audio", "yes");
        SetOption("idle", "yes");
        SetOption("keep-open", "no");
        SetOption("audio-client-name", "Kerkenez Music");

        int initErr = LibMpvInterop.mpv_initialize(_mpv);
        if (initErr < 0)
        {
            LibMpvInterop.mpv_terminate_destroy(_mpv);
            _mpv = IntPtr.Zero;
            throw new InvalidOperationException($"Failed to initialize libmpv: {LibMpvInterop.ErrorString(initErr)}");
        }

        LibMpvInterop.mpv_observe_property(_mpv, PropTimePos, "time-pos", LibMpvInterop.MPV_FORMAT_DOUBLE);
        LibMpvInterop.mpv_observe_property(_mpv, PropDuration, "duration", LibMpvInterop.MPV_FORMAT_DOUBLE);
        LibMpvInterop.mpv_observe_property(_mpv, PropPause, "pause", LibMpvInterop.MPV_FORMAT_FLAG);
        LibMpvInterop.mpv_observe_property(_mpv, PropCoreIdle, "core-idle", LibMpvInterop.MPV_FORMAT_FLAG);
        LibMpvInterop.mpv_observe_property(_mpv, PropAudioCodec, "audio-codec-name", LibMpvInterop.MPV_FORMAT_STRING);
        LibMpvInterop.mpv_observe_property(_mpv, PropAudioBitrate, "audio-bitrate", LibMpvInterop.MPV_FORMAT_DOUBLE);
        LibMpvInterop.mpv_observe_property(_mpv, PropSampleRate, "audio-params/samplerate", LibMpvInterop.MPV_FORMAT_INT64);
        LibMpvInterop.mpv_observe_property(_mpv, PropAudioFormat, "audio-params/format", LibMpvInterop.MPV_FORMAT_STRING);
        LibMpvInterop.mpv_observe_property(_mpv, PropChannels, "audio-params/channel-count", LibMpvInterop.MPV_FORMAT_INT64);
        LibMpvInterop.mpv_observe_property(_mpv, PropFileFormat, "file-format", LibMpvInterop.MPV_FORMAT_STRING);

        _eventThread = new Thread(EventLoop)
        {
            IsBackground = true,
            Name = "KerkenezMusic.LibMpvEventLoop"
        };
        _eventThread.Start();
    }

    private void SetOption(string name, string value)
    {
        if (_mpv != IntPtr.Zero)
            LibMpvInterop.mpv_set_option_string(_mpv, name, value);
    }

    public Task LoadAndPlayAsync(AudioSource source, CancellationToken cancellationToken = default)
    {
        if (_disposed || _mpv == IntPtr.Zero) return Task.CompletedTask;

        lock (_sync)
        {
            _hasPreloadedNext = false;
            _suppressNextEndEvent = Status is PlaybackStatus.Playing or PlaybackStatus.Paused;
            _activeFileSizeBytes = File.Exists(source.Uri)
                ? new FileInfo(source.Uri).Length
                : 0;
            _seekGuardUntilTick = 0;
            _seekGuardTargetMs = 0;
            _lastBitrateEmitTick = 0;
            _lastEmittedBitrateKbps = 0;
            ResetTelemetryCounters();

            int pauseFlag = 0;
            LibMpvInterop.mpv_set_property(_mpv, "pause", LibMpvInterop.MPV_FORMAT_FLAG, ref pauseFlag);

            int err = LibMpvInterop.Command(_mpv, "loadfile", source.Uri, "replace");
            if (err < 0)
            {
                _suppressNextEndEvent = false;
                string msg = LibMpvInterop.ErrorString(err);
                BackendError?.Invoke(msg);
                return Task.CompletedTask;
            }

            UpdateStatus(PlaybackStatus.Playing);
        }

        return Task.CompletedTask;
    }

    public Task PreloadNextAsync(AudioSource source, CancellationToken cancellationToken = default)
    {
        if (_disposed || _mpv == IntPtr.Zero) return Task.CompletedTask;

        lock (_sync)
        {
            if (Status == PlaybackStatus.Stopped) return Task.CompletedTask;
            // Replace any previously queued upcoming entry without disrupting active playback
            if (_hasPreloadedNext)
            {
                LibMpvInterop.Command(_mpv, "playlist-clear");
            }

            int err = LibMpvInterop.Command(_mpv, "loadfile", source.Uri, "append");
            if (err >= 0)
            {
                _hasPreloadedNext = true;
            }
        }

        return Task.CompletedTask;
    }

    public void ClearPreloadedNext()
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        lock (_sync)
        {
            if (_hasPreloadedNext)
            {
                LibMpvInterop.Command(_mpv, "playlist-clear");
                _hasPreloadedNext = false;
            }
        }
    }

    public void Pause()
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        int flag = 1;
        LibMpvInterop.mpv_set_property(_mpv, "pause", LibMpvInterop.MPV_FORMAT_FLAG, ref flag);
        UpdateStatus(PlaybackStatus.Paused);
    }

    public void Resume()
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        int flag = 0;
        LibMpvInterop.mpv_set_property(_mpv, "pause", LibMpvInterop.MPV_FORMAT_FLAG, ref flag);
        if (Status == PlaybackStatus.Paused)
            UpdateStatus(PlaybackStatus.Playing);
    }

    public void Stop()
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        lock (_sync)
        {
            _hasPreloadedNext = false;
            _suppressNextEndEvent = true;
            LibMpvInterop.Command(_mpv, "stop");
            PositionMs = 0;
            DurationMs = 0;
            _seekGuardUntilTick = 0;
            _seekGuardTargetMs = 0;
            _lastBitrateEmitTick = 0;
            _lastEmittedBitrateKbps = 0;
            ResetTelemetryCounters();
            UpdateStatus(PlaybackStatus.Stopped);
            PositionChanged?.Invoke(0, 0);
        }
    }

    public void Seek(TimeSpan position)
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        double seconds = Math.Max(0, position.TotalSeconds);
        if (DurationMs > 0)
            seconds = Math.Clamp(seconds, 0.0, DurationMs / 1000.0);

        long targetMs = (long)Math.Round(seconds * 1000.0);
        long now = Environment.TickCount64;
        _seekGuardTargetMs = targetMs;
        _seekGuardUntilTick = now + 650;

        string secStr = seconds.ToString("0.###", CultureInfo.InvariantCulture);
        int err = LibMpvInterop.Command(_mpv, "seek", secStr, "absolute+exact");
        if (err < 0)
        {
            AppLogger.Warn("LibMpv", $"seek({secStr}, absolute+exact) failed ({LibMpvInterop.ErrorString(err)}); retrying via time-pos property.");
            double propSec = seconds;
            err = LibMpvInterop.mpv_set_property(_mpv, "time-pos", LibMpvInterop.MPV_FORMAT_DOUBLE, ref propSec);
            if (err < 0)
            {
                AppLogger.Warn("LibMpv", $"set time-pos({secStr}) failed ({LibMpvInterop.ErrorString(err)}); retrying seek(absolute).");
                err = LibMpvInterop.Command(_mpv, "seek", secStr, "absolute");
                if (err < 0)
                {
                    AppLogger.Warn("LibMpv", $"All seek attempts failed for {secStr}s: {LibMpvInterop.ErrorString(err)}");
                    _seekGuardUntilTick = 0;
                    return;
                }
            }
        }

        PositionMs = DurationMs > 0 ? Math.Clamp(targetMs, 0, DurationMs) : targetMs;
        _lastPosEmitTick = now;
        PositionChanged?.Invoke(PositionMs, DurationMs);
    }

    public void SetVolume(double volume0To100, bool logarithmic = true)
    {
        Volume = Math.Clamp(volume0To100, 0.0, 100.0);
        if (_disposed || _mpv == IntPtr.Zero) return;

        // Perceptual logarithmic curve: maps 0..100 slider smoothly onto libmpv 0..100 gain
        double mpvVol = logarithmic
            ? Math.Pow(Volume / 100.0, 2.0) * 100.0
            : Volume;

        LibMpvInterop.mpv_set_property(_mpv, "volume", LibMpvInterop.MPV_FORMAT_DOUBLE, ref mpvVol);
    }

    public void SetMute(bool muted)
    {
        IsMuted = muted;
        if (_disposed || _mpv == IntPtr.Zero) return;
        int flag = muted ? 1 : 0;
        LibMpvInterop.mpv_set_property(_mpv, "mute", LibMpvInterop.MPV_FORMAT_FLAG, ref flag);
    }

    public void SetAudioDevice(string deviceId)
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        string target = string.IsNullOrWhiteSpace(deviceId) ? "auto" : deviceId;
        int err = LibMpvInterop.mpv_set_property_string(_mpv, "audio-device", target);
        if (err < 0)
        {
            AppLogger.Warn("LibMpv", $"Failed setting audio device '{target}', falling back to auto.");
            LibMpvInterop.mpv_set_property_string(_mpv, "audio-device", "auto");
        }
    }

    public void SetWasapiExclusive(bool exclusive)
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        LibMpvInterop.mpv_set_property_string(_mpv, "audio-exclusive", exclusive ? "yes" : "no");
    }

    public void SetReplayGain(ReplayGainMode mode, double preampDb, bool preventClipping)
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        string modeStr = mode switch
        {
            ReplayGainMode.Track => "track",
            ReplayGainMode.Album => "album",
            _ => "no"
        };
        LibMpvInterop.mpv_set_property_string(_mpv, "replaygain", modeStr);
        double clampedPreamp = Math.Clamp(preampDb, -15.0, 15.0);
        LibMpvInterop.mpv_set_property(_mpv, "replaygain-preamp", LibMpvInterop.MPV_FORMAT_DOUBLE, ref clampedPreamp);
        LibMpvInterop.mpv_set_property_string(_mpv, "replaygain-clip", preventClipping ? "no" : "yes");
    }

    public void SetGapless(bool enabled)
    {
        if (_disposed || _mpv == IntPtr.Zero) return;
        LibMpvInterop.mpv_set_property_string(_mpv, "gapless-audio", enabled ? "yes" : "no");
    }

    public void SetCrossfade(double seconds)
    {
        _crossfadeSeconds = Math.Clamp(seconds, 0.0, 10.0);
        // Optional subtle audio filter transition note; tracked for transition ramps
    }

    public void SetCrossfeed(CrossfeedMode mode)
    {
        lock (_sync)
        {
            CrossfeedMode = mode;
            if (_disposed || _mpv == IntPtr.Zero) return;

            string? filterSpec = BuildCrossfeedFilterSpec(mode);
            if (filterSpec == null)
            {
                int err = LibMpvInterop.Command(_mpv, "af", "remove", CrossfeedFilterLabel);
                if (err < 0)
                {
                    AppLogger.Warn("LibMpv", $"Failed removing crossfeed audio filter: {LibMpvInterop.ErrorString(err)}");
                }
            }
            else
            {
                int err = LibMpvInterop.Command(_mpv, "af", "add", filterSpec);
                if (err < 0)
                {
                    AppLogger.Warn("LibMpv", $"Failed applying crossfeed audio filter '{filterSpec}': {LibMpvInterop.ErrorString(err)}");
                }
            }
        }
    }

    internal static string? BuildCrossfeedFilterSpec(CrossfeedMode mode) => mode switch
    {
        CrossfeedMode.Default => "@crossfeed:lavfi=[bs2b=profile=default]",
        CrossfeedMode.Cmoy => "@crossfeed:lavfi=[bs2b=profile=cmoy]",
        CrossfeedMode.JanMeier => "@crossfeed:lavfi=[bs2b=profile=jmeier]",
        _ => null
    };

    public IReadOnlyList<AudioDeviceInfo> GetAudioDevices()
    {
        var list = new List<AudioDeviceInfo>
        {
            new() { Id = "auto", Description = "System Default (WASAPI)" }
        };

        if (_disposed || _mpv == IntPtr.Zero) return list;

        try
        {
            string? json = LibMpvInterop.GetPropertyString(_mpv, "audio-device-list");
            if (string.IsNullOrWhiteSpace(json)) return list;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                string? name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                string? desc = item.TryGetProperty("description", out var d) ? d.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || name == "auto") continue;
                if (!name.StartsWith("wasapi/", StringComparison.OrdinalIgnoreCase)) continue;

                list.Add(new AudioDeviceInfo
                {
                    Id = name,
                    Description = string.IsNullOrWhiteSpace(desc) ? name : desc
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("LibMpv", $"Failed enumerating audio devices: {ex.Message}");
        }

        return list;
    }

    public string GetBackendVersion()
    {
        try
        {
            string? mpvVer = _mpv != IntPtr.Zero ? LibMpvInterop.GetPropertyString(_mpv, "mpv-version") : null;
            if (!string.IsNullOrWhiteSpace(mpvVer)) return mpvVer;

            uint apiVer = LibMpvInterop.mpv_client_api_version();
            return $"libmpv API {(apiVer >> 16) & 0xFFFF}.{apiVer & 0xFFFF}";
        }
        catch
        {
            return "libmpv (unavailable)";
        }
    }

    private void EventLoop()
    {
        while (!_disposed && _mpv != IntPtr.Zero)
        {
            IntPtr evPtr = LibMpvInterop.mpv_wait_event(_mpv, 0.5);
            if (evPtr == IntPtr.Zero) continue;

            var ev = Marshal.PtrToStructure<LibMpvInterop.MpvEvent>(evPtr);
            switch (ev.EventId)
            {
                case LibMpvInterop.MPV_EVENT_SHUTDOWN:
                    return;

                case LibMpvInterop.MPV_EVENT_FILE_LOADED:
                    _suppressNextEndEvent = false;
                    UpdateStatus(PlaybackStatus.Playing);
                    EmitTelemetry();
                    break;

                case LibMpvInterop.MPV_EVENT_PLAYBACK_RESTART:
                    _seekGuardUntilTick = 0;
                    break;

                case LibMpvInterop.MPV_EVENT_END_FILE:
                    HandleEndFile(ev.Data);
                    break;

                case LibMpvInterop.MPV_EVENT_PROPERTY_CHANGE:
                    HandlePropertyChange(ev.ReplyUserdata, ev.Data);
                    break;
            }
        }
    }

    private void HandleEndFile(IntPtr dataPtr)
    {
        if (dataPtr == IntPtr.Zero) return;
        var end = Marshal.PtrToStructure<LibMpvInterop.MpvEventEndFile>(dataPtr);

        if (_suppressNextEndEvent && end.Reason == LibMpvInterop.MPV_END_FILE_REASON_STOP)
        {
            _suppressNextEndEvent = false;
            return;
        }

        _suppressNextEndEvent = false;

        if (end.Reason == LibMpvInterop.MPV_END_FILE_REASON_EOF)
        {
            if (_hasPreloadedNext)
            {
                // Gapless handoff already queued in mpv playlist
                _hasPreloadedNext = false;
            }
            TrackEnded?.Invoke(false, null);
        }
        else if (end.Reason == LibMpvInterop.MPV_END_FILE_REASON_ERROR)
        {
            string msg = LibMpvInterop.ErrorString(end.Error);
            BackendError?.Invoke(msg);
            TrackEnded?.Invoke(true, msg);
        }
    }

    private void HandlePropertyChange(ulong id, IntPtr dataPtr)
    {
        if (dataPtr == IntPtr.Zero) return;
        var prop = Marshal.PtrToStructure<LibMpvInterop.MpvEventProperty>(dataPtr);
        if (prop.Data == IntPtr.Zero || prop.Format == LibMpvInterop.MPV_FORMAT_NONE) return;

        switch (id)
        {
            case PropTimePos:
                double posSec = Marshal.PtrToStructure<double>(prop.Data);
                long newPosMs = Math.Max(0, (long)(posSec * 1000.0));
                long now = Environment.TickCount64;
                if (now < _seekGuardUntilTick)
                {
                    if (Math.Abs(newPosMs - _seekGuardTargetMs) <= 2000)
                        _seekGuardUntilTick = 0;
                    else
                        break;
                }
                PositionMs = newPosMs;
                if (now - _lastPosEmitTick >= 150)
                {
                    _lastPosEmitTick = now;
                    PositionChanged?.Invoke(PositionMs, DurationMs);
                }
                break;

            case PropDuration:
                double durSec = Marshal.PtrToStructure<double>(prop.Data);
                DurationMs = Math.Max(0, (long)(durSec * 1000.0));
                PositionChanged?.Invoke(PositionMs, DurationMs);
                break;

            case PropPause:
                int paused = Marshal.ReadInt32(prop.Data);
                if (Status != PlaybackStatus.Stopped)
                {
                    UpdateStatus(paused != 0 ? PlaybackStatus.Paused : PlaybackStatus.Playing);
                }
                break;

            case PropAudioCodec:
                _codec = ReadMpvStringData(prop.Data);
                EmitTelemetry();
                break;

            case PropAudioBitrate:
                double bps = Marshal.PtrToStructure<double>(prop.Data);
                _bitrateKbps = bps > 0 ? (int)Math.Round(bps / 1000.0) : 0;
                long bitrateTick = Environment.TickCount64;
                if (_lastEmittedBitrateKbps == 0 ||
                    (bitrateTick - _lastBitrateEmitTick >= 1500 && Math.Abs(_bitrateKbps - _lastEmittedBitrateKbps) >= 25))
                {
                    _lastBitrateEmitTick = bitrateTick;
                    _lastEmittedBitrateKbps = _bitrateKbps;
                    EmitTelemetry();
                }
                break;

            case PropSampleRate:
                _sampleRateHz = (int)Marshal.ReadInt64(prop.Data);
                EmitTelemetry();
                break;

            case PropAudioFormat:
                _bitDepth = MapFormatToBitDepth(ReadMpvStringData(prop.Data));
                EmitTelemetry();
                break;

            case PropChannels:
                _channels = (int)Marshal.ReadInt64(prop.Data);
                EmitTelemetry();
                break;

            case PropFileFormat:
                _fileFormat = ReadMpvStringData(prop.Data);
                EmitTelemetry();
                break;
        }
    }

    private static string ReadMpvStringData(IntPtr dataPtr)
    {
        IntPtr strPtr = Marshal.ReadIntPtr(dataPtr);
        return strPtr == IntPtr.Zero ? "" : (Marshal.PtrToStringUTF8(strPtr) ?? "");
    }

    private static int MapFormatToBitDepth(string fmt)
    {
        return fmt.ToLowerInvariant() switch
        {
            "u8" or "u8p" or "s8" => 8,
            "s16" or "s16p" => 16,
            "s24" or "s24p" => 24,
            "s32" or "s32p" or "float" or "floatp" or "double" or "doublep" => 32,
            _ => 0
        };
    }

    private void ResetTelemetryCounters()
    {
        _codec = "";
        _fileFormat = "";
        _bitrateKbps = 0;
        _sampleRateHz = 0;
        _bitDepth = 0;
        _channels = 0;
    }

    private void EmitTelemetry()
    {
        TelemetryUpdated?.Invoke(new PlaybackTelemetry
        {
            Codec = _codec,
            FileFormat = _fileFormat,
            BitrateKbps = _bitrateKbps,
            SampleRateHz = _sampleRateHz,
            BitDepth = _bitDepth,
            Channels = _channels,
            FileSizeBytes = _activeFileSizeBytes
        });
    }

    private void UpdateStatus(PlaybackStatus next)
    {
        if (Status == next) return;
        Status = next;
        PlaybackStateChanged?.Invoke(next);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        IntPtr handle = _mpv;
        _mpv = IntPtr.Zero;

        if (handle != IntPtr.Zero)
        {
            try
            {
                LibMpvInterop.mpv_wakeup(handle);
                LibMpvInterop.mpv_terminate_destroy(handle);
            }
            catch { }
        }

        try { _eventThread?.Join(1500); } catch { }
    }
}
