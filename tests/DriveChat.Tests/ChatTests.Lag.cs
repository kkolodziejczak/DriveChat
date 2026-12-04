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
}
