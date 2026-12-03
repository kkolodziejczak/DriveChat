using System.Security.Cryptography;

namespace DriveChat.Core;

/// <summary>Everything a person or an agent can do. The window, the CLI and MCP all use this class.</summary>
public sealed class Chat : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    private readonly IdentityKey key;
    private readonly SharedFolder folder;
    private readonly LocalState state;
    private readonly Lock gate = new(); // guards everything below
    private readonly Dictionary<Guid, SignedEvent> events = [];
    private readonly Dictionary<Guid, SignedStatement> statements = [];
    private readonly HashSet<Guid> known = [];

    /// <param name="key">This person's key; the Chat disposes it.</param>
    public Chat(Settings me, IdentityKey key)
    {
        (Me, this.key) = (me, key);
        folder = new SharedFolder(me.Folder);
        state = new LocalState(me.StatePath, DateTimeOffset.UtcNow);
        foreach (var file in state.Files()) Remember(file);
    }

    public Settings Me { get; }

    /// <summary>The code of this PC's key, to compare when someone vouches without an invite.</summary>
    public string MyCode => IdentityKey.CodeOf(key.PublicKey);

    /// <summary>Files in the last scan that could not be read: still downloading, broken, or changed by someone.</summary>
    public int Unreadable { get; private set; }

    public IReadOnlyList<string> Channels() => folder.Channels();

    public void CreateChannel(string name) => folder.CreateChannel(name);

    /// <summary>All messages, including ones that are not verified. Give agents <see cref="ReadTrusted"/>.</summary>
    public IReadOnlyList<Message> Read(string? channel = null)
    {
        if (channel is not null) folder.RequireChannel(channel);
        lock (gate)
        {
            Scan();
            return Timeline.Build(events.Values.Where(e => channel is null || e.Content.Channel == channel), CurrentTrust(), key.Id, Me.Handle);
        }
    }

    public IReadOnlyList<Message> ReadTrusted(string? channel = null) => Read(channel).Where(m => m.IsTrusted || m.IsMine).ToList();

    private IReadOnlyList<Message> ReadFor(Via reader, string? channel) => reader == Via.Agent ? ReadTrusted(channel) : Read(channel);

    /// <summary>Unread messages for this reader. An agent skips what other agents wrote, unless it mentions its owner.</summary>
    public IReadOnlyList<Message> ReadNew(Via reader, string? channel = null)
    {
        lock (gate)
        {
            var read = state.ReadBy(reader);
            return ReadFor(reader, channel).Where(m => m.SentAt >= state.JoinedAt && !read.Contains(m.Id)
                && !(m.IsMine && m.Via == reader)
                && (reader == Via.Human || m.Via == Via.Human || m.Mentions(Me.Handle))).ToList();
        }
    }

    public async Task<IReadOnlyList<Message>> WaitForNew(Via reader, string? channel, TimeSpan timeout, CancellationToken cancel = default)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            var found = ReadNew(reader, channel);
            var left = deadline - DateTimeOffset.UtcNow;
            if (found.Count > 0 || left <= TimeSpan.Zero) return found;
            await Task.Delay(left < PollInterval ? left : PollInterval, cancel);
        }
    }

    public IReadOnlyList<Message> Search(Via reader, string text, string? channel = null) =>
        ReadFor(reader, channel).Where(m => m.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();

    /// <summary>Returns only the ids this call marked: an agent works on those and leaves the rest to another session.</summary>
    public IReadOnlyList<Guid> MarkRead(Via reader, IReadOnlyCollection<Guid> ids)
    {
        var visible = ReadFor(reader, null).Select(m => m.Id).ToHashSet();
        foreach (var id in ids)
            if (!visible.Contains(id)) throw NotFound(id);
        lock (gate) return state.MarkRead(reader, ids);
    }

    public Message Send(Via via, string channel, string text) => Send(via, channel, text, null);

    public Message Reply(Via via, Guid id, string text) => Send(via, Find(via, id).Channel, text, id);

    private Message Send(Via via, string channel, string text, Guid? replyTo)
    {
        RequireText(text);
        var inChannel = ReadFor(via, channel);
        var now = DateTimeOffset.UtcNow;
        if (via == Via.Agent) AgentLoopGuard.RequireAllowed(inChannel, text, replyTo, now);
        return Find(via, Publish(new Post { Team = Me.Team, Channel = channel, Sender = Me.Handle, SenderName = Me.Name, Via = via, SentAt = now, Text = text, ReplyTo = replyTo }));
    }

    public Message Edit(Via via, Guid id, string text)
    {
        RequireText(text);
        var own = FindOwn(via, id);
        Publish(new Edit { Team = Me.Team, Channel = own.Channel, Sender = Me.Handle, SenderName = Me.Name, Via = via, SentAt = DateTimeOffset.UtcNow, Target = id, Text = text });
        return Find(via, id);
    }

    public void Delete(Via via, Guid id)
    {
        var own = FindOwn(via, id);
        Publish(new Delete { Team = Me.Team, Channel = own.Channel, Sender = Me.Handle, SenderName = Me.Name, Via = via, SentAt = DateTimeOffset.UtcNow, Target = id });
    }

    public IReadOnlyList<Person> People()
    {
        lock (gate)
        {
            Scan();
            return CurrentTrust().People;
        }
    }

    /// <summary>Asks the team to trust this PC's key. Safe to call on every start; a new invite asks again.</summary>
    public void RequestTrust(Invite? invite = null)
    {
        RequireTeam();
        if (invite is null && People().Any(p => p.KeyId == key.Id)) return;
        Publish(new Request { Team = Me.Team, At = DateTimeOffset.UtcNow, Handle = Me.Handle, Name = Me.Name, Proof = invite?.ProofFor(key.Id, Me.Handle, Me.Name) });
    }

    public Invite CreateInvite()
    {
        RequireTrusted();
        var invite = Invite.CreateFor(Me.Team);
        lock (gate) state.AddInvite(invite.Secret, DateTimeOffset.UtcNow + Invite.Lifetime);
        return invite;
    }

    /// <summary>Vouches for requests that prove they came from this PC's invites. Returns who was accepted.</summary>
    public IReadOnlyList<Person> AcceptInvited()
    {
        lock (gate)
        {
            var invites = state.OpenInvites(DateTimeOffset.UtcNow).Select(s => new Invite(Me.Team, s)).ToList();
            if (invites.Count == 0) return [];
            var accepted = new List<Person>();
            foreach (var person in People().Where(p => p.Trust == TrustLevel.NotVerified))
            {
                var request = (Request)statements[person.RequestId].Content;
                var invite = invites.FirstOrDefault(i => request.Proof is { } proof
                    && CryptographicOperations.FixedTimeEquals(proof, i.ProofFor(person.KeyId, person.Handle, person.Name)));
                if (invite is null || CurrentTrust().IsHandleTakenByOther(person.Handle, person.KeyId) && person.Handle != Me.Handle) continue;
                if (!state.UseInvite(invite.Secret)) continue;
                Vouch(person.RequestId);
                accepted.Add(person);
            }
            return accepted;
        }
    }

    /// <summary>Takes the request the person looked at, so a changed name or handle cannot slip in between.</summary>
    public void Vouch(Guid requestId, bool asOwner = false)
    {
        var me = RequireTrusted();
        if (asOwner && me.Trust != TrustLevel.Owner) throw new ChatException("Only an owner can make someone an owner.");
        var person = People().FirstOrDefault(p => p.RequestId == requestId) ?? throw new ChatException("This request was not found, or was replaced by a newer one.");
        if (person.Trust == TrustLevel.Removed) throw new ChatException("This device was removed.");
        if (me.Trust != TrustLevel.Owner && person.Handle != me.Handle && CurrentTrust().IsHandleTakenByOther(person.Handle, person.KeyId))
            throw new ChatException($"@{person.Handle} is already used. Only that person or an owner can add another device for it.");
        Publish(new Vouch { Team = Me.Team, At = DateTimeOffset.UtcNow, RequestId = requestId, AsOwner = asOwner });
    }

    /// <summary>What this PC already received from the device keeps counting. Everything else from it is refused.</summary>
    public void Remove(string keyId)
    {
        lock (gate)
        {
            RequireTrusted();
            var trust = CurrentTrust();
            if (!trust.MayRemove(key.Id, keyId)) throw new ChatException("Only an owner can remove a member's device, and only the owner who added an owner, or one above, can remove that owner's.");
            var accepted = events.Values.Where(e => e.KeyId == keyId && trust.LevelOf(keyId, e.Content.Sender, e.Id) >= TrustLevel.Member).Select(e => e.Id)
                .Concat(statements.Values.Where(s => s.KeyId == keyId).Select(s => s.Id)).ToList();
            Publish(new Remove { Team = Me.Team, At = DateTimeOffset.UtcNow, Subject = keyId, Accepted = accepted });
        }
    }

    private Person RequireTrusted()
    {
        RequireTeam();
        return People().FirstOrDefault(p => p.KeyId == key.Id && p.Trust >= TrustLevel.Member)
            ?? throw new ChatException("Your team has not confirmed you yet.");
    }

    private void RequireTeam()
    {
        if (Me.Team.Length == 0) throw new ChatException("Join or create a team first.");
    }

    private Message FindOwn(Via via, Guid id)
    {
        var found = Find(via, id);
        return found.IsMine ? found : throw new ChatException("You can only edit or delete your own messages.");
    }

    private Message Find(Via via, Guid id) => ReadFor(via, null).FirstOrDefault(m => m.Id == id) ?? throw NotFound(id);

    private static ChatException NotFound(Guid id) => new($"Message {id} was not found, or was deleted.");

    private static void RequireText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ChatException("The message is empty.");
        if (text.Length > ChatEvent.MaxTextLength) throw new ChatException($"The message is longer than {ChatEvent.MaxTextLength} characters.");
    }

    private Guid Publish(ChatEvent content)
    {
        var file = SignedFile.Sign(key, content.ToJson());
        folder.WriteEvent(file, content);
        Add([file]);
        return file.Id;
    }

    private void Publish(Statement statement)
    {
        var file = SignedFile.Sign(key, statement.ToJson());
        folder.WriteTrust(file);
        Add([file]);
    }

    private void Scan()
    {
        var scan = folder.ReadUnknown(known, Me.Team);
        Unreadable = scan.Unreadable;
        Add(scan.Files);
    }

    private void Add(IReadOnlyList<SignedFile> files)
    {
        if (files.Count == 0) return;
        lock (gate)
        {
            state.Add(files);
            foreach (var file in files) Remember(file);
        }
    }

    private void Remember(SignedFile file)
    {
        known.Add(file.Id);
        if (Statement.Parse(file.Payload) is { } statement) statements[file.Id] = new SignedStatement(file.Id, file.KeyId, file.Key, statement);
        else if (ChatEvent.Parse(file.Payload) is { } content) events[file.Id] = new SignedEvent(file.Id, file.KeyId, content);
    }

    private Trust CurrentTrust() => new(Me.Team, statements.Values);

    public void Dispose()
    {
        lock (gate)
        {
            state.Dispose();
            key.Dispose();
        }
    }
}
