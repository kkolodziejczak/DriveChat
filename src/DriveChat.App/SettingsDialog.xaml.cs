using System.Windows;
using DriveChat.Core;

namespace DriveChat.App;

public partial class SettingsDialog : Window
{
    private sealed record ChatLine(ChatPlace Place, string Title)
    {
        public string RemoveLabel => $"Remove {Title}";
    }

    private readonly List<ChatPlace> removed = [];
    private Settings settings;

    private SettingsDialog(Settings current)
    {
        InitializeComponent();
        settings = current;
        PersonName.Text = settings.Name;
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
        var place = ((ChatLine)((FrameworkElement)sender).DataContext).Place;
        removed.Add(place);
        settings = settings.WithoutChat(place);
        ShowChats();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // From disk, because the command line may have added chats while this was open.
            var chats = (Settings.Load() ?? settings).Chats.Except(removed).ToList();
            var changed = Settings.Create(PersonName.Text.Trim(), chats);
            changed.RequireFreeName();
            changed.Save();
            settings = changed;
            DialogResult = true;
        }
        catch (Exception x) when (ChatException.IsShown(x)) { Problem.Text = x.Message; }
    }
}
