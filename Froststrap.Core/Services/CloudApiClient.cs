// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Froststrap.Services;

[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal API error carries required status, request ID, and rate-limit fields.")]
internal sealed class CloudApiException(
    HttpStatusCode statusCode,
    string errorCode,
    string message,
    string? requestId,
    CloudRateLimitInfo rateLimit)
    : HttpRequestException(message, null, statusCode)
{
    public const string UnknownErrorCode = "http_error";

    public string ErrorCode { get; } = errorCode;
    public string? RequestId { get; } = requestId;
    public CloudRateLimitInfo RateLimit { get; } = rateLimit;

    /// <summary>
    /// False when the response had no Cloud API error body, such as a Cloudflare
    /// block page. Those say nothing about the account or its login.
    /// </summary>
    public bool IsFromApi => !string.Equals(ErrorCode, UnknownErrorCode, StringComparison.Ordinal);

    public bool IsAuthenticationFailure
        => IsFromApi && StatusCode is (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
}

/// <summary>
/// Thrown when a Cloud API response cannot be interpreted at all (for example
/// malformed JSON, an unknown event status, or a summary that contradicts the
/// event results). These failures are protocol violations, not transient
/// errors, so they must never be retried indefinitely.
/// </summary>
internal sealed class CloudProtocolException : Exception
{
    public CloudProtocolException()
    {
    }

    public CloudProtocolException(string message) : base(message)
    {
    }

    public CloudProtocolException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

internal sealed class CloudApiClient
{
    private const int MaxEventRequestBytes = 64 * 1024;
    private const long MaxSafeInteger = 9_007_199_254_740_991;
    private static readonly TimeSpan EventAgeLimit = TimeSpan.FromDays(90);
    private static readonly TimeSpan AllowedFutureSkew = TimeSpan.FromMinutes(5);
    private readonly HttpClient _httpClient;
    private readonly Uri _baseUri;

    public CloudApiClient(HttpClient httpClient, CloudEnvironment environment = CloudEnvironment.Production, Uri? baseUri = null)
    {
        _httpClient = httpClient;
        Environment = environment;
        _baseUri = baseUri ?? new Uri(environment == CloudEnvironment.Staging
            ? "https://staging-api.froststrap.xyz/"
            : "https://api.froststrap.xyz/");
        if (_baseUri.Scheme != Uri.UriSchemeHttps && !IsLoopback(_baseUri))
            throw new ArgumentException("Cloud API base URI must use HTTPS.", nameof(baseUri));
    }

    public CloudEnvironment Environment { get; }

    public Task<CloudApiResult<CloudRegisterResponse>> RegisterDeviceAsync(CloudRegisterRequest request, CancellationToken ct = default)
        => SendAsync<CloudRegisterResponse>(HttpMethod.Post, "/v1/auth/register", request, null, ct, HttpStatusCode.Created, 8 * 1024);

    public Task<CloudApiResult<CloudRefreshResponse>> RefreshAsync(string refreshToken, CancellationToken ct = default)
        => SendAsync<CloudRefreshResponse>(HttpMethod.Post, "/v1/auth/refresh", new CloudRefreshRequest(refreshToken), null, ct, HttpStatusCode.OK, 4 * 1024);

    public Task<CloudApiResult<CloudLinkCodeResponse>> CreateLinkCodeAsync(string accessToken, CancellationToken ct = default)
        => SendAsync<CloudLinkCodeResponse>(HttpMethod.Post, "/v1/auth/link-code", new CloudLinkCodeRequest(), accessToken, ct, HttpStatusCode.Created);

    public Task<CloudApiResult<CloudStartRobloxOAuthResponse>> StartRobloxOAuthAsync(CancellationToken ct = default)
        => SendAsync<CloudStartRobloxOAuthResponse>(HttpMethod.Post, "/v1/auth/roblox/start", null, null, ct);

    public Task<CloudApiResult<CloudCompleteRobloxOAuthResponse>> CompleteRobloxOAuthAsync(string state, CancellationToken ct = default)
        => SendAsync<CloudCompleteRobloxOAuthResponse>(HttpMethod.Get, $"/v1/auth/roblox/completion?state={Uri.EscapeDataString(state)}", null, null, ct);

    public Task<CloudApiResult<CloudRobloxOAuthStatusResponse>> GetRobloxOAuthStatusAsync(CancellationToken ct = default)
        => SendAsync<CloudRobloxOAuthStatusResponse>(HttpMethod.Get, "/v1/auth/roblox/status", null, null, ct);

    public async Task<CloudApiResult<bool>> DeleteRobloxOAuthAsync(CancellationToken ct = default)
    {
        var result = await SendAsync<JsonElement>(HttpMethod.Delete, "/v1/auth/roblox", null, null, ct, HttpStatusCode.NoContent);
        return new CloudApiResult<bool>(true, result.RequestId, result.RateLimit);
    }

    public async Task<CloudApiResult<bool>> LogoutAsync(string accessToken, CancellationToken ct = default)
    {
        var result = await SendAsync<JsonElement>(HttpMethod.Post, "/v1/auth/logout", null, accessToken, ct, HttpStatusCode.NoContent);
        return new CloudApiResult<bool>(true, result.RequestId, result.RateLimit);
    }

    public Task<CloudApiResult<CloudDevicesResponse>> GetDevicesAsync(string accessToken, CancellationToken ct = default)
        => SendAsync<CloudDevicesResponse>(HttpMethod.Get, "/v1/devices", null, accessToken, ct);

    public async Task<CloudApiResult<bool>> RevokeDeviceAsync(string accessToken, string deviceId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) throw new ArgumentException("Device ID is required.", nameof(deviceId));
        var result = await SendAsync<JsonElement>(HttpMethod.Delete, $"/v1/devices/{Uri.EscapeDataString(deviceId)}", null, accessToken, ct, HttpStatusCode.NoContent);
        return new CloudApiResult<bool>(true, result.RequestId, result.RateLimit);
    }

    public Task<CloudApiResult<CloudPlaytimeEventsResponse>> UploadEventsAsync(
        string accessToken,
        IReadOnlyList<CloudPlaytimeEventRequest> events,
        CancellationToken ct = default)
    {
        ValidateEvents(events);
        return SendAsync<CloudPlaytimeEventsResponse>(HttpMethod.Post, "/v1/playtime/events", new CloudPlaytimeEventsRequest(events), accessToken, ct, HttpStatusCode.OK, MaxEventRequestBytes);
    }

    public Task<CloudApiResult<CloudPlaytimeTotalsResponse>> GetPlaytimeAsync(
        string accessToken,
        int limit = 50,
        long? cursor = null,
        CancellationToken ct = default)
    {
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        if (cursor is < 0) throw new ArgumentOutOfRangeException(nameof(cursor));
        string query = $"?limit={limit.ToString(CultureInfo.InvariantCulture)}";
        if (cursor.HasValue) query += $"&cursor={cursor.Value.ToString(CultureInfo.InvariantCulture)}";
        return SendAsync<CloudPlaytimeTotalsResponse>(HttpMethod.Get, "/v1/playtime" + query, null, accessToken, ct);
    }

    private async Task<CloudApiResult<TResponse>> SendAsync<TResponse>(
        HttpMethod method,
        string path,
        object? body,
        string? accessToken,
        CancellationToken ct,
        HttpStatusCode expectedStatus = HttpStatusCode.OK,
        int? maxBodyBytes = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(_baseUri, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        string requestId = Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);
        request.Headers.TryAddWithoutValidation("x-request-id", requestId);
        if (!string.IsNullOrWhiteSpace(accessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        if (body != null)
        {
            var typeInfo = CloudApiJsonContext.Default.GetTypeInfo(body.GetType())
                ?? throw new InvalidOperationException($"No source-generated JSON metadata for {body.GetType().Name}.");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(body, typeInfo);
            if (maxBodyBytes.HasValue && bytes.Length > maxBodyBytes.Value)
                throw new ArgumentException($"Request body exceeds {maxBodyBytes.Value} bytes.", nameof(body));
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        CloudRateLimitInfo rateLimit = ReadRateLimit(response);
        string? responseRequestId = response.Headers.TryGetValues("x-request-id", out var ids) ? ids.FirstOrDefault() : requestId;
        if (response.StatusCode != expectedStatus)
            throw await CreateApiExceptionAsync(response, responseRequestId, rateLimit, ct);

        if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
            return new CloudApiResult<TResponse>(default, responseRequestId, rateLimit);

        var responseTypeInfo = CloudApiJsonContext.Default.GetTypeInfo(typeof(TResponse)) as JsonTypeInfo<TResponse>
            ?? throw new InvalidOperationException($"No source-generated JSON metadata for {typeof(TResponse).Name}.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var value = await JsonSerializer.DeserializeAsync(stream, responseTypeInfo, ct);
        if (value is null)
            throw new JsonException($"Cloud API returned an empty {typeof(TResponse).Name} response.");
        return new CloudApiResult<TResponse>(value, responseRequestId, rateLimit);
    }

    private static async Task<CloudApiException> CreateApiExceptionAsync(
        HttpResponseMessage response,
        string? fallbackRequestId,
        CloudRateLimitInfo rateLimit,
        CancellationToken ct)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var error = await JsonSerializer.DeserializeAsync(stream, CloudApiJsonContext.Default.CloudErrorEnvelope, ct);
            if (error?.Error is { } body)
                return new CloudApiException(response.StatusCode, body.Code, body.Message, body.RequestId ?? fallbackRequestId, rateLimit);
        }
        catch (JsonException) { }
        catch (NotSupportedException) { }

        return new CloudApiException(response.StatusCode, CloudApiException.UnknownErrorCode, "Cloud API request failed.", fallbackRequestId, rateLimit);
    }

    private static CloudRateLimitInfo ReadRateLimit(HttpResponseMessage response)
    {
        static long? ReadLong(HttpResponseMessage response, string name)
            => response.Headers.TryGetValues(name, out var values)
                && long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
                    ? value : null;

        TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta;
        if (retryAfter is null && response.Headers.RetryAfter?.Date is DateTimeOffset date)
            retryAfter = date - DateTimeOffset.UtcNow;
        if (retryAfter is null && response.Headers.TryGetValues("retry-after", out var retryValues)
            && int.TryParse(retryValues.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds))
            retryAfter = TimeSpan.FromSeconds(Math.Max(0, seconds));

        return new CloudRateLimitInfo(
            ReadLong(response, "x-ratelimit-limit"),
            ReadLong(response, "x-ratelimit-remaining"),
            ReadLong(response, "x-ratelimit-reset"),
            retryAfter);
    }

    private static void ValidateEvents(IReadOnlyList<CloudPlaytimeEventRequest> events)
    {
        if (events.Count is < 1 or > 50)
            throw new ArgumentOutOfRangeException(nameof(events), "Upload requires 1–50 events.");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var item in events)
        {
            if (item.EventId.Length is < 8 or > 128 || item.EventId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or ':' or '-')))
                throw new ArgumentException("Event ID has invalid format.", nameof(events));
            if (item.UniverseId is <= 0 or > MaxSafeInteger)
                throw new ArgumentException("Universe ID must be a positive safe integer.", nameof(events));
            if (item.Seconds is < 1 or > 86400)
                throw new ArgumentException("Event seconds must be between 1 and 86400.", nameof(events));
            if (item.EndedAt <= item.StartedAt)
                throw new ArgumentException("Event end must be after its start.", nameof(events));
            if (item.StartedAt < now - EventAgeLimit || item.EndedAt < now - EventAgeLimit
                || item.StartedAt > now + AllowedFutureSkew || item.EndedAt > now + AllowedFutureSkew)
                throw new ArgumentException("Event timestamps are outside the accepted 90-day window.", nameof(events));
            if (item.Seconds > (item.EndedAt - item.StartedAt).TotalSeconds + 5)
                throw new ArgumentException("Event seconds exceed its timestamp range.", nameof(events));
        }
    }

    private static bool IsLoopback(Uri uri)
        => uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
}
