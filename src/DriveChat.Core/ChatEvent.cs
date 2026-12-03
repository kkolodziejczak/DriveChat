using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DriveChat.Core;

[JsonConverter(typeof(JsonStringEnumConverter<Via>))]
public enum Via
{
    [JsonStringEnumMemberName("human")] Human,
    [JsonStringEnumMemberName("agent")] Agent,
}

/// <summary>What a message file says. Team and channel are signed, so a file cannot be moved elsewhere.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Post), "post")]
[JsonDerivedType(typeof(Edit), "edit")]
[JsonDerivedType(typeof(Delete), "delete")]
public abstract record ChatEvent
{
    public const int MaxTextLength = 20_000;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowOutOfOrderMetadataProperties = true,
        RespectNullableAnnotations = true,
    };

    public required string Team { get; init; }
    public required string Channel { get; init; }
    public required string Sender { get; init; }
    public required string SenderName { get; init; }
    public required Via Via { get; init; }
    public required DateTimeOffset SentAt { get; init; }
    public Guid Nonce { get; init; } = Guid.NewGuid(); // keeps two equal messages apart

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Anyone can write to the shared folder, so content that breaks the format is rejected here.</summary>
    public static ChatEvent? Parse(byte[] payload)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<ChatEvent>(Encoding.UTF8.GetString(payload), Options);
            return parsed is not null && Names.IsValid(parsed.Sender) && Names.IsValid(parsed.Channel) && Enum.IsDefined(parsed.Via)
                && parsed.SenderName.Length is > 0 and <= 80 && parsed.HasValidContent ? parsed : null;
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; } // an event without a kind
    }

    protected abstract bool HasValidContent { get; }

    protected static bool IsValidText(string text) => !string.IsNullOrWhiteSpace(text) && text.Length <= MaxTextLength;
}

public sealed record Post : ChatEvent
{
    public required string Text { get; init; }
    public Guid? ReplyTo { get; init; }
    protected override bool HasValidContent => IsValidText(Text);
}

public sealed record Edit : ChatEvent
{
    public required Guid Target { get; init; }
    public required string Text { get; init; }
    protected override bool HasValidContent => IsValidText(Text);
}

public sealed record Delete : ChatEvent
{
    public required Guid Target { get; init; }
    protected override bool HasValidContent => true;
}

public sealed record SignedEvent(Guid Id, string KeyId, ChatEvent Content);
