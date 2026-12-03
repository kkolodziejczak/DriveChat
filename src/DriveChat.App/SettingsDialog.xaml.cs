using System.Windows;
using DriveChat.Core;

namespace DriveChat.App;

public partial class SettingsDialog : Window
{
    private sealed record ChatLine(ChatPlace Place, string Title)
    {
        public string RemoveLabel => $"Remove {Title}";
    }

    private Settings settings;

    private SettingsDialog(Settings current)
    {
        InitializeComponent();
        settings = current;
        PersonName.Text = settings.Name;
        Handle.Text = settings.Handle;
        ShowChats();
    }

    /// <summary>The saved settings, or null when cancelled.</summary>
    public static Settings? Ask(Window owner, Settings current)
    {
        var dialog = new SettingsDialog(current) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.settings : null;
    }

    private void ShowChats() => ChatLines.ItemsSource = settings.Chats.Select(c => new ChatLine(c, settings.TitleOf(c))).ToList();

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        settings = settings.WithoutChat(((ChatLine)((FrameworkElement)sender).DataContext).Place);
        ShowChats();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            settings = Settings.Create(PersonName.Text, Handle.Text, settings.Chats);
            settings.Save();
            DialogResult = true;
        }
        catch (Exception x) when (ChatException.IsShown(x)) { Problem.Text = x.Message; }
    }
}
