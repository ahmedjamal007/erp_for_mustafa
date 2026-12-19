using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Infrastructure.Backup;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Tests.Backup;

/// <summary>
/// Runs the real mysqldump / mysql tools against a development database. Opt-in: set MT_BACKUP_IT_CONNECTION to the
/// API's connection string (the account needs the medical_trading_verify grant from setup-database.ps1).
/// Only dumps and verifies (test restore into the scratch database); never restores into the real database.
/// </summary>
[Collection(MySqlVerifyDatabase.Name)]
public sealed class MySqlBackupEngineIntegrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mt-backup-it-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Dump_then_verify_with_a_test_restore()
    {
        var connection = Environment.GetEnvironmentVariable("MT_BACKUP_IT_CONNECTION");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connection), "Set MT_BACKUP_IT_CONNECTION to run against MySQL.");
        var ct = TestContext.Current.CancellationToken;

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"ConnectionStrings:{DatabaseOptions.ConnectionStringName}"] = connection })
            .Build();
        await using var services = new ServiceCollection()
            .AddSingleton<ICurrentUser>(new TestUser())
            .AddSingleton(TimeProvider.System)
            .AddDbContext<AppDbContext>(o => o.UseMySQL(connection!, m => m.MigrationsHistoryTable("__ef_migrations_history")))
            .BuildServiceProvider();
        var engine = new MySqlBackupEngine(configuration, Options.Create(new BackupOptions { DataDirectory = Path.Combine(_dir, "data") }),
            services.GetRequiredService<IServiceScopeFactory>(), NullLogger<MySqlBackupEngine>.Instance);

        var file = Path.Combine(Directory.CreateDirectory(_dir).FullName, "Backup_test.tmp");
        await engine.DumpAsync(file, ct);
        Assert.True(new FileInfo(file).Length > 0);

        await engine.VerifyAsync(file, ct);

        // A truncated copy must be rejected.
        var truncated = Path.Combine(_dir, "truncated.tmp");
        var bytes = await File.ReadAllBytesAsync(file, ct);
        await File.WriteAllBytesAsync(truncated, bytes[..(bytes.Length / 2)], ct);
        await Assert.ThrowsAnyAsync<Exception>(() => engine.VerifyAsync(truncated, ct));

        // The credentials file never stays on disk.
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "data", "tmp")));
    }
}
