using System.Windows;

namespace KerkenezMusic.UI.Dialogs;

public partial class TextInputDialog : Window
{
    public string ResponseText => TxtValue.Text.Trim();

    public TextInputDialog(string title, string prompt, string initialValue = "")
    {
        InitializeComponent();
        KerkenezMusic.UI.Theme.WindowChromeHelper.ApplyDarkTitleBar(this);
        Title = title;
        LblPrompt.Text = prompt;
        TxtValue.Text = initialValue;
        Loaded += (_, _) =>
        {
            TxtValue.Focus();
            TxtValue.SelectAll();
        };
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtValue.Text)) return;
        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
