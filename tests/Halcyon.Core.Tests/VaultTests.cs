using System.Security.Cryptography;
using Halcyon.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Halcyon.Core.Tests;

public sealed class VaultTests : IDisposable
{
    private const int FastIterations = 10_000; // the real default is 600k; tests don't need to be slow
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "halcyon-vault-" + Guid.NewGuid().ToString("N"));
    private string VaultPath => Path.Combine(_dir, "vault.hcv");

    public VaultTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }

    private Vault NewVault(string password = "correct horse") => Vault.Create(VaultPath, password, FastIterations);

    [Fact]
    public void RoundTripsLoginsAcrossUnlocks()
    {
        var v = NewVault();
        v.Upsert("https://Example.com/login?next=/", "ana", "s3cret, \"quoted\"\nline");
        v.SetNeverSave("https://bank.example/", true);

        var again = Vault.Unlock(VaultPath, "correct horse")!;
        var l = Assert.Single(again.Logins);
        Assert.Equal("https://example.com", l.Origin);
        Assert.Equal("ana", l.Username);
        Assert.Equal("s3cret, \"quoted\"\nline", l.Password);
        Assert.True(again.IsNeverSave("https://bank.example/account"));
    }

    [Fact]
    public void WrongPasswordGivesNull() { NewVault(); Assert.Null(Vault.Unlock(VaultPath, "Correct horse")); }

    [Fact]
    public void TamperedFileDoesNotOpen()
    {
        NewVault().Upsert("https://a.example", "u", "p");
        var bytes = File.ReadAllBytes(VaultPath);
        bytes[^1] ^= 1;
        File.WriteAllBytes(VaultPath, bytes);
        Assert.Null(Vault.Unlock(VaultPath, "correct horse"));
    }

    [Fact]
    public void TamperedHeaderDoesNotOpen()
    {
        NewVault();
        var bytes = File.ReadAllBytes(VaultPath);
        bytes[30] ^= 1; // inside the nonce, which is authenticated
        File.WriteAllBytes(VaultPath, bytes);
        Assert.Null(Vault.Unlock(VaultPath, "correct horse"));
    }

    [Fact]
    public void FileRevealsNoSiteOrName()
    {
        NewVault().Upsert("https://very-unique-site.example", "very-unique-user", "pw");
        var text = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(VaultPath));
        Assert.DoesNotContain("very-unique", text);
    }

    [Fact]
    public void SavingKeepsABackupAndLeavesNoTempFile()
    {
        var v = NewVault();
        v.Upsert("https://a.example", "u", "p1");
        v.Upsert("https://a.example", "u", "p2");
        Assert.True(File.Exists(VaultPath + ".bak"));
        Assert.False(File.Exists(VaultPath + ".tmp"));
        Assert.Equal("p2", Assert.Single(Vault.Unlock(VaultPath, "correct horse")!.Logins).Password);
    }

    [Fact]
    public void CreateRefusesToOverwrite() { NewVault(); Assert.Throws<IOException>(() => NewVault()); }

    [Fact]
    public void ChangePasswordReEncrypts()
    {
        var v = NewVault();
        v.Upsert("https://a.example", "u", "p");
        v.ChangePassword("new one");
        Assert.Null(Vault.Unlock(VaultPath, "correct horse"));
        Assert.Equal("p", Assert.Single(Vault.Unlock(VaultPath, "new one")!.Logins).Password);
    }

    [Fact]
    public void UpsertUpdatesTheSameSiteAndUser()
    {
        var v = NewVault();
        v.Upsert("https://www.example.com/a", "u", "old");
        v.Upsert("https://example.com/b", "u", "new");
        v.Upsert("https://example.com/b", "other", "x");
        Assert.Equal(2, v.Logins.Count);
        Assert.Equal("new", v.Get("https://example.com", "u")!.Password);
    }

    [Fact]
    public void SavingALoginClearsNeverSave()
    {
        var v = NewVault();
        v.SetNeverSave("https://a.example", true);
        v.Upsert("https://a.example", "u", "p");
        Assert.False(v.IsNeverSave("https://a.example"));
    }

    [Theory]
    [InlineData("https://example.com", "https://example.com/login", true)]
    [InlineData("https://example.com", "https://www.example.com/", true)]
    [InlineData("https://www.example.com", "https://example.com/", true)]
    [InlineData("http://example.com", "https://example.com/", true)]       // saved on http, used on https: fine
    [InlineData("https://example.com", "http://example.com/", false)]      // never downgrade
    [InlineData("https://example.com", "https://a.example.com/", false)]   // other subdomains don't match
    [InlineData("https://a.example.com", "https://example.com/", false)]
    [InlineData("https://example.com", "https://example.com.evil.test/", false)]
    [InlineData("https://example.com", "https://notexample.com/", false)]
    [InlineData("https://example.com:8443", "https://example.com/", false)]
    [InlineData("https://example.com:8443", "https://example.com:8443/x", true)]
    public void MatchesOnlyTheSameSite(string saved, string page, bool match) =>
        Assert.Equal(match, Vault.Matches(saved, Vault.OriginOf(page)!));

    [Theory]
    [InlineData("https://Example.COM/path?q#f", "https://example.com")]
    [InlineData("http://example.com:80/", "http://example.com")]
    [InlineData("https://example.com:8443/x", "https://example.com:8443")]
    [InlineData("https://bücher.example/", "https://xn--bcher-kva.example")]
    [InlineData("file:///C:/x.html", null)]
    [InlineData("halcyon://passwords", null)]
    [InlineData("not a url", null)]
    public void OriginOfNormalises(string url, string? origin) => Assert.Equal(origin, Vault.OriginOf(url));

    [Fact]
    public void FindListsMatchesOnly()
    {
        var v = NewVault();
        v.Upsert("https://example.com", "a", "1");
        v.Upsert("https://www.example.com", "b", "2");
        v.Upsert("https://other.example", "c", "3");
        Assert.Equal(["a", "b"], v.Find("https://example.com/login").Select(l => l.Username).Order());
        Assert.Empty(v.Find("halcyon://newtab"));
    }

    [Fact]
    public void MergeAddsAndUpdatesAndSkipsJunk()
    {
        var v = NewVault();
        v.Upsert("https://a.example", "u", "old");
        var (added, updated) = v.Merge([
            ("https://a.example/login", "u", "new", ""),
            ("https://b.example", "v", "p", "note"),
            ("https://b.example", "v", "p", ""),        // same again: nothing
            ("android://abc@com.app", "x", "y", ""),   // not a web login
            ("https://c.example", "w", "", ""),        // no password
        ]);
        Assert.Equal((1, 1), (added, updated));
        Assert.Equal(2, v.Logins.Count);
    }

    [Fact]
    public void MergeCanLeaveWhatsThereAlone()
    {
        var v = NewVault();
        v.Upsert("https://a.example", "u", "newer");
        var (added, updated) = v.Merge([("https://www.a.example/login", "u", "older", ""), ("https://b.example", "u", "p", "")], keepExisting: true);
        Assert.Equal((1, 0), (added, updated));
        Assert.Equal("newer", v.Get("https://a.example", "u")!.Password);
    }

    [Fact]
    public void LockForgetsLogins()
    {
        var v = NewVault();
        v.Upsert("https://a.example", "u", "p");
        v.Lock();
        Assert.Empty(v.Logins);
    }

    public static TheoryData<string> Changes => ["upsert", "update", "remove", "used", "merge", "never", "password", "save"];

    [Theory, MemberData(nameof(Changes))]
    public void ALockedVaultCantBeChangedOrSaved(string change)
    {
        var v = NewVault();
        var login = v.Upsert("https://a.example", "u", "p");
        var before = File.ReadAllBytes(VaultPath);
        v.Lock();
        Assert.True(v.IsLocked);
        Assert.Throws<VaultLockedException>(() =>
        {
            switch (change)
            {
                case "upsert": v.Upsert("https://b.example", "x", "y"); break;
                case "update": v.Update(login with { Password = "z" }); break;
                case "remove": v.Remove(login.Id); break;
                case "used": v.MarkUsed(login.Id); break;
                case "merge": v.Merge([("https://b.example", "x", "imported", "")]); break;
                case "never": v.SetNeverSave("https://b.example", true); break;
                case "password": v.ChangePassword("new one", FastIterations); break;
                case "save": v.Save(); break;
            }
        });
        Assert.Equal(before, File.ReadAllBytes(VaultPath));
        Assert.Equal("p", Assert.Single(Vault.Unlock(VaultPath, "correct horse")!.Logins).Password);
    }

    [Fact]
    public async Task LockingDuringAPasswordChangeLosesNothing()
    {
        for (var i = 0; i < 20; i++)
        {
            File.Delete(VaultPath); File.Delete(VaultPath + ".bak");
            var v = NewVault();
            v.Upsert("https://a.example", "u", "p");
            var change = Task.Run(() => v.ChangePassword("new one", FastIterations));
            await Task.Delay(i / 2);
            v.Lock();
            var changed = true;
            try { await change; } catch (VaultLockedException) { changed = false; }
            Assert.Equal("p", Assert.Single(Vault.Unlock(VaultPath, changed ? "new one" : "correct horse")!.Logins).Password);
        }
    }

    [Fact]
    public void AFailedPasswordChangeKeepsTheOldPassword()
    {
        var v = NewVault();
        v.Upsert("https://a.example", "u", "p");
        using (new FileStream(VaultPath + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None)) // the save can't write
            Assert.ThrowsAny<IOException>(() => v.ChangePassword("new one", FastIterations));
        v.Upsert("https://b.example", "u", "q"); // and the next save doesn't quietly switch
        Assert.Null(Vault.Unlock(VaultPath, "new one"));
        Assert.Equal(2, Vault.Unlock(VaultPath, "correct horse")!.Logins.Count);
    }

    [Fact]
    public void AChangeThatCouldntBeSavedIsUndone()
    {
        var v = NewVault();
        var a = v.Upsert("https://a.example", "u", "p");
        using (new FileStream(VaultPath + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None)) // saving fails
        {
            Assert.ThrowsAny<IOException>(() => v.Upsert("https://b.example", "u", "never saved"));
            Assert.ThrowsAny<IOException>(() => v.Upsert("https://a.example", "u", "never saved"));
            Assert.ThrowsAny<IOException>(() => v.Update(a with { Password = "never saved" }));
            Assert.ThrowsAny<IOException>(() => v.Remove(a.Id));
            Assert.ThrowsAny<IOException>(() => v.Merge([("https://c.example", "u", "never saved", "")]));
            Assert.ThrowsAny<IOException>(() => v.SetNeverSave("https://d.example", true));
            Assert.ThrowsAny<IOException>(() => v.MarkUsed(a.Id));
        }
        Assert.Equal(a, Assert.Single(v.Logins));
        v.SetNeverSave("https://e.example", true); // the next save writes only its own change
        var again = Vault.Unlock(VaultPath, "correct horse")!;
        Assert.Equal(a, Assert.Single(again.Logins));
        Assert.Equal("https://e.example", Assert.Single(again.NeverSave));
    }

    [Fact]
    public void ADamagedFileDoesntLookWhole()
    {
        var v = NewVault();
        Assert.True(Vault.LooksWhole(VaultPath));
        Assert.False(Vault.LooksWhole(VaultPath + ".bak")); // none yet
        v.Upsert("https://a.example", "u", "p");
        Assert.True(Vault.LooksWhole(VaultPath + ".bak"));
        File.WriteAllBytes(VaultPath + ".bak", new byte[200]);
        Assert.False(Vault.LooksWhole(VaultPath + ".bak"));
        File.WriteAllBytes(VaultPath + ".bak", "HCV1"u8.ToArray());
        Assert.False(Vault.LooksWhole(VaultPath + ".bak"));
    }

    [Fact]
    public void AfterAPasswordChangeTheOldOneOpensNoCopy()
    {
        var v = NewVault();
        v.Upsert("https://a.example", "u", "p");
        v.ChangePassword("new one", FastIterations);
        File.Copy(VaultPath + ".bak", VaultPath, overwrite: true);
        Assert.Null(Vault.Unlock(VaultPath, "correct horse"));
        Assert.Equal("p", Assert.Single(Vault.Unlock(VaultPath, "new one")!.Logins).Password);
    }

    [Fact]
    public void AMissingVaultComesBackFromItsCopy()
    {
        var v = NewVault();
        v.Upsert("https://a.example", "u", "p1");
        v.Upsert("https://a.example", "u", "p2");
        File.Delete(VaultPath);
        Assert.True(Vault.Exists(VaultPath));
        Assert.Throws<IOException>(() => NewVault()); // never a new, empty one over it
        Assert.Equal("p1", Assert.Single(Vault.Unlock(VaultPath, "correct horse")!.Logins).Password);
        Assert.True(File.Exists(VaultPath));
        Assert.False(File.Exists(VaultPath + ".tmp"));
    }
}

