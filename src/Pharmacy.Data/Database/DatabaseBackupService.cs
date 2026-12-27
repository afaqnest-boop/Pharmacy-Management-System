using Microsoft.Data.Sqlite;
using Pharmacy.Core.Entities;
using Pharmacy.Data.Repositories;

namespace Pharmacy.Data.Database;

public sealed class DatabaseBackupService
{
    private readonly SqliteConnectionFactory _factory;

    public DatabaseBackupService(SqliteConnectionFactory factory)
    {
        _factory = factory;
    }

    /// <param name="actingUserId">User who asked for the copy; null for the automatic daily backup, which is not logged.</param>
    public void CreateBackup(string destinationFilePath, string? actingUserId = null)
    {
        var dir = Path.GetDirectoryName(destinationFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(destinationFilePath))
            File.Delete(destinationFilePath);

        using var source = _factory.OpenConnection();
        var destBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = destinationFilePath,
            Mode = SqliteOpenMode.ReadWriteCreate
        };
        using var destination = new SqliteConnection(destBuilder.ToString());
        destination.Open();

        source.BackupDatabase(destination);
        LogActivity(actingUserId, UserActivityActions.BackupCreated, destinationFilePath);
    }

    /// <remarks>
    /// The entry goes into the restored database, because the replaced one is gone. If that copy predates
    /// the user account there is no one to attribute it to, so the restore succeeds without an entry.
    /// </remarks>
    public void RestoreBackup(string backupFilePath, string? actingUserId = null)
    {
        if (!File.Exists(backupFilePath))
            throw new FileNotFoundException("ملف النسخة الاحتياطية غير موجود.", backupFilePath);

        // Verify the backup file is a valid SQLite database containing our core table
        var verifyBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = backupFilePath,
            Mode = SqliteOpenMode.ReadOnly
        };
        using (var verifyConn = new SqliteConnection(verifyBuilder.ToString()))
        {
            verifyConn.Open();
            using var cmd = verifyConn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Medicines';";
            if (Convert.ToInt32(cmd.ExecuteScalar()) == 0)
                throw new InvalidOperationException("الملف المحدد ليس نسخة احتياطية صالحة لقاعدة بيانات الصيدلية.");
        }

        // Clear all pooled SQLite connections before overwriting
        SqliteConnection.ClearAllPools();

        var walPath = _factory.DatabasePath + "-wal";
        var shmPath = _factory.DatabasePath + "-shm";
        if (File.Exists(walPath)) File.Delete(walPath);
        if (File.Exists(shmPath)) File.Delete(shmPath);

        File.Copy(backupFilePath, _factory.DatabasePath, overwrite: true);
        LogActivity(actingUserId, UserActivityActions.BackupRestored, backupFilePath);
    }

    private void LogActivity(string? userId, string action, string filePath)
    {
        if (!string.IsNullOrWhiteSpace(userId))
            new UserActivityRepository(_factory).Log(userId, action, $"ملف {Path.GetFileName(filePath)}");
    }

    public string? RunAutoDailyBackupIfDue(string backupDirectory, string lastAutoBackupDate, int maxBackupsToKeep = 14)
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (string.Equals(lastAutoBackupDate, today, StringComparison.Ordinal))
            return null;

        Directory.CreateDirectory(backupDirectory);
        var fileName = $"pharmacy_auto_{DateTime.Now:yyyyMMdd_HHmmss}.db";
        var fullPath = Path.Combine(backupDirectory, fileName);
        CreateBackup(fullPath);

        // Prune older auto backups
        var files = new DirectoryInfo(backupDirectory)
            .GetFiles("pharmacy_auto_*.db")
            .OrderByDescending(f => f.CreationTimeUtc)
            .Skip(maxBackupsToKeep)
            .ToList();

        foreach (var file in files)
        {
            try { file.Delete(); } catch { /* ignore cleanup errors */ }
        }

        return today;
    }
}
