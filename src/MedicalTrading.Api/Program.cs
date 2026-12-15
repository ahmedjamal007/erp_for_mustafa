using System.Globalization;
using System.Text.Json.Serialization;
using MedicalTrading.Api;
using MedicalTrading.Api.Backup;
using MedicalTrading.Api.Notifications;
using MedicalTrading.Api.Errors;
using MedicalTrading.Api.Security;
using MedicalTrading.Application;
using MedicalTrading.Contracts;
using MedicalTrading.Infrastructure;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Reporting;
using Microsoft.Extensions.Hosting.WindowsServices;
using MySql.Data.MySqlClient;
using Scalar.AspNetCore;
using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console(formatProvider: CultureInfo.InvariantCulture).CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        // A Windows service starts in System32; read config and write logs next to the executable instead.
        ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
    });

    builder.Services.AddWindowsService(options => options.ServiceName = "MedicalTradingApi");

    var logDirectory = builder.Configuration["LogFiles:Directory"] is { Length: > 0 } dir
        ? Path.GetFullPath(dir, builder.Environment.ContentRootPath)
        : Path.Combine(builder.Environment.ContentRootPath, "logs");
    builder.Services.AddSerilog((_, logger) => logger
        .ReadFrom.Configuration(builder.Configuration)
        .Enrich.FromLogContext()
        .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
        .WriteTo.File(
            Path.Combine(logDirectory, "api-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: builder.Configuration.GetValue("LogFiles:RetainedDays", 90),
            formatProvider: CultureInfo.InvariantCulture,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}"));

    builder.Services
        .AddApplication()
        .AddInfrastructure(builder.Configuration)
        .AddReporting()
        .AddApiSecurity(builder.Configuration)
        .AddApiRateLimiting();

    builder.Services.AddControllers()
        .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<AppExceptionHandler>();
    builder.Services.AddHostedService<BackupScheduler>();
    builder.Services.AddHostedService<NotificationScheduler>();
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<NotificationHubSignal>();
    builder.Services.AddSingleton<MedicalTrading.Application.Abstractions.INotificationSignal>(sp => sp.GetRequiredService<NotificationHubSignal>());
    builder.Services.AddSingleton<MedicalTrading.Application.Abstractions.ILiveEvents>(sp => sp.GetRequiredService<NotificationHubSignal>());
    builder.Services.AddOpenApi();
    builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");

    var app = builder.Build();

    app.UseExceptionHandler();
    app.UseSerilogRequestLogging();
    app.UseMiddleware<MaintenanceMiddleware>(); // a restore in progress refuses requests (plan 01 §7)
    app.UseRateLimiter();
    app.UseAuthentication();
    app.UseAuthorization();

    if (app.Configuration.GetValue<bool>("Api:EnableDocs"))
    {
        // Interactive API documentation at /scalar (development only by default).
        app.MapOpenApi().AllowAnonymous();
        app.MapScalarApiReference().AllowAnonymous();
    }

    app.MapControllers();
    app.MapHub<NotificationHub>("/" + ApiRoutes.Notifications.Hub);
    app.MapHealthChecks("/" + ApiRoutes.Health).AllowAnonymous();

    await InitializeDatabaseAsync(app);

    Log.Information("Medical Trading API starting ({Environment})", app.Environment.EnvironmentName);
    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Medical Trading API terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

// At boot the API service may start before MySQL is ready: retry for about two minutes.
static async Task InitializeDatabaseAsync(WebApplication app)
{
    const int maxAttempts = 12;
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
            return;
        }
        catch (Exception ex) when (attempt < maxAttempts && (ex is MySqlException || ex.InnerException is MySqlException))
        {
            Log.Warning("Database not reachable yet (attempt {Attempt}/{Max}): {Message}", attempt, maxAttempts, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }
}
