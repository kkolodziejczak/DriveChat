namespace DriveChat.Core;

/// <summary>A post as it reads now, after its edits. Deleted posts and posts by people not approved have no Message.</summary>
public sealed record Message(
    Guid Id, string Chat, string Channel, string Sender, string SenderName, Via Via, DateTimeOffset SentAt,
    string Text, Guid? ReplyTo, Via? EditedVia)
{
    public bool Mentions(string handle) => Names.MentionsIn(Text).Contains(handle);
}

public static class Timeline
{
    public static IReadOnlyList<Message> Build(string chat, IEnumerable<SignedEvent> events, Trust trust)
    {
        var all = events.Where(e => trust.ApprovedAs(e.KeyId)?.Handle == e.Content.Sender)
            .OrderBy(e => e.Content.SentAt).ThenBy(e => e.Id).ToList();
        var posts = all.Where(e => e.Content is Post).ToDictionary(e => e.Id);
        var deleted = new HashSet<Guid>();
        var edits = new Dictionary<Guid, Edit>();

        foreach (var e in all)
        {
            if (e.Content is Delete delete && BySamePerson(e, delete.Target)) deleted.Add(delete.Target);
            if (e.Content is Edit edit && BySamePerson(e, edit.Target)) edits[edit.Target] = edit;
        }

        return all.Where(e => e.Content is Post && !deleted.Contains(e.Id)).Select(e =>
        {
            var post = (Post)e.Content;
            var edit = edits.GetValueOrDefault(e.Id);
            return new Message(e.Id, chat, post.Channel, post.Sender, trust.ApprovedAs(e.KeyId)!.Value.Name, post.Via, post.SentAt,
                edit?.Text ?? post.Text, post.ReplyTo, edit?.Via);
        }).ToList();

        bool BySamePerson(SignedEvent change, Guid target) => posts.TryGetValue(target, out var post)
            && post.Content.Channel == change.Content.Channel && post.Content.Sender == change.Content.Sender;
    }
}
