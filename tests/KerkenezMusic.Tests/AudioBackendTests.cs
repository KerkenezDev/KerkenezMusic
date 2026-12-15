using KerkenezMusic.Audio;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Tests;

public sealed class AudioBackendTests
{
    [Fact]
    public void LibMpvDll_IsPresentInOutputDirectory()
    {
        string dllPath = Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll");
        Assert.True(File.Exists(dllPath), $"Expected libmpv-2.dll at {dllPath}");
    }

    [Fact]
    public void LibMpvAudioBackend_Initializes_EnumeratesDevices_AndDisposesCleanly()
    {
        using var backend = new LibMpvAudioBackend();
        string version = backend.GetBackendVersion();
        Assert.False(string.IsNullOrWhiteSpace(version));
        Assert.Contains("mpv", version, StringComparison.OrdinalIgnoreCase);

        var devices = backend.GetAudioDevices();
        Assert.NotEmpty(devices);
        Assert.Equal("auto", devices[0].Id);

        backend.SetVolume(65, logarithmic: true);
        Assert.Equal(65, backend.Volume);
        backend.SetMute(true);
        Assert.True(backend.IsMuted);
        backend.SetWasapiExclusive(false);
        backend.SetReplayGain(ReplayGainMode.Track, -2.5, preventClipping: true);
        backend.SetGapless(true);
        backend.SetCrossfeed(CrossfeedMode.Off);
    }

    [Fact]
    public async Task MockAudioBackend_TracksStateAndTelemetry()
    {
        using var mock = new MockAudioBackend();
        PlaybackStatus? lastStatus = null;
        PlaybackTelemetry? lastTelemetry = null;
        mock.PlaybackStateChanged += s => lastStatus = s;
        mock.TelemetryUpdated += t => lastTelemetry = t;

        await mock.LoadAndPlayAsync(new AudioSource { Uri = "test.flac" });
        Assert.Equal(PlaybackStatus.Playing, lastStatus);
        Assert.NotNull(lastTelemetry);
        Assert.Equal("flac", lastTelemetry!.Codec);

        mock.Pause();
        Assert.Equal(PlaybackStatus.Paused, mock.Status);
        mock.Resume();
        Assert.Equal(PlaybackStatus.Playing, mock.Status);
        mock.Seek(TimeSpan.FromSeconds(42));
        Assert.Equal(42_000, mock.PositionMs);
        mock.SetCrossfeed(CrossfeedMode.Cmoy);
        Assert.Equal(CrossfeedMode.Cmoy, mock.CrossfeedMode);
        mock.Stop();
        Assert.Equal(PlaybackStatus.Stopped, mock.Status);
    }

    [Fact]
    public async Task LibMpvAudioBackend_Seek_MovesPlaybackPositionAndDoesNotSnapBack()
    {
        string tempWav = Path.Combine(Path.GetTempPath(), $"km_seek_test_{Guid.NewGuid():N}.wav");
        try
        {
            WriteSilentPcmWav(tempWav, seconds: 6, sampleRate: 44100, channels: 2);

            using var backend = new LibMpvAudioBackend("null");
            backend.SetMute(true);

            var observedPostSeekPositions = new List<long>();
            bool recording = false;
            backend.PositionChanged += (posMs, _) =>
            {
                if (recording)
                {
                    lock (observedPostSeekPositions)
                        observedPostSeekPositions.Add(posMs);
                }
            };

            await backend.LoadAndPlayAsync(new AudioSource { Uri = tempWav });

            long waitDeadline = Environment.TickCount64 + 3000;
            while (Environment.TickCount64 < waitDeadline && (backend.DurationMs < 5000 || backend.Status != PlaybackStatus.Playing))
            {
                await Task.Delay(50);
            }

            Assert.True(backend.DurationMs >= 5000, $"Expected loaded duration >= 5000ms, got {backend.DurationMs}");
            await Task.Delay(150);

            recording = true;
            backend.Seek(TimeSpan.FromSeconds(3.5));
            await Task.Delay(700);
            recording = false;

            long[] recorded;
            lock (observedPostSeekPositions)
                recorded = observedPostSeekPositions.ToArray();

            Assert.NotEmpty(recorded);
            Assert.All(recorded, pos => Assert.True(pos >= 2500, $"Post-seek position snapped back to {pos}ms"));
            Assert.InRange(backend.PositionMs, 3200, 5800);
        }
        finally
        {
            try { File.Delete(tempWav); } catch { }
        }
    }

