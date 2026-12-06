namespace DriveChat.Core;

/// <summary>One chat folder, and everything a person or an agent can do in it.</summary>
public sealed class Chat : IDisposable
{
    private readonly Settings settings;
    private readonly IdentityKey key;
    private readonly SharedFolder folder;
    private readonly Lock gate = new(); // guards everything below
    private readonly Dictionary<Guid, SignedEvent> events = [];
    private readonly List<SignedStatement> statements = []; // in the order received
    private readonly HashSet<Guid> known = [];
    private long takenIn; // grows with every file this PC takes in; what is built from the files is kept until it grows
    private (long TakenIn, Trust Trust)? builtTrust;
    private (long TakenIn, IReadOnlyList<Message> All)? builtTimeline;
    private readonly ThreadLocal<int> scansShared = new(); // above 0, this thread's calls use the folder as last listed
    private LocalState? state;
    private long lastReceived;
    private bool isDisposed;

    /// <param name="key">This person's key; the Chat disposes it.</param>
    public Chat(Settings settings, ChatPlace place, IdentityKey key)
    {
        (this.settings, Place, this.key) = (settings, place, key);
        Title = settings.TitleOf(place);
        folder = new SharedFolder(place.Folder);
    }

    public string Title { get; }
    public ChatPlace Place { get; }
    public string Id => Place.Id;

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
            var mine = statements.Where(s => s.KeyId == key.Id).Select(s => s.Content).OfType<JoinRequest>().OrderBy(r => r.At).ToList();
            var asked = mine.LastOrDefault();
            if (asked?.Name == settings.Name) return;
            // A PC that shares this key through a key file may ask under another name. Each PC asks once for its own, or they would take turns forever.
            if (State().AskedAs() == settings.Name && mine.Any(r => r.Name == settings.Name)) return;
            folder.KeepOnThisDevice();
            // The latest request counts, so this one must be later even after the PC's clock was set back.
            var now = DateTimeOffset.UtcNow;
            var at = asked is not null && asked.At >= now ? asked.At.AddTicks(1) : now;
            Publish(new JoinRequest { Team = Place.Team, At = at, Name = settings.Name });
            State().RememberAsked(settings.Name);
        }
    }

    /// <summary>True when someone else here already has this person's name, so nobody can approve it.</summary>
    public bool IsMyNameTaken()
    {
        lock (gate) return CurrentTrust().IsTakenFor(key.Id, settings.Handle);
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
            var ignored = State().IgnoredRequests();
            return people.Where(p => !p.IsApproved && !ignored.Contains(p.RequestId)).ToList();
        }
    }

    /// <summary>Takes the request the person looked at, so a changed name cannot slip in between.</summary>
    public void Approve(Guid requestId)
    {
        lock (gate)
        {
            RequireMe();
            var trust = CurrentTrust();
            var person = trust.People.FirstOrDefault(p => p.RequestId == requestId) ?? throw new ChatException("This request was replaced by a newer one.");
            if (person.IsApproved) return;
            if (trust.IsTaken(person.Handle)) throw new ChatException($"{person.Name} is already used here. Ask them to choose another name.");
            Publish(new Approval { Team = Place.Team, At = DateTimeOffset.UtcNow, RequestId = requestId });
        }
    }

    /// <summary>Hides the request on this PC only.</summary>
    public void Ignore(Guid requestId)
    {
        lock (gate) State().IgnoreRequest(requestId);
    }

    public IReadOnlyList<string> Channels()
    {
        RequireMe();
        return folder.Channels();
    }

    /// <summary>Also true when the channel's folder is gone but its messages were received.</summary>
    public bool HasChannel(string channel)
    {
        if (folder.HasChannel(channel)) return true;
        lock (gate)
        {
            var trust = CurrentTrust();
            return events.Values.Any(e => e.Content.Channel == channel && trust.ApprovedAs(e.KeyId)?.Handle == e.Content.Sender);
        }
    }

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
            if (channel is not null && !HasChannel(channel)) folder.RequireChannel(channel);
            var all = AllMessages();
            return channel is null ? all : all.Where(m => m.Channel == channel).ToList();
        }
    }

    /// <summary>Unread messages for this reader. An agent skips what other agents wrote, unless it mentions its owner.</summary>
    public IReadOnlyList<Message> ReadNew(Via reader, string? channel = null)
    {
        lock (gate)
        {
            var me = RequireMe();
            var read = State().ReadBy(reader);
            return Read(channel).Where(m => m.SentAt >= State().JoinedAt && !read.Contains(m.Id)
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
        lock (gate) return State().MarkRead(reader, ids);
    }

    /// <summary>Makes these ids new again for this reader.</summary>
    public void Unmark(Via reader, IReadOnlyCollection<Guid> ids)
    {
        lock (gate) State().Unmark(reader, ids);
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
            if (via == Via.Agent) AgentLoopGuard.RequireAllowed(AsSent(), channel, text, replyTo, now);
            var id = Publish(new Post { Team = Place.Team, Channel = channel, Sender = me.Handle, Via = via, SentAt = now, Text = text, ReplyTo = replyTo, After = Newest(channel) });
            // Not read back: once the file is written, a failure to read would report a sent message as failed, and a retry would post it twice.
            return new Message(id, Title, Id, channel, me.Handle, me.Name, via, now, text, replyTo, null);
        }
    }

    /// <summary>The posts in the channel that no other post here names yet: everything else comes before them.</summary>
    private IReadOnlyList<Guid> Newest(string channel)
    {
        var shown = Read(channel);
        var named = shown.SelectMany(m => PostOf(m.Id).After).ToHashSet();
        return shown.Where(m => !named.Contains(m.Id)).OrderByDescending(m => m.SentAt).Take(Post.MaxAfter).Select(m => m.Id).ToList();
    }

    private Post PostOf(Guid id) => (Post)events[id].Content;

    /// <summary>Posts that name posts this PC has not received yet, with how many: the sync is still bringing those.</summary>
    public IReadOnlyDictionary<Guid, int> MissingBefore(string channel)
    {
        lock (gate)
        {
            return Read(channel).Select(m => (m.Id, Missing: PostOf(m.Id).After.Count(id => !known.Contains(id))))
                .Where(m => m.Missing > 0).ToDictionary(m => m.Id, m => m.Missing);
        }
    }

    /// <summary>
    /// Tells the others how far this person has seen the channel: up to the newest posts this PC has with everything they
    /// name before them. Writes only when that moved.
    /// </summary>
    public void MarkSeen(string channel)
    {
        lock (gate)
        {
            var shown = Read(channel);
            var shownIds = shown.Select(m => m.Id).ToHashSet();
            // A post is complete when every post it names is here: complete itself, or here but not shown in this channel.
            var complete = new HashSet<Guid>();
            while (shown.Where(m => !complete.Contains(m.Id) && PostOf(m.Id).After.All(id => complete.Contains(id) || (known.Contains(id) && !shownIds.Contains(id))))
                       .Select(m => complete.Add(m.Id)).ToList().Count > 0) { } // until nothing more: a skewed clock may sort a post first
            var named = complete.SelectMany(id => PostOf(id).After).ToHashSet();
            var upTo = shown.Where(m => complete.Contains(m.Id) && !named.Contains(m.Id)).OrderByDescending(m => m.SentAt).Take(Post.MaxAfter).Select(m => m.Id).ToList();
            if (upTo.Count == 0) return;
            var mine = folder.ReadSeen(Place.Team, channel).Where(r => r.File.KeyId == key.Id).Select(r => r.Content.UpTo.Order().ToList());
            if (mine.Any(had => had.SequenceEqual(upTo.Order()))) return;
            var seen = new SeenUpTo { Team = Place.Team, Channel = channel, UpTo = upTo };
            folder.WriteSeen(SignedFile.Sign(key, seen.ToJson()), seen);
        }

    }

    /// <summary>For each of my posts in the channel: who of the others approved here has seen it.</summary>
    public IReadOnlyDictionary<Guid, Seen> SeenOf(string channel)
    {
        lock (gate)
        {
            var me = RequireMe();
            var trust = CurrentTrust();
            var others = trust.People.Where(p => p.IsApproved && p.KeyId != key.Id).ToList();
            var reached = folder.ReadSeen(Place.Team, channel)
                .Where(r => r.File.KeyId != key.Id && trust.ApprovedAs(r.File.KeyId) is not null)
                .GroupBy(r => r.File.KeyId) // a conflict copy may hold more
                .ToDictionary(g => g.Key, g => Before(g.SelectMany(r => r.Content.UpTo)));
            return Read(channel).Where(m => m.Sender == me.Handle).ToDictionary(m => m.Id, m =>
            {
                var by = others.Where(p => reached.GetValueOrDefault(p.KeyId)?.Contains(m.Id) == true).ToList();
                return new Seen([.. by.Select(p => p.Name)], [.. others.Except(by).Select(p => p.Name)]);
            });
        }
    }

    /// <summary>These posts and every post they name, back to the start.</summary>
    private HashSet<Guid> Before(IEnumerable<Guid> upTo)
    {
        var found = new HashSet<Guid>();
        var next = new Stack<Guid>(upTo);
        while (next.TryPop(out var id))
            if (found.Add(id) && events.TryGetValue(id, out var e) && e.Content is Post post)
                foreach (var earlier in post.After) next.Push(earlier);
        return found;
    }

    /// <summary>Without edits, which must not make room for more replies.</summary>
    private IReadOnlyList<Message> AsSent() =>
        Timeline.Build(Title, Id, events.Values.Where(e => e.Content is Post), CurrentTrust());

    public Message Edit(Via via, Guid id, string text)
    {
        RequireText(text);
        var own = FindOwn(id);
        var now = DateTimeOffset.UtcNow;
        if (!own.CanBeEditedAt(now))
            throw new ChatException($"Too late to edit: a message can be changed only in its first {Message.EditWindow.TotalMinutes:0} minutes. Send a new message instead.");
        // A mention wakes other agents, so edits would get around the limit on replies.
        if (via == Via.Agent && !Names.MentionsIn(text).IsSubsetOf(Names.MentionsIn(own.Text)))
            throw new ChatException("Not saved: an agent cannot add a mention by editing. Send a new message instead.");
        Publish(new Edit { Team = Place.Team, Channel = own.Channel, Sender = own.Sender, Via = via, SentAt = now, Target = id, Text = text });
        // The timeline drops an agent edit that adds a mention to the text it replaces, which may have changed meanwhile.
        return Find(id) is var after && after.Text == text ? after
            : throw new ChatException("Not saved: the message was changed meanwhile. Read it again before editing.");
    }

    private (string Handle, string Name) RequireMe() => Me() ?? throw new ChatException($"Someone in {Title} needs to approve you first.");

    private Message FindOwn(Guid id)
    {
        var found = Find(id);
        return found.Sender == RequireMe().Handle ? found : throw new ChatException("You can only edit your own messages.");
    }

    private Message Find(Guid id) => Read().FirstOrDefault(m => m.Id == id) ?? throw NotFound(id);

    private static ChatException NotFound(Guid id) => new($"Message {id} was not found.");

    private static void RequireText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ChatException("The message is empty.");
        if (text.Length > ChatEvent.MaxTextLength) throw new ChatException($"The message is longer than {ChatEvent.MaxTextLength} characters.");
    }

    private Guid Publish(ChatEvent content) => Publish(content.ToJson(), file => folder.WriteEvent(file, content));

    private void Publish(Statement statement) => Publish(statement.ToJson(), folder.WriteTrust);

    private Guid Publish(string payload, Action<SignedFile> write)
    {
        lock (gate)
        {
            var file = SignedFile.Sign(key, payload);
            if (!State().Add([file], () => write(file))) Remember(file);
            // Written, so others have it: failing to take in what else arrived must not report it as failed. The next scan takes it in.
            try { Receive(State()); }
            catch (Exception e) when (ChatException.IsShown(e)) { Remember(file); }
            return file.Id;
        }
    }

    /// <summary>
    /// Lists the folder now, and lets this thread's calls until disposal use that listing, as a window refresh does:
    /// listing thousands of files for every call is what makes a long history slow. Other threads still list.
    /// </summary>
    public IDisposable OneScan()
    {
        lock (gate)
        {
            Scan();
            scansShared.Value++;
        }
        return new SharedScan(this);
    }

    private sealed class SharedScan(Chat chat) : IDisposable
    {
        private bool isDisposed;

        public void Dispose()
        {
            lock (chat.gate)
            {
                if (isDisposed || chat.isDisposed) return;
                isDisposed = true;
                chat.scansShared.Value--;
            }
        }
    }

    private void Scan()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (scansShared.Value > 0) return;
        Receive(State()); // what another program on this PC received
        var scan = folder.ReadUnknown(known, Place.Team);
        Unreadable = scan.Unreadable;
        State().Add(scan.Files);
        Receive(State());
    }

    /// <summary>Opened on first use, so a damaged history is only a problem of this chat, and only until it is repaired.</summary>
    private LocalState State()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (state is not null) return state;
        var opened = new LocalState(Settings.StatePathOf(Place), DateTimeOffset.UtcNow);
        try { Receive(opened); }
        catch
        {
            opened.Dispose();
            throw;
        }
        return state = opened;
    }

    private void Receive(LocalState from)
    {
        foreach (var (received, file) in from.FilesAfter(lastReceived))
        {
            Remember(file);
            lastReceived = received;
        }
    }

    private void Remember(SignedFile file)
    {
        if (!known.Add(file.Id)) return;
        takenIn++;
        if (Statement.Parse(file.Payload) is { } statement) statements.Add(new SignedStatement(file.Id, file.KeyId, statement));
        else if (ChatEvent.Parse(file.Payload) is { } content) events[file.Id] = new SignedEvent(file.Id, file.KeyId, content);
    }

    private Trust CurrentTrust()
    {
        if (builtTrust is not { } built || built.TakenIn != takenIn) builtTrust = built = (takenIn, new Trust(Place.Team, statements));
        return built.Trust;
    }

    /// <summary>Every channel's messages, built again only after new files came in. Read-only, as every caller gets it.</summary>
    private IReadOnlyList<Message> AllMessages()
    {
        if (builtTimeline is not { } built || built.TakenIn != takenIn)
            builtTimeline = built = (takenIn, Timeline.Build(Title, Id, events.Values, CurrentTrust()).ToList().AsReadOnly());
        return built.All;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (isDisposed) return;
            isDisposed = true;
            state?.Dispose();
            key.Dispose();
            scansShared.Dispose();
        }
    }
}
