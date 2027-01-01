// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Froststrap.Services;

namespace Froststrap.Tests;

[Collection("PlaytimeDbTests")]
public sealed class CloudSyncEngineTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "froststrap_cloud_sync_" + Guid.NewGuid().ToString("N"));
    private readonly PlaytimeDb _db;
    private readonly CloudAccountRecord _account = new("staging", "cloud-account", "device-id", null, "PC", "linux", "2.1", 1);

    public CloudSyncEngineTests()
    {
        Directory.CreateDirectory(_directory);
        _db = new PlaytimeDb(_directory);
    }

    [Fact]
    public async Task ValidAcknowledgement_RemovesOnlyAcknowledgedEventsAndCachesTotals()
    {
        var item = await AddEventAsync();
        var calls = new List<string>();
        using var http = CreateClient((request, _) =>
        {
            calls.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath == "/v1/playtime/events")
                return Task.FromResult(Json(HttpStatusCode.OK, $$"""{"accepted":1,"duplicates":0,"acceptedSeconds":600,"results":[{"eventId":"{{item.EventId}}","status":"accepted"}]}"""));
            return Task.FromResult(Json(HttpStatusCode.OK, """{"totals":[{"universeId":45,"totalSeconds":900,"firstPlayedAt":"2026-12-01T00:00:00Z","lastPlayedAt":"2026-12-02T00:00:00Z","updatedAt":"2026-12-02T00:00:01Z"}],"nextCursor":null}"""));
        });
        using var engine = CreateEngine(http);

        var result = await engine.SyncNowAsync(_account);

        result.AcknowledgedEvents.Should().Be(1);
        result.AcknowledgedSeconds.Should().Be(600);
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().BeEmpty();
        (await _db.GetCloudTotalsAsync("staging", _account.AccountId)).Should().ContainSingle(total => total.UniverseId == 45 && total.TotalSeconds == 900);
        calls.Should().Equal("/v1/playtime/events", "/v1/playtime");
    }

    [Fact]
    public async Task MalformedAcknowledgement_BlocksEventWithoutEndlessRetry()
    {
        var item = await AddEventAsync();
        using var http = CreateClient((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/v1/playtime/events"
            ? Json(HttpStatusCode.OK, """{"accepted":1,"duplicates":0,"acceptedSeconds":600,"results":[]}""")
            : Json(HttpStatusCode.OK, """{"totals":[],"nextCursor":null}""")));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        // The server contract requires one result per submitted event, so a
        // response without them is a protocol violation: the event is kept
        // locally but is not retried forever.
        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be("events-blocked");
        state.LastErrorCode.Should().Be("protocol_error");
        var stats = await _db.GetCloudOutboxStatsAsync("staging", _account.AccountId);
        stats.EventCount.Should().Be(1);
        stats.BlockedEventCount.Should().Be(1);
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().BeEmpty();
    }

    [Fact]
    public async Task PermanentValidationFailure_BlocksEventWithoutDeletingIt()
    {
        var item = await AddEventAsync();
        using var http = CreateClient((_, _) => Task.FromResult(Json(HttpStatusCode.BadRequest,
            """{"error":{"code":"invalid_request","message":"Bad event.","requestId":"request-id"}}""")));
        using var engine = CreateEngine(http);

        var result = await engine.SyncNowAsync(_account);

        result.BlockedEvents.Should().Be(1);
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().BeEmpty();
        var stats = await _db.GetCloudOutboxStatsAsync("staging", _account.AccountId);
        stats.EventCount.Should().Be(1);
        stats.BlockedEventCount.Should().Be(1);
        item.EventId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task RejectedBatch_RetriesEventsIndividuallyAndBlocksOnlyTheBadOne()
    {
        long end = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600;
        long start = end - 600;
        var first = await _db.CreateTestSessionAsync(123, 45, 46, start, end, end, presenceConfirmed: true);
        var second = await _db.CreateTestSessionAsync(123, 47, 48, start, end, end, presenceConfirmed: true);
        await _db.SaveCloudAccountAsync(_account);
        await _db.QueueCloudEventsAsync(
            [
                new CloudOutboxEvent("sync-event-0001", "staging", _account.AccountId, 123, 45, 600, start, end, start),
                new CloudOutboxEvent("sync-event-0002", "staging", _account.AccountId, 123, 47, 600, start, end, start)
            ],
            [
                new CloudSessionExportProgress(first.Id, 600, "staging", _account.AccountId),
                new CloudSessionExportProgress(second.Id, 600, "staging", _account.AccountId)
            ]);

        int eventCalls = 0;
        using var http = CreateClient(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath != "/v1/playtime/events")
                return Json(HttpStatusCode.OK, """{"totals":[],"nextCursor":null}""");

            eventCalls++;
            string body = await request.Content!.ReadAsStringAsync(ct);
            if (body.Contains("sync-event-0001", StringComparison.Ordinal))
                return Json(HttpStatusCode.BadRequest, """{"error":{"code":"invalid_request","message":"Bad event.","requestId":"request-id"}}""");
            return Json(HttpStatusCode.OK, """{"accepted":1,"duplicates":0,"acceptedSeconds":600,"results":[{"eventId":"sync-event-0002","status":"accepted"}]}""");
        });
        using var engine = CreateEngine(http);

        var result = await engine.SyncNowAsync(_account);

        eventCalls.Should().Be(3);
        result.AcknowledgedEvents.Should().Be(1);
        result.BlockedEvents.Should().Be(1);
        var stats = await _db.GetCloudOutboxStatsAsync("staging", _account.AccountId);
        stats.EventCount.Should().Be(1);
        stats.BlockedEventCount.Should().Be(1);
    }

    [Fact]
    public async Task RateLimit_HonorsRetryAfterAndRetainsOutboxRow()
    {
        var item = await AddEventAsync();
        using var http = CreateClient((_, _) =>
        {
            var response = Json(HttpStatusCode.TooManyRequests,
                """{"error":{"code":"rate_limited","message":"Slow down.","requestId":"limited"}}""");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(8));
            return Task.FromResult(response);
        });
        using var engine = CreateEngine(http);
        long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        await engine.SyncNowAsync(_account);

        var deferred = await _db.GetDueCloudEventsAsync("staging", _account.AccountId, before + 7);
        deferred.Should().BeEmpty();
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, before + 9)).Should().ContainSingle(x => x.EventId == item.EventId);
    }

    [Fact]
    public async Task NetworkFailure_RetainsOutboxAndSchedulesRetry()
    {
        var item = await AddEventAsync();
        using var http = CreateClient((_, _) => throw new HttpRequestException("offline"));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().ContainSingle(x => x.EventId == item.EventId);
        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be("retrying");
        state.LastErrorCode.Should().Be("network_error");
        CloudAccountStatuses.FromSyncState(state, hasAccount: true).Should().Be(CloudAccountStatus.Unavailable);
    }

    [Theory]
    [InlineData("/v1/playtime/events")]
    [InlineData("/v1/playtime")]
    public async Task ForbiddenPageNotFromTheApi_DoesNotEndTheLogin(string blockedPath)
    {
        var item = await AddEventAsync();
        using var http = CreateClient((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == blockedPath
                ? Json(HttpStatusCode.Forbidden, "<html>Just a moment...</html>")
                : Json(HttpStatusCode.OK, $$"""{"accepted":1,"duplicates":0,"acceptedSeconds":600,"results":[{"eventId":"{{item.EventId}}","status":"accepted"}]}""")));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        CloudAccountStatuses.IsTerminalSyncStatus(state!.Status).Should().BeFalse();
        (await _db.GetCloudOutboxStatsAsync("staging", _account.AccountId)).BlockedEventCount.Should().Be(0);
    }

    [Fact]
    public async Task UnreadableRefreshResponse_DoesNotBlockPlaytime()
    {
        await AddEventAsync();
        using var http = CreateClient((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/v1/auth/refresh"
                ? Json(HttpStatusCode.OK, "{")
                : Json(HttpStatusCode.Unauthorized, """{"error":{"code":"token_expired","message":"Expired.","requestId":"expired"}}""")));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var stats = await _db.GetCloudOutboxStatsAsync("staging", _account.AccountId);
        stats.EventCount.Should().Be(1);
        stats.BlockedEventCount.Should().Be(0);
        (await _db.GetCloudSyncStateAsync("staging", _account.AccountId))!.Status.Should().Be("retrying");
    }

    [Fact]
    public async Task EventInTheFuture_WaitsWithoutStoppingOtherEvents()
    {
        var item = await AddEventAsync();
        long start = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        var session = await _db.CreateTestSessionAsync(123, 46, 47, start, start + 600, start + 600, presenceConfirmed: true);
        await _db.QueueCloudEventsAsync(
            [new CloudOutboxEvent("sync-event-future", "staging", _account.AccountId, 123, 46, 600, start, start + 600, 1)],
            [new CloudSessionExportProgress(session.Id, 600, "staging", _account.AccountId)]);
        using var http = CreateClient((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/v1/playtime/events"
            ? Json(HttpStatusCode.OK, $$"""{"accepted":1,"duplicates":0,"acceptedSeconds":600,"results":[{"eventId":"{{item.EventId}}","status":"accepted"}]}""")
            : Json(HttpStatusCode.OK, """{"totals":[],"nextCursor":null}""")));
        using var engine = CreateEngine(http);

        var result = await engine.SyncNowAsync(_account);

        result.AcknowledgedEvents.Should().Be(1);
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, DateTimeOffset.UtcNow.ToUnixTimeSeconds())).Should().BeEmpty();
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().ContainSingle(x => x.EventId == "sync-event-future");
    }

    [Fact]
    public async Task OfflineFailure_DoesNotInterruptLocalPlaytimeTracking()
    {
        await AddEventAsync();
        using var http = CreateClient((_, _) => throw new HttpRequestException("offline"));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        long started = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var session = await _db.CreateTestSessionAsync(321, 777, 888, started, started + 120, started + 120, presenceConfirmed: true);
        var totals = await _db.GetTotalsPerUniverseAsync(321);
        totals.Should().ContainSingle(item => item.UniverseId == 777 && item.TotalSeconds == 120);
        (await _db.GetSessionsAsync(321, 777)).Should().ContainSingle(item => item.Id == session.Id);
    }

    [Fact]
    public async Task SuspendedAccount_PersistsStateAndStopsFurtherSyncAttempts()
    {
        await AddEventAsync();
        int calls = 0;
        using var http = CreateClient((_, _) =>
        {
            calls++;
            return Task.FromResult(Json(HttpStatusCode.Forbidden,
                """{"error":{"code":"account_suspended","message":"Account is suspended.","requestId":"suspended"}}"""));
        });
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        calls.Should().Be(1);
        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be(CloudAccountStatuses.Suspended);
        state.LastErrorCode.Should().Be("account_suspended");
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().ContainSingle();

        await engine.SyncNowAsync(_account);

        calls.Should().Be(1);
        (await _db.GetCloudSyncStateAsync("staging", _account.AccountId))!.Status.Should().Be(CloudAccountStatuses.Suspended);
    }

    [Fact]
    public async Task DeletionPendingAccount_PersistsStateAndStopsFurtherSyncAttempts()
    {
        await _db.SaveCloudAccountAsync(_account);
        int calls = 0;
        using var http = CreateClient((_, _) =>
        {
            calls++;
            return Task.FromResult(Json(HttpStatusCode.Forbidden,
                """{"error":{"code":"account_deleted","message":"Account is deleted.","requestId":"deleted"}}"""));
        });
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        calls.Should().Be(1);
        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be(CloudAccountStatuses.DeletionPending);
        state.LastErrorCode.Should().Be("account_deleted");

        await engine.SyncNowAsync(_account);

        calls.Should().Be(1);
    }

    [Fact]
    public async Task ExpiredSessionState_PreventsAutomaticRetryLoops()
    {
        await _db.SaveCloudAccountAsync(_account);
        await _db.SetCloudSyncStateAsync(new CloudSyncStateRecord(
            "staging", _account.AccountId, null, 1, CloudAccountStatuses.ReauthenticationRequired, "refresh_token_reuse"));
        int calls = 0;
        using var http = CreateClient((_, _) =>
        {
            calls++;
            return Task.FromResult(Json(HttpStatusCode.OK, """{"totals":[],"nextCursor":null}"""));
        });
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        calls.Should().Be(0);
        (await _db.GetCloudSyncStateAsync("staging", _account.AccountId))!.Status
            .Should().Be(CloudAccountStatuses.ReauthenticationRequired);
    }

    [Fact]
    public async Task DisabledCloudSync_DoesNotContactService()
    {
        await _db.SaveCloudAccountAsync(_account);
        int calls = 0;
        using var http = CreateClient((_, _) =>
        {
            calls++;
            return Task.FromResult(Json(HttpStatusCode.OK, """{"totals":[],"nextCursor":null}"""));
        });
        using var engine = CreateDisabledEngine(http);

        await engine.SyncNowAsync(_account);

        calls.Should().Be(0);
    }

    [Fact]
    public async Task ProductionEnvironmentFilter_SkipsLegacyStagingAccounts()
    {
        await _db.SaveCloudAccountAsync(_account);
        int calls = 0;
        using var http = CreateClient((_, _) =>
        {
            calls++;
            return Task.FromResult(Json(HttpStatusCode.OK, """{"totals":[],"nextCursor":null}"""));
        });
        var store = CreateCredentialStore();
        using var engine = new CloudSyncEngine(
            _db,
            environment => new CloudAuthService(_db, new CloudApiClient(http, environment), store),
            environmentFilter: CloudEnvironment.Production);

        await engine.SyncNowAsync(_account);

        calls.Should().Be(0);
        (await engine.RefreshTotalsAsync(_account)).Should().BeFalse();
        calls.Should().Be(0);
    }

    [Fact]
    public async Task TotalsPagination_CachesAllPagesWithoutCombiningLocalTotals()
    {
        int page = 0;
        using var http = CreateClient((request, _) =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/playtime");
            page++;
            return Task.FromResult(page == 1
                ? Json(HttpStatusCode.OK, """{"totals":[{"universeId":10,"totalSeconds":100,"firstPlayedAt":null,"lastPlayedAt":null,"updatedAt":"2026-12-02T00:00:00Z"}],"nextCursor":10}""")
                : Json(HttpStatusCode.OK, """{"totals":[{"universeId":20,"totalSeconds":200,"firstPlayedAt":null,"lastPlayedAt":null,"updatedAt":"2026-12-02T00:00:00Z"}],"nextCursor":null}"""));
        });
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        page.Should().Be(2);
        var cloudTotals = await _db.GetCloudTotalsAsync("staging", _account.AccountId);
        cloudTotals.Select(x => x.UniverseId).Should().Equal(10, 20);
        cloudTotals.Sum(x => x.TotalSeconds).Should().Be(300);
        (await _db.GetTotalsPerUniverseAsync(999)).Should().BeEmpty();
    }

    private async Task<CloudOutboxEvent> AddEventAsync()
    {
        long end = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600;
        long start = end - 600;
        var session = await _db.CreateTestSessionAsync(123, 45, 46, start, end, end, presenceConfirmed: true);
        await _db.SaveCloudAccountAsync(_account);
        await _db.QueueCloudEventsAsync(
            [new CloudOutboxEvent("sync-event-0001", "staging", _account.AccountId, 123, 45, 600, start, end, start)],
            [new CloudSessionExportProgress(session.Id, 600, "staging", _account.AccountId)]);
        return (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Single();
    }

    private CloudSyncEngine CreateEngine(HttpClient http)
    {
        var store = CreateCredentialStore();
        return new CloudSyncEngine(_db, environment => new CloudAuthService(
            _db, new CloudApiClient(http, environment), store, refreshRetryDelay: TimeSpan.FromMilliseconds(1)));
    }

    private CloudSyncEngine CreateDisabledEngine(HttpClient http)
    {
        var store = CreateCredentialStore();
        return new CloudSyncEngine(_db, environment => new CloudAuthService(_db, new CloudApiClient(http, environment), store), isEnabled: () => false);
    }

    private TestCredentialStore CreateCredentialStore()
    {
        var store = new TestCredentialStore();
        store.StoreAsync("staging", _account.AccountId, _account.DeviceId,
            new CloudTokenSet("access", DateTimeOffset.UtcNow.AddMinutes(10), "refresh", DateTimeOffset.UtcNow.AddDays(20))).GetAwaiter().GetResult();
        return store;
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback)
        => new(new TestHandler(callback));

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private sealed class TestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }

    private sealed class TestCredentialStore : ICloudCredentialStore
    {
        private readonly Dictionary<string, CloudTokenSet> _data = new(StringComparer.Ordinal);
        private static string Key(string environment, string accountId, string deviceId) => $"{environment}:{accountId}:{deviceId}";
        public Task<CloudTokenSet?> GetAsync(string environment, string accountId, string deviceId, CancellationToken ct = default)
            => Task.FromResult(_data.GetValueOrDefault(Key(environment, accountId, deviceId)));
        public Task StoreAsync(string environment, string accountId, string deviceId, CloudTokenSet tokens, CancellationToken ct = default)
        {
            _data[Key(environment, accountId, deviceId)] = tokens;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string environment, string accountId, string deviceId, CancellationToken ct = default)
        {
            _data.Remove(Key(environment, accountId, deviceId));
            return Task.CompletedTask;
        }
    }
}
