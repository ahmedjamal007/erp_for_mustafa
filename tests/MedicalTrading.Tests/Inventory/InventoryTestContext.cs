using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Support;

namespace MedicalTrading.Tests.Inventory;

/// <summary>The inventory services over one in-memory database, with a switchable user and permissions.</summary>
internal sealed class InventoryTestContext : IDisposable
{
    private readonly string _name = Guid.NewGuid().ToString();

    public InventoryTestContext(long userId = 1)
    {
        Clock = new FakeClock(new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc));
        Permissions = new FakePermissions();
        Use(userId);
    }

    public FakeClock Clock { get; }
    public FakePermissions Permissions { get; }
    public AppDbContext Db { get; private set; } = null!;
    public CatalogService Catalog { get; private set; } = null!;
    public StockService Stock { get; private set; } = null!;
    public InventoryReportService Reports { get; private set; } = null!;
    public OpeningStockImportService Import { get; private set; } = null!;
    public InventoryPurgeService Purge { get; private set; } = null!;
    public FakeBackupCheck Backup { get; } = new();

    public DateOnly Today => DateOnly.FromDateTime(Clock.UtcNow);

    /// <summary>Acts as another user from now on (same database).</summary>
    public void Use(long userId)
    {
        Db?.Dispose();
        var user = new TestUser(userId, $"user{userId}");
        Db = TestDb.Create(user, Clock, _name);
        var locks = new DbLocks(Db);
        var clock = new InventoryClock(Db, Clock);
        var sequences = new NumberSequences(Db, locks);
        Catalog = new CatalogService(Db, locks, sequences, Permissions, clock);
        Stock = new StockService(Db, locks, new StockLedger(Db, user, Clock), sequences, Permissions, user, clock);
        Reports = new InventoryReportService(Db, Permissions, clock);
        Import = new OpeningStockImportService(Db, locks, sequences, Stock, Permissions, clock);
        Purge = new InventoryPurgeService(Db, locks, Permissions, user, Backup, Clock);
    }

    public void Dispose() => Db.Dispose();

    public async Task<ProductDto> ProductAsync(string name = "Syringe 5ml", decimal price = 100m, string? barcode = null, int minStock = 0) =>
        await Catalog.CreateProductAsync(new SaveProductRequest(barcode, name, null, null, null, price, minStock, null, true, 0),
            TestContext.Current.CancellationToken);

    public async Task<StockReceiptDto> ReceiveAsync(long productId, int quantity, decimal cost, DateOnly expiry, string? batch = null) =>
        await Stock.CreateReceiptAsync(new CreateStockReceiptRequest(Today, null,
            [new StockReceiptLineInput(productId, batch, expiry, quantity, cost)], Guid.NewGuid()), TestContext.Current.CancellationToken);
}

internal sealed class FakeBackupCheck : IRecentBackupCheck
{
    public bool HasRecent { get; set; } = true;
    public bool HasRecentSuccessfulBackup(TimeSpan within) => HasRecent;
}

internal sealed class FakePermissions : IPermissionChecker
{
    public HashSet<string> Granted { get; } = [.. Permissions.All];
    public bool IsAdministrator { get; set; }

    public Task<bool> HasAsync(string permission, CancellationToken cancellationToken = default) => Task.FromResult(Granted.Contains(permission));
    public Task<bool> IsAdministratorAsync(CancellationToken cancellationToken = default) => Task.FromResult(IsAdministrator);
}
