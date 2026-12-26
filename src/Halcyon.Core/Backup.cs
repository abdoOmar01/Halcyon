using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Halcyon.Core;

/// <summary>What a backup holds and when it was made.</summary>
public sealed record BackupManifest(string App, int Format, DateTimeOffset Created, string Version, List<string> Files);

/// <summary>
/// A Halcyon backup: one zip (.halcyon-backup) with the settings, the database (bookmarks, history, downloads list),
/// the open tabs and the password vault (still encrypted with its master password). Cookies and site data aren't
/// included.
///
/// Restoring happens in two steps, because the files are in use while Halcyon runs: <see cref="Stage"/> unpacks the
/// backup next to the data, and <see cref="ApplyPending"/> swaps it in at the next start, before anything is opened.
/// The files it replaces are kept in a "before-restore" folder.
/// </summary>
public static class Backup
{
    public const string Extension = ".halcyon-backup";
    private const string ManifestName = "manifest.json";
    /// <summary>
    /// In the "before-restore" folder while files are being swapped. If that's cut off, what's kept there may be the only copy, so
    /// it stays until a restore has finished, whichever backup that one is from.
    /// </summary>
    private const string UnfinishedName = "unfinished";
    /// <summary>What 0.3.2 used for that, in the pending folder.</summary>
    private const string StartedName = "started";
    private const int FormatVersion = 1;
    private const long MaxEntryBytes = 4L << 30;

    /// <summary>The only files a backup may contain, and so the only ones a restore can write.</summary>
    public static readonly string[] KnownFiles = ["settings.json", "halcyon.db", "session.json", "vault.hcv"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string PendingDir(string root) => Path.Combine(root, "restore-pending");
    public static string KeptDir(string root) => Path.Combine(root, "before-restore");

    /// <summary>
    /// Writes a backup. <paramref name="sources"/> maps each known file name to the file to store (missing ones are
    /// left out). Written to a temporary file first, so a failed backup never leaves a half-written one behind.
    /// </summary>
    public static BackupManifest Create(string zipPath, IReadOnlyDictionary<string, string> sources, string version)
    {
        var files = KnownFiles.Where(n => sources.TryGetValue(n, out var p) && File.Exists(p)).ToList();
        var manifest = new BackupManifest("Halcyon", FormatVersion, DateTimeOffset.Now, version, files);
        var temp = zipPath + ".partial";
        File.Delete(temp); // left by a backup that was cut off (creating the zip would fail on it)
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                foreach (var name in files)
                {
                    using var from = new FileStream(sources[name], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var to = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                    from.CopyTo(to);
                }
                using var m = zip.CreateEntry(ManifestName).Open();
                m.Write(JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
            }
            File.Move(temp, zipPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return manifest;
    }

    /// <summary>Reads a backup's manifest. Throws InvalidDataException if it isn't a Halcyon backup.</summary>
    public static BackupManifest Inspect(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            return ReadManifest(zip);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException && ex is not FileNotFoundException)
        {
            throw new InvalidDataException("That file isn't a Halcyon backup, or it's damaged.", ex);
        }
    }

    private static BackupManifest ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("No manifest");
        using var s = entry.Open();
        var m = JsonSerializer.Deserialize<BackupManifest>(s, Json) ?? throw new InvalidDataException("Empty manifest");
        if (m.App != "Halcyon") throw new InvalidDataException("Not a Halcyon backup");
        if (m.Format > FormatVersion) throw new InvalidDataException("This backup was made by a newer Halcyon. Update Halcyon to restore it.");
        return m with { Files = m.Files.Where(f => KnownFiles.Contains(f)).Distinct().ToList() };
    }

    /// <summary>
    /// Unpacks a backup into the pending-restore folder and checks it, ready for <see cref="ApplyPending"/>.
    /// Only the known files are taken, under their known names, so a crafted zip can't write anywhere else.
    /// </summary>
    public static BackupManifest Stage(string zipPath, string root)
    {
        var pending = PendingDir(root);
        if (Directory.Exists(pending)) Directory.Delete(pending, recursive: true);
        Directory.CreateDirectory(pending);
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var manifest = ReadManifest(zip);
            foreach (var name in manifest.Files)
            {
                var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"The backup is missing {name}.");
                if (entry.Length > MaxEntryBytes) throw new InvalidDataException($"{name} in the backup is too large.");
                entry.ExtractToFile(Path.Combine(pending, name));
            }
            Check(pending, manifest);
            // The manifest goes in last: a pending folder without one is an unfinished unpack, and is ignored.
            File.WriteAllBytes(Path.Combine(pending, ManifestName), JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
            return manifest;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException)
        {
            Directory.Delete(pending, recursive: true);
            throw new InvalidDataException(ex is InvalidDataException ? ex.Message : "That file isn't a Halcyon backup, or it's damaged.", ex);
        }
    }

