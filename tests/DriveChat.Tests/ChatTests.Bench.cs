using System.Diagnostics;
using System.Text;
using DriveChat.App;
using DriveChat.Core;

namespace DriveChat.Tests;

/// <summary>
/// How DriveChat copes with a long history: run .\bench.ps1. Not part of build.ps1 or CI, because it takes about a minute
/// and its times depend on the machine.
/// </summary>
public sealed partial class ChatTests
{
    /// <summary>Where bench.ps1 collects the results.</summary>
    private static string BenchOut =>
        Environment.GetEnvironmentVariable("DRIVECHAT_BENCH_OUT") ?? Path.Combine(Path.GetTempPath(), "drivechat-bench.txt");

    [Theory]
    [Trait("Category", "Benchmark")]
    [InlineData(1000)]
    [InlineData(5000)]
    [InlineData(10000)]
    public Task Benchmark_a_long_history(int count) => OnUi(async () =>
    {
        var report = new StringBuilder($"== {count} messages ==\n");
        void Note(string what, double value, string unit) => report.Append($"{what,-48} {value,10:0.0} {unit}\n");
        var watch = new Stopwatch();
        T Time<T>(string what, Func<T> action)
        {
            watch.Restart();
            var result = action();
            Note(what, watch.Elapsed.TotalMilliseconds, "ms");
            return result;
        }

        var anna = Pc("anna");
        var ben = Pc("ben");
        ben.Read(); // ben is in, with nothing to read yet

        // The history as anna's PC writes it: signed posts in one channel, each naming the one before.
        using (var key = KeyOf("anna"))
        {
            var folder = new SharedFolder(Shared);
            var start = DateTimeOffset.UtcNow.AddDays(-30);
            Guid? previous = null;
            Time("write history (sign + file per post)", () =>
            {
                for (var i = 0; i < count; i++)
                {
                    var post = new Post
                    {
                        Team = anna.Place.Team, Channel = "general", Sender = "anna", Via = Via.Human, SentAt = start.AddMinutes(i * 4),
                        Text = $"Message {i}: the plan for the next sprint is in the shared doc, please have a look before Friday.",
                        After = previous is { } p ? [p] : [],
                    };
                    var file = SignedFile.Sign(key, post.ToJson());
                    folder.WriteEvent(file, post);
                    previous = file.Id;
                }
                return 0;
            });
        }
        var files = Directory.GetFiles(Path.Combine(Shared, "channels"), "*.json", SearchOption.AllDirectories);
        Note("shared folder: files", files.Length, "files");
        Note("shared folder: size", files.Sum(f => new FileInfo(f).Length) / 1024.0, "KB");
        Note("shared folder: day folders", Directory.GetDirectories(Path.Combine(Shared, "channels", "general")).Length, "dirs");

        // A PC that receives the whole history: verify every file, store it, build the timeline.
        UsePc("ben");
        Assert.Equal(count, Time("first read after the history arrives (cold)", () => ben.Read("general").Count)); // the times are for all of it
        Assert.Equal(count, Time("read again, nothing new (warm)", () => ben.Read("general").Count));
        Time("Me() (scan for new files)", () => ben.Me());
        Time("ReadNew(human)", () => ben.ReadNew(Via.Human).Count);
        Time("MissingBefore", () => ben.MissingBefore("general").Count);
        Time("MarkSeen", () => { ben.MarkSeen("general"); return 0; });
        UsePc("anna");
        Time("SeenOf, first call on the author's PC (cold)", () => anna.SeenOf("general").Count);
        Time("SeenOf again (warm)", () => anna.SeenOf("general").Count);
        UsePc("ben");
        Time("send one more (names the newest)", () => ben.Send(Via.Human, "general", "one more").Id);
        var db = Settings.StatePathOf(ben.Place);
        Note("ben's local history (SQLite + WAL)", (new FileInfo(db).Length + (File.Exists(db + "-wal") ? new FileInfo(db + "-wal").Length : 0)) / 1024.0, "KB");

        // A restart: the history is already local.
        var settings = Settings.Create("Ben", [ben.Place]);
        Assert.Equal(count + 1, Time("restart: open chat and first read", () =>
        {
            var again = new Chat(settings, ben.Place, KeyOf("ben"));
            opened.Add(again);
            return again.Read("general").Count;
        })); // and ben's "one more"

        // The window: one 3-second refresh, and showing the channel.
        var window = new MainWindow(settings);
        var list = new ChatList(settings, () => KeyOf("ben"));
        opened.Add(list);
        SetField(window, "chats", list);
        watch.Restart();
        await (Task)Call(window, "Refresh")!;
        Note("window: first Refresh (view + rows)", watch.Elapsed.TotalMilliseconds, "ms");
        watch.Restart();
        await (Task)Call(window, "Refresh")!;
        Note("window: next Refresh, nothing new (each 3 s)", watch.Elapsed.TotalMilliseconds, "ms");
        Note("window: rows in the message list", ((List<MessageRow>)Field<System.Windows.Controls.ListBox>(window, "MessageList").ItemsSource).Count, "rows");

        // The same on screen, where the rows are laid out and drawn.
        var shown = new MainWindow(settings) { Left = -10000, Top = -10000, Width = 900, Height = 600, ShowInTaskbar = false, ShowActivated = false };
        var shownList = new ChatList(settings, () => KeyOf("ben"));
        opened.Add(shownList);
        SetField(shown, "chats", shownList);
        var messages = Field<System.Windows.Controls.ListBox>(shown, "MessageList");
        var gate = Field<SemaphoreSlim>(shown, "chatGate");
        watch.Restart();
        shown.Show(); // which refreshes on its own
        for (var waited = Stopwatch.StartNew(); messages.ItemsSource is null; await Task.Delay(1))
            if (waited.Elapsed > TimeSpan.FromMinutes(1)) throw new TimeoutException("The window did not show the chat.");
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Note("window on screen: open, refresh and draw", watch.Elapsed.TotalMilliseconds, "ms");
        await gate.WaitAsync();
        gate.Release();
        watch.Restart();
        Call(shown, "ShowMessages", true); // what a refresh with a new message redraws
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Note("window on screen: redraw the list", watch.Elapsed.TotalMilliseconds, "ms");
        shown.Close();
        await gate.WaitAsync();

        File.AppendAllText(BenchOut, report.ToString());
    });
}
