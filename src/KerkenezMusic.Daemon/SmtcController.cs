using System.Runtime.InteropServices;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Services;
using Windows.Media;
using Windows.Storage.Streams;

namespace KerkenezMusic.Daemon;

public sealed class SmtcController : IDisposable
{
    private delegate int GetForWindowDelegate(IntPtr factory, IntPtr appWindow, ref Guid riid, out IntPtr smtc);

    [DllImport("api-ms-win-core-winrt-l1-1-0.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", ExactSpelling = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    private SystemMediaTransportControls? _smtc;
    private bool _enabled = true;
    private bool _disposed;

    public event Action? PlayRequested;
    public event Action? PauseRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action? StopRequested;

    public bool Initialize(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return false;
        try
        {
            string className = "Windows.Media.SystemMediaTransportControls";
            int hrStr = WindowsCreateString(className, className.Length, out IntPtr hstr);
            if (hrStr != 0 || hstr == IntPtr.Zero) return false;

            IntPtr factory = IntPtr.Zero;
            IntPtr smtcAbi = IntPtr.Zero;
            try
            {
                Guid interopIid = new("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a");
                int hrFactory = RoGetActivationFactory(hstr, ref interopIid, out factory);
                if (hrFactory != 0 || factory == IntPtr.Zero) return false;

                IntPtr vtable = Marshal.ReadIntPtr(factory);
                IntPtr fnPtr = Marshal.ReadIntPtr(vtable, 6 * IntPtr.Size);
                var getForWindow = Marshal.GetDelegateForFunctionPointer<GetForWindowDelegate>(fnPtr);

                Guid smtcIid = new("99fa3ff4-1742-42a6-902e-087d41f965ec");
                int hrSmtc = getForWindow(factory, hWnd, ref smtcIid, out smtcAbi);
                if (hrSmtc != 0 || smtcAbi == IntPtr.Zero) return false;

                _smtc = SystemMediaTransportControls.FromAbi(smtcAbi);
            }
            finally
            {
                if (smtcAbi != IntPtr.Zero) Marshal.Release(smtcAbi);
                if (factory != IntPtr.Zero) Marshal.Release(factory);
                WindowsDeleteString(hstr);
            }

            _smtc.IsEnabled = _enabled;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.IsStopEnabled = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            _smtc.ButtonPressed += OnButtonPressed;
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Debug("SmtcController", $"SMTC init skipped: {ex.Message}");
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (_smtc != null)
        {
            try { _smtc.IsEnabled = enabled; } catch { }
        }
    }

    public void UpdatePlaybackState(PlaybackStatus status, TrackRef? track, byte[]? coverBytes = null)
    {
        if (_smtc == null || _disposed || !_enabled) return;

        try
        {
            _smtc.PlaybackStatus = status switch
            {
                PlaybackStatus.Playing => MediaPlaybackStatus.Playing,
                PlaybackStatus.Paused => MediaPlaybackStatus.Paused,
                _ => MediaPlaybackStatus.Stopped
            };

            if (track != null)
            {
                var updater = _smtc.DisplayUpdater;
                updater.Type = MediaPlaybackType.Music;
                updater.MusicProperties.Title = track.DisplayTitle;
                updater.MusicProperties.Artist = track.DisplayArtist;
                updater.MusicProperties.AlbumTitle = track.Album ?? "";

                if (coverBytes is { Length: > 0 })
                {
                    try
                    {
                        var stream = new InMemoryRandomAccessStream();
                        using var writer = new DataWriter(stream.GetOutputStreamAt(0));
                        writer.WriteBytes(coverBytes);
                        writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                        writer.FlushAsync().AsTask().GetAwaiter().GetResult();
                        writer.DetachStream();
                        stream.Seek(0);
                        updater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
                    }
                    catch { }
                }
                else
                {
                    updater.Thumbnail = null;
                }

                updater.Update();
            }
        }
        catch { }
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        switch (args.Button)
        {
            case SystemMediaTransportControlsButton.Play:
                PlayRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Pause:
                PauseRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Next:
                NextRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Previous:
                PreviousRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Stop:
                StopRequested?.Invoke();
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_smtc != null)
        {
            try
            {
                _smtc.ButtonPressed -= OnButtonPressed;
                _smtc.IsEnabled = false;
            }
            catch { }
            _smtc = null;
        }
    }
}
