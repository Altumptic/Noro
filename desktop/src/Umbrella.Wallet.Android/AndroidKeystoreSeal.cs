using System.Text;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Mobile;

/// <summary>
/// The phone's <see cref="IDeviceSeal"/>: AES-256-GCM with a key that is made inside the Android Keystore
/// and never leaves it. Blob: one byte of IV length, the IV, then the ciphertext and its tag.
/// </summary>
internal sealed class AndroidKeystoreSeal : IDeviceSeal
{
    private const string Store = "AndroidKeyStore";
    private const string Alias = "phobia.local.v1";
    private const string Transformation = "AES/GCM/NoPadding";

    public byte[] Seal(byte[] data, string purpose)
    {
        var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(CipherMode.EncryptMode, Key());
        cipher.UpdateAAD(Encoding.UTF8.GetBytes("phobia:" + purpose));
        var body = cipher.DoFinal(data)!;
        var iv = cipher.GetIV()!;
        return [(byte)iv.Length, .. iv, .. body];
    }

    public byte[]? Open(byte[] blob, string purpose)
    {
        if (blob.Length < 2 || blob.Length < 1 + blob[0]) return null;
        var iv = blob.AsSpan(1, blob[0]).ToArray();
        var body = blob.AsSpan(1 + blob[0]).ToArray();

        var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(CipherMode.DecryptMode, Key(), new GCMParameterSpec(128, iv));
        cipher.UpdateAAD(Encoding.UTF8.GetBytes("phobia:" + purpose));
        return cipher.DoFinal(body);
    }

    private static readonly object Gate = new();

    private static IKey Key()
    {
        lock (Gate)
        {
            var store = KeyStore.GetInstance(Store)!;
            store.Load(null);
            if (store.GetKey(Alias, null) is { } existing) return existing;

            var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Store)!;
            generator.Init(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                .SetBlockModes(KeyProperties.BlockModeGcm)!
                .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!
                .SetKeySize(256)!
                .Build());
            return generator.GenerateKey()!;
        }
    }
}
