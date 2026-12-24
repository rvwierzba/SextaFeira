using System.Security.Cryptography;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using SextaFeira.Infrastructure.Storage;
using CipherMode = Javax.Crypto.CipherMode;

namespace SextaFeira.Android;

/// <summary>A senha da cifra mora no cofre do Android: nem o próprio aplicativo consegue lê-la, só usá-la.</summary>
public sealed class PhoneVault : ISecretBox
{
    private const string Vault = "AndroidKeyStore", Alias = "configuracoes", Mode = "AES/GCM/NoPadding";
    private const int Nonce = 12, TagBits = 128;

    public byte[] Seal(byte[] plain)
    {
        try
        {
            var cipher = Cipher.GetInstance(Mode)!;
            cipher.Init(CipherMode.EncryptMode, Key());
            return [.. cipher.GetIV()!, .. cipher.DoFinal(plain)!];
        }
        catch (Java.Lang.Exception ex) { throw new CryptographicException("O cofre do Android não respondeu.", ex); }
    }

    public byte[] Open(byte[] sealedData)
    {
        if (sealedData.Length <= Nonce) throw new CryptographicException("curto demais");
        try
        {
            var cipher = Cipher.GetInstance(Mode)!;
            cipher.Init(CipherMode.DecryptMode, Key(), new GCMParameterSpec(TagBits, sealedData, 0, Nonce));
            return cipher.DoFinal(sealedData, Nonce, sealedData.Length - Nonce)!;
        }
        catch (Java.Lang.Exception ex) { throw new CryptographicException(ex.Message, ex); }
    }

    private static IKey Key()
    {
        var store = KeyStore.GetInstance(Vault)!;
        store.Load(null);
        if (store.GetKey(Alias, null) is { } saved) return saved;
        var maker = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Vault)!;
        maker.Init(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!.SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!.SetKeySize(256)!.Build()!);
        return maker.GenerateKey()!;
    }
}
