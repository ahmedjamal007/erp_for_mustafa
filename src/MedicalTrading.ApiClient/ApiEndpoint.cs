namespace MedicalTrading.ApiClient;

/// <summary>The server address in use. Mutable so the user can change it without restarting.</summary>
public sealed class ApiEndpoint
{
    private Uri _baseUri;

    public ApiEndpoint(string baseUrl) => _baseUri = Parse(baseUrl);

    public Uri BaseUri => _baseUri;

    public void Change(string baseUrl) => _baseUri = Parse(baseUrl);

    public Uri Resolve(string route) => new(_baseUri, route.TrimStart('/'));

    public static bool TryParse(string? baseUrl, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(baseUrl)) return false;
        var text = baseUrl.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!text.EndsWith('/')) text += "/";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;
        uri = parsed;
        return true;
    }

    private static Uri Parse(string baseUrl) =>
        TryParse(baseUrl, out var uri) ? uri! : throw new ArgumentException($"'{baseUrl}' is not a valid server address.", nameof(baseUrl));
}
