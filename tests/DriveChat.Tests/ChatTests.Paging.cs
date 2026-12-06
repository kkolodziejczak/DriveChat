using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DriveChat.App;
using DriveChat.Core;

namespace DriveChat.Tests;

public sealed partial class ChatTests
{
    private static List<Message> Numbered(int count) => Enumerable.Range(0, count).Select(i => MessageBy("Anna", $"{i}")).ToList();

    private static string[] Texts(ChannelPage page) => page.Shown.Select(m => m.Text).ToArray();

    [Fact]
    public void A_channel_opens_on_its_latest_20_messages()
    {
        var page = ChannelPage.Of(Numbered(45), from: null);
        Assert.Equal(Enumerable.Range(25, 20).Select(i => $"{i}"), Texts(page));
        Assert.True(page.HasOlder);

        var short_ = ChannelPage.Of(Numbered(5), from: null);
        Assert.Equal(5, short_.Shown.Count);
        Assert.False(short_.HasOlder);
    }

    [Fact]
    public void Older_messages_come_20_at_a_time_until_the_first_one()
    {
        var messages = Numbered(45);
        var from = ChannelPage.Older(messages, from: null);
        Assert.Equal(40, ChannelPage.Of(messages, from).Shown.Count);
        from = ChannelPage.Older(messages, from);
        var all = ChannelPage.Of(messages, from);
        Assert.Equal(Enumerable.Range(0, 45).Select(i => $"{i}"), Texts(all));
        Assert.False(all.HasOlder);
    }

    [Fact]
    public void Loaded_older_messages_stay_when_a_new_one_arrives()
    {
        var messages = Numbered(45);
        var from = ChannelPage.Older(messages, from: null);
        messages.Add(MessageBy("Ben", "new"));
        var page = ChannelPage.Of(messages, from);
        Assert.Equal("5", page.Shown[0].Text);
        Assert.Equal("new", page.Shown[^1].Text);
        Assert.Equal(20, ChannelPage.Of(messages, from: null).Shown.Count); // control: at the latest page it moves on
    }

    [Fact]
    public void A_page_never_shows_fewer_than_the_latest_20()
    {
        var messages = Numbered(45);
        Assert.Equal(20, ChannelPage.Of(messages, from: Guid.NewGuid()).Shown.Count); // a message no longer there
        Assert.Equal(20, ChannelPage.Of(messages, from: messages[40].Id).Shown.Count); // one inside the latest page
    }

    [Fact]
    public Task The_window_shows_the_latest_20_and_loads_older_ones_on_request() => OnUi(async () =>
    {
        var anna = Pc("anna");
        for (var i = 0; i < 45; i++) anna.Send(Via.Human, "general", $"message {i}");
        var window = await WindowOf(anna);
        string Top() => Field<Button>(window, "OlderButton") is { Visibility: Visibility.Visible } button
            ? (string)button.Content
            : Field<TextBlock>(window, "OlderText").Text;

        Assert.Equal(20, Shown(window).Length);
        Assert.Equal("message 25", Shown(window)[0]);
        Assert.Equal("Show older messages", Top());

        ShowOlder(window);
        Assert.Equal(40, Shown(window).Length);
        anna.Send(Via.Human, "general", "message 45");
        await (Task)Call(window, "Refresh")!;
        Assert.Equal("message 45", Shown(window)[^1]); // control: the list was drawn again
        Assert.Equal(41, Shown(window).Length); // and kept the older ones

        ShowOlder(window);
        Assert.Equal("message 0", Shown(window)[0]);
        Assert.Equal("Start of #general", Top());
    });

    [Fact]
    public Task Each_channel_opens_on_its_latest_20_and_a_load_asked_in_another_does_nothing() => OnUi(async () =>
    {
        var anna = Pc("anna");
        anna.CreateChannel("other");
        for (var i = 0; i < 45; i++)
        {
            anna.Send(Via.Human, "general", $"message {i}");
            anna.Send(Via.Human, "other", $"other {i}");
        }
        var window = await WindowOf(anna);
        var general = Field<object>(window, "open");
        ShowOlder(window);
        Assert.Equal(40, Shown(window).Length); // control

        Call(window, "Open", PlaceIn(anna, "other"));
        Assert.Equal(20, Shown(window).Length);
        Call(window, "ShowOlder", general); // queued while #general was open
        Assert.Equal(20, Shown(window).Length);

        Call(window, "Open", PlaceIn(anna, "general"));
        Assert.Equal(20, Shown(window).Length);
    });

