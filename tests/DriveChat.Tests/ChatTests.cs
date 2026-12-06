using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DriveChat.Cli;
using DriveChat.Core;
using ModelContextProtocol;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DriveChat.Tests;

public sealed partial class ChatTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("drivechat-").FullName;
    private readonly List<IDisposable> opened = [];
    private readonly Dictionary<string, ECParameters> keys = [];
    private Chat? founder;

    private string Shared => Path.Combine(root, "shared");

    /// <summary>An approved person's PC, with its own local state.</summary>
    private Chat Pc(string handle)
    {
        var chat = Stranger(handle);
        if (chat.Me() is null) founder!.Approve(founder.People().Single(p => p.Handle == handle).RequestId);
        return chat;
    }

    /// <summary>A PC that asked to join. The first one starts the chat and needs no approval.</summary>
    private Chat Stranger(string handle, string? folder = null, string? pc = null)
    {
        UsePc(pc ?? handle);
        Directory.CreateDirectory(folder ?? Shared);
        using var key = KeyOf(pc ?? handle);
        var settings = Settings.Create(handle.ToUpperInvariant());
        // Someone who forges needs no permission from DriveChat to use a name.
        settings = founder is null ? settings.WithChat(folder ?? Shared, key, startNew: true).Settings : settings with { Chats = [new ChatPlace(folder ?? Shared, new SharedFolder(folder ?? Shared).FindTeam()!)] };
        var chat = new Chat(settings, settings.Chats[0], KeyOf(pc ?? handle));
        opened.Add(chat);
        founder ??= chat;
        chat.AskToJoin();
        return chat;
    }

    private void UsePc(string pc) => Environment.SetEnvironmentVariable("DRIVECHAT_HOME", Path.Combine(root, "home-" + pc));

    private IdentityKey KeyOf(string pc)
    {
        if (!keys.TryGetValue(pc, out var parameters))
        {
            using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            keys[pc] = parameters = fresh.ExportParameters(true);
        }
        return new IdentityKey(ECDsa.Create(parameters));
    }

    private static string[] MessageFiles(string folder) =>
        Directory.GetFiles(Path.Combine(folder, "channels"), "*.json", SearchOption.AllDirectories);

    private Guid ForgeAs(string pc, ChatEvent content)
    {
        using var key = KeyOf(pc);
        var file = SignedFile.Sign(key, content.ToJson());
        new SharedFolder(Shared).WriteEvent(file, content);
        return file.Id;
    }

    private void ForgeAs(string pc, Statement content)
    {
        using var key = KeyOf(pc);
        new SharedFolder(Shared).WriteTrust(SignedFile.Sign(key, content.ToJson()));
    }

    private Post PostAs(string sender) =>
        new() { Team = founder!.Place.Team, Channel = "general", Sender = sender, Via = Via.Human, SentAt = DateTimeOffset.UtcNow, Text = "forged" };

    private static Guid RequestOf(Chat viewer, string handle) => viewer.People().Single(p => p.Handle == handle && !p.IsApproved).RequestId;

    public void Dispose()
    {
        opened.ForEach(c => c.Dispose());
        Environment.SetEnvironmentVariable("DRIVECHAT_HOME", null);
        Directory.Delete(root, true);
    }

    // Writing and reading

    [Fact]
    public void Another_pc_discovers_the_channel_and_reads_the_message()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        anna.CreateChannel("pull-requests");
        anna.Send(Via.Human, "pull-requests", "zażółć https://dev.azure.com/o/p/_git/r/pullrequest/1");
        Assert.Equal(["general", "pull-requests"], ben.Channels());
        var message = Assert.Single(ben.ReadNew(Via.Agent));
        Assert.Equal(("anna", "ANNA", "zażółć https://dev.azure.com/o/p/_git/r/pullrequest/1"), (message.Sender, message.SenderName, message.Text));
    }

    [Fact]
    public void Person_and_agent_have_separate_read_marks_and_one_session_gets_each_message()
    {
        var anna = Pc("anna");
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
        var anna = Pc("anna");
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
        var anna = Pc("anna");
        anna.Send(Via.Agent, "general", "@anna mine");
        anna.Send(Via.Human, "general", "do this");
        Assert.Equal("do this", Assert.Single(anna.ReadNew(Via.Agent)).Text);
    }

    [Fact]
    public void History_before_joining_is_readable_but_not_new()
    {
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "old");
        Thread.Sleep(20);
        var ben = Pc("ben");
        Assert.Empty(ben.ReadNew(Via.Agent));
        Assert.Single(ben.Read("general"));
    }

    [Fact]
    public void Message_that_syncs_late_still_counts_as_new()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var late = anna.Send(Via.Human, "general", "written offline").Id;
        var file = Assert.Single(MessageFiles(Shared));
        File.Move(file, Path.Combine(root, "not-synced-yet"));
        var newer = ben.Send(Via.Human, "general", "newer").Id;
        ben.MarkRead(Via.Agent, [newer]);
        File.Move(Path.Combine(root, "not-synced-yet"), file);
        Assert.Equal(late, Assert.Single(ben.ReadNew(Via.Agent)).Id);
        Assert.Equal([late, newer], ben.Read("general").Select(m => m.Id));
    }

    [Fact]
    public void Edits_reach_others_and_only_work_on_own_messages()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var id = anna.Send(Via.Human, "general", "first").Id;
        Assert.Throws<ChatException>(() => ben.Edit(Via.Human, id, "x"));
        anna.Edit(Via.Agent, id, "second");
        var seen = Assert.Single(ben.Read("general"));
        Assert.Equal(("second", Via.Agent), (seen.Text, seen.EditedVia));
    }

    [Fact]
    public void A_message_can_be_edited_only_in_its_first_minutes()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var sentAt = DateTimeOffset.UtcNow - Message.EditWindow - TimeSpan.FromMinutes(1);
        var id = ForgeAs("anna", PostAs("anna") with { SentAt = sentAt, Text = "first" });

        Assert.Contains("Too late", Assert.Throws<ChatException>(() => anna.Edit(Via.Human, id, "second")).Message);
        ForgeAs("anna", new Edit { Team = anna.Place.Team, Channel = "general", Sender = "anna", Via = Via.Human, SentAt = sentAt + Message.EditWindow + TimeSpan.FromSeconds(1), Target = id, Text = "late" });
        ForgeAs("anna", new Edit { Team = anna.Place.Team, Channel = "general", Sender = "anna", Via = Via.Human, SentAt = sentAt + Message.EditWindow, Target = id, Text = "in time" });

        Assert.Equal("in time", Assert.Single(ben.Read("general")).Text);
    }

    [Fact]
    public void Same_text_twice_is_two_messages()
    {
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "ok");
        anna.Send(Via.Human, "general", "ok");
        Assert.Equal(2, anna.Read("general").Count);
    }

    [Fact]
    public void Five_people_sending_at_once_lose_nothing()
    {
        var people = Enumerable.Range(1, 5).Select(i => Pc($"p{i}")).ToList();
        Parallel.ForEach(people, p =>
        {
            for (var i = 0; i < 40; i++) p.Send(Via.Human, "general", $"{p.Me()!.Value.Handle} {i}");
        });
        foreach (var p in people) Assert.Equal(200, p.Read("general").Select(m => m.Text).Distinct().Count());
    }

    [Fact]
    public void Sessions_claiming_at_once_never_get_the_same_message()
    {
        var anna = Pc("anna");
        var sessions = Enumerable.Range(0, 4).Select(_ => Pc("ben")).ToList();
        var ids = Enumerable.Range(0, 30).Select(i => anna.Send(Via.Human, "general", $"{i}").Id).ToList();
        var claimed = sessions.AsParallel().WithDegreeOfParallelism(4)
            .SelectMany(s => ids.SelectMany(id => s.MarkRead(Via.Agent, [id])).ToList()).ToList();
        Assert.Equal(ids.Order(), claimed.Order());
    }

    [Fact]
    public void Agents_replying_to_each_other_are_stopped_until_a_person_replies()
    {
        var anna = Pc("anna");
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

    // Broken and changed files

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"kind\":\"nope\"}")]
    [InlineData("{\"payload\":\"AA==\",\"key\":\"AA==\",\"signature\":\"AA==\"}")]
    public void Broken_file_is_counted_and_does_not_hide_good_messages(string json)
    {
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "good");
        File.WriteAllText(Path.Combine(Shared, "channels", "general", $"{Guid.NewGuid()}.json"), json);
        Assert.Single(anna.Read("general"));
        Assert.Equal(1, anna.Unreadable);
    }

    [Theory]
    [InlineData("{\"kind\":\"post\"}")]
    [InlineData("{\"kind\":\"post\",\"team\":\"T\",\"channel\":\"general\",\"sender\":null,\"via\":\"human\",\"sentAt\":\"2026-01-01T00:00:00Z\",\"text\":\"x\"}")]
    [InlineData("{\"kind\":\"post\",\"team\":\"T\",\"channel\":\"../x\",\"sender\":\"anna\",\"via\":\"human\",\"sentAt\":\"2026-01-01T00:00:00Z\",\"text\":\"x\"}")]
    [InlineData("{\"kind\":\"post\",\"team\":\"T\",\"channel\":\"general\",\"sender\":\"anna\",\"via\":7,\"sentAt\":\"2026-01-01T00:00:00Z\",\"text\":\"x\"}")]
    [InlineData("{\"kind\":\"post\",\"team\":\"other\",\"channel\":\"general\",\"sender\":\"anna\",\"via\":\"human\",\"sentAt\":\"2026-01-01T00:00:00Z\",\"text\":\"x\"}")]
    public void Signed_nonsense_is_refused(string payload)
    {
        var anna = Pc("anna");
        using var key = KeyOf("anna");
        var file = SignedFile.Sign(key, payload.Replace("\"T\"", $"\"{anna.Place.Team}\""));
        File.WriteAllText(Path.Combine(Shared, "channels", "general", $"{file.Id}.json"), file.ToJson());
        Assert.Empty(anna.Read("general"));
        Assert.Equal(1, anna.Unreadable);
    }

    [Fact]
    public void Half_downloaded_file_appears_once_complete()
    {
        var anna = Pc("anna");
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
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "one");
        var file = Assert.Single(MessageFiles(Shared));
        File.Copy(file, file.Replace(".json", "-BENS-PC.json"));
        Assert.Single(anna.Read("general"));
        File.Delete(file);
        Assert.Single(anna.Read("general"));
    }

    [Fact]
    public void Changed_message_file_is_refused()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        anna.Send(Via.Human, "general", "pay 10");
        var path = Assert.Single(MessageFiles(Shared));
        var wire = JsonNode.Parse(File.ReadAllText(path))!;
        var changed = Encoding.UTF8.GetString(Convert.FromBase64String((string)wire["payload"]!)).Replace("pay 10", "pay 99");
        wire["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(changed));
        File.WriteAllText(path, wire.ToJsonString());
        Assert.Empty(ben.Read("general"));
        Assert.Equal(1, ben.Unreadable);
        Assert.Single(anna.Read("general")); // she keeps the original she already has
    }

    [Fact]
    public void Changed_message_under_its_own_new_id_is_refused()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        anna.Send(Via.Human, "general", "pay 10");
        var path = Assert.Single(MessageFiles(Shared));
        var wire = JsonNode.Parse(File.ReadAllText(path))!;
        var changed = Encoding.UTF8.GetString(Convert.FromBase64String((string)wire["payload"]!)).Replace("pay 10", "pay 99");
        wire["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(changed));
        var id = SignedFile.ParseOwnCache(wire.ToJsonString())!.Id;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, $"{id}.json"), wire.ToJsonString());
        Assert.Equal("pay 10", Assert.Single(ben.Read("general")).Text);
    }

    [Fact]
    public void Message_copied_to_another_channel_stays_in_its_own()
    {
        var anna = Pc("anna");
        anna.CreateChannel("secret");
        anna.Send(Via.Human, "general", "x");
        var path = Assert.Single(MessageFiles(Shared));
        File.Copy(path, Path.Combine(Shared, "channels", "secret", Path.GetFileName(path)));
        var ben = Pc("ben");
        Assert.Empty(ben.Read("secret"));
        Assert.Single(ben.Read("general"));
    }

    // Joining and approval

    [Fact]
    public void Not_approved_person_sees_nothing_and_is_not_seen()
    {
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "secret");
        var zed = Stranger("zed");
        Assert.Null(zed.Me());
        Assert.Throws<ChatException>(() => zed.Read());
        Assert.Throws<ChatException>(() => zed.Channels());
        Assert.Throws<ChatException>(() => zed.Send(Via.Human, "general", "hi"));
        ForgeAs("zed", PostAs("zed"));
        Assert.Equal("secret", Assert.Single(anna.Read()).Text);
    }

    [Fact]
    public void Any_approved_person_can_approve_the_next_one_even_when_the_founder_is_gone()
    {
        Pc("anna");
        var ben = Pc("ben");
        founder!.Dispose();
        var cara = Stranger("cara");
        ben.Approve(RequestOf(ben, "cara"));
        var dan = Stranger("dan");
        cara.Approve(RequestOf(cara, "dan"));
        Assert.Equal("dan", dan.Me()?.Handle);
        Assert.Equal("cara", ben.People().Single(p => p.Handle == "dan").ApprovedBy);
        dan.Send(Via.Human, "general", "hello");
        Assert.Single(ben.ReadNew(Via.Agent));
    }

    [Fact]
    public void Approvals_signed_by_people_not_approved_count_for_nothing()
    {
        var anna = Pc("anna");
        var zed = Stranger("zed");
        Stranger("yan");
        Assert.Throws<ChatException>(() => zed.Approve(Guid.NewGuid()));
        foreach (var signer in new[] { "zed", "yan" })
        foreach (var subject in new[] { "zed", "yan" })
            ForgeAs(signer, new Approval { Team = anna.Place.Team, At = DateTimeOffset.MinValue, RequestId = RequestOf(anna, subject) });
        Assert.All(anna.People().Where(p => p.Handle != "anna"), p => Assert.False(p.IsApproved));
        Assert.Null(zed.Me());
    }

    [Fact]
    public void Approval_from_another_chat_does_not_count()
    {
        var anna = Pc("anna");
        var zed = Stranger("zed");
        using var key = KeyOf("anna");
        ForgeAs("anna", new Approval { Team = TeamId.New(key), At = DateTimeOffset.UtcNow, RequestId = RequestOf(anna, "zed") });
        Assert.Null(zed.Me());
    }

    [Fact]
    public void Approved_person_cannot_write_or_edit_as_someone_else()
    {
        var anna = Pc("anna");
        Pc("ben");
        var cara = Pc("cara");
        var id = anna.Send(Via.Human, "general", "stay").Id;
        ForgeAs("ben", PostAs("anna"));
        ForgeAs("ben", new Edit { Team = anna.Place.Team, Channel = "general", Sender = "anna", Via = Via.Human, SentAt = DateTimeOffset.UtcNow, Target = id, Text = "changed" });
        ForgeAs("ben", new Edit { Team = anna.Place.Team, Channel = "general", Sender = "ben", Via = Via.Human, SentAt = DateTimeOffset.UtcNow, Target = id, Text = "changed" });
        Assert.Equal("stay", Assert.Single(cara.Read("general")).Text);
    }

    [Fact]
    public void Known_handle_cannot_be_taken_over_even_with_a_backdated_approval()
    {
        Pc("anna");
        Pc("ben");
        var cara = Pc("cara");
        Stranger("ben", pc: "fake-ben");
        Assert.Throws<ChatException>(() => cara.Approve(RequestOf(cara, "ben")));
        ForgeAs("cara", new Approval { Team = cara.Place.Team, At = DateTimeOffset.MinValue, RequestId = RequestOf(cara, "ben") });
        ForgeAs("fake-ben", PostAs("ben"));
        Assert.Empty(cara.Read());
        Assert.Single(cara.People(), p => p.Handle == "ben" && p.IsApproved);
        Assert.Empty(Pc("cara").Read()); // nor after a restart
    }

    [Fact]
    public void Name_belongs_to_one_key_even_for_its_own_holder()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var other = Stranger("BEN", pc: "other");
        Assert.True(other.IsMyNameTaken());
        Assert.Contains("already used", Assert.Throws<ChatException>(() => ben.Approve(RequestOf(ben, "ben"))).Message);
        ForgeAs("ben", new Approval { Team = anna.Place.Team, At = DateTimeOffset.UtcNow, RequestId = RequestOf(ben, "ben") });
        Assert.Null(other.Me());
        Assert.Null(Stranger("cara", pc: "cara-pc").Me()); // control: waits only for approval
        anna.Approve(RequestOf(anna, "cara"));
        Assert.Contains(anna.People(), p => p.Handle == "cara" && p.IsApproved);
    }

    [Fact]
    public void Joining_under_a_taken_name_is_refused_and_leaves_no_request()
    {
        var anna = Pc("anna");
        UsePc("other");
        using var key = KeyOf("other");
        Assert.Single(Settings.Create("Zed").WithChat(Shared, key, startNew: true).Settings.Chats); // control
        Assert.Contains("already in this chat", Assert.Throws<ChatException>(() => Settings.Create("Anna").WithChat(Shared, key, startNew: true)).Message);
        Assert.Empty(anna.Waiting());
        using var own = KeyOf("anna"); // the same key, for example after a reinstall
        Assert.Single(Settings.Create("Anna").WithChat(Shared, own, startNew: true).Settings.Chats);
    }

    [Fact]
    public void Someone_waiting_under_a_name_does_not_block_a_key_already_approved_in_the_chat()
    {
        Pc("anna");
        Stranger("ben");
        using var anna = KeyOf("anna"); // approved as anna; her settings name is Ben, as set on another PC with her key file
        Assert.Single(Settings.Create("Ben").WithChat(Shared, anna, startNew: false).Settings.Chats);
    }

    [Fact]
    public void Changing_to_a_taken_name_is_refused()
    {
        var anna = Pc("anna");
        UsePc("other");
        Settings.Create("Zed", [anna.Place]).RequireFreeName(); // control
        Assert.Throws<ChatException>(() => Settings.Create("Anna", [anna.Place]).RequireFreeName());
        Directory.Move(Shared, Shared + "-gone");
        Settings.Create("Anna", [anna.Place]).RequireFreeName(); // cannot be checked now
    }

    [Fact]
    public void Check_says_what_joining_would_do_and_writes_nothing_to_the_folder()
    {
        Pc("anna");
        var empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        var photos = Directory.CreateDirectory(Path.Combine(root, "photos")).FullName;
        File.WriteAllText(Path.Combine(photos, "a.jpg"), "");
        UsePc("other");
        var before = Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories);
        Assert.Equal(new JoinCheck(null, null, "Joins the chat shared"), Settings.Check("Zed", Shared + "\\"));
        Assert.Equal(new JoinCheck(null, null, "Starts a new chat here"), Settings.Check("Zed", empty));
        Assert.Contains("other files", Settings.Check("Zed", photos).FolderProblem);
        Assert.Contains("not found", Settings.Check("Zed", Path.Combine(root, "gone")).FolderProblem);
        Assert.Contains("full path", Settings.Check("Zed", "shared").FolderProblem);
        Assert.Contains("No spaces", Settings.Check("Zed Nowak", Shared).NameProblem);
        Assert.Contains("Lukasz, not Łukasz", Settings.Check("Łukasz", Shared).NameProblem);
        Assert.NotNull(Settings.Check("Zed", "C:\\bad\0folder").FolderProblem);
        Assert.Contains("already in this chat", Settings.Check("ANNA", Shared).NameProblem);
        Assert.Null(Settings.Check("Anna", empty).NameProblem); // taken only in the other chat
        Assert.Equal(before, Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)); // not even a key
    }

    [Theory]
    [InlineData("bill", "biii")] // BILL and BIII
    [InlineData("bill", "b1ll")]
    [InlineData("bob", "b0b")]
    public void Name_that_looks_like_a_taken_one_is_taken(string name, string lookAlike)
    {
        var anna = Pc("anna");
        Pc(name);
        var fake = Stranger(lookAlike, pc: "fake");
        Assert.True(fake.IsMyNameTaken());
        Assert.Contains("already used", Assert.Throws<ChatException>(() => anna.Approve(RequestOf(anna, lookAlike))).Message);
        ForgeAs("anna", new Approval { Team = anna.Place.Team, At = DateTimeOffset.UtcNow, RequestId = RequestOf(anna, lookAlike) });
        Assert.Null(fake.Me());
    }

    [Fact]
    public void Approving_takes_exactly_the_request_that_was_shown()
    {
        var anna = Pc("anna");
        Stranger("zed");
        var shown = RequestOf(anna, "zed");
        ForgeAs("zed", new JoinRequest { Team = anna.Place.Team, At = DateTimeOffset.UtcNow, Name = "boss" });
        Assert.Throws<ChatException>(() => anna.Approve(shown));
        Assert.DoesNotContain(anna.People(), p => p.IsApproved && p.Handle != "anna");
    }

    [Fact]
    public void Ignored_request_disappears_on_that_pc_only()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        Stranger("zed");
        anna.Ignore(Assert.Single(anna.Waiting()).RequestId);
        Assert.Empty(anna.Waiting());
        Assert.Single(ben.Waiting());
    }

    [Fact]
    public void Asking_again_does_not_add_requests()
    {
        Pc("anna");
        var zed = Stranger("zed");
        var before = Directory.GetFiles(Path.Combine(Shared, "trust")).Length;
        zed.AskToJoin();
        Assert.Equal(before, Directory.GetFiles(Path.Combine(Shared, "trust")).Length);
    }

    [Fact]
    public void Waiting_key_on_two_pcs_with_two_names_asks_once_for_each()
    {
        Pc("anna");
        var desktop = Stranger("zed");
        UsePc("zed-laptop");
        var laptop = new Chat(Settings.Create("Zed2", [desktop.Place]), desktop.Place, KeyOf("zed"));
        opened.Add(laptop);
        laptop.AskToJoin();
        var before = Directory.GetFiles(Path.Combine(Shared, "trust")).Length;
        for (var round = 0; round < 3; round++)
        {
            UsePc("zed");
            desktop.AskToJoin();
            UsePc("zed-laptop");
            laptop.AskToJoin();
        }
        Assert.Equal(before, Directory.GetFiles(Path.Combine(Shared, "trust")).Length);
    }

    [Fact]
    public void Going_back_to_an_earlier_handle_asks_again()
    {
        var anna = Pc("anna");
        Stranger("zed");
        Stranger("zed-two", pc: "zed");
        Stranger("zed");
        Assert.Equal("zed", Assert.Single(anna.Waiting()).Handle);
    }

    // Chat folders

    [Fact]
    public void Missing_folder_is_not_called_full()
    {
        using var key = KeyOf("anna");
        var gone = Path.Combine(root, "gone");
        Assert.Contains("not found", Assert.Throws<ChatException>(() => Settings.Create("Anna").WithChat(gone, key, startNew: true)).Message);
    }

    [Fact]
    public void Programs_can_save_settings_at_once()
    {
        UsePc("anna");
        var settings = Settings.Create("Anna");
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 32 }, _ => settings.Save()); // busier than a real PC, so a slow disk on CI is no surprise
        Assert.Equal("anna", Settings.Load()!.Handle);
        Assert.Single(Directory.GetFiles(Settings.Home));
    }

    [Fact]
    public void Same_request_written_twice_is_one_request()
    {
        var anna = Pc("anna");
        var request = new JoinRequest { Team = anna.Place.Team, At = DateTimeOffset.UtcNow, Name = "zed" };
        ForgeAs("zed", request);
        ForgeAs("zed", request);
        Assert.Single(anna.Waiting());
    }

    [Fact]
    public void Joining_keeps_a_folder_on_this_device_that_was_set_to_online_only()
    {
        Pc("anna");
        var channels = Path.Combine(Shared, "channels");
        File.SetAttributes(channels, File.GetAttributes(channels) | (FileAttributes)0x00100000);
        new SharedFolder(Shared).KeepOnThisDevice();
        Assert.Equal((FileAttributes)0x00080000, File.GetAttributes(channels) & (FileAttributes)0x00180000);
    }

    [Fact]
    public void Folder_with_other_files_is_refused_and_left_alone()
    {
        UsePc("anna");
        Directory.CreateDirectory(Shared);
        File.WriteAllText(Path.Combine(Shared, "report.docx"), "mine");
        using var key = KeyOf("anna");
        Assert.Throws<ChatException>(() => Settings.Create("Anna").WithChat(Shared, key, startNew: true));
        Assert.Single(Directory.GetFileSystemEntries(Shared));
    }

    [Fact]
    public void Empty_folder_becomes_a_chat_only_on_request()
    {
        UsePc("anna");
        Directory.CreateDirectory(Shared);
        using var key = KeyOf("anna");
        var settings = Settings.Create("Anna");
        Assert.Throws<ChatException>(() => settings.WithChat(Shared, key, startNew: false));
        Assert.Empty(Directory.GetFileSystemEntries(Shared));
        Assert.Single(settings.WithChat(Shared, key, startNew: true).Settings.Chats);
    }

    [Fact]
    public void Folder_swapped_for_another_chat_is_noticed()
    {
        var anna = Pc("anna");
        File.WriteAllText(Path.Combine(Shared, "trust", "team.txt"), $"{new string('a', 64)}-{Guid.NewGuid():N}");
        Assert.Contains("different chat", Assert.Throws<ChatException>(() => anna.Read()).Message);
    }

    [Fact]
    public void Moved_chat_is_found_again_with_its_read_marks()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var id = anna.Send(Via.Human, "general", "x").Id;
        ben.MarkRead(Via.Agent, [id]);
        var moved = Path.Combine(root, "moved");
        Directory.Move(Shared, moved);
        UsePc("ben");
        using var key = KeyOf("ben");
        var settings = Settings.Create("Ben", [ben.Place]).WithChat(moved, key, startNew: false).Settings;
        using var again = new Chat(settings, Assert.Single(settings.Chats), KeyOf("ben"));
        Assert.Single(again.Read());
        Assert.Empty(again.ReadNew(Via.Agent));
    }

    [Fact]
    public void Chat_that_is_still_downloading_is_not_replaced_by_a_new_one()
    {
        Pc("anna");
        File.Delete(Path.Combine(Shared, "trust", "team.txt"));
        using var key = KeyOf("ben");
        Assert.Contains("downloading", Assert.Throws<ChatException>(() => Settings.Create("Ben").WithChat(Shared, key, startNew: true)).Message);
    }

    [Fact]
    public void Missing_folder_is_reported()
    {
        var anna = Pc("anna");
        Directory.Delete(Shared, true);
        Assert.Contains("cloud storage", Assert.Throws<ChatException>(() => anna.Send(Via.Human, "general", "x")).Message);
    }

    // Several chats

    private ChatList TwoChats(out Settings settings)
    {
        UsePc("anna");
        settings = Settings.Create("Anna");
        foreach (var name in new[] { "team", "private" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            using var key = KeyOf("anna");
            settings = settings.WithChat(folder, key, startNew: true).Settings;
        }
        var list = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(list);
        foreach (var chat in list.All) chat.AskToJoin();
        return list;
    }

    private static Chat Titled(ChatList chats, string title) => chats.All.Single(c => c.Title == title);

    [Fact]
    public void An_agent_names_a_chat_by_its_id_which_no_other_chat_takes_over()
    {
        UsePc("anna");
        var settings = Settings.Create("Anna");
        foreach (var parent in new[] { "a", "b" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, parent, "team")).FullName;
            using var key = KeyOf("anna");
            settings = settings.WithChat(folder, key, startNew: true).Settings;
        }
        var removed = settings.Chats[0];
        var chats = new ChatList(settings.WithoutChat(removed), () => KeyOf("anna"));
        opened.Add(chats);

        var left = Assert.Single(chats.All);
        Assert.Equal("team", left.Title); // the title the removed chat had
        Assert.Equal(settings.Chats[1].Id, left.Id);
        Assert.Throws<ChatException>(() => chats.WithId(removed.Id));
        Assert.Same(left, chats.WithId(left.Id));
    }

    [Fact]
    public void A_page_of_one_chat_refuses_a_before_from_another()
    {
        UsePc("anna");
        var settings = Settings.Create("Anna");
        using (var key = Settings.OpenKey())
            foreach (var name in new[] { "team", "private" })
                settings = settings.WithChat(Directory.CreateDirectory(Path.Combine(root, name)).FullName, key, startNew: true).Settings;
        settings.Save();
        var chats = new ChatList(settings);
        opened.Add(chats);
        foreach (var chat in chats.All) chat.AskToJoin();
        var elsewhere = Titled(chats, "private").Send(Via.Human, "general", "elsewhere").Id;
        Titled(chats, "team").Send(Via.Human, "general", "here");
        using var live = new LiveChats();

        Assert.Contains("not in this chat", Assert.Throws<McpException>(() => new ChatTools(live).Read(chat: Titled(chats, "team").Id, before: elsewhere.ToString())).Message);
    }

    [Fact]
    public void Chats_are_separate_but_one_agent_call_covers_all()
    {
        var chats = TwoChats(out _);
        Titled(chats, "private").CreateChannel("secret");
        chats.ForChannel(null, "secret").Send(Via.Human, "secret", "only here");
        chats.ForChannel(Titled(chats, "team").Id, "general").Send(Via.Human, "general", "to the team");
        Assert.Throws<ChatException>(() => chats.ForChannel(null, "general")); // both have it
        Assert.Equal(["private", "team"], chats.Read(null, null, (c, ch) => c.ReadNew(Via.Agent, ch)).Select(m => m.Chat));
        Assert.Equal("only here", Assert.Single(chats.Read(null, "secret", (c, ch) => c.Read(ch))).Text);
        Assert.Throws<ChatException>(() => chats.Read(null, "nope", (c, ch) => c.Read(ch)));
    }

    [Fact]
    public void Claiming_works_across_chats_and_a_wrong_id_claims_nothing()
    {
        var chats = TwoChats(out _);
        var ids = chats.All.Select(c => c.Send(Via.Human, "general", "x").Id).ToList();
        Assert.Throws<ChatException>(() => chats.MarkRead(Via.Agent, [.. ids, Guid.NewGuid()]));
        Assert.Equal(ids.Order(), chats.MarkRead(Via.Agent, ids).Order());
    }

    [Fact]
    public void One_missing_chat_does_not_stop_the_others()
    {
        var chats = TwoChats(out _);
        Titled(chats, "team").Send(Via.Human, "general", "still here");
        Directory.Delete(Path.Combine(root, "private"), true);
        Assert.Equal([ChatStatus.Ready, ChatStatus.Unavailable], chats.Summaries().Select(s => s.Status));
        Assert.Single(chats.Read(null, null, (c, ch) => c.Read(ch)));
    }

    [Fact]
    public void Settings_survive_a_restart_and_a_chat_can_be_removed()
    {
        TwoChats(out var settings);
        settings.Save();
        var loaded = Settings.Load()!;
        Assert.Equal(settings.Chats, loaded.Chats);
        Assert.Equal("private", loaded.TitleOf(Assert.Single(loaded.WithoutChat(loaded.Chats[0]).Chats)));
    }

    [Fact]
    public async Task Wait_returns_when_a_message_arrives()
    {
        var chats = TwoChats(out _);
        var waiting = chats.WaitForNew(Via.Agent, null, "general", TimeSpan.FromSeconds(20));
        await Task.Delay(300);
        Titled(chats, "private").Send(Via.Human, "general", "wake");
        Assert.Equal("wake", Assert.Single(await waiting).Text);
    }

    [Theory]
    [InlineData("Anna\nZed Nowak (@zed)")]
    [InlineData("Anna\u202Edez")]
    [InlineData("Zed Nowak")]
    [InlineData("\u212Arzysztof")] // the Kelvin sign becomes a plain k in lowercase
    [InlineData("Con")]
    [InlineData("-zed")]
    [InlineData("a23456789012345678901234567890123456789012")]
    public void Names_that_are_disguised_or_cannot_be_mentioned_are_refused(string name)
    {
        var anna = Pc("anna");
        Assert.Throws<ChatException>(() => Settings.Create(name));
        ForgeAs("zed", new JoinRequest { Team = anna.Place.Team, At = DateTimeOffset.UtcNow, Name = name });
        Assert.Empty(anna.Waiting());
    }

    [Fact]
    public void Another_key_is_never_used_silently()
    {
        var settings = ChatsIn("team");
        string first;
        using (var key = Settings.OpenKey()) first = key.Id;
        using (var key = Settings.OpenKey()) Assert.Equal(first, key.Id); // control
        settings.Save();
        var path = Path.Combine(Settings.Home, "key.bin");
        File.WriteAllText(path, "AAAA");
        Assert.Contains("key", Assert.Throws<ChatException>(() => Settings.OpenKey().Dispose()).Message);
        File.Delete(path);
        Assert.Contains("key", Assert.Throws<ChatException>(() => Settings.OpenKey().Dispose()).Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Programs_starting_at_once_get_the_same_new_key()
    {
        UsePc("anna");
        using var together = new Barrier(4);
        var ids = new string[4];
        var threads = Enumerable.Range(0, 4).Select(i => new Thread(() =>
        {
            together.SignalAndWait();
            using var key = Settings.OpenKey();
            ids[i] = key.Id;
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.Single(ids.Distinct());
    }

    [Fact]
    public void Key_on_disk_is_encrypted()
    {
        UsePc("anna");
        using var key = Settings.OpenKey();
        var stored = Convert.FromBase64String(File.ReadAllText(Path.Combine(Settings.Home, "key.bin")));
        var secret = ECDsa.Create();
        secret.ImportPkcs8PrivateKey(key.Export(), out _);
        Assert.True(key.Export().AsSpan().IndexOf(secret.ExportParameters(true).D) > 0); // control
        Assert.Equal(-1, stored.AsSpan().IndexOf(secret.ExportParameters(true).D));
        var file = SignedFile.Sign(key, "x");
        Assert.NotNull(SignedFile.Verify(file.ToJson(), file.Id)); // it signs
    }

    // Key file

    private string KeyFilePath => Path.Combine(root, "anna.drivechat-key");

    /// <summary>Anna's PC with its real key and a chat, saved to the key file.</summary>
    private Settings SavedPc()
    {
        UsePc("anna");
        Directory.CreateDirectory(Shared);
        using var key = Settings.OpenKey();
        var settings = Settings.Create("Anna").WithChat(Shared, key, startNew: true).Settings;
        settings.Save();
        settings.SaveKeyFile(KeyFilePath);
        return settings;
    }

    private Chat OpenSaved()
    {
        var settings = Settings.Load()!;
        var chat = new Chat(settings, settings.Chats[0], Settings.OpenKey());
        opened.Add(chat);
        chat.AskToJoin();
        return chat;
    }

    [Fact]
    public void Key_file_sets_up_another_pc_the_same_way()
    {
        var settings = SavedPc();
        var desktop = OpenSaved();
        UsePc("laptop");
        Assert.Equal(settings.Chats, Settings.UseKeyFile(KeyFilePath).Chats);
        Assert.Equal("Anna", Settings.Load()!.Name);
        var laptop = OpenSaved();
        Assert.Equal(("anna", "Anna"), laptop.Me()); // in at once, without another approval
        UsePc("anna");
        var id = desktop.Send(Via.Human, "general", "from the desktop").Id;
        laptop.Edit(Via.Human, id, "from the laptop");
        Assert.Equal("from the laptop", Assert.Single(desktop.Read("general")).Text);
        Assert.Empty(laptop.ReadNew(Via.Human)); // own messages are not new
        Assert.Single(desktop.People());
    }

    [Fact]
    public void Key_file_finds_a_folder_under_another_user_name()
    {
        var mine = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.StartsWith(mine, root); // control
        SavedPc();
        var json = (string)JsonNode.Parse(File.ReadAllText(KeyFilePath))!["Settings"]!;
        Assert.StartsWith(@"%USERPROFILE%\", (string)JsonNode.Parse(json)!["Chats"]![0]!["Folder"]!);
        UsePc("laptop");
        Assert.Equal(Shared, Assert.Single(Settings.UseKeyFile(KeyFilePath).Chats).Folder);
    }

    [Fact]
    public void Damaged_key_file_is_refused_and_changes_nothing()
    {
        SavedPc();
        UsePc("laptop");
        var good = File.ReadAllText(KeyFilePath);
        using var otherCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var otherCurveOfTheSameSize = ECDsa.Create(ECCurve.NamedCurves.brainpoolP256r1);
        var file = JsonNode.Parse(good)!;
        foreach (var text in new[]
                 {
                     "", "null", "{}", "nonsense", good[..^10], new string(' ', 2 * 1024 * 1024) + good,
                     With("Key", "AAAA"), With("Key", "not base64!"), With("Key", Convert.ToBase64String(otherCurve.ExportPkcs8PrivateKey())),
                     With("Key", Convert.ToBase64String(otherCurveOfTheSameSize.ExportPkcs8PrivateKey())),
                     With("Key", Convert.ToBase64String(PrivateKeyOnCurve("1.2.3.4.5"))),
                     With("Settings", "{}"), With("Settings", """{"Name":"Zed Nowak","Chats":[]}"""),
                 })
        {
            File.WriteAllText(KeyFilePath, text);
            Assert.Contains("not a DriveChat key file", Assert.Throws<ChatException>(() => Settings.UseKeyFile(KeyFilePath)).Message);
        }
        Assert.False(Directory.Exists(Settings.Home)); // the failures left nothing behind
        File.WriteAllText(KeyFilePath, good); // control
        Settings.UseKeyFile(KeyFilePath);

        string With(string field, string value)
        {
            var changed = file.DeepClone();
            changed[field] = value;
            return changed.ToJsonString();
        }
    }

    [Fact]
    public void Key_file_never_replaces_a_pc_that_is_set_up_and_keeps_an_unused_key()
    {
        var settings = SavedPc();
        var shared = Path.Combine(Shared, "trust", "anna.drivechat-key");
        Assert.Contains("somewhere else", Assert.Throws<ChatException>(() => settings.SaveKeyFile(shared)).Message);
        Assert.False(File.Exists(shared));
        UsePc("other");
        Settings.Create("Zed").Save();
        Assert.Contains("already set up", Assert.Throws<ChatException>(() => Settings.UseKeyFile(KeyFilePath)).Message);
        UsePc("laptop");
        Settings.OpenKey().Dispose();
        var old = File.ReadAllText(Path.Combine(Settings.Home, "key.bin"));
        Settings.UseKeyFile(KeyFilePath);
        Assert.Contains(old, Directory.GetFiles(Settings.Home, "key-*.bin").Select(File.ReadAllText));
        Assert.NotEqual(old, File.ReadAllText(Path.Combine(Settings.Home, "key.bin")));
    }

    [Fact]
    public void Key_file_is_used_while_another_program_reads_the_old_key()
    {
        SavedPc();
        UsePc("laptop");
        Settings.OpenKey().Dispose();
        var reading = File.OpenRead(Path.Combine(Settings.Home, "key.bin")); // the welcome window checks a name
        _ = Task.Delay(100).ContinueWith(_ => reading.Dispose());
        Assert.Equal("Anna", Settings.UseKeyFile(KeyFilePath).Name);
    }

    [Fact]
    public void Key_file_is_refused_in_a_chat_folder_however_its_path_is_written()
    {
        var settings = SavedPc();
        var inside = Path.Combine(Shared, "anna.drivechat-key");
        var link = Path.Combine(root, "link");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, Shared]) { CreateNoWindow = true, UseShellExecute = false })!)
            mklink.WaitForExit();
        try
        {
            var place = settings.Chats[0];
            foreach (var (writer, path) in new[]
                     {
                         (settings, @"\\?\" + inside),
                         (settings, Path.Combine(link, "anna.drivechat-key")),
                         (settings with { Chats = [place with { Folder = Shared.Replace('\\', '/') }] }, inside),
                         (settings with { Chats = [place with { Folder = Shared + "\\" }] }, inside),
                     })
                Assert.Contains("somewhere else", Assert.Throws<ChatException>(() => writer.SaveKeyFile(path)).Message);
            Assert.DoesNotContain(Directory.GetFiles(Shared), f => f.EndsWith(".drivechat-key"));
            settings.SaveKeyFile(Path.Combine(root, "beside.drivechat-key")); // control
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Key_file_makes_a_folder_written_with_slashes_portable()
    {
        var settings = SavedPc();
        (settings with { Chats = [settings.Chats[0] with { Folder = Shared.Replace('\\', '/') + "/" }] }).Save();
        Assert.Equal(Shared, Assert.Single(Settings.Load()!.Chats).Folder);
        Settings.Load()!.SaveKeyFile(KeyFilePath);
        var json = (string)JsonNode.Parse(File.ReadAllText(KeyFilePath))!["Settings"]!;
        Assert.StartsWith(@"%USERPROFILE%\", (string)JsonNode.Parse(json)!["Chats"]![0]!["Folder"]!);
    }

    /// <summary>A private key on a curve that Windows does not know.</summary>
    private static byte[] PrivateKeyOnCurve(string curve)
    {
        var inner = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (inner.PushSequence())
        {
            inner.WriteInteger(1);
            inner.WriteOctetString(Enumerable.Repeat((byte)7, 32).ToArray());
        }
        var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(0);
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.10045.2.1");
                writer.WriteObjectIdentifier(curve);
            }
            writer.WriteOctetString(inner.Encode());
        }
        return writer.Encode();
    }

    [Fact]
    public void Agent_tools_read_claim_and_send()
    {
        UsePc("anna");
        Directory.CreateDirectory(Shared);
        Settings.Create("Anna").Save();
        using var live = new LiveChats();
        Assert.Contains("+ Add chat", Assert.Throws<McpException>(() => new ChatTools(live).People()).Message); // where the owner fixes it
        Assert.Contains("+ Add chat", Assert.Throws<McpException>(() => new ChatTools(live).Send("general", "hi")).Message);
        using var key = Settings.OpenKey();
        var (settings, place) = Settings.Create("Anna").WithChat(Shared, key, startNew: true);
        settings.Save();
        using var chats = new ChatList(settings);
        chats.At(place).AskToJoin();
        var tools = new ChatTools(live);

        var id = chats.At(place).Send(Via.Human, "general", "two\nlines").Id.ToString();
        Assert.Equal("two\nlines", (string)JsonNode.Parse(tools.Read(onlyNew: true))!["messages"]![0]!["text"]!);
        Assert.Contains(id, tools.MarkRead([Guid.Parse(id)]));
        using (var otherSession = new LiveChats())
            Assert.DoesNotContain(id, new ChatTools(otherSession).MarkRead([Guid.Parse(id)])); // this session claimed it already
        Assert.Equal("agent", (string)JsonNode.Parse(tools.Send("general", "--new"))!["via"]!);
        Assert.Throws<McpException>(() => tools.People("nonexistent"));
        Assert.Throws<McpException>(() => tools.Send("nonexistent", "hi"));
    }

    [Fact]
    public void Agent_tools_stop_using_a_chat_removed_in_the_window()
    {
        var settings = SavedPc();
        var chat = OpenSaved();
        using var live = new LiveChats();
        var tools = new ChatTools(live);
        Assert.Equal("agent", (string)JsonNode.Parse(tools.Send("general", "before"))!["via"]!); // control

        (settings with { Chats = [] }).Save(); // removed in the window, while the agent runs

        Assert.Throws<McpException>(() => tools.Send("general", "after"));
        Assert.Equal(["before"], chat.Read("general").Select(m => m.Text));
    }
}
