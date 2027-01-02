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
public sealed class PlaytimeIntegrityContractTests : IDisposable
{
    private const string TotalsJson = """
        {
          "totals": [
            {
              "universeId": 45,
              "totalSeconds": 600,
              "creditedSeconds": 600,
              "observedSeconds": 750,
              "eligibleSeconds": 600,
              "firstPlayedAt": "2026-12-01T00:00:00Z",
              "lastPlayedAt": "2026-12-01T00:10:00Z",
              "updatedAt": "2026-12-01T00:10:05Z"
            }
          ],
          "nextCursor": null,
          "eligibility": { "trustState": "normal", "leaderboardEligible": true }
        }
        """;

    private const string PendingReviewTotalsJson = """
        {
          "totals": [
            {
              "universeId": 45,
              "totalSeconds": 600,
              "creditedSeconds": 600,
              "observedSeconds": 750,
              "eligibleSeconds": 0,
              "firstPlayedAt": "2026-12-01T00:00:00Z",
              "lastPlayedAt": "2026-12-01T00:10:00Z",
              "updatedAt": "2026-12-01T00:10:05Z"
            }
          ],
          "nextCursor": null,
          "eligibility": { "trustState": "pending_review", "leaderboardEligible": false }
        }
        """;

    private const string SingleAcceptedEventResponseJson = """
        {
          "accepted": 1,
          "duplicates": 0,
          "acceptedSeconds": 600,
          "results": [
            {
              "eventId": "event-epsilon-0001",
              "status": "accepted",
              "observedSeconds": 600,
              "creditedSeconds": 600,
              "creditStatus": "accepted",
              "creditedSegments": []
            }
          ]
        }
        """;

