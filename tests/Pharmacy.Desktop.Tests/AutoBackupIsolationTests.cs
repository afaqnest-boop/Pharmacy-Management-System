using System.Runtime.CompilerServices;
using Pharmacy.Data.Database;
using Pharmacy.Desktop.Services;
using Xunit;

namespace Pharmacy.Desktop.Tests;

public sealed class AutoBackupIsolationTests
{
    [Fact]
    public void StartingOnAnotherDatabase_BacksUpBesideIt_AndLeavesTheLiveFolderAlone()
    {
        var live = SqliteConnectionFactory.GetDefaultBackupDirectory();
        var before = Snapshot(live);
        var dbPath = Path.Combine(Path.GetTempPath(), $"pharmacy_backup_isolation_{Guid.NewGuid():N}.db");

        using (var services = new AppServices(dbPath))
        {
            Assert.Equal(dbPath + ".backups", services.ConnectionFactory.AutoBackupDirectory);
            Assert.Single(Directory.GetFiles(dbPath + ".backups", "pharmacy_auto_*.db"));
        }

        Assert.Equal(before, Snapshot(live));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(dbPath + suffix); } catch { /* best-effort */ }
        }
    }

    private static string[] Snapshot(string directory) =>
        Directory.GetFiles(directory, "*.db").Select(f => $"{f}|{File.GetLastWriteTimeUtc(f):O}").Order().ToArray();
}

/// <summary>Every UI test starts the app services on a temporary database; this removes the backup folders they leave in Temp.</summary>
internal static class TemporaryBackupCleanup
{
    [ModuleInitializer]
    internal static void Register()
    {
        var started = DateTime.UtcNow;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var dir in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories("pharmacy_*.db.backups"))
            {
                if (dir.CreationTimeUtc < started)
                    continue;
                try { dir.Delete(recursive: true); } catch { /* best-effort */ }
            }
        };
    }
}
