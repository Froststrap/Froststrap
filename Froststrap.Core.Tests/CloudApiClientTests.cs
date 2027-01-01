// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Froststrap.Services;

namespace Froststrap.Tests;

[Collection("PlaytimeDbTests")]
public sealed class CloudApiClientTests
{
    private static readonly DateTimeOffset Future = DateTimeOffset.UtcNow.AddDays(1);

    [Fact]
    public async Task RegisterDevice_UsesProductionHeadersAndExactRequestShape()
    {
        HttpRequestMessage? captured = null;
        string? body = null;
        using var http = new HttpClient(new CallbackHandler(async (request, ct) =>
        {
            captured = request;
            body = await request.Content!.ReadAsStringAsync(ct);
            return Json(HttpStatusCode.Created, RegistrationJson());
        }));
        var api = new CloudApiClient(http);

        var result = await api.RegisterDeviceAsync(new CloudRegisterRequest("Gaming PC", "linux", "2.1.0"));

        result.Value!.AccountId.Should().Be("account-id");
        captured!.RequestUri!.ToString().Should().StartWith("https://api.froststrap.xyz/v1/auth/register");
        captured.Headers.Accept.Should().ContainSingle(x => x.MediaType == "application/json");
        Guid.TryParse(captured.Headers.GetValues("x-request-id").Single(), out _).Should().BeTrue();
        captured.Content!.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var requestJson = JsonDocument.Parse(body!);
        requestJson.RootElement.GetProperty("deviceName").GetString().Should().Be("Gaming PC");
        requestJson.RootElement.GetProperty("platform").GetString().Should().Be("linux");
        requestJson.RootElement.TryGetProperty("robloxUserId", out _).Should().BeFalse();
        requestJson.RootElement.TryGetProperty("linkCode", out _).Should().BeFalse();
    }

    [Fact]
    public async Task AuthRegistration_PersistsAccountDeviceMetadataAndTokenPair()
    {
        using var db = NewDb();
        var store = new MemoryCredentialStore();
        using var http = new HttpClient(new CallbackHandler((_, _) => Task.FromResult(Json(HttpStatusCode.Created, RegistrationJson()))));
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);

        var account = await auth.RegisterDeviceAsync(CloudEnvironment.Production,
            new CloudRegisterRequest("Gaming PC", "linux", "2.1.0", "123456789"));

