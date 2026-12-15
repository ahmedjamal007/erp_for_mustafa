using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MedicalTrading.ApiClient.Http;

/// <summary>
/// Low-level JSON transport shared by all endpoint classes. Translates HTTP failures into
/// <see cref="ApiException"/> / <see cref="ApiConnectionException"/>.
/// </summary>
public sealed class ApiConnection(HttpClient http, ApiEndpoint endpoint)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public Uri BaseUri => endpoint.BaseUri;

    public Task<T> GetAsync<T>(string route, CancellationToken ct = default) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Get, endpoint.Resolve(route)), ct);

    public Task<TResponse> PostAsync<TRequest, TResponse>(string route, TRequest body, CancellationToken ct = default) =>
        SendAsync<TResponse>(new HttpRequestMessage(HttpMethod.Post, endpoint.Resolve(route))
        {
            Content = JsonContent.Create(body, options: JsonOptions),
        }, ct);

    /// <summary>A POST whose answer has no body (204 No Content).</summary>
    public async Task PostAsync<TRequest>(string route, TRequest body, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(new HttpRequestMessage(HttpMethod.Post, endpoint.Resolve(route))
        {
            Content = JsonContent.Create(body, options: JsonOptions),
        }, ct);
    }

    public Task<TResponse> PutAsync<TRequest, TResponse>(string route, TRequest body, CancellationToken ct = default) =>
        SendAsync<TResponse>(new HttpRequestMessage(HttpMethod.Put, endpoint.Resolve(route))
        {
            Content = JsonContent.Create(body, options: JsonOptions),
        }, ct);

    public async Task DeleteAsync(string route, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(new HttpRequestMessage(HttpMethod.Delete, endpoint.Resolve(route)), ct);
    }

    public Task<TResponse> DeleteAsync<TResponse>(string route, CancellationToken ct = default) =>
        SendAsync<TResponse>(new HttpRequestMessage(HttpMethod.Delete, endpoint.Resolve(route)), ct);

    /// <summary>Downloads a file (e.g. an Excel report generated on the server).</summary>
    public async Task<byte[]> GetBytesAsync(string route, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(new HttpRequestMessage(HttpMethod.Get, endpoint.Resolve(route)), ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await SendRawAsync(request, ct);
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct))!;
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            using (request)
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiConnectionException(endpoint.BaseUri, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ApiConnectionException(endpoint.BaseUri, ex); // timeout
        }

        if (response.IsSuccessStatusCode)
            return response;

        using (response)
            throw await ToApiExceptionAsync(response, ct);
    }

    private static async Task<ApiException> ToApiExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string title = response.ReasonPhrase ?? response.StatusCode.ToString();
        string? detail = null;
        Dictionary<string, string[]>? errors = null;
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(JsonOptions, ct);
            if (problem is not null)
            {
                title = problem.Title ?? title;
                detail = problem.Detail;
                errors = problem.Errors;
            }
        }
        catch (JsonException) { /* not a problem-details body */ }
        catch (NotSupportedException) { /* empty or non-JSON body */ }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            detail ??= "Too many attempts. Please wait a minute and try again.";
        if (response.StatusCode == HttpStatusCode.Forbidden)
            detail ??= "You do not have permission to perform this operation.";

        return new ApiException(response.StatusCode, title, detail, errors);
    }

    private sealed record ProblemPayload(string? Title, string? Detail, int? Status, Dictionary<string, string[]>? Errors);
}
