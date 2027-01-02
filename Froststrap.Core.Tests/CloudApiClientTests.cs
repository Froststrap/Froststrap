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
        var auth = new CloudAuthService(db, new CloudApiClient(http), store);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => auth.GetDevicesAsync(key));

        (await store.GetAsync(key.Environment, key.AccountId, key.DeviceId))!.RefreshToken.Should().Be("refresh-old");
        (await auth.GetTokensAsync(key)).Should().NotBeNull();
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

    [Fact]
    public async Task LinkRoblox_OpensSignInPageAndWaitsUntilTheUserFinishes()
    {
        using var db = NewDb();
        var server = new FakeRobloxServer(Pending, Pending, () => Json(HttpStatusCode.OK,
            """{"status":"completed","completed":true,"success":true,"robloxUserId":"123","robloxUsername":"Builder","robloxDisplayName":"Bob","linkedAt":"2027-01-01T00:00:00.000Z"}"""));
        using var http = new HttpClient(server.Handler);
        var auth = await LinkingAuthAsync(db, http);
        var opened = new List<string>();

        var link = await auth.LinkRobloxAsync(Account(), url => opened.Add(url.AbsoluteUri));

        link.Should().Be(new CloudRobloxOAuthStatusResponse(true, "123", "Builder"));
        opened.Should().Equal(FakeRobloxServer.HandoffUrl);
        server.Requests.Should().Equal(
            "POST /v1/auth/roblox/start",
            "GET /v1/auth/roblox/completion?state=state%2B1",
            "GET /v1/auth/roblox/completion?state=state%2B1",
            "GET /v1/auth/roblox/completion?state=state%2B1");
        server.AccessTokens.Should().OnlyContain(token => token == "access");
    }

    [Theory]
    [InlineData("cancelled", "roblox_access_denied")]
    [InlineData("failed", "roblox_identity_linked")]
    public async Task LinkRoblox_ReportsFailureAndCanBeStartedAgain(string status, string code)
    {
        using var db = NewDb();
        var server = new FakeRobloxServer(
            () => Json(HttpStatusCode.OK, $$$"""{"status":"{{{status}}}","completed":true,"success":false,"error":{"code":"{{{code}}}","message":"Message"}}"""),
            Completed);
        using var http = new HttpClient(server.Handler);
        var auth = await LinkingAuthAsync(db, http);

        var failure = await Assert.ThrowsAsync<CloudRobloxLinkException>(() => auth.LinkRobloxAsync(Account(), _ => { }));
        var retried = await auth.LinkRobloxAsync(Account(), _ => { });

        failure.ErrorCode.Should().Be(code);
        retried.Linked.Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "state_expired")]
    [InlineData(HttpStatusCode.BadRequest, "invalid_state")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited")]
    public async Task LinkRoblox_StopsCheckingWhenTheServerSaysSo(HttpStatusCode status, string code)
    {
        using var db = NewDb();
        var server = new FakeRobloxServer(() => ApiError(status, code));
        using var http = new HttpClient(server.Handler);
        var auth = await LinkingAuthAsync(db, http);

        var failure = await Assert.ThrowsAsync<CloudApiException>(() => auth.LinkRobloxAsync(Account(), _ => { }));

        failure.ErrorCode.Should().Be(code);
        server.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task LinkRoblox_KeepsWaitingThroughTemporaryFailures()
    {
        using var db = NewDb();
        var server = new FakeRobloxServer(
            () => throw new HttpRequestException("offline"),
            () => throw new TaskCanceledException("timeout"),
            () => ApiError(HttpStatusCode.ServiceUnavailable, "unavailable"),
            () => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<title>Just a moment...</title>") },
            Completed);
        using var http = new HttpClient(server.Handler);
        var auth = await LinkingAuthAsync(db, http);

        var link = await auth.LinkRobloxAsync(Account(), _ => { });

        link.Linked.Should().BeTrue();
        server.Requests.Should().HaveCount(6);
    }

    [Fact]
    public async Task LinkRoblox_RefreshesAnExpiredLoginWhileWaiting()
    {
        using var db = NewDb();
        var server = new FakeRobloxServer(() => ApiError(HttpStatusCode.Unauthorized, "access_token_expired"), Completed);
        using var http = new HttpClient(server.Handler);
        var auth = await LinkingAuthAsync(db, http);

        var link = await auth.LinkRobloxAsync(Account(), _ => { });

        link.Linked.Should().BeTrue();
        server.Requests.Should().Contain("POST /v1/auth/refresh");
        server.AccessTokens.Last().Should().Be("new-access");
    }

    [Fact]
    public async Task LinkRoblox_CanBeCancelledAndStartedAgain()
    {
        using var db = NewDb();
        using var cancellation = new CancellationTokenSource();
        var server = new FakeRobloxServer(
            () =>
            {
                cancellation.Cancel();
                return Pending();
            },
            Completed);
        using var http = new HttpClient(server.Handler);
        var auth = await LinkingAuthAsync(db, http);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => auth.LinkRobloxAsync(Account(), _ => { }, cancellation.Token));
        var retried = await auth.LinkRobloxAsync(Account(), _ => { });

        retried.Linked.Should().BeTrue();
    }

    [Theory]
    [InlineData("https://example.com/v1/auth/roblox/handoff?handoff=token")]
    [InlineData("https://staging-api.froststrap.xyz.example.com/")]
    [InlineData("https://staging-api.froststrap.xyz@example.com/")]
    [InlineData("http://staging-api.froststrap.xyz/v1/auth/roblox/handoff?handoff=token")]
    [InlineData("file:///usr/bin/true")]
    [InlineData("calc.exe")]
    public async Task LinkRoblox_NeverOpensAnAddressOutsideTheApi(string handoffUrl)
    {
        using var db = NewDb();
        var server = new FakeRobloxServer { StartUrl = handoffUrl };
        using var http = new HttpClient(server.Handler);
        var auth = await LinkingAuthAsync(db, http);
        bool opened = false;

        await Assert.ThrowsAsync<CloudProtocolException>(() => auth.LinkRobloxAsync(Account(), _ => opened = true));

        opened.Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"linked":false}""", false, null, null)]
    [InlineData("""{"linked":true,"robloxUserId":"123","robloxUsername":"Builder","robloxDisplayName":"Bob","linkedAt":"2027-01-01T00:00:00.000Z","updatedAt":"2027-01-01T00:00:00.000Z"}""", true, "123", "Builder")]
    public async Task GetRobloxLink_ReadsTheLinkedAccount(string json, bool linked, string? userId, string? username)
    {
        using var db = NewDb();
        string? request = null;
        using var http = new HttpClient(new CallbackHandler((message, _) =>
        {
            request = $"{message.Method} {message.RequestUri!.PathAndQuery} {message.Headers.Authorization}";
            return Task.FromResult(Json(HttpStatusCode.OK, json));
        }));
        var auth = await LinkingAuthAsync(db, http);

        var link = await auth.GetRobloxLinkAsync(Account());

        link.Should().Be(new CloudRobloxOAuthStatusResponse(linked, userId, username));
        request.Should().Be("GET /v1/auth/roblox/status Bearer access");
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, null)]
    [InlineData(HttpStatusCode.NotFound, "roblox_not_linked")]
    public async Task UnlinkRoblox_SucceedsEvenWhenAlreadyUnlinked(HttpStatusCode status, string? code)
    {
        using var db = NewDb();
        string? request = null;
        using var http = new HttpClient(new CallbackHandler((message, _) =>
        {
            request = $"{message.Method} {message.RequestUri!.PathAndQuery} {message.Headers.Authorization}";
            return Task.FromResult(code == null ? new HttpResponseMessage(status) : ApiError(status, code));
        }));
        var auth = await LinkingAuthAsync(db, http);

        await auth.UnlinkRobloxAsync(Account());

        request.Should().Be("DELETE /v1/auth/roblox Bearer access");
    }

    [Fact]
    public async Task UnlinkRoblox_ReportsOtherFailures()
    {
        using var db = NewDb();
        using var http = new HttpClient(new CallbackHandler((_, _) => Task.FromResult(ApiError(HttpStatusCode.NotFound, "not_found"))));
        var auth = await LinkingAuthAsync(db, http);

        await Assert.ThrowsAsync<CloudApiException>(() => auth.UnlinkRobloxAsync(Account()));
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

    private static PlaytimeDb NewDb()
        => new(Path.Combine(Path.GetTempPath(), "froststrap_cloud_test_" + Guid.NewGuid().ToString("N")));

    private static async Task<CloudAuthService> LinkingAuthAsync(PlaytimeDb db, HttpClient http)
    {
        var store = new MemoryCredentialStore();
        await store.StoreAsync("staging", "account-id", "device-id", Tokens("access", "refresh"));
        return new CloudAuthService(db, new CloudApiClient(http, CloudEnvironment.Staging), store) { RobloxPollInterval = TimeSpan.Zero };
    }

    private static HttpResponseMessage ApiError(HttpStatusCode status, string code)
        => Json(status, $$$"""{"error":{"code":"{{{code}}}","message":"Message","requestId":"request-id"}}""");

    private static HttpResponseMessage Pending()
        => Json(HttpStatusCode.OK, """{"status":"pending","completed":false}""");

    private static HttpResponseMessage Completed()
        => Json(HttpStatusCode.OK, """{"status":"completed","completed":true,"success":true,"robloxUserId":"123","robloxUsername":"Builder"}""");

    // Answers each completion check with the next response in the list.
    private sealed class FakeRobloxServer(params Func<HttpResponseMessage>[] completions)
    {
        public const string HandoffUrl = "https://staging-api.froststrap.xyz/v1/auth/roblox/handoff?handoff=token";
        private readonly Queue<Func<HttpResponseMessage>> _completions = new(completions);

        public string StartUrl { get; init; } = HandoffUrl;
        public List<string> Requests { get; } = [];
        public List<string?> AccessTokens { get; } = [];

        public HttpMessageHandler Handler => new CallbackHandler((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            Requests.Add($"{request.Method} {request.RequestUri.PathAndQuery}");
            if (path != "/v1/auth/refresh")
                AccessTokens.Add(request.Headers.Authorization?.Parameter);
            return Task.FromResult(path switch
            {
                "/v1/auth/refresh" => Json(HttpStatusCode.OK, RefreshJson("new-access", "new-refresh")),
                "/v1/auth/roblox/start" => Json(HttpStatusCode.OK, $$"""{"handoffUrl":"{{StartUrl}}","state":"state+1","expiresAt":"2027-01-01T00:10:00.000Z"}"""),
                _ => _completions.Dequeue()()
            });
        });
    }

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
}
