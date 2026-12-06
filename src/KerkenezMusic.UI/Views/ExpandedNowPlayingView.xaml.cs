using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Views;

public sealed class SyncedLyricLineVm : INotifyPropertyChanged
{
    private static readonly Brush ActiveBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly Brush InactiveBrush = new SolidColorBrush(Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF));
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
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FontSize)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FontWeight)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Foreground)));
            }
        }
    }

    public double FontSize => _isActive ? 23.0 : 18.5;
    public FontWeight FontWeight => _isActive ? FontWeights.Bold : FontWeights.SemiBold;
    public Brush Foreground => _isActive ? ActiveBrush : InactiveBrush;

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class ExpandedNowPlayingView : UserControl
{
    private readonly ObservableCollection<SyncedLyricLineVm> _syncedLines = new();
    private string? _loadedTrackUri;
    private long _manualScrollPauseUntilTick;
    private int _activeLineIndex = -1;

    public event Action<long>? SeekToTimestampRequested;
    public event Func<Task<LyricsDocument>>? FetchLyricsRequested;
    public event Action? BackRequested;

    public ExpandedNowPlayingView()
    {
        InitializeComponent();
        var iconFont = IconFontHelper.GetIconFontFamily();
        IconPlaceholder.FontFamily = iconFont;
        IconCollapse.FontFamily = iconFont;
        SyncedLyricsList.ItemsSource = _syncedLines;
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
    {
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
                SyncedLyricsList.ScrollIntoView(_syncedLines[_activeLineIndex]);
            }
        }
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
        _syncedLines.Clear();
        _activeLineIndex = -1;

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
            SyncedLyricsList.Visibility = Visibility.Visible;
            PlainLyricsScroll.Visibility = Visibility.Collapsed;
        }
        else
        {
            TxtPlainLyrics.Text = doc.PlainText;
            PlainLyricsScroll.Visibility = Visibility.Visible;
            SyncedLyricsList.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowNoLyrics()
    {
        SyncedLyricsList.Visibility = Visibility.Collapsed;
        PlainLyricsScroll.Visibility = Visibility.Collapsed;
        NoLyricsPanel.Visibility = Visibility.Visible;
    }

    private void Lyrics_ManualScroll(object sender, MouseWheelEventArgs e)
    {
        _manualScrollPauseUntilTick = Environment.TickCount64 + 4500;
    }

    private void SyncedLine_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: long tsMs })
        {
            SeekToTimestampRequested?.Invoke(tsMs);
        }
    }
}
