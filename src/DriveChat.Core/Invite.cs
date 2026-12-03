using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace DriveChat.Core;

/// <summary>
/// Sent to a new person outside the shared folder, such as in Teams. Its secret proves later that a request came from them,
/// and the team id pins whom their app trusts, so nobody has to compare codes.
/// </summary>
public sealed record Invite(string Team, byte[] Secret)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private const string Prefix = "drivechat-invite:";
    private const int TeamBytes = 32;
    private const int SecretBytes = 16;

    public static Invite CreateFor(string team) => new(team, RandomNumberGenerator.GetBytes(SecretBytes));

    public override string ToString() => Prefix + Base64Url.EncodeToString([.. Convert.FromHexString(Team), .. Secret]);

    /// <summary>Finds the invite anywhere in pasted text, so people can paste the whole message.</summary>
    public static Invite Parse(string pasted)
    {
        var start = pasted.IndexOf(Prefix, StringComparison.OrdinalIgnoreCase);
        var code = start < 0 ? "" : new string(pasted[(start + Prefix.Length)..].TakeWhile(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        var bytes = Base64Url.IsValid(code) ? Base64Url.DecodeFromChars(code) : [];
        return bytes.Length == TeamBytes + SecretBytes
            ? new Invite(Convert.ToHexStringLower(bytes[..TeamBytes]), bytes[TeamBytes..])
            : throw new ChatException("That is not a complete DriveChat invite. Paste the whole message you received.");
    }

    public byte[] ProofFor(string keyId, string handle, string name) =>
        HMACSHA256.HashData(Secret, Encoding.UTF8.GetBytes($"{Team}\n{keyId}\n{handle}\n{name}"));
}
