using System.Security.Cryptography;

namespace Umbrella.Wallet.Infrastructure;

/// <summary>
/// The vault keys this session's password has already been stretched into, so going back to a wallet does
/// not cost the 128 MiB derivation again.
///
/// It is only for switching between wallets while one is open, when the session already holds the password
/// itself in memory: a key here opens one vault file, the password beside it opens all of them. A password a
/// person types (unlock, send, reveal the phrase) never goes through here; it is always derived in full.
///
/// Bound to one password, and to one key file beside it: asked for any other, it has nothing. Emptied, and the
/// bytes overwritten, when the wallet locks.
/// </summary>
public sealed class SessionVaultKeys : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);
    private readonly string _password;
    private readonly byte[]? _factor;
    private bool _closed;

    public SessionVaultKeys(string password, byte[]? keyFileSecret)
    {
        _password = password;
        _factor = keyFileSecret is null ? null : (byte[])keyFileSecret.Clone();
    }

    /// <summary>True when this is still open and belongs to that password, and the derivation asked for uses
    /// either no key file or this session's one.</summary>
    public bool Serves(string password, byte[]? keyFileSecret)
    {
        lock (_gate)
        {
            return !_closed && string.Equals(password, _password, StringComparison.Ordinal) &&
                   (keyFileSecret is null ||
                    (_factor is not null && CryptographicOperations.FixedTimeEquals(_factor, keyFileSecret)));
        }
    }

    /// <summary>How many keys are held (for tests).</summary>
    public int Count
    {
        get { lock (_gate) return _keys.Count; }
    }

    /// <summary>
    /// The key for a slot: from memory, or derived and remembered. The caller gets its own copy and clears
    /// it. <paramref name="withFactor"/> keeps the two derivations of one slot (with the key file and
    /// without it) apart.
    /// </summary>
    internal byte[] Get(byte[] salt, byte version, bool withFactor, Func<byte[]> derive)
    {
        var id = $"{version}:{(withFactor ? 1 : 0)}:{Convert.ToHexString(salt)}";
        lock (_gate)
        {
            if (_keys.TryGetValue(id, out var known)) return (byte[])known.Clone();
        }

        var key = derive();
        lock (_gate)
        {
            // Locked while this was being worked out: nothing is kept.
            if (!_closed && !_keys.ContainsKey(id)) _keys[id] = (byte[])key.Clone();
        }

        return key;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            foreach (var key in _keys.Values) CryptographicOperations.ZeroMemory(key);
            _keys.Clear();
            if (_factor is not null) CryptographicOperations.ZeroMemory(_factor);
        }
    }
}
