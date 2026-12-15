using System.Net;

namespace MedicalTrading.ApiClient.Http;

/// <summary>The API answered with an error (validation, permission, conflict...).</summary>
public class ApiException(HttpStatusCode statusCode, string title, string? detail, IReadOnlyDictionary<string, string[]>? errors)
    : Exception(BuildMessage(title, detail, errors))
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string Title { get; } = title;
    public string? Detail { get; } = detail;
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors ?? new Dictionary<string, string[]>();

    public bool IsConflict => StatusCode == HttpStatusCode.Conflict;
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;
    public bool IsForbidden => StatusCode == HttpStatusCode.Forbidden;

    private static string BuildMessage(string title, string? detail, IReadOnlyDictionary<string, string[]>? errors)
    {
        if (errors is { Count: > 0 })
            return string.Join(Environment.NewLine, errors.SelectMany(e => e.Value));
        return string.IsNullOrWhiteSpace(detail) ? title : detail;
    }
}

/// <summary>The server could not be reached at all (network down, Main Computer off, wrong address).</summary>
public sealed class ApiConnectionException(Uri server, Exception inner)
    : Exception($"Cannot reach the server at {server}. Check that the Main Computer is on and connected to the network.", inner)
{
    public Uri Server { get; } = server;
}
