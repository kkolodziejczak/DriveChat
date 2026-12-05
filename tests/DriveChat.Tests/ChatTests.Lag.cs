using DriveChat.Core;

namespace DriveChat.Tests;

/// <summary>Two PCs that act before OneDrive has brought them each other's files.</summary>
public sealed partial class ChatTests
{
    /// <summary>A second copy of the shared folder, for a PC that OneDrive has not reached yet.</summary>
    private string Lagging => Path.Combine(root, "lagging");

    private void CopyNewFiles(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target)) File.Copy(file, target);
        }
    }

    private void Sync()
    {
        CopyNewFiles(Shared, Lagging);
        CopyNewFiles(Lagging, Shared);
    }

    [Fact]
    public void Same_request_approved_on_two_pcs_before_they_sync_lets_the_person_in_once()
    {
        var anna = Pc("anna");
        Pc("cara");
        var ben = Stranger("ben");
        CopyNewFiles(Shared, Lagging);
        var cara = Stranger("cara", folder: Lagging);
        var request = RequestOf(anna, "ben");

        anna.Approve(request);
        cara.Approve(request);
        anna.Approve(request); // a second click
        Sync();

        Assert.Equal("ben", ben.Me()?.Handle);
        foreach (var pc in new[] { anna, cara })
            Assert.Single(pc.People(), p => p.Handle == "ben" && p.IsApproved);
        ben.Send(Via.Human, "general", "hi");
        Sync();
        Assert.Single(cara.Read(), m => m.Text == "hi");
        var approvals = Directory.GetFiles(Trusts, "*.json").Select(f => Statement.Parse(SignedFile.ParseOwnCache(File.ReadAllText(f))!.Payload));
        Assert.Equal(2, approvals.Count(s => s is Approval a && a.RequestId == request)); // anna's and cara's: the second click wrote nothing
    }

    [Fact]
    public void Of_two_keys_asking_for_one_name_the_one_approved_first_has_it_on_every_pc()
    {
        var anna = Pc("anna");
        Pc("cara");
        Stranger("ben");
        Stranger("ben", pc: "ben-laptop"); // the same person on a second PC, without the key file
        CopyNewFiles(Shared, Lagging);
        var cara = Stranger("cara", folder: Lagging);
        var desktop = anna.People().Single(p => p.KeyId == IdOf("ben")).RequestId;
        var laptop = anna.People().Single(p => p.KeyId == IdOf("ben-laptop")).RequestId;

        anna.Approve(desktop); // the window shows one request at a time; whichever is shown can be approved
        Assert.Contains("already used", Assert.Throws<ChatException>(() => anna.Approve(laptop)).Message);
        Sync();

        Assert.Contains("already used", Assert.Throws<ChatException>(() => cara.Approve(laptop)).Message);
        foreach (var pc in new[] { anna, cara })
            Assert.Equal(IdOf("ben"), pc.People().Single(p => p.Handle == "ben" && p.IsApproved).KeyId);
    }

    [Fact]
    public void The_approved_request_gives_the_name_even_when_a_newer_one_was_on_its_way()
    {
        var anna = Pc("anna");
        Pc("cara");
        Stranger("ben");
        var asked = RequestOf(anna, "ben");
        CopyNewFiles(Shared, Lagging);
        var cara = Stranger("cara", folder: Lagging);
        Stranger("benny", folder: Lagging, pc: "ben"); // Ben asks under another name; anna's PC hasn't got it yet

        anna.Approve(asked);
        Sync();

        foreach (var ben in new[] { anna, cara }.Select(pc => pc.People().Single(p => p.KeyId == IdOf("ben"))))
            Assert.Equal(("ben", true), (ben.Handle, ben.IsApproved));
    }

    [Fact]
    public void A_name_asked_for_after_the_approval_keeps_the_approved_one_and_its_messages()
    {
        var anna = Pc("anna");
        Stranger("ben");
        CopyNewFiles(Shared, Lagging); // Ben's second PC, which hasn't seen the approval yet
        anna.Approve(RequestOf(anna, "ben"));
        var ben = Stranger("ben"); // his first PC, approved now
        ben.Send(Via.Human, "general", "hello");
        keys["ben-laptop"] = keys["ben"]; // his key file, used on a second PC
        Stranger("benny", folder: Lagging, pc: "ben-laptop"); // which asks under another name
        Sync();

        Assert.Equal("ben", anna.People().Single(p => p.KeyId == IdOf("ben")).Handle);
        Assert.Equal("hello", Assert.Single(anna.Read()).Text);
    }

    [Fact]
    public void Name_that_another_key_waits_for_points_to_the_key_file()
    {
        Pc("anna");
        Stranger("ben");
        UsePc("ben-laptop");
        Assert.Null(Settings.Check("Bob", Shared).NameProblem); // control
        Assert.Contains("key file", Settings.Check("Ben", Shared).NameProblem);
        Assert.Contains("key file", Settings.Check("BEN", Shared).NameProblem);
        using var key = Settings.OpenKey();
        Assert.Contains("key file", Assert.Throws<ChatException>(() => Settings.Create("Ben").WithChat(Shared, key, startNew: false)).Message);
    }
}
