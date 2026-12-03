using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
            var rows = Enumerable.Range(0, 3).Select(i => new MessageRow(new Message(Guid.NewGuid(), "c", "general", "anna", "Anna", Via.Human, DateTimeOffset.UnixEpoch, $"{i}", null, null), null, false, false)).ToList();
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
        two.Save(); // drivechat add-chat, while the dialog is open
        Field<TextBox>(dialog, "PersonName").Text = "Anna B";
        Call(dialog, "Save_Click", null, null);
        Assert.Equal("Anna B", Settings.Load()!.Name); // control: it saved
        Assert.Equal(two.Chats, Settings.Load()!.Chats);
    });

    [Fact]
    public Task Welcome_keeps_chats_that_were_added_meanwhile() => OnUi(() =>
    {
        var two = ChatsIn("one", "two");
        try
        {
            var dialog = Activator.CreateInstance(typeof(WelcomeDialog), Private, null, [], null)!;
            two.Save(); // drivechat setup and add-chat, while the dialog is open
            Field<TextBox>(dialog, "PersonName").Text = "Anna B";
            Field<TextBox>(dialog, "Handle").Text = "anna";
            Field<TextBox>(dialog, "Folder").Text = two.Chats[1].Folder;
            Call(dialog, "Continue_Click", null, null);
            Assert.Equal("Anna B", Settings.Load()!.Name); // control: it saved
            Assert.Equal(two.Chats, Settings.Load()!.Chats);
        }
        finally { DeleteKeyOfHome(); }
    });

    [Fact]
    public Task Sent_text_does_not_come_back_when_an_edit_starts_while_it_is_sent() => OnUi(async () =>
    {
        var chat = Pc("anna");
        var old = chat.Send(Via.Human, "general", "old");
        var settings = Settings.Create("Anna", "anna", [chat.Place]);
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
        var window = new MainWindow(Settings.Create("Anna", "anna", []));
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
}
