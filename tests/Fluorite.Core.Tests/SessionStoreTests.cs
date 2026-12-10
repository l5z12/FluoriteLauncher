using System.Text;
using System.Text.Json;
using Fluorite.Core.Diagnostics;
using Fluorite.Core.Json;
using Fluorite.Core.Logging;
using Fluorite.Core.Platform;
using Fluorite.Core.Sessions;
using Fluorite.Core.Settings;

namespace Fluorite.Core.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FluoriteTests", "Sessions-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private SessionStore CreateStore() => new(Path.Combine(_root, "sessions"));

    private static SessionRecord MakeRecord(string id, SessionState state, DateTimeOffset startedAt, DateTimeOffset? endedAt = null) => new()
    {
        Id = id,
        Number = 1,
        InstanceId = "survival",
        InstanceDirectory = @"C:\Games\instances\survival",
        PlayerName = "Alex",
        AccountId = "acc-1",
        State = state,
        StartedAt = startedAt,
        EndedAt = endedAt,
        PlayTime = endedAt is { } e ? e - startedAt : TimeSpan.Zero,
        ExitCode = state == SessionState.Exited ? 0 : state == SessionState.Crashed ? 1 : null,
        VersionId = "1.21.4",
        JavaMajor = 21,
        JavaArch = CpuArch.X64,
        JavaDescription = "Temurin 21.0.5 (x64)",
        RequiredJavaMajor = 21,
    };

    [Fact]
    public void SaveAndLoadRecords_RoundTripsMetadataAndDiagnosisInChronologicalOrder()
    {
        var store = CreateStore();
        var t1 = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddHours(1);

        var second = MakeRecord("s2", SessionState.Crashed, t2, t2.AddMinutes(12));
        second.Diagnosis = new CrashAnalysis(
            [new CrashFinding("OutOfMemory", [], "java.lang.OutOfMemoryError", CrashConfidence.Likely)],
            @"C:\Games\crash-reports\crash.txt",
            null);
        second.RedactedLaunchCommand = "javaw.exe -Xmx4G --accessToken ********";

        var first = MakeRecord("s1", SessionState.Running, t1);
        first.ProcessId = 4242;
        first.ProcessCreationTimeTicks = 134_000_000_000_000_000;

        store.SaveRecord(second);
        store.SaveRecord(first);

        var loaded = store.LoadAllRecords();
        Assert.Equal(["s1", "s2"], loaded.Select(r => r.Id));
        Assert.Equal(4242, loaded[0].ProcessId);
        Assert.Equal(134_000_000_000_000_000, loaded[0].ProcessCreationTimeTicks);
        Assert.True(loaded[0].IsRunning);

        Assert.Equal(TimeSpan.FromMinutes(12), loaded[1].PlayTime);
        Assert.Equal("javaw.exe -Xmx4G --accessToken ********", loaded[1].RedactedLaunchCommand);
        Assert.NotNull(loaded[1].Diagnosis);
        Assert.Equal("OutOfMemory", Assert.Single(loaded[1].Diagnosis!.Findings).Id);
        Assert.Equal(@"C:\Games\crash-reports\crash.txt", loaded[1].Diagnosis!.CrashReportFile);
    }

    [Fact]
    public void EntriesAndLocalLogs_RoundTripAndDeleteCleanly()
    {
        var store = CreateStore();
        var ts = new DateTimeOffset(2026, 12, 10, 12, 34, 56, TimeSpan.Zero);
        var local = new GameLogEntry(ts, GameLogLevel.Warn, "Fluorite", null, "Low memory", null, false);
        var game = new GameLogEntry(ts.AddSeconds(2), GameLogLevel.Error, "Render thread", "net.minecraft.Main", "Boom", "java.lang.RuntimeException\n\tat Main.run", true);

        store.AppendLocalEntry("s1", local);
        Assert.Equal([local], store.ReadLocalEntries("s1"));

        Assert.False(store.HasEntries("s1"));
        store.SaveEntries("s1", [local, game]);
        Assert.True(store.HasEntries("s1"));
        Assert.Equal([local, game], store.ReadEntries("s1"));

        File.WriteAllText(store.StdOutPath("s1"), "raw out");
        File.WriteAllText(store.StdErrPath("s1"), "raw err");
        store.DeleteRawLogs("s1");

        Assert.False(File.Exists(store.StdOutPath("s1")));
        Assert.False(File.Exists(store.StdErrPath("s1")));
        Assert.False(File.Exists(store.LocalLogPath("s1")));
        Assert.True(store.HasEntries("s1"));
    }

    [Fact]
    public void Prune_EnforcesCountAndAge_NeverDropsRunning_AndRemovesOrphans()
    {
        var store = CreateStore();
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        var runningOld = MakeRecord("running-old", SessionState.Running, now.AddDays(-30));
        var tooOld = MakeRecord("too-old", SessionState.Exited, now.AddDays(-20), now.AddDays(-20).AddMinutes(5));
        var f1 = MakeRecord("f1", SessionState.Exited, now.AddDays(-3), now.AddDays(-3).AddMinutes(10));
        var f2 = MakeRecord("f2", SessionState.Exited, now.AddDays(-2), now.AddDays(-2).AddMinutes(10));
        var f3 = MakeRecord("f3", SessionState.Exited, now.AddDays(-1), now.AddDays(-1).AddMinutes(10));

        foreach (var r in new[] { runningOld, tooOld, f1, f2, f3 })
            store.SaveRecord(r);

        // Orphan file with no JSON manifest.
        var orphan = store.StdOutPath("orphan-999");
        File.WriteAllText(orphan, "leftover");

        store.Prune(maxFinished: 2, retentionDays: 14, now);

        var remaining = store.LoadAllRecords().Select(r => r.Id).ToHashSet();
        Assert.Contains("running-old", remaining);
        Assert.DoesNotContain("too-old", remaining);
        Assert.DoesNotContain("f1", remaining);
        Assert.Contains("f2", remaining);
        Assert.Contains("f3", remaining);
        Assert.False(File.Exists(orphan));
    }

    [Fact]
    public void ClearFinished_DeletesEndedSessionsAndKeepsRunningOnes()
    {
        var store = CreateStore();
        var now = DateTimeOffset.UtcNow;
        store.SaveRecord(MakeRecord("run", SessionState.Running, now));
        store.SaveRecord(MakeRecord("done", SessionState.Exited, now.AddMinutes(-5), now));

        store.ClearFinished();

        var remaining = Assert.Single(store.LoadAllRecords());
        Assert.Equal("run", remaining.Id);
    }

    [Fact]
    public void UiState_RoundTripsAndClearsWhenEmpty()
    {
        var store = CreateStore();
        Assert.Null(store.LoadUiState());

        store.SaveUiState(new SessionUiState
        {
            OpenWindowSessionIds = ["s1", "s2"],
            ActivePageSessionId = "s3",
        });

        var loaded = store.LoadUiState();
        Assert.NotNull(loaded);
        Assert.Equal(["s1", "s2"], loaded!.OpenWindowSessionIds);
        Assert.Equal("s3", loaded.ActivePageSessionId);

        store.SaveUiState(new SessionUiState());
        Assert.Null(store.LoadUiState());
    }

    [Fact]
    public async Task FileLogTailer_HandlesIncrementalPartialLinesUtf8AndFinalFlush()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "live.log");
        var lines = new List<string>();
        using var exited = new ManualResetEventSlim(false);
        using var stop = new CancellationTokenSource();

        var ct = TestContext.Current.CancellationToken;
        // Create file and keep a shared writer open, like a running JVM.
        using (var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            var tailTask = Task.Run(() => FileLogTailer.Tail(path, exited.WaitHandle, line =>
            {
                lock (lines)
                    lines.Add(line);
            }, pollIntervalMs: 10, stop: stop.Token), ct);

            // Write a partial line + split multi-byte UTF-8 character across two writes.
            var utf8Bytes = Encoding.UTF8.GetBytes("Hello 世界\r\n");
            writer.Write(utf8Bytes, 0, 7); // splits inside '世'
            writer.Flush();
            await Task.Delay(30, ct);

            lock (lines)
                Assert.Empty(lines); // Must not emit incomplete line before '\n'.

            writer.Write(utf8Bytes, 7, utf8Bytes.Length - 7);
            writer.Write(Encoding.UTF8.GetBytes("second line\nfinal without newline"));
            writer.Flush();

            exited.Set();
            await tailTask;
        }

        Assert.Equal(["Hello 世界", "second line", "final without newline"], lines);
        Assert.Equal(["Hello 世界", "second line", "final without newline"], FileLogTailer.ReadAllLines(path));
    }

    [Fact]
    public void LauncherSettings_SessionPreferences_HaveDefaultsAndRoundTrip()
    {
        var defaults = new LauncherSettings();
        Assert.True(defaults.RememberSessions);
        Assert.True(defaults.ReattachRunningGames);
        Assert.True(defaults.RememberFinishedSessions);
        Assert.Equal(LauncherSettings.DefaultSessionHistoryLimit, defaults.SessionHistoryLimit);
        Assert.Equal(LauncherSettings.DefaultSessionRetentionDays, defaults.SessionRetentionDays);
        Assert.True(defaults.RestoreSessionWindows);

        var custom = new LauncherSettings
        {
            RememberSessions = false,
            ReattachRunningGames = false,
            RememberFinishedSessions = true,
            SessionHistoryLimit = 50,
            SessionRetentionDays = 30,
            RestoreSessionWindows = false,
        };
        var json = JsonSerializer.Serialize(custom, FluoriteJsonContext.Default.LauncherSettings);
        var back = JsonSerializer.Deserialize(json, FluoriteJsonContext.Default.LauncherSettings);
        Assert.NotNull(back);
        Assert.False(back!.RememberSessions);
        Assert.False(back.ReattachRunningGames);
        Assert.True(back.RememberFinishedSessions);
        Assert.Equal(50, back.SessionHistoryLimit);
        Assert.Equal(30, back.SessionRetentionDays);
        Assert.False(back.RestoreSessionWindows);
    }
}
