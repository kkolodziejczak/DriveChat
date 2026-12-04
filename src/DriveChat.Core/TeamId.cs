namespace DriveChat.Core;

/// <summary>A chat's identity: the founder's key id, which nobody else can claim, and a random part, because one person can start several chats.</summary>
public static class TeamId
{
    private const int KeyIdLength = 64;

    public static string New(IdentityKey founder) => $"{founder.Id}-{Guid.NewGuid():N}";

    public static string FounderOf(string team) => team.Split('-')[0];

    public static bool IsValid(string text) => text.Split('-') is [{ Length: KeyIdLength } key, { Length: 32 } random]
        && (key + random).All(char.IsAsciiHexDigitLower);
}
