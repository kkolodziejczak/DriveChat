using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DriveChat.Core;
using Microsoft.Win32;

namespace DriveChat.App;

public partial class MainWindow : Window
{
    /// <summary>What the window knows about one chat. A problem keeps what was read before.</summary>
    private sealed record ChatView(
        ChatPlace Place, string Title, string? Problem, string? MyHandle, bool IsNameTaken, IReadOnlyList<string> Channels,
        IReadOnlyList<Message> Messages, IReadOnlyList<Message> New, IReadOnlyList<Person> Waiting, int Unreadable, IReadOnlyList<Person> People,
        IReadOnlyDictionary<Guid, Seen> Seen, IReadOnlyDictionary<Guid, int> MissingBefore)
    {
        public bool IsReady => MyHandle is not null;
    }

    /// <summary>An open channel, or a chat that has none to show.</summary>
    private sealed record Place(ChatPlace Chat, string? Channel);

    private sealed record Joining(ChatPlace Chat, Person Person);

    private abstract record Mode
    {
        public sealed record Writing : Mode;
        public sealed record Replying(Message To) : Mode;
        public sealed record Editing(Message Original) : Mode;
    }

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly SemaphoreSlim chatGate = new(1); // one chat operation at a time, and none while the folder changes
    private readonly Dictionary<Place, string> drafts = [];
    private readonly HashSet<Guid> openMessages = [];
    private Settings settings;
    private ChatList? chats;
    private IReadOnlyList<ChatView> shown = [];
    private Mode mode = new Mode.Writing();
    private Place? open;
    private Guid? oldestLoaded; // of the open channel; null shows its latest messages
    private bool arranging; // the program is scrolling the list, so that is not the user scrolling up
    private string beforeEditing = "";
    private MentionTyping.Query? mentionQuery;
    private int? dismissedMentionAt;
    private Joining? joining;

    public MainWindow(Settings settings)
    {
        InitializeComponent();
        this.settings = settings;
        timer.Tick += async (_, _) =>
        {
            foreach (var row in MessageList.ItemsSource as IEnumerable<MessageRow> ?? []) row.NoticeTime(); // Edit goes after its minutes
            await Refresh();
        };
        Loaded += async (_, _) => { await Refresh(); timer.Start(); Composer.Focus(); };
        Activated += async (_, _) => await Refresh();
        Closed += (_, _) => timer.Stop(); // the chats stay open for work that is still running; Windows closes them
        ShowOpen();
    }

    private ChatView? OpenChat => shown.FirstOrDefault(v => v.Place == open?.Chat);

    private async Task Refresh()
    {
        if (chatGate.CurrentCount == 0) return; // busy: the next tick refreshes
        var (seen, before, used) = (IsActive ? open : null, shown, settings);
        var views = await Try<IReadOnlyList<ChatView>>(all => all.All
            .Select(c => View(c, seen?.Chat == c.Place ? seen.Channel : null, before.FirstOrDefault(v => v.Place == c.Place))).ToList(), ShowBanner);
        if (views is not null && ReferenceEquals(used, settings)) Show(views); // else the chats changed meanwhile
    }

    private static ChatView View(Chat chat, string? seenChannel, ChatView? before)
    {
        try
        {
            using var scan = chat.OneScan(); // one listing of the folder for everything below
            chat.AskToJoin();
            if (chat.Me() is not { } me) return new ChatView(chat.Place, chat.Title, null, null, chat.IsMyNameTaken(), [], [], [], [], chat.Unreadable, [], Nothing<Seen>(), Nothing<int>());
            if (seenChannel is not null && chat.HasChannel(seenChannel))
            {
                chat.MarkRead(Via.Human, chat.ReadNew(Via.Human, seenChannel).Select(m => m.Id).ToList());
                chat.MarkSeen(seenChannel);
            }
            var channels = chat.Channels();
            return new ChatView(chat.Place, chat.Title, null, me.Handle, false, channels, chat.Read(), chat.ReadNew(Via.Human), chat.Waiting(), chat.Unreadable,
                chat.People(), Merged(channels.Select(chat.SeenOf)), Merged(channels.Select(chat.MissingBefore)));
        }
        catch (Exception e) when (ChatException.IsShown(e))
        {
            return (before ?? new ChatView(chat.Place, chat.Title, null, null, false, [], [], [], [], 0, [], Nothing<Seen>(), Nothing<int>())) with { Problem = e.Message };
        }
    }

