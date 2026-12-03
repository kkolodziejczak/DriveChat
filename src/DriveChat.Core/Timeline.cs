namespace DriveChat.Core;

/// <summary>A post as it reads now, after its edits. Deleted posts have no Message.</summary>
public sealed record Message(
    Guid Id, string Channel, string Sender, string SenderName, Via Via, DateTimeOffset SentAt,
    string Text, Guid? ReplyTo, Via? EditedVia)
{
    public bool Mentions(string handle) => Names.MentionsIn(Text).Contains(handle);
}

public sealed record StoredEvent(string Channel, ChatEvent Event);

public static class Timeline
{
    /// <summary>The same events give the same result on every PC, whatever order they arrived in.</summary>
    public static IReadOnlyList<Message> Build(IEnumerable<StoredEvent> stored)
    {
        var all = stored.OrderBy(s => s.Event.SentAt).ThenBy(s => s.Event.Id).ToList();
        var posts = all.Where(s => s.Event is Post).ToDictionary(s => s.Event.Id);
        var deleted = new HashSet<Guid>();
        var edits = new Dictionary<Guid, Edit>();

        foreach (var (channel, e) in all)
        {
            if (e is Delete delete && IsOwn(delete.Target)) deleted.Add(delete.Target);
            if (e is Edit edit && IsOwn(edit.Target)) edits[edit.Target] = edit;

            bool IsOwn(Guid target) => posts.TryGetValue(target, out var post)
                && post.Channel == channel && post.Event.Sender == e.Sender;
        }

        return all.Where(s => s.Event is Post && !deleted.Contains(s.Event.Id)).Select(s =>
        {
            var post = (Post)s.Event;
            var edit = edits.GetValueOrDefault(post.Id);
            return new Message(post.Id, s.Channel, post.Sender, post.SenderName, post.Via, post.SentAt,
                edit?.Text ?? post.Text, post.ReplyTo, edit?.Via);
        }).ToList();
    }
}