    [Fact]
    public async Task LibMpvAudioBackend_SetCrossfeed_AppliesSwitchesAndRemovesFilterCleanly()
    {
        string tempWav = Path.Combine(Path.GetTempPath(), $"km_crossfeed_test_{Guid.NewGuid():N}.wav");
        try
        {
            WriteSilentPcmWav(tempWav, seconds: 4, sampleRate: 44100, channels: 2);

            using var backend = new LibMpvAudioBackend("null");
            backend.SetMute(true);

            var errors = new List<string>();
            backend.BackendError += err => errors.Add(err);

            Assert.Equal(CrossfeedMode.Off, backend.CrossfeedMode);
            Assert.DoesNotContain("bs2b", backend.ActiveAudioFilters, StringComparison.OrdinalIgnoreCase);

            backend.SetCrossfeed(CrossfeedMode.Default);
            Assert.Equal(CrossfeedMode.Default, backend.CrossfeedMode);
            Assert.Contains("@crossfeed", backend.ActiveAudioFilters, StringComparison.Ordinal);
            Assert.Contains("bs2b=profile=default", backend.ActiveAudioFilters, StringComparison.OrdinalIgnoreCase);

            backend.SetCrossfeed(CrossfeedMode.Cmoy);
            Assert.Equal(CrossfeedMode.Cmoy, backend.CrossfeedMode);
            Assert.Contains("bs2b=profile=cmoy", backend.ActiveAudioFilters, StringComparison.OrdinalIgnoreCase);
            Assert.Single(backend.ActiveAudioFilters.Split("@crossfeed", StringSplitOptions.None).Skip(1));

            backend.SetCrossfeed(CrossfeedMode.JanMeier);
            Assert.Equal(CrossfeedMode.JanMeier, backend.CrossfeedMode);
            Assert.Contains("bs2b=profile=jmeier", backend.ActiveAudioFilters, StringComparison.OrdinalIgnoreCase);
            Assert.Single(backend.ActiveAudioFilters.Split("@crossfeed", StringSplitOptions.None).Skip(1));

            await backend.LoadAndPlayAsync(new AudioSource { Uri = tempWav });
            long waitDeadline = Environment.TickCount64 + 3000;
            while (Environment.TickCount64 < waitDeadline && backend.Status != PlaybackStatus.Playing)
            {
                await Task.Delay(50);
            }

            backend.SetCrossfeed(CrossfeedMode.Default);
            await Task.Delay(150);
            Assert.Contains("bs2b=profile=default", backend.ActiveAudioFilters, StringComparison.OrdinalIgnoreCase);

            backend.SetCrossfeed(CrossfeedMode.Off);
            await Task.Delay(150);
            Assert.Equal(CrossfeedMode.Off, backend.CrossfeedMode);
            Assert.DoesNotContain("@crossfeed", backend.ActiveAudioFilters, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("bs2b", backend.ActiveAudioFilters, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(errors);
        }
        finally
        {
            try { File.Delete(tempWav); } catch { }
        }
    }

    private static void WriteSilentPcmWav(string path, int seconds, int sampleRate, short channels)
    {
        short bitsPerSample = 16;
        int bytesPerSample = bitsPerSample / 8;
        int dataBytes = seconds * sampleRate * channels * bytesPerSample;
        int byteRate = sampleRate * channels * bytesPerSample;
        short blockAlign = (short)(channels * bytesPerSample);

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write(blockAlign);
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        bw.Write(new byte[dataBytes]);
    }
}
