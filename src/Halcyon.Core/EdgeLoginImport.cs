using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Halcyon.Core;

/// <summary>
/// Reads the logins that the web engine (WebView2, i.e. Edge) saved in Halcyon's own profile, so they can move into the vault.
/// Chromium keeps them in "Login Data" (SQLite). Each password is AES-256-GCM encrypted ("v10": 3-byte prefix, 12-byte nonce,
/// ciphertext, 16-byte tag) with a key stored in "Local State", itself protected by Windows (DPAPI) for this user.
/// Newer formats (e.g. "v20", app-bound) can't be read this way; they're counted, never guessed at.
/// </summary>
public static class EdgeLoginImport
{
    /// <param name="Other">Passwords that aren't for a website (e.g. android://), so the vault can't take them.</param>
    public sealed record Result(List<PasswordCsv.Entry> Logins, int Unreadable, int Other = 0);

    /// <summary>What's left in the engine's store: how many passwords, and how many of them the vault doesn't have or can't be compared.</summary>
    public sealed record OldCopies(int Count, int Missing, int Unreadable)
    {
        /// <summary>Every one is in the vault. The engine can only delete all of them together, so this has to hold for all.</summary>
        public bool CanDelete => Count > 0 && Missing == 0 && Unreadable == 0;
    }

    /// <summary>
    /// Compares the engine's store with the vault. A login the vault has for the same site and username counts, whatever the
    /// password: the engine stopped saving when the vault came, so its copy is the same or older.
    /// </summary>
    public static OldCopies Compare(Result store, IReadOnlyList<Login> vault)
    {
        var missing = store.Logins.Count(e => Vault.OriginOf(e.Url) is not { } origin
                                              || !vault.Any(l => l.Username == e.Username && Vault.SameSite(l.Origin, origin)));
        return new OldCopies(store.Logins.Count + store.Unreadable + store.Other, missing + store.Other, store.Unreadable);
    }

    /// <summary>The AES key from Local State's JSON. <paramref name="unprotect"/> is DPAPI (ProtectedData.Unprotect, CurrentUser).</summary>
    public static byte[]? KeyFromLocalState(string localStateJson, Func<byte[], byte[]> unprotect)
    {
        try
        {
            using var doc = JsonDocument.Parse(localStateJson);
            if (!doc.RootElement.TryGetProperty("os_crypt", out var oc) || !oc.TryGetProperty("encrypted_key", out var k)) return null;
            var wrapped = Convert.FromBase64String(k.GetString() ?? "");
            if (wrapped.Length < 6 || !wrapped.AsSpan(0, 5).SequenceEqual("DPAPI"u8)) return null;
            var key = unprotect(wrapped[5..]);
            return key.Length == 32 ? key : null;
        }
        catch (Exception e) when (e is JsonException or FormatException or CryptographicException) { return null; }
    }

    /// <summary>
    /// Reads a Login Data file. It's copied first (the engine keeps it open), and the copy is deleted afterwards.
    /// Entries the user marked "never save" and non-web entries (e.g. android://) are skipped, the latter counted.
    /// </summary>
    public static Result Read(string loginDataPath, byte[] key)
    {
        var logins = new List<PasswordCsv.Entry>();
        int unreadable = 0, other = 0;
        var tmp = System.IO.Path.GetTempFileName();
        try
        {
            using (var src = new FileStream(loginDataPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = File.Create(tmp))
                src.CopyTo(dst);

            using var db = new SqliteConnection($"Data Source={tmp};Mode=ReadOnly;Pooling=False");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT origin_url, username_value, password_value FROM logins WHERE blacklisted_by_user = 0";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var url = r.IsDBNull(0) ? "" : r.GetString(0);
                var user = r.IsDBNull(1) ? "" : r.GetString(1);
                var blob = r.IsDBNull(2) ? [] : (byte[])r.GetValue(2);
                if (blob.Length == 0) continue;
                if (Vault.OriginOf(url) is null) { other++; continue; }
                if (Decrypt(blob, key) is { } pass) logins.Add(new PasswordCsv.Entry(url, user, pass, ""));
                else unreadable++;
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(tmp); } catch (IOException) { }
        }
        return new Result(logins, unreadable, other);
    }

    /// <summary>A "v10" value, or null for anything else (other versions, damaged data).</summary>
    internal static string? Decrypt(byte[] blob, byte[] key)
    {
        if (blob.Length < 3 + 12 + 16 || blob[0] != 'v' || blob[1] != '1' || blob[2] != '0') return null;
        var nonce = blob.AsSpan(3, 12);
        var cipher = blob.AsSpan(15, blob.Length - 15 - 16);
        var tag = blob.AsSpan(blob.Length - 16);
        var plain = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException) { return null; }
    }

    /// <summary>The "v10" encryption, for tests (making a synthetic Login Data).</summary>
    internal static byte[] Encrypt(string password, byte[] key)
    {
        var plain = Encoding.UTF8.GetBytes(password);
        var blob = new byte[3 + 12 + plain.Length + 16];
        "v10"u8.CopyTo(blob);
        RandomNumberGenerator.Fill(blob.AsSpan(3, 12));
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(blob.AsSpan(3, 12), plain, blob.AsSpan(15, plain.Length), blob.AsSpan(15 + plain.Length));
        return blob;
    }
}
