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
    public Task The_window_shows_the_latest_20_and_loads_older_ones_on_request() => OnUi(async () =>
    {
        var anna = Pc("anna");
        for (var i = 0; i < 45; i++) anna.Send(Via.Human, "general", $"message {i}");
        var settings = Settings.Create("Anna", [anna.Place]);
        var window = new MainWindow(settings);
        var list = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(list);
        SetField(window, "chats", list);
        await (Task)Call(window, "Refresh")!;
        var messages = Field<ListBox>(window, "MessageList");
        string[] Shown() => ((List<MessageRow>)messages.ItemsSource).Select(r => r.Message.Text).ToArray();
        string Top() => Field<Button>(window, "OlderButton") is { Visibility: System.Windows.Visibility.Visible } button
            ? (string)button.Content
            : Field<TextBlock>(window, "OlderText").Text;

        Assert.Equal(20, Shown().Length);
        Assert.Equal("message 25", Shown()[0]);
        Assert.Equal("Show older messages", Top());

        Call(window, "ShowOlder");
        Assert.Equal(40, Shown().Length);
        anna.Send(Via.Human, "general", "message 45");
        await (Task)Call(window, "Refresh")!;
        Assert.Equal("message 45", Shown()[^1]); // control: the list was drawn again
        Assert.Equal(41, Shown().Length); // and kept the older ones

        Call(window, "ShowOlder");
        Assert.Equal("message 0", Shown()[0]);
        Assert.Equal("Start of #general", Top());
    });

    [Fact]
    public Task Scrolling_to_the_top_loads_older_messages_and_keeps_the_place() => OnUi(async () =>
    {
        var anna = Pc("anna");
        for (var i = 0; i < 45; i++) anna.Send(Via.Human, "general", $"message {i}");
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
            var scroll = FindScroll(messages)!;
            string[] Shown() => ((List<MessageRow>)messages.ItemsSource!).Select(r => r.Message.Text).ToArray();
            double TopOf(string text)
            {
                var row = ((List<MessageRow>)messages.ItemsSource!).Single(r => r.Message.Text == text);
                messages.UpdateLayout();
                return ((FrameworkElement)messages.ItemContainerGenerator.ContainerFromItem(row)).TranslatePoint(new Point(), scroll).Y;
            }
            Assert.Equal(20, Shown().Length);
            Assert.True(scroll.ScrollableHeight > 0); // control: the page is taller than the window, so it can scroll up
            Snap(window, "1-opened");

            scroll.ScrollToVerticalOffset(0);
            messages.UpdateLayout();
            Assert.Equal(20, Shown().Length); // control: they load after "Loading older messages…" is on screen
            var before = TopOf("message 25");
            Snap(window, "2-scrolled");
            await Settle();

            Assert.Equal(40, Shown().Length);
            Assert.InRange(TopOf("message 25"), before - 2, before + 2);
            Assert.True(scroll.VerticalOffset > 0); // so scrolling up again loads the next ones
            Snap(window, "3-loaded");
        }
        finally
        {
            window.Close();
            await gate.WaitAsync(); // a refresh still running would use the chats this test closes
        }

        static async Task Settle()
        {
            for (var i = 0; i < 5; i++) await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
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
    });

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

    [Fact]
    public Task Search_finds_messages_older_than_the_latest_20() => OnUi(async () =>
    {
        var anna = Pc("anna");
        for (var i = 0; i < 45; i++) anna.Send(Via.Human, "general", $"message {i}");
        var settings = Settings.Create("Anna", [anna.Place]);
        var window = new MainWindow(settings);
        var list = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(list);
        SetField(window, "chats", list);
        await (Task)Call(window, "Refresh")!;

        Field<TextBox>(window, "Search").Text = "message 1";
        var shown = ((List<MessageRow>)Field<ListBox>(window, "MessageList").ItemsSource).Select(r => r.Message.Text);
        Assert.Contains("message 1", shown);
        Assert.Contains("message 19", shown);
    });
}