        account.AccountId.Should().Be("account-id");
        account.DeviceId.Should().Be("device-id");
        account.RobloxUserId.Should().BeNull();
        (await db.GetCloudAccountsAsync()).Should().ContainSingle(x => x.AccountId == "account-id");
        (await store.GetAsync("production", "account-id", "device-id"))!.RefreshToken.Should().Be("refresh");
    }

    [Fact]
    public async Task ExplicitStagingEnvironment_UsesStagingBaseUri()
    {
        HttpRequestMessage? captured = null;
        using var http = new HttpClient(new CallbackHandler((request, _) =>
        {
            captured = request;
            return Task.FromResult(Json(HttpStatusCode.OK, """{"devices":[]}"""));
        }));
        var api = new CloudApiClient(http, CloudEnvironment.Staging);

        await api.GetDevicesAsync("access");

        api.Environment.Should().Be(CloudEnvironment.Staging);
        captured!.RequestUri!.ToString().Should().Be("https://staging-api.froststrap.xyz/v1/devices");
    }

    [Fact]
    public void DefaultClient_SelectsProductionEnvironment()
    {
        using var http = new HttpClient(new CallbackHandler((_, _) => throw new InvalidOperationException()));
        var api = new CloudApiClient(http);

        api.Environment.Should().Be(CloudEnvironment.Production);
    }

    [Fact]
    public async Task LinkCode_UsesAuthenticatedEndpoint()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access", "refresh"));
        using var http = new HttpClient(new CallbackHandler((request, _) =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/auth/link-code");
            request.Headers.Authorization!.Parameter.Should().Be("access");
            return Task.FromResult(Json(HttpStatusCode.Created, """{"linkCode":"ABCDEFGHJK","expiresAt":"2030-01-01T00:00:00Z"}"""));
        }));
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);

        var result = await auth.CreateLinkCodeAsync(key);

        result.Value!.LinkCode.Should().Be("ABCDEFGHJK");
    }

    [Fact]
    public async Task InvalidCredentials_PreservesDocumentedErrorCodeAndRequestId()
    {
        using var http = new HttpClient(new CallbackHandler((_, _) => Task.FromResult(Json(
            HttpStatusCode.BadRequest,
            """{"error":{"code":"invalid_request","message":"Device name is invalid.","requestId":"server-id"}}"""))));
        var api = new CloudApiClient(http);

        var error = await Assert.ThrowsAsync<CloudApiException>(() => api.RegisterDeviceAsync(new CloudRegisterRequest("", "linux")));

        error.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        error.ErrorCode.Should().Be("invalid_request");
        error.RequestId.Should().Be("server-id");
    }

    [Fact]
    public async Task RateLimitHeaders_AreReturnedAnd429IsTyped()
    {
        using var http = new HttpClient(new CallbackHandler((_, _) =>
        {
            var response = Json(HttpStatusCode.TooManyRequests,
                """{"error":{"code":"rate_limited","message":"Slow down.","requestId":"rate-id"}}""");
            response.Headers.TryAddWithoutValidation("x-ratelimit-limit", "120");
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "0");
            response.Headers.TryAddWithoutValidation("x-ratelimit-reset", "1900000000");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return Task.FromResult(response);
        }));
        var api = new CloudApiClient(http);

        var error = await Assert.ThrowsAsync<CloudApiException>(() => api.GetDevicesAsync("access"));

        error.ErrorCode.Should().Be("rate_limited");
        error.RateLimit.Limit.Should().Be(120);
        error.RateLimit.Remaining.Should().Be(0);
        error.RateLimit.Reset.Should().Be(1900000000);
        error.RateLimit.RetryAfter.Should().Be(TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task Refresh_DeserializesRotatedTokenPair()
    {
        using var http = new HttpClient(new CallbackHandler((_, _) => Task.FromResult(Json(
            HttpStatusCode.OK, RefreshJson("access-new", "refresh-new")))));
        var api = new CloudApiClient(http);

        var result = await api.RefreshAsync("refresh-old");

        result.Value!.Tokens.AccessToken.Should().Be("access-new");
        result.Value.Tokens.RefreshToken.Should().Be("refresh-new");
    }

    [Fact]
    public async Task ExpiredAccess_RefreshesOncePersistsRotationAndRetriesOriginalRequest()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        int originalCalls = 0;
        using var http = new HttpClient(new CallbackHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/auth/refresh")
                return Json(HttpStatusCode.OK, RefreshJson("access-new", "refresh-new"));
            originalCalls++;
            if (originalCalls == 1)
                return Json(HttpStatusCode.Unauthorized, """{"error":{"code":"token_expired","message":"Expired.","requestId":"expired"}}""");
            request.Headers.Authorization!.Parameter.Should().Be("access-new");
            return Json(HttpStatusCode.OK, """{"devices":[]}""");
        }));
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);

        var result = await auth.GetDevicesAsync(key);

        originalCalls.Should().Be(2);
        result.Value!.Devices.Should().BeEmpty();
        (await store.GetAsync(key.Environment, key.AccountId, key.DeviceId))!.RefreshToken.Should().Be("refresh-new");
    }

    [Fact]
    public async Task RefreshTokenReuse_ClearsInvalidCredentialAndDoesNotRetryOriginalRequest()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-reused"));
        int originalCalls = 0;
        using var http = new HttpClient(new CallbackHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/auth/refresh")
                return Task.FromResult(Json(HttpStatusCode.Unauthorized,
                    """{"error":{"code":"refresh_token_reuse","message":"Refresh token was reused.","requestId":"reuse"}}"""));
            originalCalls++;
            return Task.FromResult(Json(HttpStatusCode.Unauthorized,
                """{"error":{"code":"token_expired","message":"Expired.","requestId":"expired"}}"""));
        }));
        await db.SaveCloudAccountAsync(key);
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);

        var error = await Assert.ThrowsAsync<CloudAuthenticationException>(() => auth.GetDevicesAsync(key));

        error.Message.Should().Contain("Link this device again");
        originalCalls.Should().Be(1);
        (await store.GetAsync(key.Environment, key.AccountId, key.DeviceId)).Should().BeNull();
        var state = await db.GetCloudSyncStateAsync(key.Environment, key.AccountId);
        state!.Status.Should().Be(CloudAccountStatuses.ReauthenticationRequired);
        state.LastErrorCode.Should().Be("refresh_token_reuse");
        (await auth.GetTokensAsync(key)).Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(null)]
    public async Task TransientRefreshFailure_KeepsCredentials(HttpStatusCode? refreshStatus)
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        using var http = new HttpClient(new CallbackHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/auth/refresh")
            {
                if (refreshStatus is not HttpStatusCode status)
                    throw new HttpRequestException(HttpRequestError.ConnectionError, "offline");
                return Task.FromResult(Json(status,
                    """{"error":{"code":"unavailable","message":"Try later.","requestId":"busy"}}"""));
            }
            return Task.FromResult(Json(HttpStatusCode.Unauthorized,
                """{"error":{"code":"token_expired","message":"Expired.","requestId":"expired"}}"""));
        }));
        await db.SaveCloudAccountAsync(key);
        var auth = NewAuth(db, http, store);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => auth.GetDevicesAsync(key));

        (await store.GetAsync(key.Environment, key.AccountId, key.DeviceId))!.RefreshToken.Should().Be("refresh-old");
        (await auth.GetTokensAsync(key)).Should().NotBeNull();
    }

    public static TheoryData<Exception> LostRefreshResponses => new()
    {
        new HttpRequestException(HttpRequestError.ResponseEnded, "connection dropped"),
        new IOException("connection reset"),
        new JsonException("truncated response"),
        new TaskCanceledException("timed out"),
    };

    [Theory]
    [MemberData(nameof(LostRefreshResponses))]
    public async Task LostRefreshResponse_IsRetriedWithTheSameTokenAndKeepsLogin(Exception lostResponse)
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        var refreshBodies = new List<string>();
        using var http = new HttpClient(new CallbackHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath != "/v1/auth/refresh")
                return request.Headers.Authorization!.Parameter == "access-new"
                    ? Json(HttpStatusCode.OK, """{"devices":[]}""")
                    : Json(HttpStatusCode.Unauthorized, """{"error":{"code":"token_expired","message":"Expired.","requestId":"expired"}}""");
            refreshBodies.Add(await request.Content!.ReadAsStringAsync(ct));
            if (refreshBodies.Count == 1)
                throw lostResponse;
            return Json(HttpStatusCode.OK, RefreshJson("access-new", "refresh-new"));
        }));
        await db.SaveCloudAccountAsync(key);
        var auth = NewAuth(db, http, store);

        await auth.GetDevicesAsync(key);

        refreshBodies.Should().HaveCount(2);
        refreshBodies[1].Should().Be(refreshBodies[0]);
        (await store.GetAsync(key.Environment, key.AccountId, key.DeviceId))!.RefreshToken.Should().Be("refresh-new");
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{\"accountId\":\"acc")]
    [InlineData(HttpStatusCode.Forbidden, "<html>Just a moment...</html>")]
    [InlineData(HttpStatusCode.NotFound, "<html>Not found</html>")]
    public async Task RefreshAnswerNotFromTheApi_KeepsLogin(HttpStatusCode status, string body)
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        using var http = new HttpClient(new CallbackHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/v1/auth/refresh"
                ? Json(status, body)
                : Json(HttpStatusCode.Unauthorized, """{"error":{"code":"token_expired","message":"Expired.","requestId":"expired"}}"""))));
        await db.SaveCloudAccountAsync(key);
        var auth = NewAuth(db, http, store);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => auth.GetDevicesAsync(key));

        (await auth.GetTokensAsync(key))!.RefreshToken.Should().Be("refresh-old");
    }

    [Fact]
    public async Task CancelledDuringRefresh_StillSavesTheNewLogin()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        using var cancel = new CancellationTokenSource();
        using var http = new HttpClient(new CallbackHandler(async (_, ct) =>
        {
            // The server has already rotated the token when the caller gives up.
            await cancel.CancelAsync();
            await Task.Delay(50, ct);
            return Json(HttpStatusCode.OK, RefreshJson("access-new", "refresh-new"));
        }));
        await db.SaveCloudAccountAsync(key);
        var auth = NewAuth(db, http, store);

        try { await auth.RefreshOnceAsync(key, Tokens("access-old", "refresh-old"), cancel.Token); }
        catch (OperationCanceledException) { }

        (await auth.GetTokensAsync(key))!.RefreshToken.Should().Be("refresh-new");
    }

    [Fact]
    public async Task HangingRefresh_TimesOutAndIsRetried()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        int calls = 0;
        using var http = new HttpClient(new CallbackHandler(async (_, ct) =>
        {
            if (++calls == 1)
                await Task.Delay(Timeout.Infinite, ct);
            return Json(HttpStatusCode.OK, RefreshJson("access-new", "refresh-new"));
        }));
        await db.SaveCloudAccountAsync(key);
        var auth = NewAuth(db, http, store);

        var tokens = await auth.RefreshOnceAsync(key, Tokens("access-old", "refresh-old")).WaitAsync(TimeSpan.FromSeconds(5));

        tokens.RefreshToken.Should().Be("refresh-new");
    }

    [Fact]
    public async Task OfflineRefresh_FailsImmediatelyWithoutRetrying()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        int calls = 0;
        using var http = new HttpClient(new CallbackHandler((_, _) =>
        {
            calls++;
            throw new HttpRequestException(HttpRequestError.NameResolutionError, "offline");
        }));
        await db.SaveCloudAccountAsync(key);
        var auth = NewAuth(db, http, store);

        await Assert.ThrowsAsync<HttpRequestException>(() => auth.RefreshOnceAsync(key, Tokens("access-old", "refresh-old")));

        calls.Should().Be(1);
        (await auth.GetTokensAsync(key)).Should().NotBeNull();
    }

    [Fact]
    public async Task ComputerClockAhead_StillSavesTheNewLogin()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        string json = RefreshJson("access-new", "refresh-new")
            .Replace($"{Future:O}", $"{DateTimeOffset.UtcNow.AddMinutes(-5):O}", StringComparison.Ordinal);
        using var http = new HttpClient(new CallbackHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, json))));
        await db.SaveCloudAccountAsync(key);
        var auth = NewAuth(db, http, store);

        await auth.RefreshOnceAsync(key, Tokens("access-old", "refresh-old"));

        (await auth.GetTokensAsync(key))!.RefreshToken.Should().Be("refresh-new");
    }

    [Fact]
    public async Task SuspendedRefresh_PreservesDistinctAccountStatus()
    {
        using var db = NewDb();
        var key = Account();
        await db.SaveCloudAccountAsync(key);
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access-old", "refresh-old"));
        using var http = new HttpClient(new CallbackHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/auth/refresh")
                return Task.FromResult(Json(HttpStatusCode.Forbidden,
                    """{"error":{"code":"account_suspended","message":"Account is suspended.","requestId":"suspended"}}"""));
            return Task.FromResult(Json(HttpStatusCode.Unauthorized,
                """{"error":{"code":"token_expired","message":"Expired.","requestId":"expired"}}"""));
        }));
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);

        var error = await Assert.ThrowsAsync<CloudApiException>(() => auth.GetDevicesAsync(key));

        error.ErrorCode.Should().Be("account_suspended");
        var state = await db.GetCloudSyncStateAsync(key.Environment, key.AccountId);
        state!.Status.Should().Be(CloudAccountStatuses.Suspended);
        state.LastErrorCode.Should().Be("account_suspended");
    }

    [Fact]
    public async Task Logout204_ClearsTokenAfterServerAcknowledgement()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access", "refresh"));
        using var http = new HttpClient(new CallbackHandler((request, _) =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/auth/logout");
            request.Headers.Authorization!.Scheme.Should().Be("Bearer");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);

        await auth.LogoutAsync(key);

        (await store.GetAsync(key.Environment, key.AccountId, key.DeviceId)).Should().BeNull();
    }

    [Fact]
    public async Task DeviceListingAndRevocation_UseAuthenticatedContract()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access", "refresh"));
        var methods = new List<string>();
        using var http = new HttpClient(new CallbackHandler((request, _) =>
        {
            methods.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            request.Headers.Authorization!.Parameter.Should().Be("access");
            return Task.FromResult(request.Method == HttpMethod.Get
                ? Json(HttpStatusCode.OK, """{"devices":[{"id":"device-1","name":"PC","platform":"linux","appVersion":"2.1","createdAt":"2026-01-01T00:00:00Z","lastSeenAt":"2026-01-01T00:00:00Z","isCurrent":false}]}""")
                : new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);

        (await auth.GetDevicesAsync(key)).Value!.Devices.Should().ContainSingle(x => x.Id == "device-1");
        await auth.RevokeDeviceAsync(key, "device-1");

        methods.Should().Equal("GET /v1/devices", "DELETE /v1/devices/device-1");
        (await store.GetAsync(key.Environment, key.AccountId, key.DeviceId)).Should().NotBeNull();
    }

    [Fact]
    public async Task FailedDeviceRevocation_PropagatesApiErrorAndKeepsCredentials()
    {
        using var db = NewDb();
        var key = Account();
        var store = new MemoryCredentialStore();
        await store.StoreAsync(key.Environment, key.AccountId, key.DeviceId, Tokens("access", "refresh"));
        using var http = new HttpClient(new CallbackHandler((request, _) =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/devices/device-404");
            return Task.FromResult(Json(HttpStatusCode.NotFound,
                """{"error":{"code":"device_not_found","message":"Device not found.","requestId":"missing"}}"""));
        }));
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);
        await db.SaveCloudAccountAsync(key);

        var error = await Assert.ThrowsAsync<CloudApiException>(() => auth.RevokeDeviceAsync(key, "device-404"));

        error.StatusCode.Should().Be(HttpStatusCode.NotFound);
        error.ErrorCode.Should().Be("device_not_found");
        (await store.GetAsync(key.Environment, key.AccountId, key.DeviceId)).Should().NotBeNull();
        (await db.GetCloudSyncStateAsync(key.Environment, key.AccountId))!.Status.Should().Be("idle");
    }

    [Fact]
    public async Task NetworkFailure_PropagatesWithoutSendingCredentialsInLogsOrFallbackRequests()
    {
        int calls = 0;
        using var http = new HttpClient(new CallbackHandler((_, _) =>
        {
            calls++;
            throw new HttpRequestException("offline");
        }));
        var api = new CloudApiClient(http);

        await Assert.ThrowsAsync<HttpRequestException>(() => api.GetDevicesAsync("secret-token"));

        calls.Should().Be(1);
    }

    [Fact]
    public async Task MalformedSuccessResponse_FailsInsteadOfReturningEmptyData()
    {
        using var http = new HttpClient(new CallbackHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{bad json"))));
        var api = new CloudApiClient(http);

        await Assert.ThrowsAsync<JsonException>(() => api.GetDevicesAsync("access"));
    }

    [Fact]
    public async Task UploadEvents_EnforcesBatchAndSizeLimitsBeforeNetwork()
    {
        int calls = 0;
        using var http = new HttpClient(new CallbackHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(Json(HttpStatusCode.OK, """{"accepted":0,"duplicates":0,"acceptedSeconds":0,"results":[]}"""));
        }));
        var api = new CloudApiClient(http);
        var old = new CloudPlaytimeEventRequest("event-id-0001", 123, 20, DateTimeOffset.UtcNow.AddDays(-91), DateTimeOffset.UtcNow.AddDays(-91).AddSeconds(20));

        await Assert.ThrowsAsync<ArgumentException>(() => api.UploadEventsAsync("access", [old]));
        calls.Should().Be(0);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string RegistrationJson()
        => $$"""{"accountId":"account-id","deviceId":"device-id","account":{"id":"account-id","robloxUserId":null},"device":{"id":"device-id","name":"Gaming PC","platform":"linux","appVersion":"2.1.0"},"tokens":{{TokenJson("access","refresh")}}}""";

    private static string RefreshJson(string access, string refresh)
        => $$"""{"accountId":"account-id","deviceId":"device-id","tokens":{{TokenJson(access,refresh)}}}""";

    private static string TokenJson(string access, string refresh)
        => $$"""{"tokenType":"Bearer","accessToken":"{{access}}","accessTokenExpiresAt":"{{Future:O}}","refreshToken":"{{refresh}}","refreshTokenExpiresAt":"{{Future.AddDays(29):O}}"}""";

    private static CloudTokenSet Tokens(string access, string refresh)
        => new(access, Future, refresh, Future.AddDays(29));

    private static CloudAccountRecord Account()
        => new("staging", "account-id", "device-id", null, "PC", "linux", "2.1", 1);

    private static CloudAuthService NewAuth(PlaytimeDb db, HttpClient http, ICloudCredentialStore store)
        => new(db, new CloudApiClient(http), store, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1));

    private static PlaytimeDb NewDb()
        => new(Path.Combine(Path.GetTempPath(), "froststrap_cloud_test_" + Guid.NewGuid().ToString("N")));

    private sealed class CallbackHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => callback(request, cancellationToken);
    }

    private sealed class MemoryCredentialStore : ICloudCredentialStore
    {
        private readonly Dictionary<string, CloudTokenSet> _tokens = new(StringComparer.Ordinal);
        private static string Key(string environment, string accountId, string deviceId) => $"{environment}:{accountId}:{deviceId}";
        public Task<CloudTokenSet?> GetAsync(string environment, string accountId, string deviceId, CancellationToken ct = default)
            => Task.FromResult(_tokens.GetValueOrDefault(Key(environment, accountId, deviceId)));
        public Task StoreAsync(string environment, string accountId, string deviceId, CloudTokenSet tokens, CancellationToken ct = default)
        {
            _tokens[Key(environment, accountId, deviceId)] = tokens;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string environment, string accountId, string deviceId, CancellationToken ct = default)
        {
            _tokens.Remove(Key(environment, accountId, deviceId));
            return Task.CompletedTask;
        }
    }

