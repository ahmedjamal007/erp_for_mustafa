using MedicalTrading.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>
/// The live connection to the API's notifications hub: <see cref="Changed"/> is raised as soon as notifications change on the
/// server (plan 07). It reconnects by itself; while it is down the caller's periodic check still finds new notifications.
/// </summary>
public sealed class NotificationsHubClient(ApiEndpoint endpoint, AuthSession session, IOptions<ApiClientOptions> options) : IAsyncDisposable
{
    private HubConnection? _connection;

    /// <summary>Raised on a thread-pool thread.</summary>
    public event EventHandler? Changed;

    /// <summary>The debt alert days changed (plan 09 §8): customer screens reload their alerts. Raised on a thread-pool thread.</summary>
    public event EventHandler? CustomerAlertsChanged;

    /// <summary>Stock of these products changed on the server (empty = re-read everything). Raised on a thread-pool thread.</summary>
    public event EventHandler<IReadOnlyList<long>>? StockChanged;

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_connection is not null) return;
        var settings = options.Value;
        _connection = new HubConnectionBuilder()
            .WithUrl(endpoint.Resolve(ApiRoutes.Notifications.Hub), o =>
            {
                o.AccessTokenProvider = () => Task.FromResult(session.AccessToken);
                o.HttpMessageHandlerFactory = handler =>
                {
                    if (handler is HttpClientHandler h)
                        h.ServerCertificateCustomValidationCallback = (_, cert, _, errors) => DependencyInjection.IsTrusted(settings, cert, errors);
                    return handler;
                };
                o.WebSocketConfiguration = ws => ws.RemoteCertificateValidationCallback =
                    (_, cert, _, errors) => DependencyInjection.IsTrusted(settings, cert, errors);
            })
            .WithAutomaticReconnect(new ForeverRetry())
            .Build();
        _connection.On(ApiRoutes.Notifications.ChangedEvent, () => Changed?.Invoke(this, EventArgs.Empty));
        _connection.On(ApiRoutes.Notifications.CustomerAlertsChangedEvent, () => CustomerAlertsChanged?.Invoke(this, EventArgs.Empty));
        _connection.On<long[]>(ApiRoutes.Notifications.StockChangedEvent, ids => StockChanged?.Invoke(this, ids ?? []));
        // After a reconnect something may have been missed: check once.
        _connection.Reconnected += _ =>
        {
            Changed?.Invoke(this, EventArgs.Empty);
            StockChanged?.Invoke(this, []);
            return Task.CompletedTask;
        };

        try
        {
            await _connection.StartAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Net.WebSockets.WebSocketException or InvalidOperationException
                                       or TimeoutException)
        {
            // Server unreachable at the moment: keep trying in the background.
            _ = RetryStartAsync();
        }
    }

    private async Task RetryStartAsync()
    {
        while (_connection is { State: HubConnectionState.Disconnected } connection && session.IsSignedIn)
        {
            await Task.Delay(TimeSpan.FromSeconds(15));
            try { await connection.StartAsync(); }
            catch (Exception ex) when (ex is HttpRequestException or System.Net.WebSockets.WebSocketException or InvalidOperationException
                                           or TimeoutException) { /* try again */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        var connection = _connection;
        _connection = null;
        if (connection is not null)
            await connection.DisposeAsync();
    }

    /// <summary>Reconnect after 0, 2, 5, 10 seconds, then every 30 seconds for as long as the app runs.</summary>
    private sealed class ForeverRetry : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext retryContext) => retryContext.PreviousRetryCount switch
        {
            0 => TimeSpan.Zero,
            1 => TimeSpan.FromSeconds(2),
            2 => TimeSpan.FromSeconds(5),
            3 => TimeSpan.FromSeconds(10),
            _ => TimeSpan.FromSeconds(30),
        };
    }
}
