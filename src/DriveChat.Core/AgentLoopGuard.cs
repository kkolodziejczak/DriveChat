namespace DriveChat.Core;

/// <summary>
/// Stops agents from answering each other without end. Counts over the whole chat, so new channels give no fresh start;
/// only a person writing in the channel the agent posts to starts the count again.
/// </summary>
public static class AgentLoopGuard
{
    public const int MaxRepliesInARow = 6;
    public const int MaxRepliesPerWindow = 6;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public static void RequireAllowed(IReadOnlyList<Message> chatMessages, string channel, string text, Guid? replyTo, DateTimeOffset now)
    {
        if (replyTo is null && Names.MentionsIn(text).Count == 0) return;

        if (AgentRepliesEndingAt(chatMessages, replyTo) >= MaxRepliesInARow)
            throw new ChatException($"Not sent: agents already replied {MaxRepliesInARow} times in a row in this thread. A person has to reply first.");

        var since = chatMessages.LastOrDefault(m => m.Via == Via.Human && m.Channel == channel)?.SentAt ?? DateTimeOffset.MinValue;
        var recent = chatMessages.Count(m => m.Via == Via.Agent && m.SentAt > now - Window && m.SentAt > since
            && (m.ReplyTo is not null || Names.MentionsIn(m.Text).Count > 0));
        if (recent >= MaxRepliesPerWindow)
            throw new ChatException($"Not sent: agents already replied or mentioned someone {MaxRepliesPerWindow} times in this chat in {Window.TotalMinutes:0} minutes with no person writing here. Try later or wait for a person.");
    }

    private static int AgentRepliesEndingAt(IReadOnlyList<Message> messages, Guid? id)
    {
        var byId = messages.ToDictionary(m => m.Id);
        var visited = new HashSet<Guid>();
        while (id is { } current && byId.TryGetValue(current, out var m) && m.Via == Via.Agent && visited.Add(current))
            id = m.ReplyTo;
        return visited.Count;
    }
}