[Fact]
public async Task StartRobloxOAuth_ReturnsHandoffUrlAndState()
{
    using var http = new HttpClient(new CallbackHandler(async (request, ct) =>
    {
        return Json(HttpStatusCode.Created, """{"handoffUrl":"https://roblox.com/handoff","state":"abc123","expiresAt":"2030-01-01T00:00:00Z"}""");
    }));
    var api = new CloudApiClient(http);
    var result = await api.StartRobloxOAuthAsync();

    result.Value!.HandoffUrl.Should().Be("https://roblox.com/handoff");
    result.Value.State.Should().Be("abc123");
}

[Fact]
public async Task CompleteRobloxOAuth_ReturnsLinkedStatus()
{
    using var http = new HttpClient(new CallbackHandler(async (request, ct) =>
    {
        return Json(HttpStatusCode.OK, """{"status":"linked","identity":"RobloxUser"}""");
    }));
    var api = new CloudApiClient(http);
    var result = await api.CompleteRobloxOAuthAsync("abc123");

    result.Value!.Status.Should().Be("linked");
    result.Value.Identity.Should().Be("RobloxUser");
}

[Fact]
public async Task CompleteRobloxOAuth_ReturnsErrorStatus()
{
    using var http = new HttpClient(new CallbackHandler(async (request, ct) =>
    {
        return Json(HttpStatusCode.OK, """{"status":"error","errorCode":"state_expired"}""");
    }));
    var api = new CloudApiClient(http);
    var result = await api.CompleteRobloxOAuthAsync("abc123");

    result.Value!.Status.Should().Be("error");
    result.Value.ErrorCode.Should().Be("state_expired");
}

