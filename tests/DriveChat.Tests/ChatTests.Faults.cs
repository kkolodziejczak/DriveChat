using System.Formats.Asn1;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using DriveChat.Cli;
using DriveChat.Core;
using Microsoft.Data.Sqlite;

namespace DriveChat.Tests;

/// <summary>Damage, partial sync and hostile files. Each of these once went wrong.</summary>
public sealed partial class ChatTests
{
    private string General => Path.Combine(Shared, "channels", "general");
    private string Trusts => Path.Combine(Shared, "trust");

    private string IdOf(string pc)
    {
        using var key = KeyOf(pc);
        return key.Id;
    }

    private SignedFile Signed(string pc, Statement content)
    {
        using var key = KeyOf(pc);
        return SignedFile.Sign(key, content.ToJson());
    }

    [Fact]
    public void File_with_an_impossible_key_is_counted_and_does_not_hide_good_messages()
    {
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "good");
        Assert.Single(anna.Read("general")); // control
        using var key = KeyOf("zed");
        var offCurve = key.PublicKey.ToArray();
        offCurve[^1] ^= 1;
        var json = new JsonObject { ["payload"] = "AA==", ["key"] = Convert.ToBase64String(offCurve), ["signature"] = Convert.ToBase64String(new byte[64]) }.ToJsonString();
        File.WriteAllText(Path.Combine(General, $"{SignedFile.ParseOwnCache(json)!.Id}.json"), json);
        Assert.Null(Record.Exception(() => anna.Read("general")));
        Assert.Equal(1, anna.Unreadable);
    }

    [Fact]
    public void Handle_in_use_cannot_be_taken_over_by_a_request_that_arrives_after_its_approval()
    {
        var anna = Pc("anna");
        Pc("cara");
        var later = Signed("fake-ben", new JoinRequest { Team = anna.Place.Team, At = DateTimeOffset.UtcNow, Handle = "ben", Name = "Ben" });
        new SharedFolder(Shared).WriteTrust(Signed("cara", new Approval { Team = anna.Place.Team, At = DateTimeOffset.UtcNow, RequestId = later.Id }));
        anna.Read();
        var ben = Pc("ben");
        ben.Send(Via.Human, "general", "real");
        Assert.Equal("real", Assert.Single(anna.Read()).Text); // control: anna's PC knows and believes the real ben
        Assert.Equal(IdOf("ben"), anna.People().Single(p => p.Handle == "ben" && p.IsApproved).KeyId);

        new SharedFolder(Shared).WriteTrust(later);
        Assert.Equal(IdOf("ben"), anna.People().Single(p => p.Handle == "ben" && p.IsApproved).KeyId);
        Assert.Single(anna.Read());
    }

    [Fact]
    public void Two_programs_on_one_pc_agree_on_who_owns_a_handle()
    {
        var window = Pc("anna");
        Pc("cara");
        var agent = Pc("anna"); // a second program of the same PC, such as the MCP server
        Assert.Equal(2, agent.People().Count); // it read everything up to here
        Stranger("ben");
        window.Approve(RequestOf(window, "ben")); // this PC now saw ben approved
        Stranger("ben", pc: "fake-ben");
        var forged = RequestOf(window, "ben");
        new SharedFolder(Shared).WriteTrust(Signed("cara", new Approval { Team = window.Place.Team, At = DateTimeOffset.MinValue, RequestId = forged }));
        Assert.Equal(IdOf("ben"), window.People().Single(p => p.Handle == "ben" && p.IsApproved).KeyId); // control
        Assert.Equal(IdOf("ben"), agent.People().Single(p => p.Handle == "ben" && p.IsApproved).KeyId);
    }

    [Fact]
    public void Message_this_pc_received_stays_readable_in_every_program_after_its_file_is_deleted()
    {
        Pc("anna");
        var ben = Pc("ben");
        var window = founder!;
        var agent = Pc("anna");
        ben.Send(Via.Human, "general", "kept");
        Assert.Single(window.Read()); // this PC received it
        File.Delete(Assert.Single(Directory.GetFiles(General, "*.json", SearchOption.AllDirectories)));
        Assert.Single(window.Read());
        Assert.Single(Pc("anna").Read()); // control: it is in the local history
        Assert.Single(agent.Read());
    }

    [Fact]
    public void Latest_request_is_shown_even_when_an_older_one_arrives_later()
    {
        var anna = Pc("anna");
        var before = Directory.GetFiles(Trusts).ToHashSet();
        Stranger("zed");
        var older = Directory.GetFiles(Trusts).Single(f => !before.Contains(f));
        var aside = Path.Combine(root, "not-synced-yet");
        File.Move(older, aside);
        Stranger("zed-two", pc: "zed");
        Assert.Equal("zed-two", Assert.Single(anna.Waiting()).Handle); // control
        File.Move(aside, older);
        Assert.Equal("zed-two", Assert.Single(anna.Waiting()).Handle);
    }

    [Fact]
    public void Received_messages_of_a_channel_stay_readable_after_its_folder_is_deleted()
    {
        var anna = Pc("anna");
        anna.CreateChannel("secret");
        anna.Send(Via.Human, "secret", "kept");
        Directory.Delete(Path.Combine(Shared, "channels", "secret"), true);
        Assert.Single(anna.Read()); // control: the local history has it
        var messages = new List<Message>();
        Assert.Null(Record.Exception(() => messages.AddRange(anna.Read("secret"))));
        Assert.Single(messages);
    }

    [Fact]
    public void Agent_cannot_pass_the_reply_limit_by_editing_in_a_mention()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        var plain = ben.Send(Via.Agent, "general", "status").Id;
        Assert.Empty(anna.ReadNew(Via.Agent)); // control: the plain message wakes no agent
        var last = plain;
        for (var i = 0; i < AgentLoopGuard.MaxRepliesPerWindow; i++) ben.Send(Via.Agent, "general", $"@cara {i}");
        Assert.Throws<ChatException>(() => ben.Send(Via.Agent, "general", "@anna go")); // control: the limit is reached
        var refused = Record.Exception(() => ben.Edit(Via.Agent, plain, "@anna go"));
        Assert.True(refused is ChatException, $"The edit was accepted and anna's agent sees {anna.ReadNew(Via.Agent).Count} new message(s).");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Agent_cannot_pass_the_reply_limit_by_changing_what_it_sent(bool delete)
    {
        Pc("anna");
        var ben = Pc("ben");
        var sent = Enumerable.Range(0, AgentLoopGuard.MaxRepliesPerWindow).Select(i => ben.Send(Via.Agent, "general", $"@anna {i}").Id).ToList();
        Assert.Throws<ChatException>(() => ben.Send(Via.Agent, "general", "@anna more")); // control: the limit is reached
        foreach (var id in sent)
            if (delete) ben.Delete(Via.Agent, id);
            else ben.Edit(Via.Agent, id, "no mention");
        Assert.Throws<ChatException>(() => ben.Send(Via.Agent, "general", "@anna more"));
    }

    [Fact]
    public void Message_that_reached_others_is_not_reported_as_failed()
    {
        var anna = Pc("anna");
        var path = Settings.StatePathOf(anna.Place);
        var ben = Pc("ben");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            db.Open();
            using var failAtCommit = db.CreateCommand();
            failAtCommit.CommandText = """
                CREATE TABLE parent(id INTEGER PRIMARY KEY);
                CREATE TABLE child(id INTEGER REFERENCES parent(id) DEFERRABLE INITIALLY DEFERRED);
                CREATE TRIGGER full AFTER INSERT ON files BEGIN INSERT INTO child VALUES(1); END;
                """;
            failAtCommit.ExecuteNonQuery();
        }
        Assert.Equal("once", anna.Send(Via.Human, "general", "once").Text);
        Assert.Equal("once", Assert.Single(anna.Read()).Text);
        Assert.Equal("once", Assert.Single(ben.Read()).Text);
    }

    [Fact]
    public void Request_with_a_blank_name_is_refused()
    {
        var anna = Pc("anna");
        Assert.Throws<ChatException>(() => Settings.Create("   ", "zed")); // control: not allowed in the program
        new SharedFolder(Shared).WriteTrust(Signed("zed", new JoinRequest { Team = anna.Place.Team, At = DateTimeOffset.UtcNow, Handle = "zed", Name = "   " }));
        Assert.Empty(anna.Waiting());
    }

    [Fact]
    public void Created_channel_is_listed_even_when_its_folder_has_capital_letters()
    {
        var anna = Pc("anna");
        anna.CreateChannel("other");
        Assert.Contains("other", anna.Channels()); // control
        Directory.CreateDirectory(Path.Combine(Shared, "channels", "Deploys"));
        anna.CreateChannel("deploys");
        anna.Send(Via.Human, "deploys", "x"); // accepted
        Assert.Contains("deploys", anna.Channels());
    }

    [Fact]
    public void Unreadable_subfolder_does_not_hide_good_messages()
    {
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "good");
        var closed = Directory.CreateDirectory(Path.Combine(General, "2020-01-01"));
        Assert.Single(anna.Read()); // control
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = closed.GetAccessControl();
        acl.AddAccessRule(rule);
        closed.SetAccessControl(acl);
        try { Assert.Null(Record.Exception(() => anna.Read())); }
        finally
        {
            acl.RemoveAccessRule(rule);
            closed.SetAccessControl(acl);
        }
    }

    [Fact]
    public void Message_that_is_reported_as_not_sent_reaches_nobody()
    {
        var anna = Pc("anna");
        var ben = Pc("ben");
        anna.Send(Via.Human, "general", "works");
        Assert.Single(ben.Read()); // control
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Settings.StatePathOf(anna.Place).Replace("home-ben", "home-anna"), Pooling = false }.ToString()))
        {
            db.Open();
            using var full = db.CreateCommand();
            full.CommandText = "CREATE TRIGGER full BEFORE INSERT ON files BEGIN SELECT RAISE(ABORT, 'disk full'); END";
            full.ExecuteNonQuery();
        }
        Assert.Contains("disk full", Assert.Throws<SqliteException>(() => anna.Send(Via.Human, "general", "failed")).Message);
        Assert.DoesNotContain(ben.Read(), m => m.Text == "failed");
    }

    private Settings ChatsIn(params string[] folders)
    {
        UsePc("anna");
        var settings = Settings.Create("Anna", "anna");
        foreach (var folder in folders)
        {
            using var key = KeyOf("anna");
            settings = settings.WithChat(Directory.CreateDirectory(Path.Combine(root, folder)).FullName, key, startNew: true).Settings;
        }
        return settings;
    }

    [Fact]
    public void Every_chat_has_its_own_title()
    {
        var settings = ChatsIn("a/team", "b/team", "c/team (2)");
        Assert.Equal("team", settings.TitleOf(settings.Chats[0])); // control
        Assert.Equal(3, settings.Chats.Select(settings.TitleOf).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Message_never_goes_to_another_chat_because_one_is_missing()
    {
        var settings = ChatsIn("team", "private");
        var chats = new ChatList(settings, () => KeyOf("anna"));
        opened.Add(chats);
        foreach (var c in chats.All) c.AskToJoin();
        Assert.Throws<ChatException>(() => chats.ForChannel(null, "general")); // control: both have it, so the chat must be named
        Directory.Delete(Path.Combine(root, "private"), true);
        Assert.Throws<ChatException>(() => chats.ForChannel(null, "general"));
    }

    [Fact]
    public void One_chat_with_a_damaged_history_does_not_stop_the_others()
    {
        var settings = ChatsIn("good", "bad");
        using (var both = new ChatList(settings, () => KeyOf("anna")))
        {
            foreach (var c in both.All) c.AskToJoin();
            Assert.All(both.Summaries(), s => Assert.Equal(ChatStatus.Ready, s.Status)); // control
        }
        Damage(settings.Chats[1]);
        ChatList? list = null;
        var problem = Record.Exception(() => list = new ChatList(settings, () => KeyOf("anna")));
        if (list is not null) opened.Add(list);
        Assert.Null(problem);
        Assert.Equal([ChatStatus.Ready, ChatStatus.Unavailable], list!.Summaries().Select(s => s.Status));
    }

    [Fact]
    public void Keys_are_released_when_a_chat_cannot_be_opened()
    {
        var settings = ChatsIn("good", "bad");
        Assert.All(KeysUsed(), k => Assert.Throws<ObjectDisposedException>(() => k.Sign([1]))); // control
        Damage(settings.Chats[1]);
        Assert.All(KeysUsed(), k => Assert.Throws<ObjectDisposedException>(() => k.Sign([1])));

        List<IdentityKey> KeysUsed()
        {
            var used = new List<IdentityKey>();
            using (var list = new ChatList(settings, () => { used.Add(KeyOf("anna")); return used[^1]; })) list.Summaries();
            Assert.Equal(2, used.Count);
            return used;
        }
    }

    private static void Damage(ChatPlace place)
    {
        var path = Settings.StatePathOf(place);
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*")) File.Delete(f);
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("not a database ", 500)));
    }

    /// <summary>A key on a curve that Windows does not know.</summary>
    private static byte[] KeyOnCurve(string curve)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.10045.2.1");
                writer.WriteObjectIdentifier(curve);
            }
            writer.WriteBitString([4, .. new byte[64]]);
        }
        return writer.Encode();
    }

    [Theory]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.3.132.0.27")]
    public void File_with_an_unknown_kind_of_key_is_counted_and_does_not_hide_good_messages(string curve)
    {
        var anna = Pc("anna");
        anna.Send(Via.Human, "general", "good");
        var json = new JsonObject { ["payload"] = "AA==", ["key"] = Convert.ToBase64String(KeyOnCurve(curve)), ["signature"] = Convert.ToBase64String(new byte[64]) }.ToJsonString();
        File.WriteAllText(Path.Combine(General, $"{SignedFile.ParseOwnCache(json)!.Id}.json"), json);
        Assert.Single(anna.Read("general"));
        Assert.Equal(1, anna.Unreadable);
    }

    [Fact]
    public void Request_after_the_clock_was_set_back_is_made_once()
    {
        var anna = Pc("anna");
        new SharedFolder(Shared).WriteTrust(Signed("zed", new JoinRequest { Team = anna.Place.Team, At = DateTimeOffset.UtcNow.AddYears(1), Handle = "old", Name = "Old" }));
        var zed = Stranger("zed");
        var files = Directory.GetFiles(Trusts).Length;
        zed.AskToJoin();
        Assert.Equal(files, Directory.GetFiles(Trusts).Length);
        Assert.Equal("zed", Assert.Single(anna.Waiting()).Handle);
    }

    [Fact]
    public void Broken_copy_in_another_channel_does_not_hide_the_message()
    {
        var anna = Pc("anna");
        anna.CreateChannel("aaa");
        var cara = Pc("cara");
        var sent = anna.Send(Via.Human, "general", "important").Id;
        File.WriteAllText(Path.Combine(Shared, "channels", "aaa", $"{sent}.json"), "{broken");
        Assert.Equal("important", Assert.Single(cara.Read("general")).Text);
    }

    [Fact]
    public void Folder_of_another_program_is_refused_even_when_it_has_a_channels_folder()
    {
        Directory.CreateDirectory(Path.Combine(Shared, "channels"));
        Assert.Equal(FolderContents.Chat, new SharedFolder(Shared).Contents()); // a chat whose other files are still downloading
        File.WriteAllText(Path.Combine(Shared, "project.txt"), "x");
        Assert.Equal(FolderContents.Other, new SharedFolder(Shared).Contents());
    }

    [Fact]
    public void Extra_file_in_a_chat_folder_changes_nothing()
    {
        Pc("anna");
        File.WriteAllText(Path.Combine(Shared, "notes.txt"), "x");
        Assert.Equal(FolderContents.Chat, new SharedFolder(Shared).Contents());
    }

    [Fact]
    public void Damaged_row_in_the_history_leaves_its_file_free_to_delete()
    {
        var anna = Pc("anna");
        var place = anna.Place;
        anna.Dispose();
        opened.Remove(anna);
        var path = Settings.StatePathOf(place);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE files SET json = '{damaged'";
            Assert.NotEqual(0, command.ExecuteNonQuery());
        }
        using var chat = new Chat(Settings.Create("Anna", "anna", [place]), place, KeyOf("anna"));
        Assert.Contains("damaged", Assert.Throws<ChatException>(() => chat.Me()).Message);
        File.Delete(path);
        Assert.Equal("anna", chat.Me()?.Handle); // and the chat recovers from the shared folder
    }

    [Fact]
    public void Keys_are_released_when_the_next_one_is_not_available()
    {
        var settings = ChatsIn("one", "two");
        IdentityKey? first = null;
        Assert.Throws<ChatException>(() => new ChatList(settings, () => first is null ? first = KeyOf("anna") : throw new ChatException("no key")));
        Assert.Throws<ObjectDisposedException>(() => first!.Sign([1]));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"Folder\":null,\"Team\":null}")]
    [InlineData("{\"Folder\":\"C:\\\\x\",\"Team\":\"nonsense\"}")]
    public void Damaged_chat_in_the_settings_is_reported(string chat)
    {
        UsePc("anna");
        Directory.CreateDirectory(Settings.Home);
        var path = Path.Combine(Settings.Home, "settings.json");
        File.WriteAllText(path, "{\"Name\":\"Anna\",\"Handle\":\"anna\",\"Chats\":[]}");
        Assert.Empty(Settings.Load()!.Chats);
        File.WriteAllText(path, $"{{\"Name\":\"Anna\",\"Handle\":\"anna\",\"Chats\":[{chat}]}}");
        Assert.Contains("damaged", Assert.Throws<ChatException>(() => Settings.Load()).Message);
    }

    [Fact]
    public void Title_of_a_chat_stays_when_another_one_is_added()
    {
        var two = ChatsIn("a/team", "b/team");
        var three = ChatsIn("a/team", "b/team", "c/team (2)");
        Assert.Equal("team (2)", two.TitleOf(two.Chats[1]));
        Assert.Equal("team (2)", three.TitleOf(three.Chats[1])); // else a saved command would reach another chat
    }

    [Fact]
    public async Task Adding_a_new_chat_in_a_folder_that_held_another_one_works()
    {
        UsePc("anna");
        Directory.CreateDirectory(Shared);
        try
        {
            await Commands.Run(["setup", "--name", "Anna", "--handle", "anna"], TextReader.Null);
            Assert.Contains("ready", await Commands.Run(["add-chat", Shared, "--new"], TextReader.Null)); // control
            foreach (var d in Directory.GetDirectories(Shared)) Directory.Delete(d, true);
            var problem = await Record.ExceptionAsync(() => Commands.Run(["add-chat", Shared, "--new"], TextReader.Null));
            Assert.True(problem is null or ChatException, $"Crashed: {problem?.GetType().Name}: {problem?.Message}");
        }
        finally { DeleteKeyOfHome(); }
    }

    [Fact]
    public async Task Adding_a_chat_without_a_path_is_refused_with_a_message()
    {
        UsePc("anna");
        try
        {
            await Commands.Run(["setup", "--name", "Anna", "--handle", "anna"], TextReader.Null);
            await Assert.ThrowsAsync<ChatException>(() => Commands.Run(["add-chat", Path.Combine(root, "gone")], TextReader.Null)); // control
            await Assert.ThrowsAsync<ChatException>(() => Commands.Run(["add-chat", ""], TextReader.Null));
        }
        finally { DeleteKeyOfHome(); }
    }

    // Installer

    [Fact]
    public async Task Failed_update_keeps_the_installed_program()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "install", "install.ps1")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        var source = Path.Combine(root, "distribution");
        var target = Path.Combine(root, "installed");
        Directory.CreateDirectory(Path.Combine(source, "App"));
        Directory.CreateDirectory(Path.Combine(source, "Cli"));
        Directory.CreateDirectory(Path.Combine(target, "App"));
        var oldExe = Path.Combine(target, "App", "DriveChat.exe");
        File.WriteAllText(oldExe, "working old version");
        var newExe = Path.Combine(source, "App", "DriveChat.exe");
        File.WriteAllText(newExe, "new version");
        File.WriteAllText(Path.Combine(source, "Cli", "drivechat.exe"), "new cli");
        Assert.Equal("working old version", File.ReadAllText(oldExe));
        var scriptPath = Path.Combine(root, "isolated-update.ps1");
        // Parse only the binary-update region, between distribution validation and shortcut creation.
        // All variable bindings point into this test's temporary directory. No installer-wide execution.
        File.WriteAllText(scriptPath, """
            param($Installer, $Source, $Destination)
            $ErrorActionPreference = 'Stop'
            $target = [IO.Path]::GetFullPath($Destination)
            $distribution = [IO.Path]::GetFullPath($Source)
            $errors = $null; $tokens = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseFile($Installer, [ref]$tokens, [ref]$errors)
            if ($errors.Count) { throw 'Parse failed' }
            $statements = @($ast.EndBlock.Statements)
            $first = -1; $last = -1
            for ($i = 0; $i -lt $statements.Count; $i++) {
                if ($statements[$i].Extent.Text.StartsWith('if (-not $Uninstall -and')) { $first = $i + 1 }
                if ($statements[$i].Extent.Text.StartsWith('foreach ($link in $links)')) { $last = $i - 1; break }
            }
            if ($first -lt 0 -or $last -lt $first) { throw 'Update region not found' }
            $Uninstall = $false
            foreach ($piece in $statements[$first..$last]) { . ([scriptblock]::Create($piece.Extent.Text.Replace('$PSScriptRoot', '$distribution'))) }
            """ );
        using (new FileStream(newExe, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var (code, problems) = await Update();
            Assert.NotEqual(0, code);
            Assert.Contains("IOException", problems.ReplaceLineEndings("")); // control: the lock is what fails
        }
        Assert.Equal("working old version", File.ReadAllText(oldExe));

        Directory.Move(target, target + ".old"); // as if an update had been cut off here
        Assert.Equal((0, ""), await Update());
        Assert.Equal("new version", File.ReadAllText(oldExe));
        Assert.False(Directory.Exists(target + ".new") || Directory.Exists(target + ".old"));

        async Task<(int Code, string Problems)> Update()
        {
            var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath,
                         Path.Combine(repository.FullName, "install", "install.ps1"), source, target })
                start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start)!;
            var problems = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000)) process.Kill(entireProcessTree: true);
            return (process.ExitCode, await problems);
        }
    }
}
