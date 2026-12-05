using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using DriveChat.Core;
using Microsoft.Win32;

namespace DriveChat.App;

public partial class SettingsDialog : Window
{
    private sealed record ChatLine(ChatPlace Place, string Title)
    {
        public string RemoveLabel => $"Remove {Title}";
    }

    public const string KeyFileFilter = "DriveChat key file|*.drivechat-key";

    private readonly List<ChatPlace> removed = [];
    private Settings settings;

    private SettingsDialog(Settings current)
    {
        InitializeComponent();
        settings = current;
        PersonName.Text = settings.Name; // also fills the hint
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

    private void Name_Changed(object sender, TextChangedEventArgs e) => NameHint.Text = PersonName.Text.Trim() == settings.Name
        ? "Your name belongs to the key on this PC." : "Chats where you are approved keep your old name.";

    private void SaveKeyFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var saved = Settings.Load() ?? settings;
            var picker = new SaveFileDialog { Title = "Save key file. Anyone who has it can write as you.", FileName = $"{saved.Handle}.drivechat-key", Filter = KeyFileFilter };
            if (picker.ShowDialog(this) != true) return;
            Problem.Text = "";
            saved.SaveKeyFile(picker.FileName);
        }
        catch (Exception x) when (ChatException.IsShown(x)) { Problem.Text = x.Message; }
    }

    private void CopySkill_Click(object sender, RoutedEventArgs e) => Copy((Button)sender, AgentTexts.Skill);
    private void CopyInstructions_Click(object sender, RoutedEventArgs e) => Copy((Button)sender, AgentTexts.Instructions);
    private void CopyMcpCommand_Click(object sender, RoutedEventArgs e) => Copy((Button)sender, AgentTexts.McpCommand);

    private async void Copy(Button button, string text)
    {
        try { Clipboard.SetDataObject(text, copy: true); }
        catch (ExternalException)
        {
            Problem.Text = "Another program is using the clipboard. Try again.";
            return;
        }
        Problem.Text = "";
        if (button.Tag is not null) return; // already says so
        (button.Tag, button.Content) = (button.Content, "Copied");
        await Task.Delay(2000);
        (button.Content, button.Tag) = (button.Tag, null);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // From disk, because another DriveChat window may have added chats while this was open.
            var chats = (Settings.Load() ?? settings).Chats.Except(removed).ToList();
            var changed = Settings.Create(PersonName.Text.Trim(), chats);
            if (changed.Name != settings.Name) changed.RequireFreeName(); // a name kept is not taken from anyone
            changed.Save();
            settings = changed;
            DialogResult = true;
        }
        catch (Exception x) when (ChatException.IsShown(x)) { Problem.Text = x.Message; }
    }
}