    /// <summary>Runs off the window's thread. A known problem is reported and gives null.</summary>
    private async Task<T?> Try<T>(Func<ChatList, T> action, Action<string> report) where T : class
    {
        await chatGate.WaitAsync();
        try
        {
            return await Task.Run(() => action(chats ??= new ChatList(settings)));
        }
        catch (Exception e) when (ChatException.IsShown(e))
        {
            report(e.Message);
            return null;
        }
        finally { chatGate.Release(); }
    }

    private void ShowBanner(string problem)
    {
        BannerText.Text = problem;
        Banner.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Show(IReadOnlyList<ChatView> views)
    {
        var (before, wasOpen) = (OpenChat, open);
        shown = views;
        ShowSidebar();
        var chat = OpenChat ?? views.FirstOrDefault();
        var next = chat is null ? null : new Place(chat.Place, chat.Channels.Contains(open?.Channel) ? open!.Channel : chat.Channels.FirstOrDefault());
        if (next != open) Open(next);
        else
        {
            ShowOpen();
            if (before is null || chat is null || !SameRows(before, chat)) ShowMessages(keepPosition: true);
        }
    }

    /// <summary>Nothing the message rows show changed: no message, eye or gap.</summary>
    private static bool SameRows(ChatView before, ChatView now) =>
        before.Messages.SequenceEqual(now.Messages) && SameEntries(before.Seen, now.Seen) && SameEntries(before.MissingBefore, now.MissingBefore);

    private static bool SameEntries<T>(IReadOnlyDictionary<Guid, T> a, IReadOnlyDictionary<Guid, T> b) =>
        a.Count == b.Count && a.All(entry => b.TryGetValue(entry.Key, out var other) && Equals(entry.Value, other));

    private void ShowSidebar()
    {
        var rows = shown.SelectMany(v => new SidebarRow[] { new ChatRow(v.Place, v.Title, v.IsReady) }
            .Concat(v.Channels.Select(c => new ChannelRow(v.Place, c, v.New.Count(m => m.Channel == c))))
            .Concat(v.IsReady ? [new NewChannelRow(v.Place, v.Title)] : [])).ToList();
        if (Sidebar.ItemsSource is List<SidebarRow> old && old.SequenceEqual(rows)) return;
        var hadFocus = Sidebar.IsKeyboardFocusWithin;
        Sidebar.ItemsSource = rows;
        SelectOpenRow();
        Sidebar.UpdateLayout();
        if (hadFocus && Sidebar.SelectedItem is not null) (Sidebar.ItemContainerGenerator.ContainerFromItem(Sidebar.SelectedItem) as ListBoxItem)?.Focus();
    }

    private void SelectOpenRow() =>
        Sidebar.SelectedItem = open is null ? null : (Sidebar.ItemsSource as List<SidebarRow>)?.FirstOrDefault(r => PlaceOf(r) == open);

    private static Place? PlaceOf(object? row) => row switch
    {
        ChannelRow c => new Place(c.Place, c.Name),
        ChatRow { CanOpen: true } c => new Place(c.Place, null),
        _ => null,
    };

    private void Sidebar_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Replacing the rows clears the selection for a moment; only a real other place counts.
        if (PlaceOf(Sidebar.SelectedItem) is not { } chosen || chosen == open) return;
        Open(chosen);
        _ = Refresh();
    }

