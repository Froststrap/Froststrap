// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Services;

namespace Froststrap.Tests;

[Collection("PlaytimeDbTests")]
public sealed class PlaytimeCloudEventQueueTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "froststrap_cloud_queue_" + Guid.NewGuid().ToString("N"));
    private readonly PlaytimeDb _db;

    public PlaytimeCloudEventQueueTests()
    {
        Directory.CreateDirectory(_directory);
        _db = new PlaytimeDb(_directory);
    }

    [Fact]
    public async Task BelowThreshold_LeavesCompletedSessionsLocal()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var account = await AddAccountAsync(now);
        await AddCompletedSessionAsync(11, 99, 1200, now - 1200);
        await AddCompletedSessionAsync(11, 99, 900, now - 1800);
        var queue = new PlaytimeCloudEventQueue(_db);
        queue.SetActiveAccount(account);

        int created = await queue.EvaluateAsync(now);

        created.Should().Be(0);
        (await _db.GetDueCloudEventsAsync("staging", account.AccountId, now)).Should().BeEmpty();
        (await _db.GetCloudSyncCandidatesAsync()).Sum(session => session.ExportedSeconds).Should().Be(0);
    }

    [Fact]
    public async Task ThresholdAcrossSessions_QueuesExactly3600SecondsAndKeepsRemainder()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var account = await AddAccountAsync(now);
        var durations = new[] { 1200, 900, 1000, 900 };
        long cursor = now - durations.Sum();
        foreach (int duration in durations)
        {
            await AddCompletedSessionAsync(11, 99, duration, cursor);
            cursor += duration;
        }
        var queue = new PlaytimeCloudEventQueue(_db);
        queue.SetActiveAccount(account);

        int created = await queue.EvaluateAsync(now);

        created.Should().Be(4);
        var events = await _db.GetDueCloudEventsAsync("staging", account.AccountId, now);
        events.Sum(item => item.Seconds).Should().Be(3600);
        events.Select(item => item.EventId).Should().OnlyHaveUniqueItems();
        events.Should().OnlyContain(item => item.StartedAt >= now - (long)TimeSpan.FromDays(90).TotalSeconds
            && item.EndedAt > item.StartedAt && item.Seconds <= (item.EndedAt - item.StartedAt) + 5);
        var candidates = await _db.GetCloudSyncCandidatesAsync();
        candidates.Sum(session => session.EndedAt - session.StartedAt - session.ExportedSeconds).Should().Be(400);

        var secondEvaluation = await queue.EvaluateAsync(now);
        secondEvaluation.Should().Be(0);
        (await _db.GetDueCloudEventsAsync("staging", account.AccountId, now)).Sum(item => item.Seconds).Should().Be(3600);
    }

    [Fact]
    public async Task UnconfirmedSession_IsNotQueuedUntilPresenceConfirmsExit()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var account = await AddAccountAsync(now);
        var session = await _db.CreateTestSessionAsync(11, 99, 100, now - 3600, now, now, presenceConfirmed: false);
        var queue = new PlaytimeCloudEventQueue(_db);
        queue.SetActiveAccount(account);

        (await queue.EvaluateAsync(now)).Should().Be(0);
        (await _db.ConfirmUnconfirmedSessionsAsync(11)).Should().Be(1);
        (await queue.EvaluateAsync(now)).Should().Be(1);
    }

    [Fact]
    public async Task DisabledCloudSync_DoesNotQueueEvents_ButKeepsLocalPlaytimeAvailable()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var account = await AddAccountAsync(now);
        await AddCompletedSessionAsync(11, 99, 3600, now - 3600);
        using var queue = new PlaytimeCloudEventQueue(_db, () => false);
        queue.SetActiveAccount(account);

        int created = await queue.EvaluateAsync(now);

        created.Should().Be(0);
        (await _db.GetCloudOutboxStatsAsync("staging", account.AccountId)).EventCount.Should().Be(0);
        (await _db.GetCloudSyncCandidatesAsync()).Should().ContainSingle(
            session => session.UniverseId == 99 && session.ExportedSeconds == 0);
        (await _db.GetTotalsPerUniverseAsync(11)).Should().ContainSingle(
            total => total.UniverseId == 99 && total.TotalSeconds == 3600);
    }

    [Fact]
    public async Task ThresholdDoesNotCombineDifferentUsersOrUniverses_AndAssignedSessionsStayWithOriginalAccount()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var firstAccount = await AddAccountAsync(now, "account-one");
        await AddCompletedSessionAsync(1, 10, 2000, now - 4000);
        await AddCompletedSessionAsync(2, 10, 2000, now - 2000);
        var queue = new PlaytimeCloudEventQueue(_db);
        queue.SetActiveAccount(firstAccount);
        (await queue.EvaluateAsync(now)).Should().Be(0);

        var secondAccount = await AddAccountAsync(now, "account-two");
        await _db.AssignCompletedSessionsToCloudAccountAsync("staging", secondAccount.AccountId);
        var candidates = await _db.GetCloudSyncCandidatesAsync();
        candidates.Should().OnlyContain(item => item.AccountId == firstAccount.AccountId);
    }

    private async Task<CloudAccountRecord> AddAccountAsync(long now, string accountId = "account-one")
    {
        var account = new CloudAccountRecord("staging", accountId, "device-" + accountId, "1", "PC", "linux", "2.1", now);
        await _db.SaveCloudAccountAsync(account);
        return account;
    }

    private Task<PlaytimeDb.SessionRow> AddCompletedSessionAsync(long userId, long universeId, int seconds, long startedAt)
        => _db.CreateTestSessionAsync(userId, universeId, 100, startedAt, startedAt + seconds, startedAt + seconds,
            presenceConfirmed: true);

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }
}
