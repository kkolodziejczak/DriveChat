using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DriveChat.Core;

namespace DriveChat.App;

public partial class MainWindow : Window
{
    private sealed record Snapshot(IReadOnlyList<string> Channels, IReadOnlyList<Message> Messages, IReadOnlyList<Message> New, int Unreadable);

    private abstract record Mode
    {
        public sealed record Writing : Mode;
        public sealed record Replying(Message To) : Mode;
        public sealed record Editing(Message Original) : Mode;
    }

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly SemaphoreSlim chatGate = new(1); // one chat operation at a time, and none while the folder changes
    private Settings settings;
    private Chat? chat;
    private Snapshot shown = new([], [], [], 0);
    private Mode mode = new Mode.Writing();
    private string? channel;

    public MainWindow(Settings settings)
    {
        InitializeComponent();
        this.settings = settings;
        timer.Tick += async (_, _) => await Refresh();
        Loaded += async (_, _) => { await Refresh(); timer.Start(); Composer.Focus(); };
        Activated += async (_, _) => await Refresh();
        Closed += (_, _) => { timer.Stop(); chat?.Dispose(); };
        ShowChannel();
    }

    private async Task Refresh()
    {
        if (chatGate.CurrentCount == 0) return; // busy: the next tick refreshes
        var openChannel = IsActive ? channel : null;
        var snapshot = await Try(c =>
        {
            var all = c.Read();
            if (openChannel is not null) c.MarkRead(Via.Human, c.ReadNew(Via.Human).Where(m => m.Channel == openChannel).Select(m => m.Id).ToList());
            return new Snapshot(c.Channels(), all, c.ReadNew(Via.Human), c.Unreadable);
        }, ShowBanner);
        if (snapshot is null) return;
        Banner.Visibility = Visibility.Collapsed;
        Show(snapshot);
    }

    /// <summary>Runs off the window's thread. A known problem is reported and gives null.</summary>
    private async Task<T?> Try<T>(Func<Chat, T> action, Action<string> report) where T : class
    {
        await chatGate.WaitAsync();
        try
        {
            return await Task.Run(() => action(chat ??= new Chat(settings, IdentityKey.OfThisPc(Settings.KeyName))));
        }
        catch (Exception e) when (e is ChatException or IOException or UnauthorizedAccessException)
        {
            report(e.Message);
            return null;
        }
        finally { chatGate.Release(); }
    }

    private void ShowBanner(string problem)
    {
        BannerText.Text = problem;
        Banner.Visibility = Visibility.Visible;
        StatusDot.Fill = (Brush)FindResource("Danger");
        StatusText.Text = "Folder unavailable";
    }

    private void Show(Snapshot snapshot)
    {
        var messagesChanged = !snapshot.Messages.SequenceEqual(shown.Messages);
        shown = snapshot;
        StatusDot.Fill = (Brush)FindResource("Connected");
        StatusText.Text = snapshot.Unreadable == 0 ? "Folder connected" : $"Folder connected, {snapshot.Unreadable} not readable yet";

        var rows = snapshot.Channels.Select(c => new ChannelRow(c, snapshot.New.Count(m => m.Channel == c))).ToList();
        if (channel is null || !snapshot.Channels.Contains(channel)) SelectChannel(snapshot.Channels.FirstOrDefault());
        if (ChannelList.ItemsSource is not List<ChannelRow> old || !old.SequenceEqual(rows))
        {
            var hadFocus = ChannelList.IsKeyboardFocusWithin;
            ChannelList.ItemsSource = rows;
            ChannelList.SelectedItem = rows.FirstOrDefault(r => r.Name == channel);
            if (hadFocus) (ChannelList.ItemContainerGenerator.ContainerFromItem(ChannelList.SelectedItem) as ListBoxItem)?.Focus();
        }
        if (messagesChanged || MessageList.ItemsSource is null) ShowMessages(keepPosition: true);
    }