    private void Open(Place? place)
    {
        SetMode(new Mode.Writing());
        if (open is not null) drafts[open] = Composer.Text;
        open = place;
        oldestLoaded = null;
        Composer.Text = place is null ? "" : drafts.GetValueOrDefault(place, "");
        Search.Clear();
        SelectOpenRow();
        ShowOpen();
        ShowMessages(keepPosition: false);
    }

    private void ShowOpen()
    {
        var waiting = OpenChat is { IsReady: false, Problem: null };
        WaitingView.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        ChatContent.Visibility = OpenChat is { IsReady: true } ? Visibility.Visible : Visibility.Collapsed;
        if (waiting) WaitingText.Text = OpenChat!.IsNameTaken
            ? $"{settings.Name} is already used in {OpenChat.Title}. Choose another name in Settings."
            : $"Someone in {OpenChat.Title} needs to approve you.";

        var channel = open?.Channel;
        Heading.Text = channel is null ? "" : $"# {channel}";
        ComposerHint.Text = channel is null ? "Create a channel first" : $"Message #{channel}";
        System.Windows.Automation.AutomationProperties.SetName(Composer, ComposerHint.Text);
        Composer.IsEnabled = Search.IsEnabled = channel is not null;
        ShowSendState();
        ShowBanner(OpenChat?.Problem ?? "");
        ShowStatus();
        ShowJoining();
    }

    private void ShowStatus()
    {
        var (color, text) = OpenChat switch
        {
            null => ("Muted", "No chat yet"),
            { Problem: not null } => ("Danger", "Folder unavailable"),
            { Unreadable: > 0 } v => ("Connected", $"Folder connected, {v.Unreadable} not readable yet"),
            _ => ("Connected", "Folder connected"),
        };
        StatusDot.Fill = (Brush)FindResource(color);
        StatusText.Text = text;
    }

    /// <summary>One request at a time, those of the open chat first.</summary>
    private void ShowJoining()
    {
        var next = shown.OrderByDescending(v => v.Place == open?.Chat).SelectMany(v => v.Waiting.Select(p => new Joining(v.Place, p))).FirstOrDefault();
        if (next != joining) ShowJoinProblem("");
        joining = next;
        JoinBar.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        if (next is null) return;
        var chat = next.Chat == open?.Chat ? "" : $" {shown.First(v => v.Place == next.Chat).Title}";
        JoinText.Text = $"{next.Person.Name} wants to join{chat}.";
    }

    private void ShowJoinProblem(string problem)
    {
        JoinProblem.Text = problem;
        JoinProblem.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Approve_Click(object sender, RoutedEventArgs e) => await AnswerJoining((chat, request) => chat.Approve(request));

    private async void Ignore_Click(object sender, RoutedEventArgs e) => await AnswerJoining((chat, request) => chat.Ignore(request));

    private async Task AnswerJoining(Action<Chat, Guid> answer)
    {
        if (joining is not { } asked) return; // exactly the request that was on screen
        JoinBar.IsEnabled = false;
        await Try(all => { answer(all.At(asked.Chat), asked.Person.RequestId); return asked; }, ShowJoinProblem);
        JoinBar.IsEnabled = true;
        await Refresh();
    }

    private void ShowMessages(bool keepPosition)
    {
        var scroll = FindScrollViewer(MessageList);
        var atEnd = !keepPosition || scroll is null || scroll.VerticalOffset >= scroll.ScrollableHeight - 40;
        var offset = scroll?.VerticalOffset ?? 0;
        var selected = (MessageList.SelectedItem as MessageRow)?.Message.Id;
        var hadFocus = MessageList.IsKeyboardFocusWithin;

        var messages = OpenChat?.Messages ?? [];
        var me = OpenChat?.MyHandle ?? "";
        var byId = messages.ToDictionary(m => m.Id);
        var searching = Search.Text.Length > 0;
        var page = searching // a search looks through the whole channel
            ? new ChannelPage(ChannelMessages().Where(m => m.Text.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase)).ToList(), false)
            : ChannelPage.Of(ChannelMessages(), oldestLoaded);
        var rows = page.Shown
            .Select(m => new MessageRow(m, m.ReplyTo is { } id ? byId.GetValueOrDefault(id) : null, m.Sender == me, m.Mentions(me))
            {
                Seen = OpenChat!.Seen.GetValueOrDefault(m.Id),
                MissingBefore = OpenChat.MissingBefore.GetValueOrDefault(m.Id),
                IsOpen = searching || openMessages.Contains(m.Id), // a found text must be visible
            })
            .ToList();
        ProgramScrolls();
        MessageList.ItemsSource = rows;
        Empty.Text = rows.Count > 0 ? "" : searching ? "No messages found" : open?.Channel is null ? "No channels yet" : "No messages yet";
        ShowTop(page.HasOlder, visible: rows.Count > 0 && !searching);

        MessageList.SelectedItem = rows.FirstOrDefault(r => r.Message.Id == selected);
        MessageList.UpdateLayout();
        if (atEnd && rows.Count > 0) MessageList.ScrollIntoView(rows[^1]);
        else scroll?.ScrollToVerticalOffset(offset);
        if (hadFocus && MessageList.SelectedItem is not null) (MessageList.ItemContainerGenerator.ContainerFromItem(MessageList.SelectedItem) as ListBoxItem)?.Focus();
    }

