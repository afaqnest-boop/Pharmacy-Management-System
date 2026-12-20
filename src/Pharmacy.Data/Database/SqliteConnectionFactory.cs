using Microsoft.Data.Sqlite;

namespace Pharmacy.Data.Database;

public sealed class SqliteConnectionFactory
{
    public string DatabasePath { get; }
    public string ConnectionString { get; }

    public SqliteConnectionFactory(string databasePath)
    {
        DatabasePath = databasePath;
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 5
        };
        ConnectionString = builder.ToString();
    }

    public static string GetDefaultDatabasePath()
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PharmacyManagement");
        Directory.CreateDirectory(baseDir);
        return Path.Combine(baseDir, "pharmacy.db");
    }

    /// <summary>
    /// Separate demo/trial database — never overwrites the live pharmacy.db file.
    /// Canonical open flag: <c>--demo</c> (resolves this path in-process; prefer over <c>--db</c>
    /// when the path contains spaces).
    /// </summary>
    public static string GetDemoDatabasePath()
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PharmacyManagement");
        Directory.CreateDirectory(baseDir);
        return Path.Combine(baseDir, "pharmacy-demo.db");
    }

    /// <summary>Single documented command to open the demo database in Desktop.</summary>
    public static string GetDemoDesktopLaunchCommand() =>
        "dotnet run --project src/Pharmacy.Desktop -- --demo";

    public static string GetDefaultBackupDirectory()
    {
        var backupDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PharmacyManagement",
            "Backups");
        Directory.CreateDirectory(backupDir);
        return backupDir;
    }

    /// <summary>Auto backups of the demo database live in Backups\Demo so they never mix with (or prune) live backups.</summary>
    public static string GetDemoBackupDirectory()
    {
        var backupDir = Path.Combine(GetDefaultBackupDirectory(), "Demo");
        Directory.CreateDirectory(backupDir);
        return backupDir;
    }

    public static bool IsDemoDatabasePath(string? databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(databasePath),
                Path.GetFullPath(GetDemoDatabasePath()),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public bool IsDemoDatabase => IsDemoDatabasePath(DatabasePath);

    /// <summary>Backups\Demo for the demo database, Backups for everything else.</summary>
    public string AutoBackupDirectory => IsDemoDatabase ? GetDemoBackupDirectory() : GetDefaultBackupDirectory();

    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(ConnectionString);
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 5000;
            """;
        cmd.ExecuteNonQuery();
        return conn;
    }
}