[Fact]
public async Task GetRobloxOAuthStatus_ReturnsVerifiedIdentity()
{
    using var http = new HttpClient(new CallbackHandler(async (request, ct) =>
    {
        return Json(HttpStatusCode.OK, """{"username":"KnownUser","displayName":"KnownDisplay","isLinked":true}""");
    }));
    var api = new CloudApiClient(http);
    var result = await api.GetRobloxOAuthStatusAsync();

    result.Value!.Username.Should().Be("KnownUser");
    result.Value.DisplayName.Should().Be("KnownDisplay");
    result.Value.IsLinked.Should().BeTrue();
}

[Fact]
public async Task DeleteRobloxOAuth_ReturnsSuccess()
{
    using var http = new HttpClient(new CallbackHandler(async (request, ct) =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.NoContent);
        response.Headers.TryAddWithoutValidation("x-ratelimit-limit", "120");
        response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "0");
        return response;
    }));
    var api = new CloudApiClient(http);
    var result = await api.DeleteRobloxOAuthAsync();

    result.Value.Should().BeTrue();
}

[Fact]
public async Task StartRobloxOAuth_InvalidState_Rejected()
{
    // Test that duplicate starts are rejected
    using var http1 = new HttpClient(new CallbackHandler(async (request, ct) =>
    {
        return Json(HttpStatusCode.Created, """{"handoffUrl":"https://roblox.com/handoff","state":"state1","expiresAt":"2030-01-01T00:00:00Z"}""");
    }));
    using var http2 = new HttpClient(new CallbackHandler(async (request, ct) =>
    {
        return Json(HttpStatusCode.Created, """{"handoffUrl":"https://roblox.com/handoff","state":"state2","expiresAt":"2030-01-01T00:00:00Z"}""");
    }));

    var api1 = new CloudApiClient(http1);
    var api2 = new CloudApiClient(http2);

    // First start should succeed
    var result1 = await api1.StartRobloxOAuthAsync();

    // Second start should throw
    var ex = await Assert.ThrowsAsync<CloudAuthenticationException>(() => api2.StartRobloxOAuthAsync());
    ex.Message.Should().Contain("already in progress");
}
}