    private static void Check(string dir, BackupManifest m)
    {
        if (m.Files.Contains("halcyon.db"))
        {
            var header = new byte[16];
            using (var f = File.OpenRead(Path.Combine(dir, "halcyon.db"))) f.ReadExactly(header);
            if (Encoding.ASCII.GetString(header) != "SQLite format 3\0") throw new InvalidDataException("The backup's database is damaged.");
        }
        foreach (var json in new[] { "settings.json", "session.json" }.Where(m.Files.Contains))
            using (JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, json)))) { }
    }

    /// <summary>
    /// At startup: if a restore is waiting, moves the current files into "before-restore" and the backup's into
    /// place. Files the backup doesn't have (e.g. no vault) are left as they are. Returns true if it restored.
    /// </summary>
    public static bool ApplyPending(string root)
    {
        var pending = PendingDir(root);
        if (!Directory.Exists(pending)) return false;
        BackupManifest? manifest = null;
        try { manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllBytes(Path.Combine(pending, ManifestName)), Json); }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        if (manifest is null)
        {
            Directory.Delete(pending, recursive: true); // an unpack that didn't finish
            return false;
        }

        var kept = KeptDir(root);
        // Only a restore that's just beginning clears what an earlier one kept. One that was cut off has already moved some of
        // the current files there, and they're the only copies.
        var unfinished = Path.Combine(kept, UnfinishedName);
        if (!File.Exists(unfinished) && !File.Exists(Path.Combine(pending, StartedName)) && Directory.Exists(kept))
            Directory.Delete(kept, recursive: true);
        Directory.CreateDirectory(kept);
        File.WriteAllBytes(unfinished, []);
        foreach (var name in manifest.Files.Where(KnownFiles.Contains))
        {
            var from = Path.Combine(pending, name);
            if (!File.Exists(from)) continue;
            var target = Path.Combine(root, name);
            // The database's write-ahead log belongs with the old database, not the restored one.
            var suffixes = name == "halcyon.db" ? new[] { "", "-wal", "-shm" } : [""];
            // Nothing kept is ever overwritten: if Halcyon was used after a restore was cut off, there are newer files to keep too
            // ("vault.hcv.2"). Without its database, a log is what the cut-off restore still had to move.
            var place = Path.Combine(kept, name);
            bool Taken(string x) => File.Exists(place + x) && (File.Exists(target) || File.Exists(target + x));
            for (var n = 2; suffixes.Any(Taken); n++) place = Path.Combine(kept, $"{name}.{n}");
            foreach (var suffix in suffixes)
                if (File.Exists(target + suffix)) File.Move(target + suffix, place + suffix, overwrite: false);
            File.Move(from, target);
        }
        Directory.Delete(pending, recursive: true);
        File.Delete(unfinished);
        return true;
    }
}

/// <summary>Exports of Halcyon's data in common formats.</summary>
public static class DataExport
{
    /// <summary>History as a CSV (visited, title, address), newest first, for spreadsheets.</summary>
    public static string HistoryCsv(IEnumerable<HistoryEntry> entries)
    {
        var sb = new StringBuilder("visited,title,url\r\n");
        foreach (var e in entries)
        {
            var when = DateTimeOffset.FromUnixTimeMilliseconds(e.Visited).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            sb.Append(when).Append(',').Append(Cell(e.Title)).Append(',').Append(Cell(e.Url)).Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>
    /// A CSV cell. Page titles come from websites, and spreadsheets run a cell starting with = + - @ as a formula,
    /// so those get a leading apostrophe (shown as text, not run).
    /// </summary>
    internal static string Cell(string s)
    {
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
        return s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