    [Fact]
    public Task Search_finds_messages_older_than_the_latest_20() => OnUi(async () =>
    {
        var anna = Pc("anna");
        for (var i = 0; i < 45; i++) anna.Send(Via.Human, "general", $"message {i}");
        var window = await WindowOf(anna);

        Field<TextBox>(window, "Search").Text = "message 1";
        Assert.Equal(["message 1", .. Enumerable.Range(10, 10).Select(i => $"message {i}")], Shown(window));
    });

    [Fact]
    public Task Clicking_a_quote_during_a_search_shows_the_original() => OnUi(async () =>
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var original = anna.Send(Via.Human, "general", "Can you send the plan?");
        for (var i = 0; i < 30; i++) anna.Send(Via.Human, "general", $"filler {i}");
        var reply = ben.Reply(Via.Human, original.Id, "Here it is.");
        var window = await WindowOf(anna);
        Field<TextBox>(window, "Search").Text = "Here it is";
        Assert.DoesNotContain("Can you send the plan?", Shown(window)); // control

        Call(window, "Quote_Click", new TextBlock { DataContext = Rows(window).Single(r => r.Message.Id == reply.Id) }, null);

        Assert.True(Rows(window).Single(r => r.Message.Id == original.Id).IsFlashing);
        Assert.Equal("", Field<TextBox>(window, "Search").Text);
    });

    [Fact]
    public Task The_eye_on_my_message_changes_when_someone_sees_it() => OnUi(async () =>
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        anna.Send(Via.Human, "general", "hi");
        var window = await WindowOf(anna);
        Assert.Equal("Not seen yet", Rows(window).Single().SeenText);

        ben.MarkSeen("general");
        await (Task)Call(window, "Refresh")!;

        Assert.Equal("Seen by everyone", Rows(window).Single().SeenText);
    });

    [Fact]
    public Task Scrolling_to_the_top_loads_older_messages_and_keeps_the_place() => OnUi(async () =>
    {
        var anna = Pc("anna");
        for (var i = 0; i < 45; i++) anna.Send(Via.Human, "general", $"message {i}");
        await OnScreen(anna, async (window, messages, scroll) =>
        {
            Assert.Equal(20, Shown(window).Length);
            Assert.True(scroll.ScrollableHeight > 0); // control: the page is taller than the window, so it can scroll up
            Snap(window, "1-opened");

            scroll.ScrollToVerticalOffset(0);
            messages.UpdateLayout();
            Assert.Equal(20, Shown(window).Length); // control: they load after "Loading older messages…" is on screen
            var before = TopOf(messages, scroll, "message 25");
            Snap(window, "2-scrolled");
            await Settle();

            Assert.Equal(40, Shown(window).Length);
            Assert.InRange(TopOf(messages, scroll, "message 25"), before - 2, before + 2);
            Assert.True(scroll.VerticalOffset > 0); // so scrolling up again loads the next ones
            Snap(window, "3-loaded");
        });
    });

    [Fact]
    public Task Show_older_messages_keeps_the_place_far_down_the_list() => OnUi(async () =>
    {
        var anna = Pc("anna");
        for (var i = 0; i < 45; i++) anna.Send(Via.Human, "general", $"message {i}");
        await OnScreen(anna, async (window, messages, scroll) =>
        {
            ShowOlder(window);
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight - 200); // not at the end; the first rows are far above, not laid out
            await Settle();
            var seen = Rows(window).First(r => messages.ItemContainerGenerator.ContainerFromItem(r) is FrameworkElement item
                && item.TranslatePoint(new Point(), scroll).Y >= 0).Message.Text;
            var before = TopOf(messages, scroll, seen);

            ShowOlder(window);
            messages.UpdateLayout();

            Assert.Equal(45, Shown(window).Length);
            Assert.InRange(TopOf(messages, scroll, seen), before - 2, before + 2);
        });
    });

    [Fact]
    public Task Jumping_to_a_quoted_first_message_loads_nothing_more() => OnUi(async () =>
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        for (var i = 0; i < 25; i++) anna.Send(Via.Human, "general", $"earlier {i}");
        var original = anna.Send(Via.Human, "general", "Can you send the plan?");
        for (var i = 0; i < 18; i++) anna.Send(Via.Human, "general", $"filler {i}");
        var reply = ben.Reply(Via.Human, original.Id, "Here it is.");
        await OnScreen(anna, async (window, messages, scroll) =>
        {
            Assert.Equal("Can you send the plan?", Shown(window)[0]); // control: the first of the 20

            Call(window, "Quote_Click", new TextBlock { DataContext = Rows(window).Single(r => r.Message.Id == reply.Id) }, null);
            await Settle();

            Assert.Equal(0, scroll.VerticalOffset); // control: it reached the top
            Assert.Equal(20, Shown(window).Length);
            Assert.True(Rows(window).Single(r => r.Message.Id == original.Id).IsFlashing);
        });
    });

    private static List<MessageRow> Rows(MainWindow window) => (List<MessageRow>)Field<ListBox>(window, "MessageList").ItemsSource;

    private static string[] Shown(MainWindow window) => Rows(window).Select(r => r.Message.Text).ToArray();

    /// <summary>What the button does, in the open channel.</summary>
    private static void ShowOlder(MainWindow window) => Call(window, "ShowOlder", Field<object>(window, "open"));

    private static object PlaceIn(Chat chat, string channel) =>
        Activator.CreateInstance(typeof(MainWindow).GetNestedType("Place", System.Reflection.BindingFlags.NonPublic)!, chat.Place, channel)!;

    /// <summary>Anna's window with her chat read, not on screen.</summary>
    private async Task<MainWindow> WindowOf(Chat anna)
    {
        var settings = Settings.Create("Anna", [anna.Place]);
        var window = new MainWindow(settings);
        var list = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(list);
        SetField(window, "chats", list);
        await (Task)Call(window, "Refresh")!;
        return window;
    }

    /// <summary>Anna's window on screen (but off the desktop), scrolled to the newest message as it opens.</summary>
    private async Task OnScreen(Chat anna, Func<MainWindow, ListBox, ScrollViewer, Task> test)
    {
        var settings = Settings.Create("Anna", [anna.Place]);
        var window = new MainWindow(settings) { Left = -10000, Top = -10000, Width = 900, Height = 600, ShowInTaskbar = false, ShowActivated = false };
        var list = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(list);
        SetField(window, "chats", list);
        var gate = Field<SemaphoreSlim>(window, "chatGate");
        var messages = Field<ListBox>(window, "MessageList");
        window.Show(); // which refreshes on its own
        try
        {
            for (var tries = 0; messages.ItemsSource is null && tries < 100; tries++) await Task.Delay(50);
            await Settle();
            await test(window, messages, FindScroll(messages)!);
        }
        finally
        {
            window.Close();
            await gate.WaitAsync(); // a refresh still running would use the chats this test closes
        }

        static ScrollViewer? FindScroll(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if ((child as ScrollViewer ?? FindScroll(child)) is { } found) return found;
            }
            return null;
        }
    }

    private static async Task Settle()
    {
        for (var i = 0; i < 5; i++) await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Where the message is on screen, from the top of the list.</summary>
    private static double TopOf(ListBox messages, ScrollViewer scroll, string text)
    {
        var row = ((List<MessageRow>)messages.ItemsSource).Single(r => r.Message.Text == text);
        messages.UpdateLayout();
        return ((FrameworkElement)messages.ItemContainerGenerator.ContainerFromItem(row)).TranslatePoint(new Point(), scroll).Y;
    }

    /// <summary>A picture of the window for a person checking the change; only when DRIVECHAT_SNAPS names a folder.</summary>
    private static void Snap(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("DRIVECHAT_SNAPS") is not { Length: > 0 } folder) return;
        var content = (FrameworkElement)window.Content;
        var area = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
        var picture = new DrawingVisual();
        using (var draw = picture.RenderOpen())
        {
            draw.DrawRectangle(window.Background ?? Brushes.White, null, area); // the content alone has no background: it would come out transparent
            draw.DrawRectangle(new VisualBrush(content), null, area);
        }
        var bitmap = new RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(picture);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, $"{name}.png"));
        png.Save(file);
    }
}
