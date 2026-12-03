using System.Windows;
using DriveChat.Core;

namespace DriveChat.App;

public partial class NewChannelDialog : Window
{
    private NewChannelDialog() => InitializeComponent();

    /// <summary>A valid channel name, or null when cancelled.</summary>
    public static string? Ask(Window owner)
    {
        var dialog = new NewChannelDialog { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.ChannelName.Text.Trim() : null;
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Names.Require(ChannelName.Text.Trim(), "channel name");
            DialogResult = true;
        }
        catch (ChatException x) { Problem.Text = x.Message; }
    }
}
