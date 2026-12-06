using DriveChat.Core;

namespace DriveChat.Tests;

/// <summary>Each post names the newest posts its PC had in the channel, so a PC sees what it is missing and what others have seen.</summary>
public sealed partial class ChatTests
{
    private Post PostIn(Guid id) =>
        (Post)ChatEvent.Parse(SignedFile.ParseOwnCache(File.ReadAllText(Directory.GetFiles(root, $"{id}.json", SearchOption.AllDirectories)[0]))!.Payload)!;

    /// <summary>The sync brings this one file.</summary>
    private static void CopyFile(Guid id, string from, string to)
    {
        var file = Directory.GetFiles(from, $"{id}.json", SearchOption.AllDirectories).Single();
        var target = Path.Combine(to, Path.GetRelativePath(from, file));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file, target);
    }

    [Fact]
    public void Calls_inside_one_scan_share_it_and_the_next_call_sees_new_files()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        ben.Read();
        anna.Send(Via.Human, "general", "before");
        using (ben.OneScan())
        {
            Assert.Single(ben.Read("general")); // listed once, here
            anna.Send(Via.Human, "general", "hi");
            Assert.Single(ben.Read("general")); // the same listing: a window refresh shows one moment
            var onAnotherThread = 0;
            var other = new Thread(() => onAnotherThread = ben.Read("general").Count);
            other.Start();
            other.Join();
            Assert.Equal(2, onAnotherThread); // another thread lists
        }
        Assert.Equal(["before", "hi"], ben.Read("general").Select(m => m.Text));
    }

    [Fact]
    public void A_chat_closed_inside_one_scan_says_so()
    {
        var anna = Pc("anna");
        using var scan = anna.OneScan();
        anna.Dispose();
        Assert.Throws<ObjectDisposedException>(() => anna.Read("general"));
    }

    [Fact]
    public void Changing_what_was_read_does_not_change_the_chat()
    {
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "hi");
        if (anna.Read() is IList<Message> { IsReadOnly: false } list) list.Clear();
        Assert.Single(anna.Read());
    }

    [Fact]
    public void A_post_names_the_newest_posts_its_pc_had_in_the_channel()
    {
        var anna = Pc("anna");
        Pc("cara");
        var first = anna.Send(Via.Human, "general", "first").Id;
        anna.CreateChannel("other");
        anna.Send(Via.Human, "other", "elsewhere");
        CopyNewFiles(Shared, Lagging);
        var cara = Stranger("cara", folder: Lagging);

        var fromAnna = anna.Send(Via.Human, "general", "from anna").Id;
        var fromCara = cara.Send(Via.Human, "general", "from cara").Id; // before the sync brought anna's
        Sync();
        var both = anna.Send(Via.Human, "general", "after both").Id;

        Assert.Equal([first], PostIn(fromAnna).After);
        Assert.Equal([first], PostIn(fromCara).After);
        Assert.Equal(new[] { fromAnna, fromCara }.Order(), PostIn(both).After.Order());
    }

    [Fact]
    public void A_post_that_names_one_not_received_yet_shows_a_gap_before_it()
    {
        var anna = Pc("anna");
        Pc("ben");
        CopyNewFiles(Shared, Lagging);
        Directory.CreateDirectory(Path.Combine(Lagging, "channels", "general")); // the copy brings files only
        var ben = Stranger("ben", folder: Lagging);
        var early = ben.Send(Via.Human, "general", "early").Id;
        var late = ben.Send(Via.Human, "general", "late").Id;

        CopyFile(late, Lagging, Shared); // the sync brings the later one first
        Assert.Equal(1, anna.MissingBefore("general")[late]);

        CopyFile(early, Lagging, Shared);
        Assert.Empty(anna.MissingBefore("general"));
    }
}
