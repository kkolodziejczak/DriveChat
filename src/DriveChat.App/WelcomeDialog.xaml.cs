using System.Windows;
using DriveChat.Core;
using Microsoft.Win32;

namespace DriveChat.App;

public partial class WelcomeDialog : Window
{
    private Settings? saved;

    private WelcomeDialog() => InitializeComponent();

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

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = Settings.Create(PersonName.Text, Handle.Text, Settings.Load()?.Chats); // the command line may have added chats meanwhile
            using var key = Settings.OpenKey();
            saved = settings.WithChat(Folder.Text.Trim(), key, startNew: true).Settings;
            saved.Save();
            DialogResult = true;
        }
        catch (Exception x) when (ChatException.IsShown(x)) { Problem.Text = x.Message; }
    }
}