    /// <summary>Until the window is idle again, the list scrolls because of the program, not the user, so that loads nothing.</summary>
    private void ProgramScrolls()
    {
        arranging = true;
        Dispatcher.InvokeAsync(() => arranging = false, DispatcherPriority.ContextIdle);
    }

    private IReadOnlyList<Message> ChannelMessages() => (OpenChat?.Messages ?? []).Where(m => m.Channel == open?.Channel).ToList();

    private void ShowTop(bool hasOlder, bool visible)
    {
        OlderButton.Visibility = visible && hasOlder ? Visibility.Visible : Visibility.Collapsed;
        OlderText.Text = $"Start of #{open?.Channel}";
        OlderText.Visibility = visible && !hasOlder ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Older_Click(object sender, RoutedEventArgs e) => ShowOlder(open);

    /// <summary>Scrolling up to the top loads the next older messages, as the button does.</summary>
    private void Messages_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (arranging || e.VerticalChange >= 0 || e.VerticalOffset > 0 || OlderButton.Visibility != Visibility.Visible) return;
        OlderButton.Visibility = Visibility.Collapsed;
        OlderText.Text = "Loading older messages…";
        OlderText.Visibility = Visibility.Visible;
        var asked = open;
        Dispatcher.InvokeAsync(() => ShowOlder(asked), DispatcherPriority.Background); // after the text is on screen
    }

    /// <summary>Adds the next <see cref="ChannelPage.Size"/> older messages above, and keeps the first message the user saw where it was.</summary>
    /// <param name="asked">The channel they were asked for; another one may be open by now.</param>
    private void ShowOlder(Place? asked)
    {
        if (asked != open) return;
        var scroll = FindScrollViewer(MessageList);
        var anchor = scroll is null ? null : Rows.FirstOrDefault(r => ItemOf(r) is { } item && TopOf(item, scroll) + item.ActualHeight > 0);
        var wasAt = anchor is not null && ItemOf(anchor) is { } before ? TopOf(before, scroll!) : (double?)null;
        oldestLoaded = ChannelPage.Older(ChannelMessages(), oldestLoaded);
        ShowMessages(keepPosition: true);
        if (wasAt is null || RowWith(anchor!.Message.Id) is not { } row) return;
        MessageList.ScrollIntoView(row);
        MessageList.UpdateLayout();
        if (ItemOf(row) is { } item) scroll!.ScrollToVerticalOffset(scroll.VerticalOffset + TopOf(item, scroll) - wasAt.Value);
    }

    private List<MessageRow> Rows => MessageList.ItemsSource as List<MessageRow> ?? [];

    private MessageRow? RowWith(Guid message) => Rows.FirstOrDefault(r => r.Message.Id == message);