public class PasswordCsvTests
{
    [Fact]
    public void ReadsChromeExports()
    {
        var (e, err) = PasswordCsv.Read("\uFEFFname,url,username,password,note\r\nexample.com,https://example.com/,ana,\"p,w\"\"x\",\r\n");
        Assert.Null(err);
        var x = Assert.Single(e);
        Assert.Equal(("https://example.com/", "ana", "p,w\"x"), (x.Url, x.Username, x.Password));
    }

    [Fact]
    public void ReadsFirefoxExports()
    {
        var (e, _) = PasswordCsv.Read("\"url\",\"username\",\"password\",\"httpRealm\",\"formActionOrigin\",\"guid\",\"timeCreated\",\"timeLastUsed\",\"timePasswordChanged\"\n" +
                                      "\"https://example.com\",\"bo\",\"pw\",,\"https://example.com\",\"{x}\",\"1\",\"2\",\"3\"\n");
        Assert.Equal(("https://example.com", "bo", "pw"), (e[0].Url, e[0].Username, e[0].Password));
    }

    [Fact]
    public void ReadsBitwardenExports()
    {
        var (e, _) = PasswordCsv.Read("folder,favorite,type,name,notes,fields,reprompt,login_uri,login_username,login_password,login_totp\n" +
                                      ",,login,Example,\"multi\nline note\",,0,\"https://example.com\nhttps://alt.example\",cy,pw,\n" +
                                      ",,note,Secure note,text,,0,,,,\n");
        var x = Assert.Single(e); // the secure note has no login
        Assert.Equal(("https://example.com", "cy", "pw", "multi\nline note"), (x.Url, x.Username, x.Password, x.Note));
    }

