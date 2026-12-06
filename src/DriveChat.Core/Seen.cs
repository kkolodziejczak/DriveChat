using System.Text;
using System.Text.Json;

namespace DriveChat.Core;

/// <summary>
/// A person's PC has seen the channel up to these posts, and everything they name before them. One file per person and
/// channel, replaced as they read on, so the folder does not fill up with receipts.
/// </summary>
public sealed record SeenUpTo
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };

    public required string Team { get; init; }
    public required string Channel { get; init; }
    public required IReadOnlyList<Guid> UpTo { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static SeenUpTo? Parse(byte[] payload)
    {
        try
        {
            return JsonSerializer.Deserialize<SeenUpTo>(Encoding.UTF8.GetString(payload), Options) is { } parsed
                && Names.IsValid(parsed.Channel) && parsed.UpTo.Count <= Post.MaxAfter ? parsed : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Who in the chat has seen one of my posts, and who not yet, by name.</summary>
public sealed record Seen(IReadOnlyList<string> By, IReadOnlyList<string> NotYet)
{
    public bool ByEveryone => NotYet.Count == 0;

    /// <summary>The same names, so the window knows when an eye changed.</summary>
    public bool Equals(Seen? other) => other is not null && By.SequenceEqual(other.By) && NotYet.SequenceEqual(other.NotYet);

    public override int GetHashCode() => HashCode.Combine(By.Count, NotYet.Count);
}
