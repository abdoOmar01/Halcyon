using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Halcyon.Core;

/// <summary>A saved login. <see cref="Origin"/> is "https://example.com" (scheme, host and any port; no path).</summary>
public sealed record Login(string Id, string Origin, string Username, string Password, string Note, long Created, long Updated, long LastUsed);

/// <summary>The vault was locked meanwhile (by its timer, by Windows locking, or in another window), so nothing was changed.</summary>
public sealed class VaultLockedException() : InvalidOperationException("Your passwords were locked meanwhile. Unlock them and try again.");

/// <summary>
/// Halcyon's password vault: one file, encrypted with a key derived from the master password. Everything inside is encrypted,
/// sites and usernames included, so the file doesn't even say which sites you use.
/// <para>Layout: "HCV1" | iterations (int32 LE) | salt (16) | nonce (12) | tag (16) | AES-256-GCM ciphertext of the JSON body.
/// The first 36 bytes (magic to nonce) are authenticated too, so the header can't be swapped.</para>
/// There's no way back in without the master password: no recovery key, no copy anywhere else.
/// </summary>
public sealed class Vault
{
    public const int DefaultIterations = 600_000;
    private static readonly byte[] Magic = "HCV1"u8.ToArray();
    private const int HeaderSize = 4 + 4 + 16 + 12;

    private readonly string _path;
    private byte[] _key;
    private byte[] _salt;
    private int _iterations;
    private Body _body;
    /// <summary>Every change and save holds this: changing the master password runs on another thread than the rest.</summary>
    private readonly Lock _gate = new();
    private bool _locked;

