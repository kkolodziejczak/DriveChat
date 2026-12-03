using System.IO;
using System.Windows;
using System.Windows.Controls;
using DriveChat.Core;
using Microsoft.Win32;

namespace DriveChat.App;

public partial class SetupDialog : Window
{
    private Settings? saved;

    private SetupDialog(Settings? current)
    {
        InitializeComponent();
        Folder.Text = current?.Folder ?? "";
        PersonName.Text = current?.Name ?? "";
        Handle.Text = current?.Handle ?? "";
        ShowHandleHelp();
    }

    /// <summary>The saved settings, or null when cancelled.</summary>
    public static Settings? Ask(Window? owner, Settings? current)
    {
        var dialog = new SetupDialog(current)
        {
            Owner = owner,
            ShowInTaskbar = owner is null,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        return dialog.ShowDialog() == true ? dialog.saved : null;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Pick the shared OneDrive folder", InitialDirectory = Folder.Text };
        if (picker.ShowDialog(this) == true) Folder.Text = picker.FolderName;
    }

    private void Handle_TextChanged(object sender, TextChangedEventArgs e) => ShowHandleHelp();

    private void ShowHandleHelp() =>
        HandleHelp.Text = Handle.Text.Length == 0 ? "Lowercase letters, numbers and dashes" : $"Others mention you as @{Handle.Text}";

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            saved = Settings.Create(Folder.Text.Trim(), PersonName.Text, Handle.Text.Trim());
            saved.Save();
            DialogResult = true;
        }
        catch (Exception x) when (x is ChatException or IOException or UnauthorizedAccessException)
        {
            Problem.Text = x.Message;
        }
    }
}
