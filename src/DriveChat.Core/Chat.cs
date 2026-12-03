namespace DriveChat.Core;

/// <summary>One chat folder, and everything a person or an agent can do in it.</summary>
public sealed class Chat : IDisposable
{
    private readonly Settings settings;
    private readonly IdentityKey key;
    private readonly SharedFolder folder;
    private readonly LocalState state;
    private readonly Lock gate = new(); // guards everything below
    private readonly Dictionary<Guid, SignedEvent> events = [];
    private readonly List<SignedStatement> statements = []; // in the order received
    private readonly HashSet<Guid> known = [];

    /// <param name="key">This person's key; the Chat disposes it.</param>
    public Chat(Settings settings, ChatPlace place, IdentityKey key)
    {
        (this.settings, Place, this.key) = (settings, place, key);
        Title = settings.TitleOf(place);
        folder = new SharedFolder(place.Folder);
        state = new LocalState(Settings.StatePathOf(place), DateTimeOffset.UtcNow);
        foreach (var file in state.Files()) Remember(file);
    }

    public string Title { get; }
    public ChatPlace Place { get; }

    /// <summary>Files in the last scan that could not be read: still downloading, broken, or changed by someone.</summary>
    public int Unreadable { get; private set; }

    /// <summary>The name and handle under which this PC's key was approved here, or null while it waits.</summary>
    public (string Handle, string Name)? Me()
    {
        lock (gate)
        {
            Scan();
            return CurrentTrust().ApprovedAs(key.Id);
        }
    }

    /// <summary>Asks to join unless that was done already. Founders are in with their request.</summary>
    public void AskToJoin()
    {
        lock (gate)
        {
            if (Me() is not null) return;
            var asked = statements.Where(s => s.KeyId == key.Id).Select(s => s.Content).OfType<JoinRequest>().LastOrDefault();
            if (asked is not null && asked.Handle == settings.Handle && asked.Name == settings.Name) return;
            folder.KeepOnThisDevice();
            Publish(new JoinRequest { Team = Place.Team, At = DateTimeOffset.UtcNow, Handle = settings.Handle, Name = settings.Name });
        }
    }

    /// <summary>True when someone else here already has this PC's handle, so only their other PC could approve it.</summary>
    public bool IsMyHandleTaken()
    {
        lock (gate) return CurrentTrust().People.Any(p => p.IsApproved && p.Handle == settings.Handle && p.KeyId != key.Id);
    }

    public IReadOnlyList<Person> People()
    {
        lock (gate)
        {
            RequireMe();
            return CurrentTrust().People;
        }
    }

    /// <summary>People who wait for approval and whom this PC does not ignore.</summary>
    public IReadOnlyList<Person> Waiting()
    {
        var people = People();
        lock (gate)
        {
            var ignored = state.IgnoredRequests();
            return people.Where(p => !p.IsApproved && !ignored.Contains(p.RequestId)).ToList();
        }
    }

    /// <summary>Takes the request the person looked at, so a changed name or handle cannot slip in between.</summary>
    public void Approve(Guid requestId)
    {
        lock (gate)
        {
            var me = RequireMe();
            var trust = CurrentTrust();
            var person = trust.People.FirstOrDefault(p => p.RequestId == requestId) ?? throw new ChatException("This request was replaced by a newer one.");
            if (person.IsApproved) return;
            if (!trust.IsHandleFreeFor(person.Handle, me.Handle))
                throw new ChatException($"@{person.Handle} is already used here. Ask them to choose another handle. For a second PC, they approve it on their first one.");
            Publish(new Approval { Team = Place.Team, At = DateTimeOffset.UtcNow, RequestId = requestId });
        }
    }

    /// <summary>Hides the request on this PC only.</summary>
    public void Ignore(Guid requestId)
    {
        lock (gate) state.IgnoreRequest(requestId);
    }

    public IReadOnlyList<string> Channels()
    {
        RequireMe();
        return folder.Channels();
    }

