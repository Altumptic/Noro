using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Umbrella.Wallet.Infrastructure;

/// <summary>
/// Linux: AES-256-GCM with a random key kept in the desktop's keyring (GNOME Keyring, KWallet, KeePassXC:
/// whatever answers the Secret Service interface), through the system's own libsecret. The keyring file is
/// encrypted with the login password, so a copied home folder does not hold the key.
///
/// Not every Linux system has a keyring, or an unlocked one. <see cref="Connect"/> then returns null and
/// the caller goes on without a seal, as on any device that has none.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class SecretServiceSeal : IDeviceSeal
{
    private const string SchemaName = "com.altumptic.noro.DeviceKey";
    private const string Label = "Noro: key for wallet names and settings";
    private const int KeyBytes = 32;

    private readonly string _key;

    private SecretServiceSeal(string key) => _key = key;

    public byte[] Seal(byte[] data, string purpose) => SealedFile.Seal(data, _key, Domain(purpose));

    public byte[]? Open(byte[] blob, string purpose) => SealedFile.Open(blob, _key, Domain(purpose), out _);

    private static string Domain(string purpose) => "noro-device:" + purpose;

    /// <summary>
    /// The seal with this account's key, created on first use; null when there is no keyring to keep it in.
    ///
    /// A key that is there but locked makes the system ask for the keyring password. If that is refused,
    /// the answer is null: a second key would replace the first, and what the first one sealed would be
    /// lost. A new key is only ever put into a keyring that is already open, so a first start asks nothing.
    /// </summary>
    public static SecretServiceSeal? Connect()
    {
        // Without a session bus the library would try to start one.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")) &&
            !File.Exists(Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/nonexistent", "bus")))
            return null;

        try
        {
            using var keyring = new Keyring();
            if (!keyring.HasKey())
            {
                if (!keyring.IsOpen()) return null;
                keyring.Store(Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes)));
            }

            return keyring.Read() is { } key ? new SecretServiceSeal(key) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or KeyringException)
        {
            return null;
        }
    }

    private sealed class KeyringException(string message) : Exception(message);

    /// <summary>The few libsecret calls this needs, for the one item it keeps.</summary>
    private sealed class Keyring : IDisposable
    {
        private const int SearchAll = 1 << 1;

        private readonly IntPtr _name = Marshal.StringToCoTaskMemUTF8(SchemaName);
        private readonly IntPtr _attributeName = Marshal.StringToCoTaskMemUTF8("use");
        private readonly IntPtr _attributeValue = Marshal.StringToCoTaskMemUTF8("device-key");
        private readonly IntPtr _schema;
        private readonly IntPtr _attributes;

        public Keyring()
        {
            // struct SecretSchema { const char *name; int flags; struct { const char *name; int type; }
            // attributes[32]; int reserved; void *reserved1..7; } — one string attribute, the rest zero.
            var size = 2 * IntPtr.Size + 32 * 2 * IntPtr.Size + 8 * IntPtr.Size;
            _schema = Marshal.AllocCoTaskMem(size);
            Marshal.Copy(new byte[size], 0, _schema, size);
            Marshal.WriteIntPtr(_schema, _name);
            Marshal.WriteIntPtr(_schema, 2 * IntPtr.Size, _attributeName);

            var glib = NativeLibrary.Load("libglib-2.0.so.0");
            _attributes = g_hash_table_new(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
            g_hash_table_insert(_attributes, _attributeName, _attributeValue);
        }

        /// <summary>Whether the key is there, locked or not. Never asks for a password.</summary>
        public bool HasKey()
        {
            var found = secret_password_searchv_sync(_schema, _attributes, SearchAll, IntPtr.Zero, out var error);
            ThrowIf(error);
            if (found == IntPtr.Zero) return false;
            for (var at = found; at != IntPtr.Zero; at = Marshal.ReadIntPtr(at, IntPtr.Size))
                g_object_unref(Marshal.ReadIntPtr(at));
            g_list_free(found);
            return true;
        }

        /// <summary>Whether the default keyring exists and is unlocked. Never asks for a password.</summary>
        public bool IsOpen()
        {
            var service = secret_service_get_sync(0, IntPtr.Zero, out var error);
            ThrowIf(error);
            var collection = secret_collection_for_alias_sync(service, "default", 0, IntPtr.Zero, out error);
            g_object_unref(service);
            ThrowIf(error);
            if (collection == IntPtr.Zero) return false;
            var locked = secret_collection_get_locked(collection);
            g_object_unref(collection);
            return locked == 0;
        }

        public void Store(string key)
        {
            var stored = secret_password_storev_sync(_schema, _attributes, "default", Label, key, IntPtr.Zero, out var error);
            ThrowIf(error);
            if (stored == 0) throw new KeyringException("The keyring did not keep the key.");
        }

        /// <summary>The key; null when the person does not unlock the keyring.</summary>
        public string? Read()
        {
            var text = secret_password_lookupv_sync(_schema, _attributes, IntPtr.Zero, out var error);
            ThrowIf(error);
            if (text == IntPtr.Zero) return null;
            var key = Marshal.PtrToStringUTF8(text)!;
            secret_password_free(text);
            return key;
        }

        private static void ThrowIf(IntPtr error)
        {
            if (error == IntPtr.Zero) return;
            // struct GError { guint32 domain; gint code; gchar *message; }
            var message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8));
            g_error_free(error);
            throw new KeyringException(message ?? "The keyring did not answer.");
        }

        public void Dispose()
        {
            g_hash_table_unref(_attributes);
            Marshal.FreeCoTaskMem(_schema);
            Marshal.FreeCoTaskMem(_name);
            Marshal.FreeCoTaskMem(_attributeName);
            Marshal.FreeCoTaskMem(_attributeValue);
        }

        private const string Library = "libsecret-1.so.0";
        private const string GLib = "libglib-2.0.so.0";

        [DllImport(Library)]
        private static extern IntPtr secret_password_searchv_sync(
            IntPtr schema, IntPtr attributes, int flags, IntPtr cancellable, out IntPtr error);

        [DllImport(Library)]
        private static extern IntPtr secret_password_lookupv_sync(
            IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

        [DllImport(Library)]
        private static extern int secret_password_storev_sync(
            IntPtr schema, IntPtr attributes, [MarshalAs(UnmanagedType.LPUTF8Str)] string collection,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string label, [MarshalAs(UnmanagedType.LPUTF8Str)] string password,
            IntPtr cancellable, out IntPtr error);

        [DllImport(Library)]
        private static extern void secret_password_free(IntPtr password);

        [DllImport(Library)]
        private static extern IntPtr secret_service_get_sync(int flags, IntPtr cancellable, out IntPtr error);

        [DllImport(Library)]
        private static extern IntPtr secret_collection_for_alias_sync(
            IntPtr service, [MarshalAs(UnmanagedType.LPUTF8Str)] string alias, int flags, IntPtr cancellable, out IntPtr error);

        [DllImport(Library)]
        private static extern int secret_collection_get_locked(IntPtr collection);

        [DllImport(GLib)]
        private static extern IntPtr g_hash_table_new(IntPtr hash, IntPtr equal);

        [DllImport(GLib)]
        private static extern int g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);

        [DllImport(GLib)]
        private static extern void g_hash_table_unref(IntPtr table);

        [DllImport(GLib)]
        private static extern void g_list_free(IntPtr list);

        [DllImport(GLib)]
        private static extern void g_error_free(IntPtr error);

        [DllImport("libgobject-2.0.so.0")]
        private static extern void g_object_unref(IntPtr instance);
    }
}
