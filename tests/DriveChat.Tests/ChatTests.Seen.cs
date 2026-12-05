using DriveChat.Core;

namespace DriveChat.Tests;

/// <summary>Who has seen my posts: each person's PC says how far it has seen a channel, and the chain covers everything before.</summary>
public sealed partial class ChatTests
{
    private static string[] SeenFiles(string folder) =>
        Directory.Exists(Path.Combine(folder, "seen")) ? Directory.GetFiles(Path.Combine(folder, "seen"), "*.json", SearchOption.AllDirectories) : [];

    [Fact]
    public void My_posts_show_who_has_seen_them()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var cara = Pc("cara");
        var first = anna.Send(Via.Human, "general", "first").Id;
        var second = anna.Send(Via.Human, "general", "second").Id;

        ben.MarkSeen("general");
        Assert.Equal(("BEN", "CARA"), Names(anna.SeenOf("general")[first]));
        Assert.Equal(("BEN", "CARA"), Names(anna.SeenOf("general")[second]));

        cara.MarkSeen("general");
        var third = anna.Send(Via.Human, "general", "third").Id;
        ben.MarkSeen("general");
        Assert.Equal(("BEN,CARA", ""), Names(anna.SeenOf("general")[second]));
        Assert.Equal(("BEN", "CARA"), Names(anna.SeenOf("general")[third]));
        Assert.Equal(3, anna.SeenOf("general").Count);
        Assert.Empty(ben.SeenOf("general")); // only my own posts

        static (string By, string NotYet) Names(Seen seen) => (string.Join(",", seen.By), string.Join(",", seen.NotYet));
    }

    [Fact]
    public void A_receipt_is_replaced_not_added()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        anna.Send(Via.Human, "general", "one");
        ben.MarkSeen("general");
        anna.Send(Via.Human, "general", "two");
        ben.MarkSeen("general");
        ben.MarkSeen("general"); // nothing new: nothing written

        Assert.Single(SeenFiles(Shared));
    }

    [Fact]
    public void A_pc_says_it_has_seen_only_what_it_has_with_everything_before()
    {
        var anna = Pc("anna");
        Pc("ben");
        var before = anna.Send(Via.Human, "general", "before").Id;
        CopyNewFiles(Shared, Lagging);
        var ben = Stranger("ben", folder: Lagging);
        var early = anna.Send(Via.Human, "general", "early").Id;
        var late = anna.Send(Via.Human, "general", "late").Id;
        CopyFile(late, Shared, Lagging); // ben's PC got the later one first

        ben.MarkSeen("general");
        CopyNewFiles(Lagging, Shared);

        var seen = anna.SeenOf("general");
        Assert.Equal(["BEN"], seen[before].By); // control
        Assert.Equal(["BEN"], seen[early].NotYet);
        Assert.Equal(["BEN"], seen[late].NotYet);
    }

    [Fact]
    public void A_receipt_of_someone_not_approved_does_not_count()
    {
        var anna = Pc("anna");
        Pc("ben");
        Stranger("zed");
        var post = anna.Send(Via.Human, "general", "hi").Id;
        using var key = KeyOf("zed");
        var receipt = new SeenUpTo { Team = anna.Place.Team, Channel = "general", UpTo = [post] };
        new SharedFolder(Shared).WriteSeen(SignedFile.Sign(key, receipt.ToJson()), receipt);

        Assert.Equal(["BEN"], anna.SeenOf("general")[post].NotYet);
        Assert.Empty(anna.SeenOf("general")[post].By);
    }
}
