namespace DriveChat.Core;

/// <summary>Everything a person or an agent can do. The window, the CLI and MCP all use this class.</summary>
public sealed class Chat : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    private readonly SharedFolder folder;
    private readonly LocalState state;
    private readonly Lock gate = new(); // guards state and events
    private readonly Dictionary<Guid, StoredEvent> events;

    public Chat(Settings me)
    {
        Me = me;
        folder = new SharedFolder(me.Folder);
        state = new LocalState(me.StatePath, DateTimeOffset.UtcNow);
        events = state.Events().ToDictionary(s => s.Event.Id);
    }

    public Settings Me { get; }

    /// <summary>Files in the last scan that could not be read, such as ones still downloading.</summary>
    public int Unreadable { get; private set; }

    public IReadOnlyList<string> Channels() => folder.Channels();

    public void CreateChannel(string name) => folder.CreateChannel(name);

    public IReadOnlyList<Message> Read(string? channel = null)
    {
        if (channel is not null) folder.RequireChannel(channel);
        lock (gate)
        {
            var scan = folder.ReadUnknown(events.Keys.ToHashSet());
            Unreadable = scan.Unreadable;
            Remember(scan.Events);
            return Timeline.Build(events.Values.Where(s => channel is null || s.Channel == channel));
        }
    }

    /// <summary>Unread messages for this reader. An agent skips what other agents wrote, unless it mentions its owner.</summary>
    public IReadOnlyList<Message> ReadNew(Via reader, string? channel = null)
    {
        lock (gate)
        {
            var read = state.ReadBy(reader);
            return Read(channel).Where(m => m.SentAt >= state.JoinedAt && !read.Contains(m.Id)
                && !(m.Sender == Me.Handle && m.Via == reader)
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

    public IReadOnlyList<Message> Search(string text, string? channel = null) =>
        Read(channel).Where(m => m.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();

    /// <summary>Returns only the ids this call marked: an agent works on those and leaves the rest to another session.</summary>
    public IReadOnlyList<Guid> MarkRead(Via reader, IReadOnlyCollection<Guid> ids)
    {
        var known = Read().Select(m => m.Id).ToHashSet();
        foreach (var id in ids)
            if (!known.Contains(id)) throw NotFound(id);
        lock (gate) return state.MarkRead(reader, ids);
    }

    public Message Send(Via via, string channel, string text) => Send(via, channel, text, null);

    public Message Reply(Via via, Guid id, string text) => Send(via, Find(id).Channel, text, id);

    private Message Send(Via via, string channel, string text, Guid? replyTo)
    {
        RequireText(text);
        var inChannel = Read(channel);
        var now = DateTimeOffset.UtcNow;
        if (via == Via.Agent) AgentLoopGuard.RequireAllowed(inChannel, text, replyTo, now);
        var id = Guid.CreateVersion7();
        Publish(channel, new Post { Id = id, Sender = Me.Handle, SenderName = Me.Name, Via = via, SentAt = now, Text = text, ReplyTo = replyTo });
        return Find(id);
    }

    public Message Edit(Via via, Guid id, string text)
    {
        RequireText(text);
        var own = FindOwn(id);
        Publish(own.Channel, new Edit { Id = Guid.CreateVersion7(), Sender = Me.Handle, SenderName = Me.Name, Via = via, SentAt = DateTimeOffset.UtcNow, Target = id, Text = text });
        return Find(id);
    }

    public void Delete(Via via, Guid id)
    {
        var own = FindOwn(id);
        Publish(own.Channel, new Delete { Id = Guid.CreateVersion7(), Sender = Me.Handle, SenderName = Me.Name, Via = via, SentAt = DateTimeOffset.UtcNow, Target = id });
    }

    private Message FindOwn(Guid id)
    {
        var found = Find(id);
        return found.Sender == Me.Handle ? found : throw new ChatException("You can only edit or delete your own messages.");
    }

    private Message Find(Guid id) => Read().FirstOrDefault(m => m.Id == id) ?? throw NotFound(id);

    private static ChatException NotFound(Guid id) => new($"Message {id} was not found, or was deleted.");

    private static void RequireText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ChatException("The message is empty.");
        if (text.Length > ChatEvent.MaxTextLength) throw new ChatException($"The message is longer than {ChatEvent.MaxTextLength} characters.");
    }

    private void Publish(string channel, ChatEvent e)
    {
        folder.Write(channel, e);
        lock (gate) Remember([new StoredEvent(channel, e)]);
    }

    private void Remember(IReadOnlyList<StoredEvent> added)
    {
        if (added.Count == 0) return;
        state.Add(added);
        foreach (var e in added) events[e.Event.Id] = e;
    }

    public void Dispose()
    {
        lock (gate) state.Dispose();
    }
}