    private sealed class Body
    {
        public List<Login> Logins { get; set; } = [];
        public List<string> NeverSave { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private Vault(string path, byte[] key, byte[] salt, int iterations, Body body)
    {
        _path = path; _key = key; _salt = salt; _iterations = iterations; _body = body;
    }

    public string Path => _path;
    public IReadOnlyList<Login> Logins => _body.Logins;
    public IReadOnlyList<string> NeverSave => _body.NeverSave;

    /// <summary>Is there a vault here? The copy from before the last save (.bak) counts too: <see cref="Unlock"/> brings it back.</summary>
    public static bool Exists(string path) => File.Exists(path) || File.Exists(path + ".bak");

    /// <summary>Does this file start like a vault? (Whether the rest is whole only shows with the master password.)</summary>
    public static bool LooksWhole(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var start = new byte[8];
            return f.Length >= HeaderSize + 16 && f.ReadAtLeast(start, 8, throwOnEndOfStream: false) == 8
                   && start.AsSpan(0, 4).SequenceEqual(Magic) && BitConverter.ToInt32(start, 4) is >= 10_000 and <= 50_000_000;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The vault file is gone but the copy from before the last save is still there: put that back.</summary>
    private static void BringBackCopy(string path)
    {
        if (!File.Exists(path) && File.Exists(path + ".bak"))
        {
            File.Copy(path + ".bak", path + ".tmp", overwrite: true);
            File.Move(path + ".tmp", path);
        }
    }

    /// <summary>Makes a new, empty vault file. Fails if one is already there.</summary>
    public static Vault Create(string path, string password, int iterations = DefaultIterations)
    {
        if (Exists(path)) throw new IOException("A vault already exists.");
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("The master password can't be empty.", nameof(password));
        var salt = RandomNumberGenerator.GetBytes(16);
        var vault = new Vault(path, Derive(password, salt, iterations), salt, iterations, new Body());
        vault.Save();
        return vault;
    }

    /// <summary>Opens the vault, or returns null if the password is wrong (or the file was tampered with).</summary>
    public static Vault? Unlock(string path, string password)
    {
        BringBackCopy(path);
        var data = File.ReadAllBytes(path);
        if (data.Length < HeaderSize + 16 || !data.AsSpan(0, 4).SequenceEqual(Magic))
            throw new InvalidDataException("This isn't a Halcyon vault file.");
        var iterations = BitConverter.ToInt32(data, 4);
        if (iterations is < 10_000 or > 50_000_000) throw new InvalidDataException("The vault file's header is damaged.");
        var salt = data[8..24];
        var key = Derive(password, salt, iterations);
        var body = Decrypt(data, key);
        if (body is null) { CryptographicOperations.ZeroMemory(key); return null; }
        return new Vault(path, key, salt, iterations,
            JsonSerializer.Deserialize<Body>(body, Json) ?? new Body());
    }

    /// <summary>
    /// Re-encrypts everything under a new master password (and a fresh salt). The new key is only taken once the file is
    /// saved with it, so a failed save leaves the old password working.
    /// </summary>
    public void ChangePassword(string newPassword, int iterations = DefaultIterations)
    {
        if (string.IsNullOrEmpty(newPassword)) throw new ArgumentException("The master password can't be empty.", nameof(newPassword));
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Derive(newPassword, salt, iterations); // slow, so outside the lock
        lock (_gate)
        {
            try
            {
                ThrowIfLocked();
                Write(key, salt, iterations);
            }
            catch { CryptographicOperations.ZeroMemory(key); throw; }
            CryptographicOperations.ZeroMemory(_key);
            _key = key; _salt = salt; _iterations = iterations;
            // Once more, so the copy (.bak) doesn't open with the old password either. The change itself is already saved.
            try { Write(_key, _salt, _iterations); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Forgets the key and the logins. The object is useless afterwards: changing or saving it throws
    /// <see cref="VaultLockedException"/>. Unlock again for a new one.
    /// </summary>
    public void Lock()
    {
        lock (_gate)
        {
            _locked = true;
            CryptographicOperations.ZeroMemory(_key);
            _body = new Body();
        }
    }

    public bool IsLocked { get { lock (_gate) return _locked; } }

    private void ThrowIfLocked() { if (_locked) throw new VaultLockedException(); }

    /// <summary>Makes a change that saves. If it can't be saved it's undone, so the next save doesn't write it after all.</summary>
    private T Change<T>(Func<T> change)
    {
        lock (_gate)
        {
            ThrowIfLocked();
            var before = new Body { Logins = [.. _body.Logins], NeverSave = [.. _body.NeverSave] };
            try { return change(); }
            catch { _body = before; throw; }
        }
    }

    // ---- Logins ------------------------------------------------------------------------------

    /// <summary>Logins that may be filled on a page at <paramref name="url"/> (see <see cref="Matches"/>), most recently used first.</summary>
    public List<Login> Find(string url) =>
        OriginOf(url) is { } origin
            ? _body.Logins.Where(l => Matches(l.Origin, origin)).OrderByDescending(l => l.LastUsed).ThenBy(l => l.Username).ToList()
            : [];

    /// <summary>The login for this site and username, if one is saved.</summary>
    public Login? Get(string url, string username) =>
        OriginOf(url) is { } origin
            ? _body.Logins.FirstOrDefault(l => SameSite(l.Origin, origin) && l.Username == username)
            : null;

    /// <summary>Saves a login: updates the password if this site and username are already saved, otherwise adds it.</summary>
    public Login Upsert(string url, string username, string password, string note = "") => Change(() =>
    {
        var origin = OriginOf(url) ?? throw new ArgumentException("Only web addresses can have logins.", nameof(url));
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var i = _body.Logins.FindIndex(l => SameSite(l.Origin, origin) && l.Username == username);
        Login saved;
        if (i >= 0)
        {
            var old = _body.Logins[i];
            saved = old with { Password = password, Note = note.Length > 0 ? note : old.Note, Updated = now };
            _body.Logins[i] = saved;
        }
        else
        {
            saved = new Login(Guid.NewGuid().ToString("N"), origin, username, password, note, now, now, 0);
            _body.Logins.Add(saved);
        }
        _body.NeverSave.RemoveAll(o => SameSite(o, origin));
        Save();
        return saved;
    });

    public bool Update(Login login) => Change(() =>
    {
        var i = _body.Logins.FindIndex(l => l.Id == login.Id);
        if (i < 0) return false;
        var origin = OriginOf(login.Origin) ?? _body.Logins[i].Origin;
        _body.Logins[i] = login with { Origin = origin, Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        Save();
        return true;
    });

    public bool Remove(string id) => Change(() =>
    {
        if (_body.Logins.RemoveAll(l => l.Id == id) == 0) return false;
        Save();
        return true;
    });

    public void MarkUsed(string id)
    {
        Change(() =>
        {
            var i = _body.Logins.FindIndex(l => l.Id == id);
            if (i < 0) return false;
            _body.Logins[i] = _body.Logins[i] with { LastUsed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            Save();
            return true;
        });
    }

    /// <summary>
    /// Adds many logins at once (imports). Returns how many were added and how many updated an existing one.
    /// <paramref name="keepExisting"/>: a login that's here already stays as it is (for sources older than the vault).
    /// </summary>
    public (int Added, int Updated) Merge(IEnumerable<(string Url, string Username, string Password, string Note)> logins, bool keepExisting = false) => Change(() =>
    {
        int added = 0, updated = 0;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var (url, user, pass, note) in logins)
        {
            if (OriginOf(url) is not { } origin || pass.Length == 0) continue;
            var i = _body.Logins.FindIndex(l => SameSite(l.Origin, origin) && l.Username == user);
            if (i >= 0)
            {
                if (keepExisting || _body.Logins[i].Password == pass) continue;
                _body.Logins[i] = _body.Logins[i] with { Password = pass, Updated = now };
                updated++;
            }
            else
            {
                _body.Logins.Add(new Login(Guid.NewGuid().ToString("N"), origin, user, pass, note, now, now, 0));
                added++;
            }
        }
        if (added + updated > 0) Save();
        return (added, updated);
    });

    public bool IsNeverSave(string url) => OriginOf(url) is { } o && _body.NeverSave.Any(n => SameSite(n, o));

    public void SetNeverSave(string url, bool never)
    {
        Change(() =>
        {
            if (OriginOf(url) is not { } origin) return false;
            _body.NeverSave.RemoveAll(n => SameSite(n, origin));
            if (never) _body.NeverSave.Add(origin);
            Save();
            return true;
        });
    }

    // ---- Origins -----------------------------------------------------------------------------

    /// <summary>"https://example.com" for "https://Example.com/login?x" (lowercase host, default port dropped); null for non-web addresses.</summary>
    public static string? OriginOf(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0) return null;
        return u.IsDefaultPort ? $"{u.Scheme}://{u.IdnHost.ToLowerInvariant()}" : $"{u.Scheme}://{u.IdnHost.ToLowerInvariant()}:{u.Port}";
    }

    /// <summary>
    /// May a login saved for <paramref name="saved"/> be filled on <paramref name="page"/>? The same host (www. or not), the same port,
    /// and the same scheme, except that a login saved on http may be used on https (never the reverse). Other subdomains don't match.
    /// </summary>
    public static bool Matches(string saved, string page)
    {
        if (!Uri.TryCreate(saved, UriKind.Absolute, out var s) || !Uri.TryCreate(page, UriKind.Absolute, out var p)) return false;
        if (!SameHost(s.Host, p.Host) || s.Port != p.Port && !(s.IsDefaultPort && p.IsDefaultPort)) return false;
        return s.Scheme == p.Scheme || s.Scheme == "http" && p.Scheme == "https";
    }

    /// <summary>Same site for saving purposes: same host (www. or not), scheme and port.</summary>
    internal static bool SameSite(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y)
        && x.Scheme == y.Scheme && SameHost(x.Host, y.Host) && (x.Port == y.Port || x.IsDefaultPort && y.IsDefaultPort);

    private static bool SameHost(string a, string b) =>
        string.Equals(StripWww(a), StripWww(b), StringComparison.OrdinalIgnoreCase);

    private static string StripWww(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    // ---- File ------------------------------------------------------------------------------

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static byte[]? Decrypt(byte[] data, byte[] key)
    {
        var nonce = data.AsSpan(24, 12);
        var tag = data.AsSpan(HeaderSize, 16);
        var cipher = data.AsSpan(HeaderSize + 16);
        var plain = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(nonce, cipher, tag, plain, data.AsSpan(0, HeaderSize));
            return plain;
        }
        catch (AuthenticationTagMismatchException) { return null; }
    }

    /// <summary>Encrypts with a fresh nonce and replaces the file atomically, keeping the previous one as .bak.</summary>
    public void Save()
    {
        lock (_gate)
        {
            ThrowIfLocked();
            Write(_key, _salt, _iterations);
        }
    }

    private void Write(byte[] key, byte[] salt, int iterations)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(_body, Json);
        var data = new byte[HeaderSize + 16 + plain.Length];
        Magic.CopyTo(data, 0);
        BitConverter.TryWriteBytes(data.AsSpan(4), iterations);
        salt.CopyTo(data, 8);
        RandomNumberGenerator.Fill(data.AsSpan(24, 12));
        using (var gcm = new AesGcm(key, 16))
            gcm.Encrypt(data.AsSpan(24, 12), plain, data.AsSpan(HeaderSize + 16), data.AsSpan(HeaderSize, 16), data.AsSpan(0, HeaderSize));
        CryptographicOperations.ZeroMemory(plain);

        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_path))!;
        Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(data);
            f.Flush(flushToDisk: true);
        }
        if (File.Exists(_path)) File.Replace(tmp, _path, _path + ".bak", ignoreMetadataErrors: true);
        else File.Move(tmp, _path);
    }
}
