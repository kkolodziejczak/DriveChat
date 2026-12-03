using System.Security.Cryptography;

namespace DriveChat.Core;

/// <summary>A key that signs. Its public half is the identity others vouch for.</summary>
public sealed class IdentityKey(ECDsa key) : IDisposable
{
    private const int CodeLength = 20;
    private const string CodeLetters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // without I, O, 0 and 1, which look alike

    public byte[] PublicKey { get; } = key.ExportSubjectPublicKeyInfo();
    public string Id => IdOf(PublicKey);

    public static string IdOf(byte[] publicKey) => Convert.ToHexStringLower(SHA256.HashData(publicKey));

    /// <summary>100 bits of the key's hash, short enough to read out on a call.</summary>
    public static string CodeOf(byte[] publicKey)
    {
        var hash = SHA256.HashData(publicKey);
        var letters = Enumerable.Range(0, CodeLength).Select(i =>
        {
            var bit = i * 5;
            var pair = (hash[bit / 8] << 8) | hash[bit / 8 + 1];
            return CodeLetters[(pair >> (11 - bit % 8)) & 31];
        });
        return string.Join('-', letters.Chunk(4).Select(c => new string(c)));
    }

    /// <summary>The key of this PC and Windows user, kept in the security chip where there is one. It cannot be exported.</summary>
    public static IdentityKey OfThisPc(string name)
    {
        var chip = new CngProvider("Microsoft Platform Crypto Provider");
        foreach (var provider in new[] { chip, CngProvider.MicrosoftSoftwareKeyStorageProvider })
        {
            if (TryOpen(name, provider) is { } existing) return existing;
        }
        try { return Create(name, chip); }
        catch (CryptographicException) { return Create(name, CngProvider.MicrosoftSoftwareKeyStorageProvider); } // no usable chip
    }

    private static IdentityKey? TryOpen(string name, CngProvider provider)
    {
        try { return CngKey.Exists(name, provider) ? new IdentityKey(new ECDsaCng(CngKey.Open(name, provider))) : null; }
        catch (CryptographicException) { return null; } // no usable chip
    }

    private static IdentityKey Create(string name, CngProvider provider) =>
        new(new ECDsaCng(CngKey.Create(CngAlgorithm.ECDsaP256, name, new CngKeyCreationParameters { Provider = provider, ExportPolicy = CngExportPolicies.None })));

    public byte[] Sign(byte[] data) => key.SignData(data, HashAlgorithmName.SHA256);

    public void Dispose() => key.Dispose();
}
