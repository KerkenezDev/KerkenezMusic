using System.Security;
using KerkenezMusic.Core.Native;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace KerkenezMusic.Core.Services;

public static class NotificationService
{
    public const string AppUserModelId = "KerkenezDev.Music";
    private static bool _registered;
    private static readonly object LockObj = new();

    public static void EnsureRegistered()
    {
        if (_registered) return;
        lock (LockObj)
        {
            if (_registered) return;
            try
            {
                Win32Methods.SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
                _registered = true;
            }
            catch { }
        }
    }

    public static bool ShowTrackNotification(string title, string artist, Action? balloonFallback = null)
    {
        try
        {
            EnsureRegistered();
            string safeTitle = SecurityElement.Escape(string.IsNullOrWhiteSpace(title) ? "Kerkenez Music" : title);
            string safeArtist = SecurityElement.Escape(artist ?? "");

            string xml = $"""
                <toast duration="short">
                    <visual>
                        <binding template="ToastGeneric">
                            <text>{safeTitle}</text>
                            <text>{safeArtist}</text>
                        </binding>
                    </visual>
                    <audio silent="true" />
                </toast>
                """;

            var doc = new XmlDocument();
            doc.LoadXml(xml);
            var toast = new ToastNotification(doc);
            ToastNotificationManager.CreateToastNotifier(AppUserModelId).Show(toast);
            return true;
        }
        catch
        {
            try { balloonFallback?.Invoke(); } catch { }
            return false;
        }
    }
}