    public bool HasChannel(string channel) => folder.HasChannel(channel);

    public void CreateChannel(string name)
    {
        RequireMe();
        folder.CreateChannel(name);
    }

    public IReadOnlyList<Message> Read(string? channel = null)
    {
        lock (gate)
        {
            RequireMe();
            if (channel is not null) folder.RequireChannel(channel);
            return Timeline.Build(Title, events.Values.Where(e => channel is null || e.Content.Channel == channel), CurrentTrust());
        }
    }

    /// <summary>Unread messages for this reader. An agent skips what other agents wrote, unless it mentions its owner.</summary>
    public IReadOnlyList<Message> ReadNew(Via reader, string? channel = null)
    {
        lock (gate)
        {
            var me = RequireMe();
            var read = state.ReadBy(reader);
            return Read(channel).Where(m => m.SentAt >= state.JoinedAt && !read.Contains(m.Id)
                && !(m.Sender == me.Handle && m.Via == reader)
                && (reader == Via.Human || m.Via == Via.Human || m.Mentions(me.Handle))).ToList();
        }
    }

    public IReadOnlyList<Message> Search(string text, string? channel = null) =>
        Read(channel).Where(m => m.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();

    /// <summary>Returns only the ids this call marked: an agent works on those and leaves the rest to another session.</summary>
    public IReadOnlyList<Guid> MarkRead(Via reader, IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0) return [];
        var visible = Read().Select(m => m.Id).ToHashSet();
        foreach (var id in ids)
            if (!visible.Contains(id)) throw NotFound(id);
        lock (gate) return state.MarkRead(reader, ids);
    }

    public Message Send(Via via, string channel, string text) => Send(via, channel, text, null);

    public Message Reply(Via via, Guid id, string text) => Send(via, Find(id).Channel, text, id);

    private Message Send(Via via, string channel, string text, Guid? replyTo)
    {
        RequireText(text);
        lock (gate)
        {
            var me = RequireMe();
            var now = DateTimeOffset.UtcNow;
            var inChannel = Read(channel);
            if (via == Via.Agent) AgentLoopGuard.RequireAllowed(inChannel, text, replyTo, now);
            return Find(Publish(new Post { Team = Place.Team, Channel = channel, Sender = me.Handle, Via = via, SentAt = now, Text = text, ReplyTo = replyTo }));
        }
    }

    public Message Edit(Via via, Guid id, string text)
    {
        RequireText(text);
        var own = FindOwn(id);
        Publish(new Edit { Team = Place.Team, Channel = own.Channel, Sender = own.Sender, Via = via, SentAt = DateTimeOffset.UtcNow, Target = id, Text = text });
        return Find(id);
    }

    public void Delete(Via via, Guid id)
    {
        var own = FindOwn(id);
        Publish(new Delete { Team = Place.Team, Channel = own.Channel, Sender = own.Sender, Via = via, SentAt = DateTimeOffset.UtcNow, Target = id });
    }

    private (string Handle, string Name) RequireMe() => Me() ?? throw new ChatException($"Someone in {Title} needs to approve you first.");

    private Message FindOwn(Guid id)
    {
        var found = Find(id);
        return found.Sender == RequireMe().Handle ? found : throw new ChatException("You can only edit or delete your own messages.");
    }

    private Message Find(Guid id) => Read().FirstOrDefault(m => m.Id == id) ?? throw NotFound(id);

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
        var scan = folder.ReadUnknown(known, Place.Team);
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
        if (!known.Add(file.Id)) return;
        if (Statement.Parse(file.Payload) is { } statement) statements.Add(new SignedStatement(file.Id, file.KeyId, statement));
        else if (ChatEvent.Parse(file.Payload) is { } content) events[file.Id] = new SignedEvent(file.Id, file.KeyId, content);
    }

    private Trust CurrentTrust() => new(Place.Team, statements);

    public void Dispose()
    {
        lock (gate)
        {
            state.Dispose();
            key.Dispose();
        }
    }
}
