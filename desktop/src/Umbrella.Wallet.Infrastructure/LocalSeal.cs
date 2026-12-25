using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Umbrella.Wallet.Infrastructure;

/// <summary>Encrypts with a key the operating system keeps for this account on this device.</summary>
public interface IDeviceSeal
{
    byte[] Seal(byte[] data, string purpose);

    /// <summary>The data, or null when this device's key does not open it.</summary>
    byte[]? Open(byte[] blob, string purpose);
}

/// <summary>
/// For what the wallet has to read before any password is typed, so no password can protect it: wallet
/// names in the wallet list, and the private fields of the settings. Sealed with the system's own key —
/// DPAPI on Windows, the Android Keystore on a phone, the desktop's keyring on Linux — so a copied data
/// folder does not show them.
///
/// It does not hide them from a program already running as the same user. A Linux system without a keyring
/// has no such key; there the fields stay plain, readable by the owner only.
///
/// Nothing that money depends on goes through here: when the key is gone (a data folder moved to another
/// computer, a reinstalled system), names and preferences are lost, never a wallet.
/// </summary>
public static class LocalSeal
{
    /// <summary>The platform's seal, or null where there is none. The Android app and the Linux one
    /// (<see cref="SecretServiceSeal"/>) set theirs at start.</summary>
    public static IDeviceSeal? Device { get; set; } =
        OperatingSystem.IsWindows() ? new WindowsDataProtection() : null;

    /// <summary>The text sealed, as base64; null when it cannot be, and the caller keeps it as it was.</summary>
    public static string? TrySeal(string text, string purpose)
    {
        if (Device is not { } device) return null;
        try { return Convert.ToBase64String(device.Seal(Encoding.UTF8.GetBytes(text), purpose)); }
        catch { return null; }
    }

    /// <summary>The text, or null when this device cannot open it.</summary>
    public static string? TryOpen(string sealedText, string purpose)
    {
        if (Device is not { } device) return null;
        try
        {
            return device.Open(Convert.FromBase64String(sealedText), purpose) is { } data
                ? Encoding.UTF8.GetString(data)
                : null;
        }
        catch { return null; }
    }
}

/// <summary>Windows DPAPI, for the current user. The purpose is mixed in, so one field's blob does not
/// open as another's.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDataProtection : IDeviceSeal
{
    private const int NoUserInterface = 0x1;

    public byte[] Seal(byte[] data, string purpose) =>
        Run(data, purpose, protect: true) ?? throw new InvalidOperationException("Windows could not protect the data.");

    public byte[]? Open(byte[] blob, string purpose) => Run(blob, purpose, protect: false);

    private static byte[]? Run(byte[] input, string purpose, bool protect)
    {
        var entropy = Encoding.UTF8.GetBytes("phobia:" + purpose);
        var inputHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var output = default(Blob);
        try
        {
            var data = new Blob { Length = input.Length, Data = inputHandle.AddrOfPinnedObject() };
            var extra = new Blob { Length = entropy.Length, Data = entropyHandle.AddrOfPinnedObject() };
            var ok = protect
                ? CryptProtectData(ref data, null, ref extra, IntPtr.Zero, IntPtr.Zero, NoUserInterface, ref output)
                : CryptUnprotectData(ref data, IntPtr.Zero, ref extra, IntPtr.Zero, IntPtr.Zero, NoUserInterface, ref output);
            if (!ok) return null;

            var result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, output.Length);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
            inputHandle.Free();
            entropyHandle.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Length;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref Blob dataIn, string? description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(
        ref Blob dataIn, IntPtr description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