    private const string MixedStatusBatchResponseJson = """
        {
          "accepted": 2,
          "duplicates": 1,
          "acceptedSeconds": 900,
          "results": [
            {
              "eventId": "event-alpha-0001",
              "status": "accepted",
              "observedSeconds": 600,
              "creditedSeconds": 600,
              "creditStatus": "accepted",
              "creditedSegments": [
                { "startedAt": "2026-12-01T00:00:00Z", "endedAt": "2026-12-01T00:10:00Z", "seconds": 600 }
              ]
            },
            {
              "eventId": "event-alpha-0002",
              "status": "partially_credited",
              "observedSeconds": 600,
              "creditedSeconds": 300,
              "creditStatus": "partially_credited",
              "creditedSegments": [
                { "startedAt": "2026-12-01T00:05:00Z", "endedAt": "2026-12-01T00:10:00Z", "seconds": 300 }
              ]
            },
            {
              "eventId": "event-alpha-0003",
              "status": "duplicate",
              "observedSeconds": 600,
              "creditedSeconds": 600,
              "creditStatus": "accepted",
              "creditedSegments": [
                { "startedAt": "2026-12-01T00:20:00Z", "endedAt": "2026-12-01T00:30:00Z", "seconds": 600 }
              ]
            },
            {
              "eventId": "event-alpha-0004",
              "status": "rejected_overlap",
              "observedSeconds": 600,
              "creditedSeconds": 0,
              "creditStatus": "rejected_overlap",
              "creditedSegments": []
            },
            {
              "eventId": "event-alpha-0005",
              "status": "rejected_daily_limit",
              "observedSeconds": 7200,
              "creditedSeconds": 0,
              "creditStatus": "rejected_daily_limit",
              "creditedSegments": []
            }
          ]
        }
        """;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "froststrap_integrity_" + Guid.NewGuid().ToString("N"));
    private readonly PlaytimeDb _db;
    private readonly CloudAccountRecord _account = new("staging", "cloud-account", "device-id", null, "PC", "linux", "2.1", 1);

    public PlaytimeIntegrityContractTests()
    {
        Directory.CreateDirectory(_directory);
        _db = new PlaytimeDb(_directory);
    }

    [Fact]
    public async Task MixedStatusBatch_AcknowledgesEverySubmittedEventAndPreservesResultMapping()
    {
        var ids = new[] { "event-alpha-0001", "event-alpha-0002", "event-alpha-0003", "event-alpha-0004", "event-alpha-0005" };
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        for (int i = 0; i < ids.Length; i++)
        {
            long start = now - (ids.Length - i) * 600 - 600;
            long end = start + 600;
            await QueueEventAsync(ids[i], start, end, 600);
        }

        using var http = CreateClient((request, _) =>
            request.RequestUri!.AbsolutePath == "/v1/playtime/events"
                ? Task.FromResult(Json(HttpStatusCode.OK, MixedStatusBatchResponseJson))
                : Task.FromResult(Json(HttpStatusCode.OK, TotalsJson)));
        using var engine = CreateEngine(http);

        var result = await engine.SyncNowAsync(_account);

        result.AcknowledgedEvents.Should().Be(5);
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().BeEmpty();

        using var document = JsonDocument.Parse(MixedStatusBatchResponseJson);
        var root = document.RootElement;
        root.GetProperty("accepted").GetInt32().Should().Be(2);
        root.GetProperty("duplicates").GetInt32().Should().Be(1);
        var results = root.GetProperty("results");
        results.GetArrayLength().Should().Be(5);
        var expectedStatuses = new[] { "accepted", "partially_credited", "duplicate", "rejected_overlap", "rejected_daily_limit" };
        for (int i = 0; i < expectedStatuses.Length; i++)
        {
            var item = results[i];
            item.GetProperty("eventId").GetString().Should().Be(ids[i]);
            item.GetProperty("status").GetString().Should().Be(expectedStatuses[i]);
        }

        var zeroCredit = results[3];
        zeroCredit.GetProperty("creditedSeconds").GetInt64().Should().Be(0);
        zeroCredit.GetProperty("creditedSegments").GetArrayLength().Should().Be(0);

        var dailyLimit = results[4];
        dailyLimit.GetProperty("status").GetString().Should().Be("rejected_daily_limit");
        dailyLimit.GetProperty("observedSeconds").GetInt64().Should().Be(7200);
    }

    [Fact]
    public async Task AcceptedSeconds_NeedsNoEqualityWithObservedSecondSum()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long firstStart = now - 3600;
        long firstEnd = firstStart + 600;
        long secondStart = firstStart + 300;
        long secondEnd = secondStart + 600;
        await QueueEventAsync("event-gamma-0001", firstStart, firstEnd, 600);
        await QueueEventAsync("event-gamma-0002", secondStart, secondEnd, 600);

        var responseJson = """
            {
              "accepted": 2,
              "duplicates": 0,
              "acceptedSeconds": 900,
              "results": [
                { "eventId": "event-gamma-0001", "status": "accepted", "observedSeconds": 600, "creditedSeconds": 600, "creditStatus": "accepted", "creditedSegments": [] },
                { "eventId": "event-gamma-0002", "status": "partially_credited", "observedSeconds": 600, "creditedSeconds": 300, "creditStatus": "partially_credited", "creditedSegments": [] }
              ]
            }
            """;
        using var http = CreateClient((request, _) =>
            request.RequestUri!.AbsolutePath == "/v1/playtime/events"
                ? Task.FromResult(Json(HttpStatusCode.OK, responseJson))
                : Task.FromResult(Json(HttpStatusCode.OK, TotalsJson)));
        using var engine = CreateEngine(http);

        var result = await engine.SyncNowAsync(_account);

        // The submitted observed seconds sum to 1200, but acceptedSeconds is
        // the net increase in credited union seconds (900).
        result.AcknowledgedSeconds.Should().Be(900);
        using var document = JsonDocument.Parse(responseJson);
        var results = document.RootElement.GetProperty("results");
        results[0].GetProperty("creditedSeconds").GetInt64().Should().Be(600);
        results[1].GetProperty("creditedSeconds").GetInt64().Should().Be(300);
        results[1].GetProperty("observedSeconds").GetInt64().Should().Be(600);
    }

    [Fact]
    public async Task UnknownStatusInAcknowledgement_BlocksEventWithoutEndlessRetry()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-delta-0001", now - 3600, now - 3000, 600);
        var responseJson = """{"accepted":0,"duplicates":0,"acceptedSeconds":0,"results":[{"eventId":"event-delta-0001","status":"mystery_status"}]}""";

        using var http = CreateClient((request, _) =>
            request.RequestUri!.AbsolutePath == "/v1/playtime/events"
                ? Task.FromResult(Json(HttpStatusCode.OK, responseJson))
                : Task.FromResult(Json(HttpStatusCode.OK, TotalsJson)));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be("events-blocked");
        state.LastErrorCode.Should().Be("protocol_error");
        var stats = await _db.GetCloudOutboxStatsAsync("staging", _account.AccountId);
        stats.EventCount.Should().Be(1);
        stats.BlockedEventCount.Should().Be(1);
        // The queued event is retained but must not be retried forever.
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().BeEmpty();
    }

    [Fact]
    public async Task MalformedAcknowledgementResponse_BlocksEventWithoutEndlessRetry()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-delta-0001", now - 3600, now - 3000, 600);

        using var http = CreateClient((request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/playtime/events")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{bad json", Encoding.UTF8, "application/json") });
            return Task.FromResult(Json(HttpStatusCode.OK, TotalsJson));
        });
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be("events-blocked");
        state.LastErrorCode.Should().Be("protocol_error");
        var stats = await _db.GetCloudOutboxStatsAsync("staging", _account.AccountId);
        stats.EventCount.Should().Be(1);
        stats.BlockedEventCount.Should().Be(1);
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().BeEmpty();
    }

    [Fact]
    public async Task PlaytimeReconciliationLimit_IsRetriedWithBackoff()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-epsilon-0001", now - 3600, now - 3000, 600);
        var responseJson = """{"error":{"code":"playtime_reconciliation_limit","message":"Too many UTC days affected by this batch.","requestId":"req-1"}}""";

        using var http = CreateClient((request, _) =>
            request.RequestUri!.AbsolutePath == "/v1/playtime/events"
                ? Task.FromResult(Json(HttpStatusCode.Conflict, responseJson))
                : Task.FromResult(Json(HttpStatusCode.OK, TotalsJson)));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be("retrying");
        state.LastErrorCode.Should().Be("playtime_reconciliation_limit");
        var item = (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Single();
        item.IsBlocked.Should().BeFalse();
        item.NextAttemptAt.Should().NotBeNull();
        item.NextAttemptAt!.Value.Should().BeGreaterThan(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task PlaytimeIngestUnavailable_RespectsRetryAfter()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-epsilon-0001", now - 3600, now - 3000, 600);
        var responseJson = """{"error":{"code":"playtime_ingest_unavailable","message":"Playtime ingestion is temporarily unavailable. Retry the request.","requestId":"req-2"}}""";

        using var http = CreateClient((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/v1/playtime/events")
                return Task.FromResult(Json(HttpStatusCode.OK, TotalsJson));
            var response = Json(HttpStatusCode.Conflict, responseJson);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
            return Task.FromResult(response);
        });
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be("retrying");
        state.LastErrorCode.Should().Be("playtime_ingest_unavailable");
        var item = (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Single();
        item.NextAttemptAt.Should().NotBeNull();
        long assertionNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        item.NextAttemptAt!.Value.Should().BeGreaterThanOrEqualTo(assertionNow);
        item.NextAttemptAt!.Value.Should().BeLessThanOrEqualTo(assertionNow + 5);
    }

    [Fact]
    public async Task LegacyObservationConflict_IsTerminalAndKeepsQueuedEvent()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-epsilon-0001", now - 3600, now - 3000, 600);
        var responseJson = """{"error":{"code":"legacy_observation_conflict","message":"Playtime event ID conflicts with an unverified legacy observation.","requestId":"req-3"}}""";

        using var http = CreateClient((request, _) =>
            request.RequestUri!.AbsolutePath == "/v1/playtime/events"
                ? Task.FromResult(Json(HttpStatusCode.Conflict, responseJson))
                : Task.FromResult(Json(HttpStatusCode.OK, TotalsJson)));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state!.Status.Should().Be("events-blocked");
        state.LastErrorCode.Should().Be("legacy_observation_conflict");
        var stats = await _db.GetCloudOutboxStatsAsync("staging", _account.AccountId);
        stats.EventCount.Should().Be(1);
        stats.BlockedEventCount.Should().Be(1);
        (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Should().BeEmpty();
    }

    [Fact]
    public async Task Totals_RetainObservedCreditedEligibleAndTrustState()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-epsilon-0001", now - 3600, now - 3000, 600);

        using var http = CreateClient((request, _) =>
            request.RequestUri!.AbsolutePath == "/v1/playtime/events"
                ? Task.FromResult(Json(HttpStatusCode.OK, SingleAcceptedEventResponseJson))
                : Task.FromResult(Json(HttpStatusCode.OK, TotalsJson)));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var totals = await _db.GetCloudTotalsAsync("staging", _account.AccountId);
        totals.Should().ContainSingle();
        var total = totals[0];
        total.UniverseId.Should().Be(45);
        total.TotalSeconds.Should().Be(600);
        total.CreditedSeconds.Should().Be(600);
        total.ObservedSeconds.Should().Be(750);
        total.EligibleSeconds.Should().Be(600);
        total.TrustState.Should().Be("normal");
        total.LeaderboardEligible.Should().BeTrue();
    }

    [Fact]
    public async Task Totals_PendingReviewZeroesEligibleSeconds()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-epsilon-0001", now - 3600, now - 3000, 600);

        using var http = CreateClient((request, _) =>
            request.RequestUri!.AbsolutePath == "/v1/playtime/events"
                ? Task.FromResult(Json(HttpStatusCode.OK, SingleAcceptedEventResponseJson))
                : Task.FromResult(Json(HttpStatusCode.OK, PendingReviewTotalsJson)));
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        var totals = await _db.GetCloudTotalsAsync("staging", _account.AccountId);
        totals.Should().ContainSingle();
        var total = totals[0];
        total.TotalSeconds.Should().Be(600);
        total.CreditedSeconds.Should().Be(600);
        total.ObservedSeconds.Should().Be(750);
        total.EligibleSeconds.Should().Be(0);
        total.TrustState.Should().Be("pending_review");
        total.LeaderboardEligible.Should().BeFalse();
    }

    [Fact]
    public async Task OutgoingEventPayload_IsUnchanged()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-epsilon-0001", now - 3600, now - 3000, 600);

        HttpRequestMessage? capturedRequest = null;
        string? capturedBody = null;
        using var http = CreateClient((request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/playtime/events")
            {
                capturedRequest = request;
                capturedBody = request.Content is null ? null : request.Content.ReadAsStringAsync(ct).GetAwaiter().GetResult();
                return Task.FromResult(Json(HttpStatusCode.OK, SingleAcceptedEventResponseJson));
            }
            return Task.FromResult(Json(HttpStatusCode.OK, TotalsJson));
        });
        using var engine = CreateEngine(http);

        await engine.SyncNowAsync(_account);

        capturedRequest.Should().NotBeNull();
        capturedBody.Should().NotBeNull();
        using var document = JsonDocument.Parse(capturedBody!);
        var root = document.RootElement;
        root.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(new[] { "events" });
        var events = root.GetProperty("events");
        events.GetArrayLength().Should().Be(1);
        var item = events[0];
        item.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(new[]
        {
            "eventId", "universeId", "seconds", "startedAt", "endedAt"
        });
    }

    [Fact]
    public async Task UnexpectedSyncFailure_LeavesSyncStateOutOfSyncing()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await QueueEventAsync("event-zeta-0001", now - 3600, now - 3000, 600);

        using var http = CreateClient((_, _) => throw new InvalidOperationException("disk exploded"));
        using var engine = CreateEngine(http);

        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.SyncNowAsync(_account));

        var state = await _db.GetCloudSyncStateAsync("staging", _account.AccountId);
        state.Should().NotBeNull();
        state!.Status.Should().NotBe("syncing");
        state.Status.Should().Be("failed");
        state.LastErrorCode.Should().NotBeNull();
        var item = (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue)).Single();
        item.EventId.Should().Be("event-zeta-0001");
    }

    private async Task<CloudOutboxEvent> QueueEventAsync(string eventId, long start, long end, int seconds)
    {
        var session = await _db.CreateTestSessionAsync(123, 45, 46, start, end, end, presenceConfirmed: true);
        await _db.SaveCloudAccountAsync(_account);
        await _db.QueueCloudEventsAsync(
            [new CloudOutboxEvent(eventId, "staging", _account.AccountId, 123, 45, seconds, start, end, start)],
            [new CloudSessionExportProgress(session.Id, seconds, "staging", _account.AccountId)]);
        return (await _db.GetDueCloudEventsAsync("staging", _account.AccountId, long.MaxValue))
            .Single(item => item.EventId == eventId);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private HttpClient CreateClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback)
        => new(new StubHandler(callback));

    private CloudSyncEngine CreateEngine(HttpClient http)
    {
        var store = CreateCredentialStore();
        return new CloudSyncEngine(_db, environment => new CloudAuthService(_db, new CloudApiClient(http, environment), store));
    }

    private TestCredentialStore CreateCredentialStore()
    {
        var store = new TestCredentialStore();
        store.StoreAsync("staging", _account.AccountId, _account.DeviceId,
            new CloudTokenSet("access", DateTimeOffset.UtcNow.AddMinutes(10), "refresh", DateTimeOffset.UtcNow.AddDays(20))).GetAwaiter().GetResult();
        return store;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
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

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
