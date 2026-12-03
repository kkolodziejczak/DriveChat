using System.Security.Cryptography;

namespace DriveChat.Core;

/// <summary>A key that signs. Its public half is the identity others approve.</summary>
public sealed class IdentityKey(ECDsa key) : IDisposable
{
    public byte[] PublicKey { get; } = key.ExportSubjectPublicKeyInfo();
    public string Id => IdOf(PublicKey);

    public static string IdOf(byte[] publicKey) => Convert.ToHexStringLower(SHA256.HashData(publicKey));

    /// <summary>The key of this PC and Windows user, kept in the security chip where there is one. It cannot be exported.</summary>
    public static IdentityKey OfThisPc(string name)
    {
        // The chip lets programs that start together create the key twice, so only one may look and create at a time.
        using var oneAtATime = new Mutex(false, $@"Local\{name}");
        try { oneAtATime.WaitOne(); }
        catch (AbandonedMutexException) { } // the other program ended; the key is either there or not
        try
        {
            var chip = new CngProvider("Microsoft Platform Crypto Provider");
            if ((TryOpen(name, chip) ?? TryOpen(name, CngProvider.MicrosoftSoftwareKeyStorageProvider)) is { } existing) return existing;
            try { return Create(name, chip); }
            catch (CryptographicException) { return Create(name, CngProvider.MicrosoftSoftwareKeyStorageProvider); } // no usable chip
        }
        finally { oneAtATime.ReleaseMutex(); }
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