    [Fact]
    public void RejectsOtherFiles() => Assert.NotNull(PasswordCsv.Read("a,b,c\n1,2,3\n").Error);

    [Fact]
    public void EmptyFileIsAnError() => Assert.NotNull(PasswordCsv.Read("").Error);

    [Fact]
    public void ExportRoundTrips()
    {
        var logins = new[]
        {
            new Login("1", "https://example.com", "ana", "a,b\"c\r\nd", "n", 0, 0, 0),
            new Login("2", "https://x.example:8443", " spaced ", "=SUM(1)", "", 0, 0, 0),
        };
        var csv = PasswordCsv.Write(logins);
        Assert.StartsWith("name,url,username,password,note\r\n", csv);
        var (back, err) = PasswordCsv.Read(csv);
        Assert.Null(err);
        Assert.Equal(logins.Select(l => (l.Origin + "/", l.Username, l.Password, l.Note)), back.Select(b => (b.Url, b.Username, b.Password, b.Note)));
    }
}

public class PasswordGeneratorTests
{
    [Fact]
    public void HasTheLengthAndEverySet()
    {
        for (var i = 0; i < 200; i++)
        {
            var p = PasswordGenerator.Generate(12);
            Assert.Equal(12, p.Length);
            Assert.Contains(p, PasswordGenerator.Lower.Contains);
            Assert.Contains(p, PasswordGenerator.Upper.Contains);
            Assert.Contains(p, PasswordGenerator.Digits.Contains);
            Assert.Contains(p, PasswordGenerator.Symbols.Contains);
            Assert.DoesNotContain(p, "Il1O0o".Contains);
        }
    }

