using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DriveChat.App;
using DriveChat.Core;

namespace DriveChat.Tests;

public sealed partial class ChatTests
{
    private static readonly Lazy<Dispatcher> Ui = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            new DriveChat.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown }.InitializeComponent();
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.Result;
    });

    private static Task OnUi(Func<Task> action) => Ui.Value.InvokeAsync(action).Task.Unwrap();
    private static Task OnUi(Action action) => Ui.Value.InvokeAsync(action).Task;

    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private static object? Call(object target, string method, params object?[] args)
    {
        try { return target.GetType().GetMethod(method, Private)!.Invoke(target, args); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException { TargetSite.Name: "set_DialogResult" }) { return null; } // not opened as a dialog here
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Private)!.GetValue(target)!;
    private static void SetField(object target, string name, object? value) => target.GetType().GetField(name, Private)!.SetValue(target, value);

    [Fact]
    public Task Link_that_ends_with_its_own_bracket_is_complete() => OnUi(() =>
    {
        const string url = "https://en.wikipedia.org/wiki/Chat_(software)";
        Assert.Equal(url.Replace("(software)", "software"), LinkIn($"({url.Replace("(software)", "software")})")); // control
        Assert.Equal(url, LinkIn($"see {url} please"));

        static string LinkIn(string text)
        {
            var block = new TextBlock();
            LinkedText.SetText(block, text);
            return block.Inlines.OfType<Hyperlink>().Single().NavigateUri.OriginalString;
        }
    });

    [Fact]
    public Task Selecting_another_message_deselects_one_that_was_opened() => OnUi(() =>
    {
        Assert.False(StaysSelected(open: false)); // control
        Assert.False(StaysSelected(open: true));

        static bool StaysSelected(bool open)
        {
            var rows = Enumerable.Range(0, 3).Select(i => new MessageRow(new Message(Guid.NewGuid(), "c", "c1", "general", "anna", "Anna", Via.Human, DateTimeOffset.UnixEpoch, $"{i}", null, null), null, false, false)).ToList();
            var list = new ListBox { ItemsSource = rows, DisplayMemberPath = "OpenLabel" };
            var window = new Window { Content = list, Left = -10000, Top = -10000, Width = 300, Height = 300, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            try
            {
                list.UpdateLayout();
                list.SelectedItem = rows[0];
                if (open) rows[0].IsOpen = true;
                list.SelectedItem = rows[1];
                list.UpdateLayout();
                Assert.True(((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1)).IsSelected);
                return ((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0)).IsSelected;
            }
            finally { window.Close(); }
        }
    });

    [Fact]
    public Task Saving_settings_keeps_a_chat_that_was_added_meanwhile() => OnUi(() =>
    {
        var two = ChatsIn("one", "two");
        (two with { Chats = [two.Chats[0]] }).Save();
        var dialog = Activator.CreateInstance(typeof(SettingsDialog), Private, null, [Settings.Load()!], null)!;
        two.Save(); // another DriveChat window adds a chat while the dialog is open
        Field<List<ChatPlace>>(dialog, "removed").Add(two.Chats[0]);
        Call(dialog, "Save_Click", null, null);
        Assert.Equal([two.Chats[1]], Settings.Load()!.Chats);
    });

    [Fact]
    public Task Settings_show_the_name_without_a_way_to_change_it() => OnUi(() =>
    {
        ChatsIn("one").Save();
        var dialog = Activator.CreateInstance(typeof(SettingsDialog), Private, null, [Settings.Load()!], null)!;
        Assert.Equal("Anna", Field<TextBlock>(dialog, "PersonName").Text);
        Call(dialog, "Save_Click", null, null);
        Assert.Equal("Anna", Settings.Load()!.Name);
    });

    [Fact]
    public Task Welcome_keeps_chats_that_were_added_meanwhile() => OnUi(() =>
    {
        var two = ChatsIn("one", "two");
        var dialog = Activator.CreateInstance(typeof(WelcomeDialog), Private, null, [], null)!;
        Settings.OpenKey().Dispose();
        two.Save(); // another DriveChat window sets up and adds a chat while the dialog is open
        Field<TextBox>(dialog, "PersonName").Text = "Anna-B";
        Field<TextBox>(dialog, "Folder").Text = two.Chats[1].Folder;
        Call(dialog, "Continue_Click", null, null);
        Assert.Equal("Anna-B", Settings.Load()!.Name); // control: it saved
        Assert.Equal(two.Chats, Settings.Load()!.Chats);
    });

    [Fact]
    public Task Welcome_checks_the_name_in_chats_that_were_added_meanwhile() => OnUi(() =>
    {
        var anna = Pc("anna");
        UsePc("other");
        var dialog = Activator.CreateInstance(typeof(WelcomeDialog), Private, null, [], null)!;
        Settings.OpenKey().Dispose();
        Settings.Create("Zed", [anna.Place]).Save(); // another DriveChat window sets up and adds a chat while the dialog is open
        Field<TextBox>(dialog, "PersonName").Text = "Anna";
        Field<TextBox>(dialog, "Folder").Text = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        Call(dialog, "Continue_Click", null, null);
        Assert.Contains("already in this chat", Field<TextBlock>(dialog, "Problem").Text);
        Assert.Equal("Zed", Settings.Load()!.Name);
    });

    [Fact]
    public Task Saving_a_key_file_with_damaged_settings_says_so() => OnUi(() =>
    {
        UsePc("anna");
        var dialog = Activator.CreateInstance(typeof(SettingsDialog), Private, null, [Settings.Create("Anna")], null)!;
        Directory.CreateDirectory(Settings.Home);
        File.WriteAllText(Path.Combine(Settings.Home, "settings.json"), "{");
        Call(dialog, "SaveKeyFile_Click", null, null);
        Assert.Contains("damaged", Field<TextBlock>(dialog, "Problem").Text);
    });

    [Fact]
    public Task Sent_text_does_not_come_back_when_an_edit_starts_while_it_is_sent() => OnUi(async () =>
    {
        var chat = Pc("anna");
        var old = chat.Send(Via.Human, "general", "old");
        var settings = Settings.Create("Anna", [chat.Place]);
        var window = new MainWindow(settings);
        var list = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(list);
        SetField(window, "chats", list);
        await (Task)Call(window, "Refresh")!;
        var composer = Field<TextBox>(window, "Composer");

        composer.Text = "first";
        await (Task)Call(window, "Send")!;
        Assert.Equal("", composer.Text); // control: sending empties the box

        composer.Text = "hello";
        var gate = Field<SemaphoreSlim>(window, "chatGate");
        await gate.WaitAsync(); // a refresh is running
        var sending = (Task)Call(window, "Send")!;
        Call(window, "Edit_Click", new Button { DataContext = new MessageRow(old, null, true, false) }, null);
        gate.Release();
        await sending;
        Assert.Equal(["old", "first", "hello"], chat.Read().Select(m => m.Text)); // control: it was sent
        Assert.NotEqual("hello", composer.Text);
    });

    [Fact]
    public Task Status_line_is_lower_than_the_message_box_and_keeps_long_text_inside() => OnUi(() =>
    {
        var window = new MainWindow(Settings.Create("Anna", []));
        var content = (FrameworkElement)window.Content;
        var status = Field<TextBlock>(window, "StatusText");
        var footer = (Border)((DockPanel)status.Parent).Parent;

        foreach (var text in new[] { "Folder connected", "Folder connected, 12 not readable yet" })
        {
            status.Text = text;
            content.Measure(new Size(760, 430));
            content.Arrange(new Rect(0, 0, 760, 430));
            Assert.Equal(35, footer.ActualHeight, 0.5);
            Assert.True(status.ActualHeight <= footer.ActualHeight - 1);
        }
    });

    [Fact]
    public Task Add_chat_sits_at_the_bottom_of_the_sidebar_above_the_status_line() => OnUi(() =>
    {
        var window = new MainWindow(Settings.Create("Anna", []));
        var content = (FrameworkElement)window.Content;
        var footer = (Border)((DockPanel)Field<TextBlock>(window, "StatusText").Parent).Parent;
        var addChat = ((DockPanel)footer.Parent).Children.OfType<Button>().Single();
        content.Measure(new Size(760, 430));
        content.Arrange(new Rect(0, 0, 760, 430));

        var bottom = addChat.TranslatePoint(new Point(0, addChat.ActualHeight + addChat.Margin.Bottom), footer).Y;
        Assert.Equal("+ Add chat", addChat.Content);
        Assert.Equal(0, bottom, 0.5);
    });

    [Fact]
    public Task Welcome_shows_the_icon_sharp() => OnUi(() =>
    {
        var dialog = (WelcomeDialog)Activator.CreateInstance(typeof(WelcomeDialog), Private, null, [], null)!;
        var content = (FrameworkElement)dialog.Content;
        content.Measure(new Size(540, 500));
        content.Arrange(new Rect(0, 0, 540, 500));
        var icon = Images(dialog).Single();
        Assert.Equal(40, icon.ActualWidth);
        Assert.True(((BitmapSource)icon.Source).PixelWidth >= 120); // 300% scaling

        static IEnumerable<Image> Images(DependencyObject parent) => LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
            .SelectMany(c => c is Image image ? [image] : Images(c));
    });

    [Fact]
    public Task Welcome_continues_only_with_a_free_name_and_a_usable_folder() => OnUi(async () =>
    {
        Pc("anna");
        UsePc("other");
        var dialog = Activator.CreateInstance(typeof(WelcomeDialog), Private, null, [], null)!;
        var (name, folder) = (Field<TextBox>(dialog, "PersonName"), Field<TextBox>(dialog, "Folder"));
        var (nameLine, folderLine) = (Field<TextBlock>(dialog, "NameLine"), Field<TextBlock>(dialog, "FolderLine"));
        var button = Field<Button>(dialog, "ContinueButton");
        Assert.False(button.IsEnabled);

        folder.Text = Shared;
        await Until(() => folderLine.Text == "Joins the chat shared");
        Assert.False(button.IsEnabled); // no name yet
        Assert.Equal("", nameLine.Text);

        name.Text = "Zed";
        await Until(() => button.IsEnabled);
        Assert.Equal("Others mention you as @zed. You cannot change it later.", nameLine.Text);

        name.Text = "Zed Nowak";
        Assert.False(button.IsEnabled); // at once, before the folder is checked again
        Assert.Contains("No spaces", nameLine.Text);

        name.Text = "Anna";
        await Until(() => nameLine.Text.Contains("already in this chat"));
        Assert.False(button.IsEnabled);

        name.Text = "Zed";
        folder.Text = Path.Combine(root, "gone");
        await Until(() => folderLine.Text.Contains("not found"));
        Assert.False(button.IsEnabled);

        static async Task Until(Func<bool> condition)
        {
            for (var i = 0; !condition() && i < 500; i++) await Task.Delay(20);
            Assert.True(condition());
        }
    });

    [Fact]
    public void Agent_texts_register_the_running_program_as_the_mcp_server()
    {
        var registration = $"claude mcp add drivechat -- \"{Environment.ProcessPath}\" mcp";
        Assert.Equal(registration, AgentTexts.McpCommand);
        Assert.StartsWith("---\nname: drivechat\n", AgentTexts.Skill);
        Assert.Contains("mark_read", AgentTexts.Skill);
        Assert.All([AgentTexts.Skill, AgentTexts.Instructions], text => Assert.Contains(registration, text));
    }

    [Theory]
    [InlineData("Thanks @", 7, "")]
    [InlineData("Thanks @Be", 7, "be")]
    [InlineData("@an", 0, "an")]
    public void A_mention_is_typed_after_an_at_sign_that_starts_a_word(string text, int start, string typed) =>
        Assert.Equal(new MentionTyping.Query(start, typed), MentionTyping.At(text, text.Length));

    [Theory]
    [InlineData("mail anna@ex")] // an address, not a mention
    [InlineData("Thanks @ben and")] // the cursor has left the name
    [InlineData("Thanks")]
    public void No_mention_is_typed_elsewhere(string text) => Assert.Null(MentionTyping.At(text, text.Length));

    [Fact]
    public void Choosing_a_person_replaces_what_was_typed_with_their_handle()
    {
        var query = MentionTyping.At("Thanks @be!", 10)!;
        Assert.Equal(("Thanks @ben !", 12), MentionTyping.Insert("Thanks @be!", query, 10, "ben"));
    }

    [Fact]
    public Task Typing_an_at_sign_suggests_the_other_people_in_the_chat() => OnUi(async () =>
    {
        var anna = Pc("anna");
        Pc("ben");
        Pc("benny");
        Pc("cara");
        Stranger("bert"); // waits; a mention would not reach him yet
        var settings = Settings.Create("Anna", [anna.Place]);
        var window = new MainWindow(settings);
        var list = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(list);
        SetField(window, "chats", list);
        await (Task)Call(window, "Refresh")!;
        var composer = Field<TextBox>(window, "Composer");
        var suggestions = Field<ListBox>(window, "Suggestions");
        string[] Shown() => suggestions.Items.Cast<Person>().Select(p => p.Handle).ToArray();

        composer.Text = "Thanks @";
        composer.CaretIndex = composer.Text.Length;
        Assert.Equal(["ben", "benny", "cara"], Shown());
        composer.Text = "Thanks @be";
        composer.CaretIndex = composer.Text.Length;
        Assert.Equal(["ben", "benny"], Shown());
        Assert.True((bool)Call(window, "ChooseSuggestion", Key.Down)!);
        Assert.True((bool)Call(window, "ChooseSuggestion", Key.Enter)!);

        Assert.Equal("Thanks @benny ", composer.Text);
        Assert.False(Field<Popup>(window, "SuggestionPopup").IsOpen);
        Assert.False((bool)Call(window, "ChooseSuggestion", Key.Enter)!); // Enter sends again
    });

    private static Message MessageBy(string name, string text, Guid? replyTo = null) =>
        new(Guid.NewGuid(), "c", "c1", "general", name.ToLowerInvariant(), name, Via.Human, DateTimeOffset.UtcNow, text, replyTo, null);

    [Fact]
    public void A_reply_quotes_the_first_line_of_what_it_answers()
    {
        var original = MessageBy("Anna", "Can you send the plan?\nIt is for Friday.");
        Assert.Equal("Anna: Can you send the plan?", new MessageRow(MessageBy("Ben", "Yes", original.Id), original, false, false).Quote);
        Assert.Equal("a message you don't have", new MessageRow(MessageBy("Ben", "Yes", Guid.NewGuid()), null, false, false).Quote);
    }

    [Theory]
    [InlineData(1, "1 earlier message has not synced yet")]
    [InlineData(3, "3 earlier messages have not synced yet")]
    public void A_gap_says_how_many_messages_are_on_their_way(int missing, string text) =>
        Assert.Equal(text, new MessageRow(MessageBy("Ben", "late"), null, false, false) { MissingBefore = missing }.Gap);

    [Fact]
    public void My_message_shows_who_has_seen_it()
    {
        MessageRow Mine(Seen? seen) => new(MessageBy("Anna", "hi"), null, true, false) { Seen = seen };

        Assert.Equal("Seen by Ben · Not yet: Cara", Mine(new Seen(["Ben"], ["Cara"])).SeenText);
        Assert.Equal("Seen by everyone", Mine(new Seen(["Ben", "Cara"], [])).SeenText);
        Assert.Equal("Not seen yet", Mine(new Seen([], ["Ben"])).SeenText);
        Assert.Null(Mine(null).SeenText); // someone else's message, or nobody else in the chat
        Assert.Null(Mine(new Seen([], [])).SeenText);
    }

    [Fact]
    public Task Clicking_a_quote_shows_the_original() => OnUi(async () =>
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var original = anna.Send(Via.Human, "general", "Can you send the plan?");
        for (var i = 0; i < 30; i++) anna.Send(Via.Human, "general", $"filler {i}");
        var reply = ben.Reply(Via.Human, original.Id, "Here it is.");
        var settings = Settings.Create("Anna", [anna.Place]);
        var window = new MainWindow(settings);
        var list = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(list);
        SetField(window, "chats", list);
        await (Task)Call(window, "Refresh")!;
        List<MessageRow> Rows() => (List<MessageRow>)Field<ListBox>(window, "MessageList").ItemsSource;
        Assert.DoesNotContain(Rows(), r => r.Message.Id == original.Id); // control: older than the latest 20

        Call(window, "Quote_Click", new TextBlock { DataContext = Rows().Single(r => r.Message.Id == reply.Id) }, null);

        Assert.True(Rows().Single(r => r.Message.Id == original.Id).IsFlashing);
    });

    [Fact]
    public void Showing_a_channel_in_the_window_tells_the_others_it_was_seen()
    {
        Pc("anna").Send(Via.Human, "general", "hi");
        var ben = Pc("ben");
        var view = typeof(MainWindow).GetMethod("View", BindingFlags.NonPublic | BindingFlags.Static)!;
        view.Invoke(null, [ben, null, null]);
        Assert.Empty(SeenFiles(Shared)); // control: a channel not shown is not seen
        view.Invoke(null, [ben, "general", null]);
        Assert.Single(SeenFiles(Shared));
    }

    [Fact]
    public void Edit_is_offered_only_on_own_messages_in_their_first_minutes()
    {
        MessageRow Row(bool mine, TimeSpan age) => new(new Message(Guid.NewGuid(), "c", "c1", "general", "anna", "Anna", Via.Human,
            DateTimeOffset.UtcNow - age, "hi", null, null), null, mine, false);

        Assert.True(Row(mine: true, TimeSpan.FromSeconds(5)).CanEdit); // control
        Assert.False(Row(mine: true, Message.EditWindow + TimeSpan.FromSeconds(5)).CanEdit);
        Assert.False(Row(mine: false, TimeSpan.FromSeconds(5)).CanEdit);
    }

    [Theory]
    [InlineData("chats")] // a command of the 0.1.0 draft, from texts copied then
    [InlineData("mcp", "--verbose")]
    public void Arguments_other_than_mcp_exit_at_once_without_a_window(params string[] args)
    {
        Assert.Null(DriveChat.Cli.McpHost.Start([])); // control: no arguments open the window
        Assert.Equal(2, DriveChat.Cli.McpHost.Start(args));
    }

    [Fact]
    public Task Every_window_has_the_icon() => OnUi(() =>
    {
        Window[] windows =
        [
            new MainWindow(Settings.Create("Anna")),
            (Window)Activator.CreateInstance(typeof(WelcomeDialog), Private, null, [], null)!,
            (Window)Activator.CreateInstance(typeof(SettingsDialog), Private, null, [Settings.Create("Anna")], null)!,
        ];
        Assert.All(windows, w => Assert.NotNull(w.Icon)); // Windows would show the icon of whichever program hosts it
    });
}
