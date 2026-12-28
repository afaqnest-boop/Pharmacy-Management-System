using Microsoft.Data.Sqlite;

namespace Pharmacy.Data.Database;

public sealed class SqliteConnectionFactory
{
    public string DatabasePath { get; }
    public string ConnectionString { get; }

    public SqliteConnectionFactory(string databasePath)
        : this(databasePath, SqliteCacheMode.Shared)
    {
    }

    private SqliteConnectionFactory(string databasePath, SqliteCacheMode cache)
    {
        DatabasePath = databasePath;
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = cache,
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

    public static bool IsDemoDatabasePath(string? databasePath) => IsSamePath(databasePath, GetDemoDatabasePath());

    /// <summary>True only for the default pharmacy.db, the one database that owns the main Backups folder.</summary>
    public static bool IsLiveDatabasePath(string? databasePath) => IsSamePath(databasePath, GetDefaultDatabasePath());

    private static bool IsSamePath(string? databasePath, string expectedPath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(databasePath),
                Path.GetFullPath(expectedPath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public bool IsDemoDatabase => IsDemoDatabasePath(DatabasePath);

    /// <summary>
    /// Backups for the live database, Backups\Demo for the demo one, and a "name.db.backups" folder beside any other
    /// file. Old copies are pruned per folder, so another database (a test, a --db copy) must never share the live one.
    /// </summary>
    public string AutoBackupDirectory =>
        IsDemoDatabase ? GetDemoBackupDirectory()
        : IsLiveDatabasePath(DatabasePath) ? GetDefaultBackupDirectory()
        : Path.GetFullPath(DatabasePath) + ".backups";

    /// <summary>
    /// Same database for background reading. Shared-cache connections lock tables against each other, so a long read
    /// would hold up a sale; with a private cache the reader works on its own WAL snapshot and blocks nobody.
    /// </summary>
    public SqliteConnectionFactory WithPrivateCache() => new(DatabasePath, SqliteCacheMode.Private);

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
