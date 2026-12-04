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
    public void Two_keys_asking_for_one_name_end_up_as_the_same_person_on_every_pc()
    {
        var anna = Pc("anna");
        Pc("cara");
        Stranger("ben");
        Stranger("ben", pc: "ben-laptop"); // the same person on a second PC, without the key file
        CopyNewFiles(Shared, Lagging);
        var cara = Stranger("cara", folder: Lagging);
        var desktop = anna.People().Single(p => p.KeyId == IdOf("ben")).RequestId;
        var laptop = anna.People().Single(p => p.KeyId == IdOf("ben-laptop")).RequestId;

        // Without this, each could approve another one before OneDrive syncs, and their PCs would disagree for good.
        Assert.Contains("Ignore the other", Assert.Throws<ChatException>(() => anna.Approve(desktop)).Message);
        Assert.Contains("Ignore the other", Assert.Throws<ChatException>(() => cara.Approve(laptop)).Message);
        anna.Ignore(laptop);
        anna.Approve(desktop);
        Sync();

        Assert.Throws<ChatException>(() => cara.Approve(laptop));
        foreach (var pc in new[] { anna, cara })
            Assert.Equal(IdOf("ben"), pc.People().Single(p => p.Handle == "ben" && p.IsApproved).KeyId);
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
