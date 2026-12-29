using Halcyon.Core;

namespace Halcyon.Core.Tests;

public sealed class CrashLogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("halcyon-crashlog").FullName;
    private readonly CrashLog _log;

    public CrashLogTests() => _log = new CrashLog(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Text => File.ReadAllText(_log.FilePath);

    private static Exception Thrown(Exception e)
    {
        try { throw e; } catch (Exception caught) { return caught; }
    }

    private static void OpenPrivatePage() => throw new InvalidOperationException(
        "Can't open https://bank.example/account?id=42 for alice", new FileNotFoundException(@"C:\Users\Alice\letter to the doctor.txt", new ArgumentException("hunter2")));

    [Fact]
    public void KeepsTypesAndMethodsButNoMessages()
    {
        Exception error;
        try { OpenPrivatePage(); return; } catch (Exception e) { error = e; }
        _log.Add("An error ended Halcyon.", "Halcyon 1.2.3", CrashLog.Describe(error));

        Assert.Contains("System.InvalidOperationException (0x80131509)", Text);
        Assert.Contains("Caused by: System.IO.FileNotFoundException", Text);
        Assert.Contains("Caused by: System.ArgumentException", Text);
        Assert.Contains(nameof(OpenPrivatePage), Text);
        Assert.Contains("Halcyon 1.2.3", Text);
        foreach (var secret in new[] { "bank", "https:", "alice", "Alice", "doctor", @"C:\", "hunter2", ".cs" }) Assert.DoesNotContain(secret, Text);
    }

    [Fact]
    public void ListsEveryCauseOfAnAggregate()
    {
        var text = CrashLog.Describe(new AggregateException(Thrown(new TimeoutException()), Thrown(new IOException())));
        Assert.Contains("Caused by: System.TimeoutException", text);
        Assert.Contains("Caused by: System.IO.IOException", text);
    }

    [Fact]
    public void CountsEntriesAndGivesTheLastDate()
    {
        Assert.Equal((0, null), _log.Summary());
        var at = new DateTimeOffset(2026, 12, 29, 9, 30, 5, TimeSpan.FromHours(2));
        _log.Add("one", "v", "=== 2030-01-01 00:00:00 +00:00", at.AddDays(-1));
        _log.Add("two", "v", "x\n=== 2030-01-01 00:00:00 +00:00", at); // looks like an entry, but isn't one
        Assert.Equal(at, _log.Summary().Last);
    }

    [Fact]
    public void DetailsNeverCountAsEntries()
    {
        _log.Add("what", "v", "=== 2030-01-01 00:00:00 +00:00\n=== 2030-01-01 00:00:00 +00:00");
        Assert.Equal(1, _log.Summary().Count);
    }

    [Fact]
    public void DropsTheOldestWholeEntriesWhenTooBig()
    {
        for (var i = 0; i < 60; i++) _log.Add($"entry number {i:00}.", "v", new string('é', 5000));
        var size = new FileInfo(_log.FilePath).Length;
        Assert.InRange(size, CrashLog.MaxBytes / 2, CrashLog.MaxBytes);
        Assert.Contains("entry number 59.", Text);
        Assert.DoesNotContain("entry number 00.", Text);
        Assert.StartsWith("Halcyon's error log.", Text);
        Assert.Equal(Text.Split("entry number ").Length - 1, _log.Summary().Count);
    }

    [Fact]
    public void OneHugeEntryIsCutOff()
    {
        _log.Add("what", "v", new string('x', 2_000_000));
        Assert.True(new FileInfo(_log.FilePath).Length < 20_000);
    }

    [Fact]
    public void ADamagedFileIsReplaced()
    {
        File.WriteAllBytes(_log.FilePath, [0, 1, 2, 0xFF, 0xFE, 10, 13, 0]);
        Assert.Equal(0, _log.Summary().Count);
        Assert.True(_log.Add("after", "v", "d"));
        Assert.Equal(1, _log.Summary().Count);
        Assert.StartsWith("Halcyon's error log.", Text);
    }

    [Fact]
    public void ALockedFileIsLeftAlone()
    {
        _log.Add("what", "v", "d");
        using (File.Open(_log.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(_log.Add("what", "v", "d"));
            Assert.Equal(0, _log.Summary().Count);
            Assert.False(_log.Delete());
        }
        Assert.Equal(1, _log.Summary().Count);
        Assert.True(_log.Delete());
        Assert.Equal(0, _log.Summary().Count);
        Assert.True(_log.Delete()); // nothing there is fine too
    }

    [Fact]
    public void NeverCreatesTheDataFolder()
    {
        var missing = Path.Combine(_dir, "not yet");
        var log = new CrashLog(missing);
        Assert.False(log.Add("what", "v", "d"));
        log.Started("v");
        log.Ended();
        Assert.Equal(0, log.Summary().Count);
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void NoticesWhenTheLastTimeNeverEnded()
    {
        _log.Started("v");
        _log.Ended();
        _log.Started("v");
        Assert.Equal(0, _log.Summary().Count);
        new CrashLog(_dir).Started("v"); // no Ended in between
        Assert.Equal(1, _log.Summary().Count);
        Assert.Contains("gone without closing", Text);
    }

    [Fact]
    public void IsNotPartOfABackup() => Assert.DoesNotContain(Path.GetFileName(_log.FilePath), Backup.KnownFiles);
}
