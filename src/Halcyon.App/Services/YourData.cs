using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using Halcyon.App.Controls;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>
/// Settings → Your data: importing from other browsers and bookmark files, exporting, backing up and restoring.
/// The database is only touched on the UI thread; reading other browsers' files happens in the background.
/// </summary>
internal static class YourData
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private static List<BrowserProfile> _browsers = [];

    /// <summary>Where the file dialogs start: Documents, or a separate profile's own folder (HALCYON_DATA_DIR), so tests stay out of yours.</summary>
    internal static string Documents => AppPaths.IsDefaultRoot ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : AppPaths.Root;
    private static string Stamp => DateTime.Now.ToString("yyyy-MM-dd");

    // ---- Importing ------------------------------------------------------------------------------

    /// <summary>
    /// Other browsers on this PC. HALCYON_IMPORT_FROM points at a folder with Local and Roaming subfolders
    /// instead of the real AppData, for testing.
    /// </summary>
    public static object Browsers()
    {
        var test = Environment.GetEnvironmentVariable("HALCYON_IMPORT_FROM");
        _browsers = test is { Length: > 0 }
            ? BrowserImport.Detect(Path.Combine(test, "Local"), Path.Combine(test, "Roaming"))
            : BrowserImport.Detect(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                   Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        return _browsers.Select((p, i) => new { index = i, name = p.DisplayName, bookmarks = p.HasBookmarks, history = p.HasHistory }).ToList();
    }

    public static async Task<object> ImportFromBrowserAsync(int index, bool bookmarks, bool history)
    {
        if (index < 0 || index >= _browsers.Count) return new { error = "That browser isn't here any more." };
        var p = _browsers[index];
        var temp = Path.Combine(AppPaths.Root, "import-temp", Guid.NewGuid().ToString("N"));
        try
        {
            // Read in the background: other browsers' history can be large.
            var (tree, visits) = await Task.Run(() =>
            {
                BookmarkNode? t = null;
                List<(string, string, long)>? v = null;
                if (bookmarks && p.HasBookmarks)
                    t = p.Family == BrowserFamily.Chromium
                        ? BrowserImport.ReadChromiumBookmarks(ReadShared(p.BookmarksFile))
                        : BrowserImport.ReadFirefoxBookmarks(BrowserImport.CopyDatabase(p.BookmarksFile, temp));
                if (history && p.HasHistory)
                {
                    var copy = BrowserImport.CopyDatabase(p.HistoryFile, Path.Combine(temp, "h"));
                    v = p.Family == BrowserFamily.Chromium ? BrowserImport.ReadChromiumHistory(copy) : BrowserImport.ReadFirefoxHistory(copy);
                }
                return (t, v);
            });
            var db = AppServices.Db;
            var b = tree is null ? 0 : db.Bookmarks.Import(tree, $"Imported from {p.Browser}");
            var h = visits is null ? 0 : db.History.Import(visits);
            return new { bookmarks = b, history = h };
        }
        catch (IOException)
        {
            return new { error = $"{p.Browser} is using its files right now. Close {p.Browser} and try again." };
        }
        catch (Exception ex) when (ex is JsonException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            return new { error = $"Halcyon couldn't read {p.Browser}'s data ({ex.GetType().Name})." };
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
                var parent = Path.GetDirectoryName(temp)!;
                if (!Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
            }
            catch (IOException) { }
        }
    }

    public static async Task<object> ImportBookmarksFileAsync(Window? owner)
    {
        var dlg = new OpenFileDialog { Title = "Import bookmarks", Filter = "Bookmark files (*.html, *.htm)|*.html;*.htm|All files|*.*", InitialDirectory = Documents };
        if (dlg.ShowDialog(owner) != true) return new { cancelled = true };
        if (new FileInfo(dlg.FileName).Length > 64 << 20) return new { error = "That file is too large to be a bookmarks file." };
        var (root, skipped) = BookmarkHtml.Parse(await File.ReadAllTextAsync(dlg.FileName));
        var count = AppServices.Db.Bookmarks.Import(root.HoistToolbar(), "Imported bookmarks");
        if (count == 0) return new { error = "There were no bookmarks in that file." };
        return new { bookmarks = count, skipped };
    }

    private static string ReadShared(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(f);
        return r.ReadToEnd();
    }

    // ---- Exporting ------------------------------------------------------------------------------

    private static string? AskWhere(Window? owner, string title, string filter, string fileName)
    {
        var dlg = new SaveFileDialog { Title = title, Filter = filter, FileName = fileName, InitialDirectory = Documents };
        return dlg.ShowDialog(owner) == true ? dlg.FileName : null;
    }

    public static async Task<object> ExportBookmarksAsync(Window? owner)
    {
        var path = AskWhere(owner, "Export bookmarks", "Bookmarks file (*.html)|*.html", $"Halcyon bookmarks {Stamp}.html");
        if (path is null) return new { cancelled = true };
        var tree = AppServices.Db.Bookmarks.Tree();
        await File.WriteAllTextAsync(path, BookmarkHtml.Write(tree), Utf8);
        return new { path, count = tree.CountLinks() };
    }

    public static async Task<object> ExportHistoryAsync(Window? owner)
    {
        var path = AskWhere(owner, "Export history", "Spreadsheet (*.csv)|*.csv", $"Halcyon history {Stamp}.csv");
        if (path is null) return new { cancelled = true };
        var all = AppServices.Db.History.All();
        // With a byte-order mark, so Excel reads accented and non-Latin titles correctly.
        await File.WriteAllTextAsync(path, DataExport.HistoryCsv(all), new UTF8Encoding(true));
        return new { path, count = all.Count };
    }

    public static async Task<object> ExportSettingsAsync(Window? owner)
    {
        var path = AskWhere(owner, "Export settings", "Settings file (*.json)|*.json", $"Halcyon settings {Stamp}.json");
        if (path is null) return new { cancelled = true };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(AppServices.Settings.Current, new JsonSerializerOptions { WriteIndented = true }), Utf8);
        return new { path };
    }

    // ---- Backup and restore -------------------------------------------------------------------------

    public static async Task<object> BackupAsync(Window? owner)
    {
        var path = AskWhere(owner, "Back up Halcyon", $"Halcyon backup (*{Backup.Extension})|*{Backup.Extension}", $"Halcyon backup {Stamp}{Backup.Extension}");
        if (path is null) return new { cancelled = true };
        WindowManager.SaveNow(); // the open tabs as they are now
        var snapshot = Path.Combine(AppPaths.Root, "backup-snapshot.db");
        try
        {
            AppServices.Db.SnapshotTo(snapshot);
            var sources = new Dictionary<string, string>
            {
                ["settings.json"] = AppPaths.SettingsFile,
                ["halcyon.db"] = snapshot,
                ["session.json"] = AppPaths.SessionFile,
                ["vault.hcv"] = VaultService.FilePath,
            };
            var version = typeof(YourData).Assembly.GetName().Version?.ToString(3) ?? "";
            var made = await Task.Run(() => Backup.Create(path, sources, version));
            return new { path, files = made.Files, size = new FileInfo(path).Length };
        }
        finally
        {
            try { File.Delete(snapshot); } catch (IOException) { }
        }
    }

    /// <summary>Picks a backup, says what it will replace, and if you agree, restarts Halcyon into it.</summary>
    public static object Restore(Window? owner)
    {
        var dlg = new OpenFileDialog { Title = "Restore a Halcyon backup", Filter = $"Halcyon backup (*{Backup.Extension})|*{Backup.Extension}|All files|*.*", InitialDirectory = Documents };
        if (dlg.ShowDialog(owner) != true) return new { cancelled = true };

        BackupManifest manifest;
        try { manifest = Backup.Inspect(dlg.FileName); }
        catch (InvalidDataException ex) { return new { error = ex.Message }; }

        var what = new List<string>();
        if (manifest.Files.Contains("halcyon.db")) what.Add("bookmarks, history and downloads list");
        if (manifest.Files.Contains("settings.json")) what.Add("settings");
        if (manifest.Files.Contains("session.json")) what.Add("open tabs");
        if (manifest.Files.Contains("vault.hcv")) what.Add("saved passwords");
        var message = $"Made {manifest.Created.LocalDateTime:d MMMM yyyy, HH:mm}. It replaces your {Join(what)}, and Halcyon restarts.\n\n"
            + "What you have now is kept in the \"before-restore\" folder in Halcyon's data folder.";
        if (manifest.Files.Contains("vault.hcv")) message += "\n\nThe passwords unlock with the master password you had when the backup was made.";

        if (!AeroDialog.Show(owner, new() { Heading = "Restore this backup?", Icon = "IconSave", OkText = "Restore and restart", Message = message, SafeDefault = true }).Ok)
            return new { cancelled = true };

        try { Backup.Stage(dlg.FileName, AppPaths.Root); }
        catch (InvalidDataException ex) { return new { error = ex.Message }; }
        Application.Current.Dispatcher.BeginInvoke(App.RestartForRestore);
        return new { restarting = true };
    }

    private static string Join(List<string> parts) =>
        parts.Count <= 1 ? string.Concat(parts) : string.Join(", ", parts[..^1]) + " and " + parts[^1];
}