    /// <summary>Null while the row is not laid out.</summary>
    private ListBoxItem? ItemOf(MessageRow row) => MessageList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;

    private static double TopOf(ListBoxItem item, ScrollViewer scroll) => item.TranslatePoint(new Point(), scroll).Y;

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
        if (MessageList.SelectedItem is not MessageRow row) return;
        try { Clipboard.SetText(row.Message.Text); }
        catch (System.Runtime.InteropServices.COMException) { ShowSendProblem("The clipboard is in use. Try again."); }
    }

    private void Composer_TextChanged(object sender, TextChangedEventArgs e)
    {
        ShowSendState();
        ShowSuggestions();
    }

    private void Composer_SelectionChanged(object sender, RoutedEventArgs e) => ShowSuggestions();

    /// <summary>People to mention while an @name is typed before the cursor. Esc hides them until another @ is typed.</summary>
    private void ShowSuggestions()
    {
        var me = OpenChat?.MyHandle;
        var query = me is null ? null : MentionTyping.At(Composer.Text, Composer.CaretIndex);
        if (query?.Start != dismissedMentionAt) dismissedMentionAt = null;
        IReadOnlyList<Person> people = query is null || dismissedMentionAt is not null ? [] : MentionTyping.Matching(query, OpenChat!.People, me!);
        mentionQuery = people.Count > 0 ? query : null;
        Suggestions.ItemsSource = people;
        Suggestions.SelectedIndex = people.Count > 0 ? 0 : -1;
        if (mentionQuery is not null && Composer.GetRectFromCharacterIndex(mentionQuery.Start) is { IsEmpty: false } at) SuggestionPopup.HorizontalOffset = at.X;
        SuggestionPopup.IsOpen = mentionQuery is not null && Composer.IsKeyboardFocused;
    }

    /// <returns>True when the key went to the suggestions.</returns>
    private bool ChooseSuggestion(Key key)
    {
        if (mentionQuery is not { } query) return false;
        var count = Suggestions.Items.Count;
        switch (key)
        {
            case Key.Down or Key.Up:
                Suggestions.SelectedIndex = (Suggestions.SelectedIndex + (key == Key.Down ? 1 : count - 1)) % count;
                Suggestions.ScrollIntoView(Suggestions.SelectedItem);
                return true;
            case Key.Enter or Key.Tab:
                Mention((Person)Suggestions.SelectedItem);
                return true;
            case Key.Escape:
                dismissedMentionAt = query.Start;
                ShowSuggestions();
                return true;
            default:
                return false;
        }
    }

    private void Suggestion_Click(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Person person) Mention(person);
    }

    private void Mention(Person person)
    {
        var (text, caret) = MentionTyping.Insert(Composer.Text, mentionQuery!, Composer.CaretIndex, person.Handle);
        Composer.Text = text;
        Composer.CaretIndex = caret;
        ShowSuggestions();
    }

    private void HideSuggestions(object sender, EventArgs e) => SuggestionPopup.IsOpen = false;

    private void ShowSendState()
    {
        ComposerHint.Visibility = Composer.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SendButton.IsEnabled = open?.Channel is not null && !string.IsNullOrWhiteSpace(Composer.Text);
    }

    private async void Composer_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && ChooseSuggestion(e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && mode is not Mode.Writing) SetMode(new Mode.Writing());
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        await Send();
    }

    private async void Send_Click(object sender, RoutedEventArgs e) => await Send();

    private async Task Send()
    {
        if (!SendButton.IsEnabled || open is not { Channel: { } target } place) return;
        var (text, sending) = (Composer.Text, mode);
        SendButton.IsEnabled = false;
        Composer.IsReadOnly = true;
        ShowSendProblem("");
        var sent = await Try(all =>
        {
            var chat = all.At(place.Chat);
            return sending switch
            {
                Mode.Replying r => chat.Reply(Via.Human, r.To.Id, text),
                Mode.Editing m => chat.Edit(Via.Human, m.Original.Id, text),
                _ => chat.Send(Via.Human, target, text),
            };
        }, ShowSendProblem);
        Composer.IsReadOnly = false;
        if (sent is not null && open != place)
        {
            if (sending is not Mode.Editing) drafts.Remove(place);
        }
        else if (sent is not null)
        {
            // Meanwhile the person may have started an edit, which keeps the sent text to bring it back later.
            if (sending is not Mode.Editing && mode is Mode.Editing) beforeEditing = "";
            else if (sending is not Mode.Editing) Composer.Clear();
            if (ReferenceEquals(mode, sending)) SetMode(new Mode.Writing()); // leaving an edit brings the draft back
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
        if (mode is Mode.Editing && next is not Mode.Editing) Composer.Text = beforeEditing;
        if (mode is not Mode.Editing && next is Mode.Editing) beforeEditing = Composer.Text;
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

    private static IReadOnlyDictionary<Guid, T> Nothing<T>() => new Dictionary<Guid, T>();

    private static IReadOnlyDictionary<Guid, T> Merged<T>(IEnumerable<IReadOnlyDictionary<Guid, T>> parts) =>
        parts.SelectMany(p => p).ToDictionary(p => p.Key, p => p.Value);

    /// <summary>Shows the message a reply answers, lit up for a moment.</summary>
    private async void Quote_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender).Message.ReplyTo is not { } id) return;
        if (RowWith(id) is null && ChannelMessages().Any(m => m.Id == id))
        {
            Search.Clear(); // the search may hide it
            if (RowWith(id) is null)
            {
                oldestLoaded = id; // older than the page: load back to it
                ShowMessages(keepPosition: true);
            }
        }
        if (RowWith(id) is not { } original) return;
        ProgramScrolls(); // reaching the top this way loads nothing more
        MessageList.ScrollIntoView(original);
        original.IsFlashing = true;
        await Task.Delay(1500);
        original.IsFlashing = false;
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        row.IsOpen = !row.IsOpen;
        if (row.IsOpen) openMessages.Add(row.Message.Id);
        else openMessages.Remove(row.Message.Id);
        MessageList.UpdateLayout();
        if (!row.IsOpen) MessageList.ScrollIntoView(row); // its start may have been scrolled far away
    }


    private static MessageRow RowOf(object button) => (MessageRow)((FrameworkElement)button).DataContext;

    private async void NewChannel_Click(object sender, RoutedEventArgs e)
    {
        var place = ((NewChannelRow)((FrameworkElement)sender).DataContext).Place;
        if (NewChannelDialog.Ask(this) is not { } name) return;
        if (await Try(all => { all.At(place).CreateChannel(name); return name; }, ShowBanner) is null) return;
        Open(new Place(place, name));
        await Refresh();
    }

    private async void AddChat_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Choose a chat folder, or an empty folder for a new chat" };
        if (picker.ShowDialog(this) != true) return;
        await ShowingProblems("Add chat", async () =>
        {
            var (changed, added) = await Task.Run(() =>
            {
                using var key = Settings.OpenKey();
                return LatestSettings().WithChat(picker.FolderName, key, startNew: true);
            });
            changed.Save();
            await Use(changed, new Place(added, null));
        });
    }

    private async void Settings_Click(object sender, RoutedEventArgs e) => await ShowingProblems("Settings", async () =>
    {
        if (SettingsDialog.Ask(this, LatestSettings()) is { } changed) await Use(changed, open);
    });

    /// <summary>From disk, because another DriveChat window may have added chats.</summary>
    private Settings LatestSettings() => Settings.Load() ?? settings;

    private async Task ShowingProblems(string title, Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) when (ChatException.IsShown(e)) { MessageBox.Show(this, e.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async Task Use(Settings changed, Place? next)
    {
        await chatGate.WaitAsync();
        chats?.Dispose();
        chats = null;
        settings = changed;
        chatGate.Release();
        shown = [];
        Open(next);
        await Refresh();
    }
}