    private void Channel_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Replacing the rows clears the selection for a moment; only a real other channel counts.
        if (ChannelList.SelectedItem is ChannelRow row && row.Name != channel)
        {
            SelectChannel(row.Name);
            _ = Refresh();
        }
    }

    private void SelectChannel(string? name)
    {
        channel = name;
        SetMode(new Mode.Writing());
        Search.Clear();
        ShowChannel();
        ShowMessages(keepPosition: false);
    }

    private void ShowChannel()
    {
        Heading.Text = channel is null ? "" : $"# {channel}";
        ComposerHint.Text = channel is null ? "Create a channel first" : $"Message #{channel}";
        System.Windows.Automation.AutomationProperties.SetName(Composer, ComposerHint.Text);
        Composer.IsEnabled = Search.IsEnabled = channel is not null;
        ShowSendState();
    }

    private void ShowMessages(bool keepPosition)
    {
        var scroll = FindScrollViewer(MessageList);
        var atEnd = !keepPosition || scroll is null || scroll.VerticalOffset >= scroll.ScrollableHeight - 40;
        var offset = scroll?.VerticalOffset ?? 0;
        var selected = (MessageList.SelectedItem as MessageRow)?.Message.Id;
        var hadFocus = MessageList.IsKeyboardFocusWithin;

        var names = shown.Messages.ToDictionary(m => m.Id, m => m.SenderName);
        var rows = shown.Messages
            .Where(m => m.Channel == channel && m.Text.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase))
            .Select(m => new MessageRow(m, m.ReplyTo is { } id ? names.GetValueOrDefault(id) : null, m.Sender == settings.Handle, m.Mentions(settings.Handle)))
            .ToList();
        MessageList.ItemsSource = rows;
        Empty.Text = rows.Count > 0 ? "" : Search.Text.Length > 0 ? "No messages found" : channel is null ? "No channels yet" : "No messages yet";

        MessageList.SelectedItem = rows.FirstOrDefault(r => r.Message.Id == selected);
        MessageList.UpdateLayout();
        if (atEnd && rows.Count > 0) MessageList.ScrollIntoView(rows[^1]);
        else scroll?.ScrollToVerticalOffset(offset);
        if (hadFocus && MessageList.SelectedItem is not null) (MessageList.ItemContainerGenerator.ContainerFromItem(MessageList.SelectedItem) as ListBoxItem)?.Focus();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } found) return found;
        }
        return null;
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowMessages(keepPosition: false);
    }

    private void Copy_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        if (MessageList.SelectedItem is MessageRow row) Clipboard.SetText(row.Message.Text);
    }

    private void Composer_TextChanged(object sender, TextChangedEventArgs e) => ShowSendState();

    private void ShowSendState()
    {
        ComposerHint.Visibility = Composer.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SendButton.IsEnabled = channel is not null && !string.IsNullOrWhiteSpace(Composer.Text);
    }

    private async void Composer_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && mode is not Mode.Writing) SetMode(new Mode.Writing());
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        await Send();
    }

    private async void Send_Click(object sender, RoutedEventArgs e) => await Send();

    private async Task Send()
    {
        if (!SendButton.IsEnabled || channel is not { } target) return;
        var (text, sending) = (Composer.Text, mode);
        SendButton.IsEnabled = false;
        Composer.IsReadOnly = true;
        ShowSendProblem("");
        var sent = await Try(c => sending switch
        {
            Mode.Replying r => c.Reply(Via.Human, r.To.Id, text),
            Mode.Editing m => c.Edit(Via.Human, m.Original.Id, text),
            _ => c.Send(Via.Human, target, text),
        }, ShowSendProblem);
        Composer.IsReadOnly = false;
        if (sent is not null && Composer.Text == text)
        {
            Composer.Clear();
            SetMode(new Mode.Writing());
        }
        ShowSendState();
        await Refresh();
    }

    private void ShowSendProblem(string problem)
    {
        SendProblem.Text = problem;
        SendProblem.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Reply_Click(object sender, RoutedEventArgs e) => SetMode(new Mode.Replying(RowOf(sender).Message));

    private void Edit_Click(object sender, RoutedEventArgs e) => SetMode(new Mode.Editing(RowOf(sender).Message));

    private void CancelMode_Click(object sender, RoutedEventArgs e) => SetMode(new Mode.Writing());

    private void SetMode(Mode next)
    {
        if (mode is Mode.Editing && next is not Mode.Editing) Composer.Clear();
        mode = next;
        ComposerModeText.Text = next switch
        {
            Mode.Replying r => $"Replying to {r.To.SenderName}",
            Mode.Editing => "Editing your message",
            _ => "",
        };
        ComposerMode.Visibility = next is Mode.Writing ? Visibility.Collapsed : Visibility.Visible;
        SendButton.Content = next is Mode.Editing ? "Save" : "Send";
        ShowSendProblem("");
        if (next is Mode.Editing m) Composer.Text = m.Original.Text;
        if (next is Mode.Writing) return;
        Composer.Focus();
        Composer.CaretIndex = Composer.Text.Length;
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var message = RowOf(sender).Message;
        if (!DeleteDialog.Confirm(this)) return;
        await Try(c => { c.Delete(Via.Human, message.Id); return message; }, ShowSendProblem);
        await Refresh();
    }

    private static MessageRow RowOf(object button) => (MessageRow)((FrameworkElement)button).DataContext;

    private async void NewChannel_Click(object sender, RoutedEventArgs e)
    {
        if (NewChannelDialog.Ask(this) is not { } name) return;
        if (await Try(c => { c.CreateChannel(name); return name; }, ShowBanner) is null) return;
        SelectChannel(name);
        await Refresh();
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (SetupDialog.Ask(this, settings) is not { } changed) return;
        await chatGate.WaitAsync();
        chat?.Dispose();
        chat = null;
        settings = changed;
        chatGate.Release();
        shown = new Snapshot([], [], [], 0);
        SelectChannel(null);
        await Refresh();
    }
}
