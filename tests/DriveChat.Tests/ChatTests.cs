using System.Security.Cryptography;
using DriveChat.Core;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DriveChat.Tests;

public sealed class ChatTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("drivechat-").FullName;
    private readonly List<Chat> opened = [];
    private string Shared => Path.Combine(root, "shared");

    private readonly Dictionary<string, ECParameters> keys = [];
    private Chat? owner;

    /// <summary>A trusted person's PC with its own local state and, optionally, its own copy of the shared folder.</summary>
    private Chat Pc(string handle, string? folder = null)
    {
        var isNewPerson = !keys.ContainsKey(handle);
        var chat = Stranger(handle, folder);
        if (isNewPerson && chat != owner) owner!.Vouch(owner.People().Single(p => p.Handle == handle).RequestId);
        return chat;
    }

    /// <summary>Someone who asked to join, but whom nobody vouched for yet. The first one starts the team.</summary>
    private Chat Stranger(string handle, string? folder = null, Invite? invite = null, string? pc = null)
    {
        Environment.SetEnvironmentVariable("DRIVECHAT_HOME", Path.Combine(root, "home-" + (pc ?? handle)));
        Directory.CreateDirectory(folder ?? Shared);
        if (!keys.TryGetValue(pc ?? handle, out var parameters))
        {
            using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            keys[pc ?? handle] = parameters = fresh.ExportParameters(true);
        }
        var key = new IdentityKey(ECDsa.Create(parameters));
        var settings = Settings.Create(folder ?? Shared, handle.ToUpperInvariant(), handle);
        settings = owner is null ? settings.StartTeam(key) : settings with { Team = owner.Me.Team };
        settings.Save();
        var chat = new Chat(settings, key);
        opened.Add(chat);
        owner ??= chat;
        chat.RequestTrust(invite);
        return chat;
    }

    private Chat PcWithChannel(string handle, string channel)
    {
        var chat = Pc(handle);
        chat.CreateChannel(channel);
        return chat;
    }

    private static string[] MessageFiles(string folder) =>
        Directory.GetFiles(Path.Combine(folder, "channels"), "*.json", SearchOption.AllDirectories);

    public void Dispose()
    {
        opened.ForEach(c => c.Dispose());
        Environment.SetEnvironmentVariable("DRIVECHAT_HOME", null);
        Directory.Delete(root, true);
    }

    [Fact]
    public void Another_pc_discovers_the_channel_and_reads_the_message()
    {
        var anna = PcWithChannel("anna", "pull-requests");
        var ben = Pc("ben");
        anna.Send(Via.Human, "pull-requests", "zażółć https://dev.azure.com/o/p/_git/r/pullrequest/1");
        Assert.Equal(["pull-requests"], ben.Channels());
        var message = Assert.Single(ben.ReadNew(Via.Agent));
        Assert.Equal(("anna", "zażółć https://dev.azure.com/o/p/_git/r/pullrequest/1"), (message.Sender, message.Text));
    }

    [Fact]
    public void Person_and_agent_have_separate_read_marks_and_one_session_gets_each_message()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        var secondSession = Pc("ben");
        var id = anna.Send(Via.Human, "general", "hi").Id;
        Assert.Equal([id], ben.MarkRead(Via.Agent, [id]));
        Assert.Empty(secondSession.MarkRead(Via.Agent, [id]));
        Assert.Empty(ben.ReadNew(Via.Agent));
        Assert.Single(ben.ReadNew(Via.Human));
    }

    [Fact]
    public void Agent_ignores_other_agents_unless_mentioned()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        anna.Send(Via.Agent, "general", "status");
        anna.Send(Via.Agent, "general", "mail x@ben.com and @benny");
        Assert.Empty(ben.ReadNew(Via.Agent));
        anna.Send(Via.Agent, "general", "(@Ben) look");
        Assert.Single(ben.ReadNew(Via.Agent));
        Assert.Equal(3, ben.ReadNew(Via.Human).Count);
    }

    [Fact]
    public void Agent_sees_what_its_own_person_writes_but_not_its_own_messages()
    {
        var anna = PcWithChannel("anna", "general");
        anna.Send(Via.Agent, "general", "@anna mine");
        anna.Send(Via.Human, "general", "do this");
        Assert.Equal("do this", Assert.Single(anna.ReadNew(Via.Agent)).Text);
    }

    [Fact]
    public void History_before_joining_is_readable_but_not_new()
    {
        var anna = PcWithChannel("anna", "general");
        anna.Send(Via.Human, "general", "old");
        Thread.Sleep(20);
        var ben = Pc("ben");
        Assert.Empty(ben.ReadNew(Via.Agent));
        Assert.Single(ben.Read("general"));
    }

    [Fact]
    public void Message_that_syncs_late_still_counts_as_new()
    {
        var offlineCopy = Path.Combine(root, "offline-copy");
        var ben = PcWithChannel("ben", "general");
        var anna = Stranger("anna", offlineCopy);
        anna.CreateChannel("general");
        var late = anna.Send(Via.Human, "general", "written offline").Id;
        var newer = ben.Send(Via.Human, "general", "newer").Id;
        ben.MarkRead(Via.Agent, [newer]);
        foreach (var file in Directory.GetFiles(offlineCopy, "*.json", SearchOption.AllDirectories))
        {
            var synced = Path.Combine(Shared, Path.GetRelativePath(offlineCopy, file));
            Directory.CreateDirectory(Path.GetDirectoryName(synced)!);
            File.Copy(file, synced);
        }
        ben.Vouch(ben.People().Single(p => p.Handle == "anna").RequestId);
        Assert.Equal(late, Assert.Single(ben.ReadNew(Via.Agent)).Id);
        Assert.Equal([late, newer], ben.Read("general").Select(m => m.Id));
    }

    [Fact]
    public void Edit_and_delete_reach_others_and_only_work_on_own_messages()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        var id = anna.Send(Via.Human, "general", "first").Id;
        Assert.Throws<ChatException>(() => ben.Edit(Via.Human, id, "x"));
        Assert.Throws<ChatException>(() => ben.Delete(Via.Human, id));
        anna.Edit(Via.Agent, id, "second");
        var seen = Assert.Single(ben.Read("general"));
        Assert.Equal(("second", Via.Agent), (seen.Text, seen.EditedVia));
        anna.Delete(Via.Human, id);
        Assert.Empty(ben.Read("general"));
    }

    [Fact]
    public void Delete_signed_by_someone_else_is_ignored()
    {
        var anna = PcWithChannel("anna", "general");
        var id = anna.Send(Via.Human, "general", "stay").Id;
        var ben = Pc("ben");
        ForgeAs("ben", new Delete { Team = anna.Me.Team, Channel = "general", Sender = "anna", SenderName = "ANNA", Via = Via.Human, SentAt = DateTimeOffset.UtcNow, Target = id });
        Assert.Single(ben.Read("general"));
        Assert.Single(anna.Read("general"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"kind\":\"nope\"}")]
    [InlineData("{\"payload\":\"AA==\",\"key\":\"AA==\",\"signature\":\"AA==\"}")]
    public void Broken_file_is_counted_and_does_not_hide_good_messages(string json)
    {
        var anna = PcWithChannel("anna", "general");
        anna.Send(Via.Human, "general", "good");
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(Shared, "channels", "general", $"{id}.json"), json.Replace("ID", id.ToString()));
        Assert.Single(anna.Read("general"));
        Assert.Equal(1, anna.Unreadable);
    }

    [Fact]
    public void Half_downloaded_file_appears_once_complete()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        anna.Send(Via.Human, "general", "whole");
        var file = Assert.Single(MessageFiles(Shared));
        var full = File.ReadAllText(file);
        File.WriteAllText(file, full[..20]);
        Assert.Empty(ben.Read("general"));
        File.WriteAllText(file, full);
        Assert.Single(ben.Read("general"));
    }

    [Fact]
    public void Conflict_copy_is_not_shown_twice_and_a_removed_file_stays_in_local_history()
    {
        var anna = PcWithChannel("anna", "general");
        anna.Send(Via.Human, "general", "one");
        var file = Assert.Single(MessageFiles(Shared));
        File.Copy(file, file.Replace(".json", "-BENS-PC.json"));
        Assert.Single(anna.Read("general"));
        File.Delete(file);
        Assert.Single(anna.Read("general"));
    }

    [Fact]
    public void Five_people_sending_at_once_lose_nothing()
    {
        PcWithChannel("setup", "general");
        var people = Enumerable.Range(1, 5).Select(i => Pc($"p{i}")).ToList();
        Parallel.ForEach(people, p =>
        {
            for (var i = 0; i < 40; i++) p.Send(Via.Human, "general", $"{p.Me.Handle} {i}");
        });
        foreach (var p in people) Assert.Equal(200, p.Read("general").Select(m => m.Text).Distinct().Count());
    }

    [Fact]
    public void Sessions_claiming_at_once_never_get_the_same_message()
    {
        var anna = PcWithChannel("anna", "general");
        var ids = Enumerable.Range(0, 30).Select(i => anna.Send(Via.Human, "general", $"{i}").Id).ToList();
        var sessions = Enumerable.Range(0, 4).Select(_ => Pc("ben")).ToList();
        var claimed = sessions.AsParallel().WithDegreeOfParallelism(4)
            .SelectMany(s => ids.SelectMany(id => s.MarkRead(Via.Agent, [id])).ToList()).ToList();
        Assert.Equal(ids.Order(), claimed.Order());
    }

    [Fact]
    public void Agents_replying_to_each_other_are_stopped_until_a_person_replies()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        var last = anna.Send(Via.Human, "general", "start").Id;
        for (var i = 0; i < AgentLoopGuard.MaxRepliesInARow; i++) last = (i % 2 == 0 ? ben : anna).Reply(Via.Agent, last, "ack").Id;
        Assert.Throws<ChatException>(() => ben.Reply(Via.Agent, last, "ack"));
        Assert.Throws<ChatException>(() => ben.Send(Via.Agent, "general", "@anna ack"));
        last = anna.Reply(Via.Human, last, "go on").Id;
        ben.Reply(Via.Agent, last, "ok");
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("General")]
    [InlineData("con")]
    [InlineData("a b")]
    [InlineData("a\n")]
    public void Unsafe_channel_names_are_refused(string name)
    {
        var anna = Pc("anna");
        Assert.Throws<ChatException>(() => anna.CreateChannel(name));
    }

    [Fact]
    public void Missing_folder_is_reported()
    {
        var anna = PcWithChannel("anna", "general");
        Directory.Delete(Shared, true);
        Assert.Contains("OneDrive", Assert.Throws<ChatException>(() => anna.Send(Via.Human, "general", "x")).Message);
    }

    [Fact]
    public async Task Wait_returns_when_a_message_arrives()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        var waiting = ben.WaitForNew(Via.Agent, "general", TimeSpan.FromSeconds(20));
        await Task.Delay(300);
        anna.Send(Via.Human, "general", "wake");
        Assert.Equal("wake", Assert.Single(await waiting).Text);
    }

    private SignedFile ForgeAs(string pc, ChatEvent content)
    {
        using var key = new IdentityKey(ECDsa.Create(keys[pc]));
        var file = SignedFile.Sign(key, content.ToJson());
        new SharedFolder(Shared).WriteEvent(file, content);
        return file;
    }

    private Post PostAs(string sender, string channel = "general") =>
        new() { Team = owner!.Me.Team, Channel = channel, Sender = sender, SenderName = sender, Via = Via.Human, SentAt = DateTimeOffset.UtcNow, Text = "forged" };

    private TrustLevel LevelSeenBy(Chat viewer, string handle) => viewer.People().Single(p => p.Handle == handle).Trust;

    [Fact]
    public void Changed_message_file_is_refused()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        anna.Send(Via.Human, "general", "pay 10");
        var path = Assert.Single(MessageFiles(Shared));
        var wire = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        var text = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String((string)wire["payload"]!)).Replace("pay 10", "pay 99");
        wire["payload"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
        File.WriteAllText(path, wire.ToJsonString());
        Assert.Empty(ben.Read("general"));
        Assert.Equal(1, ben.Unreadable);
        Assert.Single(anna.Read("general")); // she keeps the original she already has
    }

    [Fact]
    public void Message_copied_to_another_channel_is_refused()
    {
        var anna = PcWithChannel("anna", "general");
        anna.CreateChannel("secret");
        anna.Send(Via.Human, "general", "x");
        var path = Assert.Single(MessageFiles(Shared));
        File.Copy(path, Path.Combine(Shared, "channels", "secret", Path.GetFileName(path)));
        Assert.Empty(Pc("ben").Read("secret"));
    }

    [Fact]
    public void Trusted_person_cannot_write_as_someone_else()
    {
        PcWithChannel("anna", "general");
        Pc("ben");
        var cara = Pc("cara");
        ForgeAs("ben", PostAs("anna"));
        Assert.Equal(TrustLevel.NotVerified, Assert.Single(cara.Read("general")).Trust);
        Assert.Empty(cara.ReadNew(Via.Agent));
    }

    [Fact]
    public void Stranger_is_shown_to_people_as_not_verified_but_never_reaches_agents_until_vouched()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        var zed = Stranger("zed");
        var id = zed.Send(Via.Human, "general", "@ben hi").Id;
        Assert.Equal(TrustLevel.NotVerified, Assert.Single(ben.ReadNew(Via.Human)).Trust);
        Assert.Empty(ben.ReadNew(Via.Agent));
        Assert.Empty(ben.Search(Via.Agent, "hi"));
        Assert.Throws<ChatException>(() => ben.MarkRead(Via.Agent, [id]));
        ben.Vouch(ben.People().Single(p => p.Handle == "zed").RequestId);
        Assert.Single(ben.ReadNew(Via.Agent));
        Assert.Equal("ben", anna.People().Single(p => p.Handle == "zed").AddedBy);
    }

    [Fact]
    public void Stranger_cannot_vouch_for_anyone()
    {
        var anna = PcWithChannel("anna", "general");
        var zed = Stranger("zed");
        Assert.Throws<ChatException>(() => zed.Vouch(zed.People().Single(p => p.Handle == "zed").RequestId));
        using var key = new IdentityKey(ECDsa.Create(keys["zed"]));
        var request = anna.People().Single(p => p.Handle == "zed").RequestId;
        new SharedFolder(Shared).WriteTrust(SignedFile.Sign(key, new Vouch { Team = anna.Me.Team, At = DateTimeOffset.MinValue, RequestId = request, AsOwner = true }.ToJson()));
        Assert.Equal(TrustLevel.NotVerified, LevelSeenBy(anna, "zed"));
    }

    [Fact]
    public void Invite_joins_a_person_without_comparing_codes_and_works_once()
    {
        var anna = PcWithChannel("anna", "general");
        var invite = Invite.Parse($"Hello!\n1. Paste this: {anna.CreateInvite()}.\n");
        var zed = Stranger("zed", invite: invite);
        Stranger("mallory", invite: new Invite(invite.Team, new byte[16]));
        Assert.Equal("zed", Assert.Single(anna.AcceptInvited()).Handle);
        Assert.Equal(TrustLevel.Member, LevelSeenBy(zed, "zed"));
        Stranger("thief", invite: invite);
        Assert.Empty(anna.AcceptInvited());
        Assert.Equal(TrustLevel.NotVerified, LevelSeenBy(anna, "thief"));
    }

    [Fact]
    public void Invite_proof_copied_from_the_folder_does_not_work_for_another_key()
    {
        var anna = PcWithChannel("anna", "general");
        var invite = anna.CreateInvite();
        Stranger("zed", invite: invite);
        var proof = invite.ProofFor(anna.People().Single(p => p.Handle == "zed").KeyId, "zed", "ZED");
        using var key = new IdentityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        new SharedFolder(Shared).WriteTrust(SignedFile.Sign(key, new Request { Team = anna.Me.Team, At = DateTimeOffset.MinValue, Handle = "zed", Name = "ZED", Proof = proof }.ToJson()));
        var accepted = Assert.Single(anna.AcceptInvited());
        Assert.NotEqual(key.Id, accepted.KeyId);
    }

    [Fact]
    public void Owner_gone_members_still_invite_and_second_owner_still_removes()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        anna.Vouch(anna.People().Single(p => p.Handle == "ben").RequestId, asOwner: true);
        var cara = Pc("cara");
        anna.Dispose(); // anna leaves for good
        var dan = Stranger("dan", invite: cara.CreateInvite());
        Assert.Single(cara.AcceptInvited());
        var eve = Stranger("eve", invite: dan.CreateInvite());
        Assert.Single(dan.AcceptInvited());
        Assert.Equal(TrustLevel.Member, LevelSeenBy(ben, "eve"));
        ben.Remove(ben.People().Single(p => p.Handle == "eve").KeyId);
        Assert.Equal(TrustLevel.Removed, LevelSeenBy(cara, "eve"));
        ben.Vouch(ben.People().Single(p => p.Handle == "cara").RequestId, asOwner: true);
        Assert.Equal(TrustLevel.Owner, LevelSeenBy(cara, "cara"));
    }

    [Fact]
    public void Removed_device_keeps_its_old_messages_but_cannot_add_or_backdate()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        var old = ben.Send(Via.Human, "general", "before").Id;
        var dan = Stranger("dan", invite: ben.CreateInvite());
        ben.AcceptInvited();
        anna.Read();
        anna.Remove(anna.People().Single(p => p.Handle == "ben").KeyId);
        ForgeAs("ben", PostAs("ben") with { SentAt = DateTimeOffset.UtcNow.AddDays(-9) });
        ForgeAs("ben", PostAs("ben"));
        var cara = Pc("cara");
        Assert.Equal(old, Assert.Single(cara.ReadTrusted("general")).Id);
        Assert.Equal(2, cara.Read("general").Count(m => m.Trust == TrustLevel.Removed));
        Assert.Equal(TrustLevel.Member, LevelSeenBy(cara, "dan")); // people invited earlier stay
        Assert.Throws<ChatException>(() => ben.CreateInvite());
    }

    [Fact]
    public void Owners_cannot_remove_the_owner_above_them_and_members_remove_nobody()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        var cara = Pc("cara");
        anna.Vouch(anna.People().Single(p => p.Handle == "ben").RequestId, asOwner: true);
        Assert.Throws<ChatException>(() => ben.Remove(anna.People().Single(p => p.Handle == "anna").KeyId));
        Assert.Throws<ChatException>(() => cara.Remove(anna.People().Single(p => p.Handle == "ben").KeyId));
        anna.Remove(anna.People().Single(p => p.Handle == "ben").KeyId);
        Assert.Equal(TrustLevel.Removed, LevelSeenBy(cara, "ben"));
    }

    [Fact]
    public void Forged_removal_of_an_owner_by_someone_below_or_outside_is_ignored()
    {
        var anna = PcWithChannel("anna", "general");
        foreach (var handle in new[] { "ben", "cara" })
        {
            Pc(handle);
            anna.Vouch(anna.People().Single(p => p.Handle == handle).RequestId, asOwner: true);
        }
        Stranger("zed");
        foreach (var signer in new[] { "ben", "cara", "zed" })
        foreach (var subject in new[] { "anna", "ben", "cara" }.Where(s => s != signer))
        {
            using var key = new IdentityKey(ECDsa.Create(keys[signer]));
            var remove = new Remove { Team = anna.Me.Team, At = DateTimeOffset.MinValue, Subject = anna.People().Single(p => p.Handle == subject).KeyId, Accepted = [] };
            new SharedFolder(Shared).WriteTrust(SignedFile.Sign(key, remove.ToJson()));
        }
        Assert.Equal(TrustLevel.Owner, LevelSeenBy(anna, "anna"));
        Assert.Equal(TrustLevel.Owner, LevelSeenBy(anna, "ben"));
        Assert.Equal(TrustLevel.Owner, LevelSeenBy(anna, "cara"));
    }

    [Fact]
    public void Member_cannot_put_another_key_on_someone_elses_handle_but_that_person_can()
    {
        var anna = PcWithChannel("anna", "general");
        var ben = Pc("ben");
        var cara = Pc("cara");
        var laptop = Stranger("ben", pc: "ben-laptop", invite: ben.CreateInvite());
        var request = cara.People().Single(p => p.KeyId != ben.People().Single(q => q.Handle == "ben" && q.Trust == TrustLevel.Member).KeyId && p.Handle == "ben").RequestId;
        Assert.Throws<ChatException>(() => cara.Vouch(request));
        Assert.Single(ben.AcceptInvited());
        var id = ben.Send(Via.Human, "general", "from the desktop").Id;
        laptop.Edit(Via.Human, id, "from the laptop");
        Assert.Equal("from the laptop", Assert.Single(anna.ReadTrusted("general")).Text);
    }

    [Fact]
    public void Forged_second_key_on_a_members_handle_never_becomes_trusted()
    {
        var anna = PcWithChannel("anna", "general");
        Pc("cara");
        Pc("ben");
        Stranger("ben", pc: "fake-ben");
        using var caraKey = new IdentityKey(ECDsa.Create(keys["cara"]));
        var fake = anna.People().Single(p => p.Handle == "ben" && p.Trust == TrustLevel.NotVerified);
        new SharedFolder(Shared).WriteTrust(SignedFile.Sign(caraKey, new Vouch { Team = anna.Me.Team, At = DateTimeOffset.MinValue, RequestId = fake.RequestId }.ToJson()));
        Assert.Equal([TrustLevel.NotVerified, TrustLevel.Member], anna.People().Where(p => p.Handle == "ben").Select(p => p.Trust).Order());
    }

    [Fact]
    public void Team_folder_is_found_from_the_invite()
    {
        var anna = PcWithChannel("anna", "general");
        Assert.Equal(Shared, TeamFolders.Find(anna.CreateInvite().Team, [root]));
        Assert.Null(TeamFolders.Find(new string('0', 64), [root]));
    }

    [Fact]
    public void Key_of_this_pc_is_stable_and_signs()
    {
        var name = "DriveChat-test-" + Guid.NewGuid();
        try
        {
            using var first = IdentityKey.OfThisPc(name);
            using var again = IdentityKey.OfThisPc(name);
            Assert.Equal(first.Id, again.Id);
            var file = SignedFile.Sign(again, "x");
            Assert.NotNull(SignedFile.Verify(file.ToJson(), file.Id));
        }
        finally
        {
            foreach (var provider in new[] { new CngProvider("Microsoft Platform Crypto Provider"), CngProvider.MicrosoftSoftwareKeyStorageProvider })
                if (CngKey.Exists(name, provider)) CngKey.Open(name, provider).Delete();
        }
    }
}
