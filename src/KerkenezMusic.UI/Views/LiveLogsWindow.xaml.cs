using System.Windows;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Services;
using KerkenezMusic.UI.Ipc;

namespace KerkenezMusic.UI.Views;

public partial class LiveLogsWindow : Window
{
    private readonly NamedPipeIpcClient _ipc;

    public LiveLogsWindow(NamedPipeIpcClient ipc)
    {
        _ipc = ipc;
        InitializeComponent();
        KerkenezMusic.UI.Theme.WindowChromeHelper.ApplyDarkTitleBar(this);
        Title = Lang.T(StringKeys.LiveLogsTitle);
        TxtHeader.Text = Lang.T(StringKeys.LiveLogsTitle);
        Loaded += async (_, _) => await LoadLogsAsync();
    }

    private async Task LoadLogsAsync()
    {
        try
        {
            var entries = await _ipc.SendAsync<List<LogEntry>>(IpcCommands.GetRecentLogs) ?? new();
            TxtLogs.Text = string.Join(Environment.NewLine, entries.Select(e => e.FormattedLine));
            TxtLogs.ScrollToEnd();
        }
        catch (Exception ex)
        {
            TxtLogs.Text = $"Failed loading logs: {ex.Message}";
        }
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await LoadLogsAsync();
}
