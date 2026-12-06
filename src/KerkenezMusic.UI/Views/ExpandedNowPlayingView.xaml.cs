using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Views;

public sealed class SyncedLyricLineVm : INotifyPropertyChanged
{
    private bool _isActive;

    public long TimestampMs { get; init; }
    public string Text { get; init; } = "";

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive != value)
            {
                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class ExpandedNowPlayingView : UserControl
{
    private const double ScrollAnimDurationMs = 280.0;

    private readonly ObservableCollection<SyncedLyricLineVm> _syncedLines = new();
    private string? _loadedTrackUri;
    private long _manualScrollPauseUntilTick;
    private int _activeLineIndex = -1;
    private long _lastPositionMs;

    private bool _scrollAnimActive;
    private long _scrollAnimStartTick;
    private double _scrollFromY;
    private double _scrollToY;
    private bool _isProgrammaticScroll;

    public event Action<long>? SeekToTimestampRequested;
    public event Func<Task<LyricsDocument>>? FetchLyricsRequested;
    public event Action? BackRequested;

    public ExpandedNowPlayingView()
    {
        InitializeComponent();
        var iconFont = IconFontHelper.GetIconFontFamily();
        IconPlaceholder.FontFamily = iconFont;
        IconCollapse.FontFamily = iconFont;
        SyncedLyricsItems.ItemsSource = _syncedLines;
        Unloaded += (_, _) => StopScrollAnimation();
        ApplyLocalization();
    }

    public void ApplyLocalization()
    {
        BtnCollapse.ToolTip = Lang.T(StringKeys.PlayerCollapseTooltip);
        TxtNoLyrics.Text = Lang.T(StringKeys.NowPlayingNoLyrics);
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    public void ReleaseHeavyAssets()
    {
        StopScrollAnimation();
        ImgFullCover.Source = null;
        CoverPlaceholderBg.Visibility = Visibility.Visible;
        _loadedTrackUri = null;
        _syncedLines.Clear();
        TxtPlainLyrics.Text = "";
        _activeLineIndex = -1;
    }

    public void UpdateState(PlaybackStateSnapshot pb, bool isVisible)
    {
        if (!isVisible) return;

        var track = pb.CurrentEntry?.Track;
        if (track == null)
        {
            ReleaseHeavyAssets();
            TxtTitle.Text = Lang.T(StringKeys.PlayerIdleTitle);
            TxtArtistAlbum.Text = "";
            TxtTechSummary.Text = "";
            TxtTechSummary.Visibility = Visibility.Collapsed;
            ShowNoLyrics();
            return;
        }

        TxtTitle.Text = track.DisplayTitle;
        string yearStr = track.Year > 0 ? $" ({track.Year})" : "";
        TxtArtistAlbum.Text = string.IsNullOrWhiteSpace(track.Album)
            ? track.DisplayArtist
            : $"{track.DisplayArtist} · {track.Album}{yearStr}";

        var tel = pb.Telemetry;
        string codec = !string.IsNullOrWhiteSpace(tel.Codec)
            ? tel.Codec.ToUpperInvariant()
            : (string.IsNullOrWhiteSpace(track.Codec) ? "" : track.Codec.ToUpperInvariant());
        int kbps = tel.BitrateKbps > 0 ? tel.BitrateKbps : track.BitrateKbps;
        int sr = tel.SampleRateHz > 0 ? tel.SampleRateHz : track.SampleRateHz;
        int bd = tel.BitDepth > 0 ? tel.BitDepth : track.BitDepth;
        int ch = tel.Channels > 0 ? tel.Channels : track.Channels;
        long bytes = tel.FileSizeBytes > 0 ? tel.FileSizeBytes : track.FileSizeBytes;

        var parts = new List<string>(6);
        if (!string.IsNullOrWhiteSpace(codec)) parts.Add(codec);
        if (kbps > 0) parts.Add($"{kbps} kbps");
        if (sr > 0) parts.Add($"{sr / 1000.0:0.#} kHz");
        if (bd > 0) parts.Add($"{bd}-bit");
        if (ch > 0) parts.Add($"{ch}ch");
        if (bytes > 0) parts.Add($"{bytes / (1024.0 * 1024.0):0.0} MB");

        TxtTechSummary.Text = string.Join("  ·  ", parts);
        TxtTechSummary.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!string.Equals(_loadedTrackUri, track.TrackUri, StringComparison.OrdinalIgnoreCase))
        {
            _loadedTrackUri = track.TrackUri;
            _ = LoadCoverAndLyricsAsync(track);
        }

        UpdateActiveLyricPosition(pb.PositionMs);
    }

    public void UpdateActiveLyricPosition(long positionMs)
        => UpdateActiveLyricPosition(positionMs, animateScroll: true);

    private void UpdateActiveLyricPosition(long positionMs, bool animateScroll)
    {
        _lastPositionMs = positionMs;
        if (_syncedLines.Count == 0) return;

        int nextIdx = -1;
        for (int i = 0; i < _syncedLines.Count; i++)
        {
            if (_syncedLines[i].TimestampMs <= positionMs + 120)
                nextIdx = i;
            else
                break;
        }

        if (nextIdx == _activeLineIndex) return;
        if (_activeLineIndex >= 0 && _activeLineIndex < _syncedLines.Count)
            _syncedLines[_activeLineIndex].IsActive = false;

        _activeLineIndex = nextIdx;
        if (_activeLineIndex >= 0 && _activeLineIndex < _syncedLines.Count)
        {
            _syncedLines[_activeLineIndex].IsActive = true;
            if (Environment.TickCount64 > _manualScrollPauseUntilTick)
            {
                ScrollActiveLineToMiddle(_activeLineIndex, animateScroll);
            }
        }
    }

    private double ComputeTargetScrollOffsetForLine(int lineIndex)
    {
        if (lineIndex < 0 || lineIndex >= _syncedLines.Count) return 0.0;
        if (SyncedLyricsItems.ItemContainerGenerator.ContainerFromIndex(lineIndex) is not FrameworkElement elem || elem.ActualHeight <= 0)
            return SyncedLyricsScroll.VerticalOffset;

        double elemTop = elem.TransformToAncestor(SyncedLyricsContent).Transform(new Point(0, 0)).Y;
        double elemCenterY = elemTop + elem.ActualHeight * 0.5;
        double anchorY = SyncedLyricsScroll.ViewportHeight * 0.42;
        return Math.Clamp(elemCenterY - anchorY, 0.0, SyncedLyricsScroll.ScrollableHeight);
    }

    private void ScrollActiveLineToMiddle(int lineIndex, bool animate)
    {
        if (lineIndex < 0 || lineIndex >= _syncedLines.Count) return;

        if (SyncedLyricsScroll.ViewportHeight <= 0 ||
            SyncedLyricsItems.ItemContainerGenerator.ContainerFromIndex(lineIndex) is not FrameworkElement elem ||
            elem.ActualHeight <= 0)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (_activeLineIndex == lineIndex && SyncedLyricsScroll.Visibility == Visibility.Visible)
                    ScrollActiveLineToMiddle(lineIndex, animate);
            });
            return;
        }

        double targetOffset = ComputeTargetScrollOffsetForLine(lineIndex);
        if (!animate || Math.Abs(targetOffset - SyncedLyricsScroll.VerticalOffset) < 1.0)
        {
            StopScrollAnimation();
            SetScrollOffsetProgrammatically(targetOffset);
            return;
        }

        _scrollFromY = SyncedLyricsScroll.VerticalOffset;
        _scrollToY = targetOffset;
        _scrollAnimStartTick = Environment.TickCount64;
        if (!_scrollAnimActive)
        {
            _scrollAnimActive = true;
            CompositionTarget.Rendering += OnScrollAnimationFrame;
        }
    }

    private void OnScrollAnimationFrame(object? sender, EventArgs e)
    {
        if (!_scrollAnimActive) return;

        double t = Math.Clamp((Environment.TickCount64 - _scrollAnimStartTick) / ScrollAnimDurationMs, 0.0, 1.0);
        double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
        double nextY = _scrollFromY + (_scrollToY - _scrollFromY) * ease;
        SetScrollOffsetProgrammatically(nextY);

        if (t >= 1.0)
            StopScrollAnimation();
    }

    private void SetScrollOffsetProgrammatically(double offset)
    {
        _isProgrammaticScroll = true;
        try
        {
            SyncedLyricsScroll.ScrollToVerticalOffset(offset);
        }
        finally
        {
            _isProgrammaticScroll = false;
        }
    }

    private void StopScrollAnimation()
    {
        if (!_scrollAnimActive) return;
        _scrollAnimActive = false;
        CompositionTarget.Rendering -= OnScrollAnimationFrame;
    }

    private async Task LoadCoverAndLyricsAsync(TrackRef track)
    {
        string targetUri = track.TrackUri;
        ImgFullCover.Source = null;
        CoverPlaceholderBg.Visibility = Visibility.Visible;

        var bmp = await Task.Run(() => ThumbnailLruCache.LoadFullResolutionFromTrack(targetUri));
        if (string.Equals(_loadedTrackUri, targetUri, StringComparison.OrdinalIgnoreCase))
        {
            ImgFullCover.Source = bmp;
            CoverPlaceholderBg.Visibility = bmp != null ? Visibility.Collapsed : Visibility.Visible;
        }

        if (FetchLyricsRequested != null)
        {
            try
            {
                var doc = await FetchLyricsRequested.Invoke();
                if (string.Equals(_loadedTrackUri, targetUri, StringComparison.OrdinalIgnoreCase))
                {
                    DisplayLyrics(doc);
                }
            }
            catch
            {
                ShowNoLyrics();
            }
        }
        else
        {
            ShowNoLyrics();
        }
    }

    private void DisplayLyrics(LyricsDocument doc)
    {
        StopScrollAnimation();
        _syncedLines.Clear();
        _activeLineIndex = -1;
        _manualScrollPauseUntilTick = 0;
        SetScrollOffsetProgrammatically(0);

        if (!doc.HasLyrics)
        {
            ShowNoLyrics();
            return;
        }

        NoLyricsPanel.Visibility = Visibility.Collapsed;

        if (doc.IsSynced && doc.Lines.Count > 0)
        {
            foreach (var line in doc.Lines)
            {
                _syncedLines.Add(new SyncedLyricLineVm { TimestampMs = line.TimestampMs, Text = line.Text });
            }
            SyncedLyricsScroll.Visibility = Visibility.Visible;
            PlainLyricsScroll.Visibility = Visibility.Collapsed;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateActiveLyricPosition(_lastPositionMs, animateScroll: false));
        }
        else
        {
            TxtPlainLyrics.Text = doc.PlainText;
            PlainLyricsScroll.Visibility = Visibility.Visible;
            SyncedLyricsScroll.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowNoLyrics()
    {
        StopScrollAnimation();
        SyncedLyricsScroll.Visibility = Visibility.Collapsed;
        PlainLyricsScroll.Visibility = Visibility.Collapsed;
        NoLyricsPanel.Visibility = Visibility.Visible;
    }

    private void SyncedLyricsScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double vpH = SyncedLyricsScroll.ViewportHeight;
        if (vpH <= 0) vpH = e.NewSize.Height;
        if (vpH <= 0) return;

        LyricsTopSpacer.Height = Math.Max(64.0, vpH * 0.22);
        LyricsBottomSpacer.Height = Math.Max(140.0, vpH * 0.56);
    }

    private void SyncedLyricsScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_isProgrammaticScroll && !_scrollAnimActive && Math.Abs(e.VerticalChange) > 0.5)
        {
            _manualScrollPauseUntilTick = Environment.TickCount64 + 4500;
        }
    }

    private void Lyrics_ManualScroll(object sender, MouseWheelEventArgs e)
    {
        StopScrollAnimation();
        _manualScrollPauseUntilTick = Environment.TickCount64 + 4500;
    }

    private void SyncedLine_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: long tsMs })
        {
            _manualScrollPauseUntilTick = 0;
            SeekToTimestampRequested?.Invoke(tsMs);
        }
    }
}
