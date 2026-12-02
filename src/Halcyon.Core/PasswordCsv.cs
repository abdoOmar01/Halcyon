using System.Text;

namespace Halcyon.Core;

/// <summary>
/// Password CSV files, the format every browser and password manager can export and import.
/// Reads Chrome/Edge/Brave (name,url,username,password,note), Firefox (url,username,password,httpRealm,…) and Bitwarden
/// (…,login_uri,login_username,login_password,…), telling them apart by the header. Writes the Chrome format.
/// </summary>
public static class PasswordCsv
{
    public sealed record Entry(string Url, string Username, string Password, string Note);

    /// <summary>The logins in a CSV export, or an error message saying why the file can't be read.</summary>
    public static (List<Entry> Entries, string? Error) Read(string text)
    {
        var rows = Parse(text);
        if (rows.Count == 0) return ([], "The file is empty.");
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names) { foreach (var n in names) { var i = header.IndexOf(n); if (i >= 0) return i; } return -1; }

        var url = Col("url", "login_uri", "origin", "website", "web site", "login url");
        var user = Col("username", "login_username", "user", "login", "email");
        var pass = Col("password", "login_password");
        var note = Col("note", "notes", "comment");
        if (url < 0 || pass < 0)
            return ([], "This doesn't look like a password export: it needs at least a url and a password column.");

        var list = new List<Entry>();
        foreach (var row in rows.Skip(1))
        {
            string At(int i) => i >= 0 && i < row.Count ? row[i] : "";
            var u = At(url).Trim();
            // Bitwarden can put several URIs in one cell, one per line; the first is the main one.
            if (u.Contains('\n')) u = u.Split('\n')[0].Trim();
            var p = At(pass);
            if (u.Length == 0 || p.Length == 0) continue;
            list.Add(new Entry(u, At(user), p, At(note)));
        }
        return (list, null);
    }

    /// <summary>A Chrome-format CSV (UTF-8, CRLF), which Chrome, Edge, Firefox, Bitwarden, 1Password and KeePass all import.</summary>
    public static string Write(IEnumerable<Login> logins)
    {
        var sb = new StringBuilder("name,url,username,password,note\r\n");
        foreach (var l in logins.OrderBy(l => l.Origin).ThenBy(l => l.Username))
        {
            var name = Uri.TryCreate(l.Origin, UriKind.Absolute, out var u) ? u.Host : l.Origin;
            sb.Append(Field(name)).Append(',').Append(Field(l.Origin + "/")).Append(',').Append(Field(l.Username)).Append(',')
              .Append(Field(l.Password)).Append(',').Append(Field(l.Note)).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Field(string s)
    {
        // Spreadsheet apps run cells starting with = + - @ as formulas; a leading apostrophe would change the password,
        // so such values are only quoted (Halcyon's export is meant for password managers, not spreadsheets).
        return s.IndexOfAny([',', '"', '\r', '\n']) >= 0 || s.StartsWith(' ') || s.EndsWith(' ')
            ? "\"" + s.Replace("\"", "\"\"") + "\""
            : s;
    }

    /// <summary>RFC 4180: quoted fields, doubled quotes, line breaks inside quotes; also a UTF-8 BOM and LF-only files.</summary>
    internal static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var any = false; // the current row has content
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': quoted = true; any = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); any = true; break;
                case '\r': break;
                case '\n':
                    if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
                    row = []; field.Clear(); any = false;
                    break;
                default: field.Append(c); any = true; break;
            }
        }
        if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}
