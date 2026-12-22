// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Services;

internal sealed class PlaytimeCloudEventQueue(PlaytimeDb db, Func<bool>? isEnabled = null) : IDisposable
{
    public const int UploadThresholdSeconds = 3600;
    private static readonly TimeSpan ApiEventAgeLimit = TimeSpan.FromDays(90);
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _queueLock = new(1, 1);
    private CloudAccountRecord? _activeAccount;

    public CloudAccountRecord? ActiveAccount => Volatile.Read(ref _activeAccount);

    public void SetActiveAccount(CloudAccountRecord? account)
        => Volatile.Write(ref _activeAccount, account);

    public void Dispose() => _queueLock.Dispose();

    public async Task<int> EvaluateAsync(long? nowUnix = null, CancellationToken ct = default)
    {
        if (isEnabled?.Invoke() == false)
            return 0;

        var account = ActiveAccount;
        if (account is null)
            return 0;

        await _queueLock.WaitAsync(ct);
        try
        {
            account = ActiveAccount;
            if (account is null)
                return 0;

            await db.AssignCompletedSessionsToCloudAccountAsync(account.Environment, account.AccountId, ct);
            var candidates = await db.GetCloudSyncCandidatesAsync(ct);
            long now = nowUnix ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long earliestAccepted = now - (long)ApiEventAgeLimit.TotalSeconds;
            long latestAccepted = now + (long)FutureTolerance.TotalSeconds;
            var grouped = candidates
                .Where(session => session.Environment == account.Environment
                    && session.AccountId == account.AccountId
                    && session.StartedAt >= earliestAccepted
                    && session.StartedAt <= latestAccepted
                    && session.EndedAt <= latestAccepted)
                .GroupBy(session => (session.UserId, session.UniverseId));

            var events = new List<CloudOutboxEvent>();
            var progress = new Dictionary<string, CloudSessionExportProgress>(StringComparer.Ordinal);
            foreach (var group in grouped)
            {
                var sessions = group.OrderBy(session => session.StartedAt).ThenBy(session => session.SessionId).ToList();
                var offsets = sessions.ToDictionary(session => session.SessionId, session => session.ExportedSeconds, StringComparer.Ordinal);
                long pendingSeconds = sessions.Sum(session => Math.Max(0, session.EndedAt - session.StartedAt - offsets[session.SessionId]));

                while (pendingSeconds >= UploadThresholdSeconds && events.Count < 50)
                {
                    int remaining = UploadThresholdSeconds;
                    foreach (var session in sessions)
                    {
                        if (remaining == 0) break;
                        int alreadyExported = offsets[session.SessionId];
                        long duration = Math.Max(0, session.EndedAt - session.StartedAt);
                        int available = (int)Math.Min(int.MaxValue, Math.Max(0, duration - alreadyExported));
                        int seconds = Math.Min(available, remaining);
                        if (seconds == 0) continue;

                        long startedAt = session.StartedAt + alreadyExported;
                        long endedAt = startedAt + seconds;
                        events.Add(new CloudOutboxEvent(
                            Guid.NewGuid().ToString("D"), account.Environment, account.AccountId,
                            session.UserId, session.UniverseId, seconds, startedAt, endedAt, now));
                        offsets[session.SessionId] += seconds;
                        progress[session.SessionId] = new CloudSessionExportProgress(
                            session.SessionId, offsets[session.SessionId], account.Environment, account.AccountId);
                        remaining -= seconds;
                        pendingSeconds -= seconds;
                    }
                    if (remaining != 0)
                        throw new InvalidOperationException("Completed session time changed while queuing Cloud events.");
                }
            }

            if (events.Count == 0)
                return 0;
            await db.QueueCloudEventsAsync(events, progress.Values.ToArray(), ct);
            return events.Count;
        }
        finally
        {
            _queueLock.Release();
        }
    }
}
