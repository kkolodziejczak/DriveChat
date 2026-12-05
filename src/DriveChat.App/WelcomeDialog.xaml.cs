using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using DriveChat.Core;
using Microsoft.Win32;

namespace DriveChat.App;

public partial class WelcomeDialog : Window
{
    private Settings? saved;
    private int changes;

    private WelcomeDialog()
    {
        InitializeComponent();
        // XAML would pick the smallest size in the icon file and blur it.
        var icon = new Uri(BaseUriHelper.GetBaseUri(this), "DriveChat.ico");
        AppIcon.Source = BitmapDecoder.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth);
    }

    /// <summary>The saved settings, or null when closed.</summary>
    public static Settings? Ask()
    {
        var dialog = new WelcomeDialog();
        return dialog.ShowDialog() == true ? dialog.saved : null;
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Choose a chat folder, or an empty folder for a new chat" };
        if (picker.ShowDialog(this) == true) Folder.Text = picker.FolderName;
    }

    /// <summary>Checks in the background, because a folder can be slow to open. Only the latest check counts.</summary>
    private async void Changed(object sender, TextChangedEventArgs e)
    {
        var change = ++changes;
        var (name, folder) = (PersonName.Text.Trim(), Folder.Text.Trim());
        ContinueButton.IsEnabled = false;
        Problem.Text = "";
        Show(PersonName, NameLine, name.Length == 0 ? null : Names.ProblemWithPersonName(name), MentionedAs(name));
        Show(Folder, FolderLine, null, "");
        if (folder.Length == 0) return;

        await Task.Delay(300);
        if (change != changes) return;
        var check = await Task.Run(() => Settings.Check(name, folder));
        if (change != changes) return;
        Show(PersonName, NameLine, name.Length == 0 ? null : check.NameProblem, MentionedAs(name));
        Show(Folder, FolderLine, check.FolderProblem, check.Outcome ?? "");
        ContinueButton.IsEnabled = check.CanContinue;

        void Show(TextBox box, TextBlock line, string? problem, string otherwise)
        {
            line.Text = problem ?? (box.Text.Trim().Length == 0 ? "" : otherwise);
            line.SetResourceReference(TextBlock.ForegroundProperty, problem is null ? "Muted" : "Danger");
            box.SetResourceReference(Control.BorderBrushProperty, problem is null ? "InputLine" : "Danger");
        }

        static string MentionedAs(string name) => $"Others mention you as @{Names.HandleOf(name)}. You cannot change it later.";
    }

    private void UseKeyFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = SettingsDialog.KeyFileFilter };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            saved = Settings.UseKeyFile(picker.FileName);
            DialogResult = true;
        }
        catch (Exception x) when (ChatException.IsShown(x)) { Problem.Text = x.Message; }
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = Settings.Create(PersonName.Text.Trim(), Settings.Load()?.Chats); // another DriveChat window may have added chats meanwhile
            using var key = Settings.OpenKey();
            var withChat = settings.WithChat(Folder.Text.Trim(), key, startNew: true).Settings;
            withChat.RequireFreeName(); // also in those chats
            withChat.Save();
            saved = withChat;
            DialogResult = true;
        }
        catch (Exception x) when (ChatException.IsShown(x)) { Problem.Text = x.Message; }
    }
}
