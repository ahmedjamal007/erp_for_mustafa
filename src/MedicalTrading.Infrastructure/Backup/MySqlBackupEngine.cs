using System.IO.Compression;
using MedicalTrading.Application.Backup;
using MedicalTrading.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MySql.Data.MySqlClient;

namespace MedicalTrading.Infrastructure.Backup;

/// <summary>
/// Backups with the MySQL tools (plan 01 §2-4, §7). The file is a gzip-compressed mysqldump of the database
/// (without CREATE DATABASE, so it can be loaded into the scratch database for the test restore).
/// </summary>
internal sealed class MySqlBackupEngine(
    IConfiguration configuration,
    IOptions<BackupOptions> options,
    IServiceScopeFactory scopes,
    ILogger<MySqlBackupEngine> logger) : IBackupEngine
{
    private const string MigrationsHistoryTable = "__ef_migrations_history";
    private const int MaxErrorLength = 600;

    private MySqlConnectionStringBuilder Connection => new(
        configuration.GetConnectionString(DatabaseOptions.ConnectionStringName)
        ?? throw new BackupException("The database connection is not configured."));

    private string VerifyDatabase => Connection.Database + "_verify";

    public async Task DumpAsync(string targetFile, CancellationToken cancellationToken)
    {
        var tools = MySqlTools.Locate(options.Value.MySqlBinDirectory);
        var connection = Connection;
        using var credentials = MySqlCredentialsFile.Create(options.Value.DataDirectory, connection);
        string[] arguments =
        [
            $"--defaults-extra-file={credentials.FilePath}", // must be the first option
            "--single-transaction", // consistent snapshot without locking: users keep working
            "--quick",
            "--routines",
            "--triggers",
            "--no-tablespaces",
            "--set-gtid-purged=OFF",
            "--default-character-set=utf8mb4",
            "--hex-blob",
            connection.Database,
        ];

        int exitCode;
        string errors;
        await using (var file = new FileStream(targetFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        await using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
            (exitCode, errors) = await ProcessRunner.RunAsync(tools.MySqlDump, arguments, null, gzip, cancellationToken);

        if (exitCode != 0)
            throw new BackupException($"mysqldump failed (exit code {exitCode}): {Short(errors)}");
    }

    public async Task VerifyAsync(string file, CancellationToken cancellationToken)
    {
        // Level 1: the file itself (plan 01 §4).
        var info = new FileInfo(file);
        if (!info.Exists || info.Length == 0)
            throw new BackupException("The backup file is empty.");

        DumpSummary summary;
        try
        {
            await using var dump = OpenDump(file);
            summary = await DumpReader.ReadAsync(dump, cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            throw new BackupException("The backup file is damaged (the compressed data cannot be read).", ex);
        }
        if (!summary.HasHeader)
            throw new BackupException("This file is not a backup made by this program (no MySQL dump header).");
        if (!summary.IsComplete)
            throw new BackupException("The backup file is incomplete (the \"Dump completed\" end marker is missing).");
        if (!summary.RowsByTable.ContainsKey(MigrationsHistoryTable))
            throw new BackupException("This file is not a backup of the Medical Trading database.");

        // Level 2: test restore into a scratch database, then compare row counts.
        await RecreateVerifyDatabaseAsync(cancellationToken);
        try
        {
            await LoadAsync(file, VerifyDatabase, cancellationToken);

            var verify = Connection;
            verify.Database = VerifyDatabase;
            await using var connection = new MySqlConnection(verify.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            foreach (var (table, expected) in summary.RowsByTable)
            {
                await using var count = new MySqlCommand($"SELECT COUNT(*) FROM {Quote(table)}", connection);
                var actual = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
                if (actual != expected)
                    throw new BackupException($"The test restore is incomplete: table {table} has {actual} rows instead of {expected}.");
            }

            var unknown = await UnknownMigrationsAsync(connection, cancellationToken);
            if (unknown.Count > 0)
                throw new BackupException(
                    "This backup was made by a newer version of the program and cannot be used with this version. " +
                    "Update the program first. Unknown changes: " + string.Join(", ", unknown));
        }
        finally
        {
            await DropVerifyDatabaseAsync();
        }
    }

    public async Task RestoreAsync(string file, CancellationToken cancellationToken)
    {
        // Every table is removed first: tables added by newer migrations must not survive, or re-applying those
        // migrations on top of the restored data would fail.
        await using (var connection = new MySqlConnection(Connection.ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            var objects = new List<(string Name, bool IsView)>();
            await using (var list = new MySqlCommand(
                "SELECT TABLE_NAME, TABLE_TYPE FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE()", connection))
            await using (var reader = await list.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    objects.Add((reader.GetString(0), reader.GetString(1) == "VIEW"));
            }

            var drop = "SET FOREIGN_KEY_CHECKS = 0;" +
                string.Concat(objects.Select(o => $"DROP {(o.IsView ? "VIEW" : "TABLE")} IF EXISTS {Quote(o.Name)};")) +
                "SET FOREIGN_KEY_CHECKS = 1;";
            await using var command = new MySqlCommand(drop, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await LoadAsync(file, Connection.Database, cancellationToken);
        MySqlConnection.ClearAllPools();

        // A backup from an older version gets this version's tables and columns (plan 01 §7 step 6).
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync(cancellationToken);
        await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync(cancellationToken);
    }

    private async Task LoadAsync(string file, string database, CancellationToken cancellationToken)
    {
        var tools = MySqlTools.Locate(options.Value.MySqlBinDirectory);
        using var credentials = MySqlCredentialsFile.Create(options.Value.DataDirectory, Connection);
        string[] arguments =
        [
            $"--defaults-extra-file={credentials.FilePath}",
            "--default-character-set=utf8mb4",
            "--max-allowed-packet=64M",
            database,
        ];
        await using var dump = OpenDump(file);
        var (exitCode, errors) = await ProcessRunner.RunAsync(tools.MySql, arguments, dump, null, cancellationToken);
        if (exitCode != 0)
            throw new BackupException($"Loading the backup into MySQL failed: {Short(errors)}");
    }

    private async Task RecreateVerifyDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteOnServerAsync(
                $"DROP DATABASE IF EXISTS {Quote(VerifyDatabase)}; " +
                $"CREATE DATABASE {Quote(VerifyDatabase)} CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;", cancellationToken);
        }
        catch (MySqlException ex)
        {
            throw new BackupException(
                $"The test restore database {VerifyDatabase} could not be created ({ex.Message}). " +
                "Run deploy\\mysql\\setup-database.ps1 again: it grants the database account access to it.", ex);
        }
    }

    private async Task DropVerifyDatabaseAsync()
    {
        try
        {
            await ExecuteOnServerAsync($"DROP DATABASE IF EXISTS {Quote(VerifyDatabase)};", CancellationToken.None);
        }
        catch (MySqlException ex)
        {
            logger.LogWarning(ex, "Could not drop the test restore database {Database}", VerifyDatabase);
        }
    }

    private async Task ExecuteOnServerAsync(string sql, CancellationToken cancellationToken)
    {
        var server = Connection;
        server.Database = "";
        await using var connection = new MySqlConnection(server.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<List<string>> UnknownMigrationsAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        HashSet<string> known;
        using (var scope = scopes.CreateScope())
            known = [.. scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetMigrations()];

        var unknown = new List<string>();
        await using var command = new MySqlCommand($"SELECT `MigrationId` FROM {Quote(MigrationsHistoryTable)}", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetString(0);
            if (!known.Contains(id)) unknown.Add(id);
        }
        return unknown;
    }

    private static GZipStream OpenDump(string file) =>
        new GZipStream(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true), CompressionMode.Decompress);

    private static string Quote(string identifier) => "`" + identifier.Replace("`", "``", StringComparison.Ordinal) + "`";

    private static string Short(string errors)
    {
        var text = errors.Trim();
        return text.Length <= MaxErrorLength ? text : text[..MaxErrorLength] + "...";
    }
}
