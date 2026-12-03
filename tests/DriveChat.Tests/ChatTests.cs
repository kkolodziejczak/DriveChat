using DriveChat.Core;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DriveChat.Tests;

public sealed class ChatTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("drivechat-").FullName;
    private readonly List<Chat> opened = [];
    private string Shared => Path.Combine(root, "shared");

    /// <summary>A PC with its own local state and, optionally, its own copy of the shared folder.</summary>
    private Chat Pc(string handle, string? folder = null)
    {
        Environment.SetEnvironmentVariable("DRIVECHAT_HOME", Path.Combine(root, "home-" + handle));
        Directory.CreateDirectory(folder ?? Shared);
        var settings = Settings.Create(folder ?? Shared, handle.ToUpperInvariant(), handle);
        settings.Save();
        var chat = new Chat(settings);
        opened.Add(chat);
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
        var anna = Pc("anna", offlineCopy);
        anna.CreateChannel("general");
        var late = anna.Send(Via.Human, "general", "written offline").Id;
        var newer = ben.Send(Via.Human, "general", "newer").Id;
        ben.MarkRead(Via.Agent, [newer]);
        foreach (var file in MessageFiles(offlineCopy))
        {
            var synced = Path.Combine(Shared, Path.GetRelativePath(offlineCopy, file));
            Directory.CreateDirectory(Path.GetDirectoryName(synced)!);
            File.Copy(file, synced);
        }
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
    public void Delete_file_under_another_handle_is_ignored()
    {
        var anna = PcWithChannel("anna", "general");
        var id = anna.Send(Via.Human, "general", "stay").Id;
        new SharedFolder(Shared).Write("general", new Delete
        {
            Id = Guid.CreateVersion7(), Sender = "ben", SenderName = "Ben", Via = Via.Human, SentAt = DateTimeOffset.UtcNow, Target = id,
        });
        Assert.Single(anna.Read("general"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"kind\":\"nope\"}")]
    [InlineData("{\"id\":\"ID\"}")]
    [InlineData("{\"kind\":\"post\",\"id\":\"ID\",\"sender\":null,\"senderName\":\"A\",\"via\":\"human\",\"sentAt\":\"2026-01-01T00:00:00Z\",\"text\":\"x\"}")]
    [InlineData("{\"kind\":\"post\",\"id\":\"ID\",\"sender\":\"../x\",\"senderName\":\"A\",\"via\":\"human\",\"sentAt\":\"2026-01-01T00:00:00Z\",\"text\":\"x\"}")]
    [InlineData("{\"kind\":\"post\",\"id\":\"ID\",\"sender\":\"a\",\"senderName\":\"A\",\"via\":7,\"sentAt\":\"2026-01-01T00:00:00Z\",\"text\":\"x\"}")]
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
}