    [Fact]
    public void LeavesOutSetsWhenAsked()
    {
        var p = PasswordGenerator.Generate(40, upper: false, digits: false, symbols: false);
        Assert.All(p, c => Assert.Contains(c, PasswordGenerator.Lower));
    }

    [Fact]
    public void ClampsTheLength() => Assert.Equal(8, PasswordGenerator.Generate(3).Length);

    [Fact]
    public void IsNotRepetitive() => Assert.Equal(50, Enumerable.Range(0, 50).Select(_ => PasswordGenerator.Generate()).Distinct().Count());
}

public sealed class EdgeLoginImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "halcyon-edge-" + Guid.NewGuid().ToString("N"));
    public EdgeLoginImportTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }

    [Fact]
    public void KeyComesOutOfLocalState()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var json = $$$"""{"os_crypt":{"encrypted_key":"{{{Convert.ToBase64String([.. "DPAPI"u8, .. key])}}}"}}""";
        Assert.Equal(key, EdgeLoginImport.KeyFromLocalState(json, b => b)); // the test's "DPAPI" is the identity
        Assert.Null(EdgeLoginImport.KeyFromLocalState("""{"os_crypt":{}}""", b => b));
        Assert.Null(EdgeLoginImport.KeyFromLocalState("not json", b => b));
    }

    [Fact]
    public void ReadsV10LoginsAndCountsTheRest()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var path = Path.Combine(_dir, "Login Data");
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "CREATE TABLE logins(origin_url TEXT, username_value TEXT, password_value BLOB, blacklisted_by_user INTEGER)";
            c.ExecuteNonQuery();
            void Add(string url, string user, byte[] pw, int never = 0)
            {
                using var i = db.CreateCommand();
                i.CommandText = "INSERT INTO logins VALUES ($u, $n, $p, $b)";
                i.Parameters.AddWithValue("$u", url); i.Parameters.AddWithValue("$n", user);
                i.Parameters.AddWithValue("$p", pw); i.Parameters.AddWithValue("$b", never);
                i.ExecuteNonQuery();
            }
            Add("https://example.com/login", "ana", EdgeLoginImport.Encrypt("pässword", key));
            Add("https://other.example/", "bo", [.. "v20"u8, .. RandomNumberGenerator.GetBytes(40)]); // app-bound: can't read
            Add("https://never.example/", "", [], never: 1);                                         // "never save" marker
            Add("android://hash@com.example/", "cy", EdgeLoginImport.Encrypt("x", key));            // not a web login
            Add("https://wrongkey.example/", "dee", EdgeLoginImport.Encrypt("y", RandomNumberGenerator.GetBytes(32)));
        }

        var r = EdgeLoginImport.Read(path, key);
        var l = Assert.Single(r.Logins);
        Assert.Equal(("https://example.com/login", "ana", "pässword"), (l.Url, l.Username, l.Password));
        Assert.Equal(2, r.Unreadable);
        Assert.Equal(1, r.Other);
    }

    [Fact]
    public void OldCopiesCanOnlyGoWhenTheVaultHasThemAll()
    {
        static PasswordCsv.Entry Old(string url, string user) => new(url, user, "old", "");
        static Login Saved(string origin, string user) => new("1", origin, user, "maybe newer", "", 0, 0, 0);
        List<PasswordCsv.Entry> two = [Old("https://a.example/login", "ana"), Old("https://b.example/", "bo")];

        Assert.Equal(new(2, 0, 0), EdgeLoginImport.Compare(new(two, 0), [Saved("https://www.a.example", "ana"), Saved("https://b.example", "bo")]));
        Assert.True(EdgeLoginImport.Compare(new(two, 0), [Saved("https://a.example", "ana"), Saved("https://b.example", "bo")]).CanDelete);

        Assert.Equal(new(2, 1, 0), EdgeLoginImport.Compare(new(two, 0), [Saved("https://a.example", "ana"), Saved("https://b.example", "someone else")]));
        Assert.Equal(new(2, 1, 0), EdgeLoginImport.Compare(new(two, 0), [Saved("https://a.example", "ana"), Saved("http://b.example", "bo")]));
        Assert.False(EdgeLoginImport.Compare(new(two, 1), [Saved("https://a.example", "ana"), Saved("https://b.example", "bo")]).CanDelete);
        Assert.False(EdgeLoginImport.Compare(new(two, 0, Other: 1), [Saved("https://a.example", "ana"), Saved("https://b.example", "bo")]).CanDelete);
        Assert.False(EdgeLoginImport.Compare(new([], 0), []).CanDelete); // nothing to delete
    }
}
