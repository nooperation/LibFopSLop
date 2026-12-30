using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using LibFopSLop.Avalonia.Services;
using CipherMode = Javax.Crypto.CipherMode;

namespace LibFopSLop.Phone;

/// <summary>
/// Remembered passwords, encrypted with a key that Android keeps and never gives out, not even to this app. The app is
/// left out of backups, and a copy of its files is of no use on another phone.
/// </summary>
internal sealed class KeyStoreCredentials : ICredentialVault
{
    private const string Store = "AndroidKeyStore";
    private const string KeyName = "fopslop-credentials";
    private const string Method = "AES/GCM/NoPadding";
    private const int NonceLength = 12;
    private const int TagBits = 128;

    public byte[] Protect(byte[] clear)
    {
        using var cipher = Cipher.GetInstance(Method)!;
        cipher.Init(CipherMode.EncryptMode, FindKey() ?? MakeKey());
        // The key store insists on choosing the nonce itself
        return [.. cipher.GetIV()!, .. cipher.DoFinal(clear)!];
    }

    public byte[] Unprotect(byte[] kept)
    {
        if (kept.Length <= NonceLength || FindKey() is not { } key)
        {
            throw new System.Security.Cryptography.CryptographicException("The key is gone, or this is no kept password.");
        }

        using var cipher = Cipher.GetInstance(Method)!;
        using var nonce = new GCMParameterSpec(TagBits, kept, 0, NonceLength);
        cipher.Init(CipherMode.DecryptMode, key, nonce);
        return cipher.DoFinal(kept, NonceLength, kept.Length - NonceLength)!;
    }

    private static IKey? FindKey()
    {
        using var store = KeyStore.GetInstance(Store)!;
        store.Load(null);
        return store.GetKey(KeyName, null);
    }

    private static IKey MakeKey()
    {
        using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Store)!;
        generator.Init(new KeyGenParameterSpec.Builder(KeyName, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!
            .SetKeySize(256)!
            .Build());
        return generator.GenerateKey()!;
    }
}
