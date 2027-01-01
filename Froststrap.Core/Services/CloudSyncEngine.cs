// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Security.Cryptography;

namespace Froststrap.Services;

internal sealed record CloudSyncResult(int AcknowledgedEvents, long AcknowledgedSeconds, int BlockedEvents, bool Busy = false);

internal sealed class CloudSyncEngine : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TotalsRefreshInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan BaseRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(6);
    private static readonly TimeSpan EventAgeLimit = TimeSpan.FromDays(90);
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);
    private readonly PlaytimeDb _db;
    private readonly Func<CloudEnvironment, CloudAuthService> _authFactory;
    private readonly Action<Exception>? _errorHandler;
    private readonly Func<bool>? _isEnabled;
    private readonly CloudEnvironment? _environmentFilter;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private bool _disposed;

    public CloudSyncEngine(
        PlaytimeDb db,
        Func<CloudEnvironment, CloudAuthService> authFactory,
        Action<Exception>? errorHandler = null,
        Func<bool>? isEnabled = null,
        CloudEnvironment? environmentFilter = null)
    {
        _db = db;
        _authFactory = authFactory;
        _errorHandler = errorHandler;
        _isEnabled = isEnabled;
        _environmentFilter = environmentFilter;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loop != null) return;
        // stays on the caller's (UI) context: it shares the playtime database connection with other UI thread code
        _loop = RunLoopAsync(_stop.Token);
    }

    public async Task<CloudSyncResult> SyncNowAsync(CloudAccountRecord? selectedAccount = null, CancellationToken ct = default)
    {
        if (_isEnabled?.Invoke() == false)
            return new CloudSyncResult(0, 0, 0);

        if (!await _syncLock.WaitAsync(0, ct))
            return new CloudSyncResult(0, 0, 0, Busy: true);

        try
        {
            var accounts = selectedAccount == null
                ? await _db.GetCloudAccountsAsync(ct)
                : [selectedAccount];
            int acknowledged = 0;
            long acknowledgedSeconds = 0;
            int blocked = 0;

            foreach (var group in accounts.GroupBy(account => (account.Environment, account.AccountId)))
            {
                var environment = ParseEnvironment(group.Key.Environment);
                if (_environmentFilter is { } filter && environment != filter)
                    continue;

                var existingState = await _db.GetCloudSyncStateAsync(group.Key.Environment, group.Key.AccountId, ct);
                if (CloudAccountStatuses.IsTerminalSyncStatus(existingState?.Status))
                    continue;

                bool attempted = false;
                foreach (var account in group.OrderByDescending(item => item.UpdatedAt))
                {
                    var auth = _authFactory(environment);
                    CloudTokenSet? tokens;
                    try
                    {
                        tokens = await auth.GetTokensAsync(account, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _errorHandler?.Invoke(ex);
                        continue;
                    }
                    if (tokens == null) continue;

                    attempted = true;
                    try
                    {
                        var result = await SyncAccountAsync(account, auth, ct);
                        acknowledged += result.AcknowledgedEvents;
                        acknowledgedSeconds += result.AcknowledgedSeconds;
                        blocked += result.BlockedEvents;
                    }
                    catch (CloudAuthenticationException)
                    {
                        // A sibling device may still hold a valid session for this account.
                        continue;
                    }
                    catch (CloudApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        continue;
                    }
                    break;
                }

                if (!attempted)
                {
                    var state = await _db.GetCloudSyncStateAsync(group.Key.Environment, group.Key.AccountId, ct);
                    if (!CloudAccountStatuses.IsTerminalSyncStatus(state?.Status))
                        await SetStateAsync(group.Key.Environment, group.Key.AccountId, "unauthenticated", null, null, ct);
                }
            }

            return new CloudSyncResult(acknowledged, acknowledgedSeconds, blocked);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<bool> RefreshTotalsAsync(CloudAccountRecord account, CancellationToken ct = default)
    {
        if (_isEnabled?.Invoke() == false)
            return false;
        var environment = ParseEnvironment(account.Environment);
        if (_environmentFilter is { } filter && environment != filter)
            return false;
        if (!await _syncLock.WaitAsync(0, ct))
            return false;
        try
        {
            var auth = _authFactory(environment);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            await RefreshTotalsIfNeededAsync(account, auth, now, force: true, ct);
            await SetStateAsync(account.Environment, account.AccountId, "idle", now, null, ct);
            return true;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task<CloudSyncResult> SyncAccountAsync(CloudAccountRecord account, CloudAuthService auth, CancellationToken ct)
    {
        string environment = account.Environment;
        string accountId = account.AccountId;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var previousState = await _db.GetCloudSyncStateAsync(environment, accountId, ct);
        await SetStateAsync(environment, accountId, "syncing", previousState?.LastSuccessfulSyncAt, null, ct);
        try
        {
            return await SyncAccountCoreAsync(account, auth, now, previousState?.LastSuccessfulSyncAt, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await EnsureSyncStateNotSyncingAsync(environment, accountId, previousState?.LastSuccessfulSyncAt, ex, ct);
            throw;
        }
    }

    private async Task<CloudSyncResult> SyncAccountCoreAsync(
        CloudAccountRecord account,
        CloudAuthService auth,
        long now,
        long? lastSuccess,
        CancellationToken ct)
    {
        string environment = account.Environment;
        string accountId = account.AccountId;
        var events = await _db.GetDueCloudEventsAsync(environment, accountId, now, 50, ct);
        int acknowledgedCount = 0;
        long acknowledgedSeconds = 0;
        int blockedCount = 0;

        long earliestAccepted = now - (long)EventAgeLimit.TotalSeconds;
        var expired = events.Where(item => item.StartedAt < earliestAccepted || item.EndedAt < earliestAccepted).ToList();
        foreach (var item in expired)
        {
            await _db.RecordCloudEventFailureAsync(item.EventId, item.AttemptCount + 1, null, "event_too_old", blocked: true, ct);
            blockedCount++;
        }
        if (expired.Count > 0)
            events = events.Except(expired).ToList();

        // The API client refuses events from the future, which happens after the
        // computer's clock is corrected. Hold them back so they don't stop the rest.
        long latestAccepted = now + (long)FutureTolerance.TotalSeconds;
        var early = events.Where(item => item.EndedAt > latestAccepted).ToList();
        foreach (var item in early)
            await _db.RecordCloudEventFailureAsync(item.EventId, item.AttemptCount, item.EndedAt, "event_in_future", blocked: false, ct);
        if (early.Count > 0)
            events = events.Except(early).ToList();

        if (events.Count > 0)
        {
            var batch = await UploadBatchAsync(account, auth, events, now, lastSuccess, ct);
            if (batch.Outcome == UploadOutcome.Rejected && events.Count > 1)
            {
                foreach (var item in events)
                {
                    var single = await UploadBatchAsync(account, auth, [item], now, lastSuccess, ct);
                    acknowledgedCount += single.AcknowledgedCount;
                    acknowledgedSeconds += single.AcknowledgedSeconds;
                    blockedCount += single.BlockedCount;
                    if (single.Outcome is not (UploadOutcome.Uploaded or UploadOutcome.Rejected))
                        return new CloudSyncResult(acknowledgedCount, acknowledgedSeconds, blockedCount);
                }
            }
            else
            {
                acknowledgedCount += batch.AcknowledgedCount;
                acknowledgedSeconds += batch.AcknowledgedSeconds;
                blockedCount += batch.BlockedCount;
                if (batch.Outcome != UploadOutcome.Uploaded)
                    return new CloudSyncResult(acknowledgedCount, acknowledgedSeconds, blockedCount);
            }
        }

        try
        {
            await RefreshTotalsIfNeededAsync(account, auth, now, force: acknowledgedCount > 0, ct);
            await SetStateAsync(environment, accountId, "idle", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), null, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (CloudApiException ex) when (CloudAccountStatuses.TryMapApiErrorCode(ex.ErrorCode, out string syncStatus, out _))
        {
            await SetStateAsync(environment, accountId, syncStatus, lastSuccess, ex.ErrorCode, ct);
        }
        catch (CloudApiException ex) when (ex.IsAuthenticationFailure)
        {
            await SetStateAsync(environment, accountId, CloudAccountStatuses.ReauthenticationRequired, lastSuccess, ex.ErrorCode, ct);
        }
        catch (CloudAuthenticationException)
        {
            await SetStateAsync(environment, accountId, CloudAccountStatuses.ReauthenticationRequired, lastSuccess, "authentication_required", ct);
        }
        // A malformed totals response only invalidates the cached totals; it is
        // not an event-acknowledgement protocol failure, so the next refresh
        // can still succeed. Keep it in the pre-existing stale-totals state.
        catch (Exception ex) when (IsRetryable(ex) || ex is JsonException)
        {
            await SetStateAsync(environment, accountId, "totals-stale", lastSuccess, GetErrorCode(ex), ct);
        }

        return new CloudSyncResult(acknowledgedCount, acknowledgedSeconds, blockedCount);
    }

    private enum UploadOutcome { Uploaded, Rejected, Stopped }

    private readonly record struct UploadResult(UploadOutcome Outcome, int AcknowledgedCount, long AcknowledgedSeconds, int BlockedCount);

    private async Task<UploadResult> UploadBatchAsync(
        CloudAccountRecord account,
        CloudAuthService auth,
        List<CloudOutboxEvent> events,
        long now,
        long? lastSuccess,
        CancellationToken ct)
    {
        string environment = account.Environment;
        string accountId = account.AccountId;
        var payload = events.Select(item => new CloudPlaytimeEventRequest(
            item.EventId,
            item.UniverseId,
            item.Seconds,
            DateTimeOffset.FromUnixTimeSeconds(item.StartedAt),
            DateTimeOffset.FromUnixTimeSeconds(item.EndedAt))).ToArray();
        try
        {
            var result = await auth.UploadEventsAsync(account, payload, ct);
            var response = result.Value ?? throw new JsonException("Cloud playtime acknowledgement was empty.");
            ValidateAcknowledgement(events, response);
            await _db.AcknowledgeCloudEventsAsync(response.Results.Select(item => item.EventId).ToArray(), ct);
            return new UploadResult(UploadOutcome.Uploaded, response.Results.Count, response.AcceptedSeconds, 0);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (CloudApiException ex) when (CloudAccountStatuses.TryMapApiErrorCode(ex.ErrorCode, out string syncStatus, out _))
        {
            await SetStateAsync(environment, accountId, syncStatus, lastSuccess, ex.ErrorCode, ct);
            return new UploadResult(UploadOutcome.Stopped, 0, 0, 0);
        }
        catch (CloudApiException ex) when (ex.IsAuthenticationFailure)
        {
            await SetStateAsync(environment, accountId, CloudAccountStatuses.ReauthenticationRequired, lastSuccess, ex.ErrorCode, ct);
            throw new CloudAuthenticationException($"Cloud device authentication failed ({ex.ErrorCode}).");
        }
        catch (CloudAuthenticationException)
        {
            await SetStateAsync(environment, accountId, CloudAccountStatuses.ReauthenticationRequired, lastSuccess, "authentication_required", ct);
            throw;
        }
        catch (CloudApiException ex) when (events.Count > 1 && IsPermanentEventFailure(ex))
        {
            return new UploadResult(UploadOutcome.Rejected, 0, 0, 0);
        }
        catch (Exception ex) when (IsPermanentEventFailure(ex))
        {
            string code = GetPermanentEventErrorCode(ex);
            foreach (var item in events)
                await _db.RecordCloudEventFailureAsync(item.EventId, item.AttemptCount + 1, null, code, blocked: true, ct);
            await SetStateAsync(environment, accountId, "events-blocked", lastSuccess, code, ct);
            return new UploadResult(events.Count == 1 ? UploadOutcome.Rejected : UploadOutcome.Stopped, 0, 0, events.Count);
        }
        catch (Exception ex) when (IsRetryable(ex))
        {
            TimeSpan? serverDelay = ex is CloudApiException cloudError ? GetRetryDelay(cloudError) : null;
            foreach (var item in events)
            {
                TimeSpan delay = serverDelay ?? ComputeBackoff(item.AttemptCount + 1);
                await _db.RecordCloudEventFailureAsync(item.EventId, item.AttemptCount + 1,
                    now + (long)Math.Ceiling(delay.TotalSeconds), GetErrorCode(ex), blocked: false, ct);
            }
            await SetStateAsync(environment, accountId, "retrying", lastSuccess, GetErrorCode(ex), ct);
            return new UploadResult(UploadOutcome.Stopped, 0, 0, 0);
        }
    }

    private async Task RefreshTotalsIfNeededAsync(CloudAccountRecord account, CloudAuthService auth, long now, bool force, CancellationToken ct)
    {
        var current = await _db.GetCloudSyncStateAsync(account.Environment, account.AccountId, ct);
        if (!force && current?.LastSuccessfulSyncAt is long lastSuccess
            && now - lastSuccess < TotalsRefreshInterval.TotalSeconds
            && (await _db.GetCloudTotalsAsync(account.Environment, account.AccountId, ct)).Count > 0)
            return;

        var totals = new List<CloudTotalRecord>();
        var cursors = new HashSet<long>();
        long? cursor = null;
        string? trustState = null;
        bool? leaderboardEligible = null;
        do
        {
            var page = await auth.GetPlaytimeAsync(account, 100, cursor, ct);
            var response = page.Value ?? throw new JsonException("Cloud playtime totals response was empty.");
            if (response.Eligibility is { } eligibility)
            {
                trustState = eligibility.TrustState;
                leaderboardEligible = eligibility.LeaderboardEligible;
            }
            totals.AddRange(response.Totals.Select(item => ToCloudTotalRecord(account, item, trustState, leaderboardEligible, now)));
            cursor = response.NextCursor;
            if (cursor.HasValue && !cursors.Add(cursor.Value))
                throw new JsonException("Cloud playtime pagination repeated a cursor.");
        }
        while (cursor.HasValue);

        await _db.ReplaceCloudTotalsAsync(account.Environment, account.AccountId, totals, ct);
    }

    private static CloudTotalRecord ToCloudTotalRecord(
        CloudAccountRecord account,
        CloudPlaytimeTotal item,
        string? trustState,
        bool? leaderboardEligible,
        long cachedAt)
    {
        long credited = item.CreditedSeconds ?? item.TotalSeconds;
        long observed = item.ObservedSeconds ?? 0;
        long eligible = item.EligibleSeconds ?? (CloudPlaytimeTrustState.IsEligible(trustState) ? credited : 0);
        return new CloudTotalRecord(
            account.Environment,
            account.AccountId,
            item.UniverseId,
            item.TotalSeconds,
            item.FirstPlayedAt?.ToUnixTimeSeconds(),
            item.LastPlayedAt?.ToUnixTimeSeconds(),
            item.UpdatedAt.ToUnixTimeSeconds(),
            cachedAt,
            credited,
            observed,
            eligible,
            trustState,
            leaderboardEligible);
    }

    private async Task SetStateAsync(string environment, string accountId, string status, long? lastSuccess, string? error, CancellationToken ct)
    {
        var previous = await _db.GetCloudSyncStateAsync(environment, accountId, ct);
        await _db.SetCloudSyncStateAsync(new CloudSyncStateRecord(
            environment, accountId, lastSuccess ?? previous?.LastSuccessfulSyncAt,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), status, error), ct);
    }

    /// <summary>
    /// Safety net: if an unexpected failure escaped while the sync state was
    /// still "syncing", record a terminal failure state so the state machine
    /// never stays stuck in "syncing".
    /// </summary>
    private async Task EnsureSyncStateNotSyncingAsync(
        string environment,
        string accountId,
        long? lastSuccess,
        Exception ex,
        CancellationToken ct)
    {
        var current = await _db.GetCloudSyncStateAsync(environment, accountId, ct);
        if (current is not null && !string.Equals(current.Status, "syncing", StringComparison.Ordinal))
            return;
        await SetStateAsync(environment, accountId, CloudAccountStatuses.Failed, lastSuccess, GetErrorCode(ex), ct);
    }

    private static void ValidateAcknowledgement(List<CloudOutboxEvent> sent, CloudPlaytimeEventsResponse response)
    {
        if (response.Results.Count != sent.Count)
            throw new CloudProtocolException("Cloud acknowledgement did not include every submitted event.");
        var expected = sent.ToDictionary(item => item.EventId, StringComparer.Ordinal);
        var received = new HashSet<string>(StringComparer.Ordinal);
        int accepted = 0;
        int duplicates = 0;
        foreach (var result in response.Results)
        {
            if (!expected.TryGetValue(result.EventId, out _))
                throw new CloudProtocolException($"Cloud acknowledgement included an unknown event ID '{result.EventId}'.");
            if (!received.Add(result.EventId))
                throw new CloudProtocolException($"Cloud acknowledgement repeated event ID '{result.EventId}'.");
            if (!CloudPlaytimeEventStatus.IsKnown(result.Status))
                throw new CloudProtocolException($"Cloud acknowledgement returned an unknown status '{result.Status}'.");
            if (CloudPlaytimeEventStatus.IsAcceptingCredit(result.Status))
                accepted++;
            else if (CloudPlaytimeEventStatus.IsDuplicate(result.Status))
                duplicates++;
        }
        // acceptedSeconds is the account-wide net increase in credited union
        // seconds; it is not derived from the submitted observed seconds, so
        // it is intentionally not cross-checked here.
        if (accepted != response.Accepted || duplicates != response.Duplicates)
            throw new CloudProtocolException("Cloud acknowledgement summary did not match its event results.");
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await SyncNowAsync(ct: ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _errorHandler?.Invoke(ex);
            }

            try { await Task.Delay(PollInterval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static CloudEnvironment ParseEnvironment(string environment)
        => string.Equals(environment, "staging", StringComparison.Ordinal)
            ? CloudEnvironment.Staging
            : CloudEnvironment.Production;

    private static bool IsPermanentEventFailure(Exception ex)
    {
        if (ex is CloudApiException api)
        {
            return (api.StatusCode is HttpStatusCode.BadRequest
                || api.StatusCode == HttpStatusCode.RequestEntityTooLarge
                || api.StatusCode == HttpStatusCode.UnsupportedMediaType)
                || (api.StatusCode == HttpStatusCode.Conflict
                    && api.ErrorCode == CloudPlaytimeApiError.LegacyObservationConflict);
        }

        // A response that cannot be parsed or interpreted at all is a protocol
        // violation, never a transient failure.
        return ex is CloudProtocolException or JsonException;
    }

    private static bool IsRetryable(Exception ex)
    {
        if (ex is CloudApiException api)
        {
            if (api.StatusCode is HttpStatusCode status
                && ((int)status >= 500 || status == HttpStatusCode.RequestTimeout || status == HttpStatusCode.TooManyRequests))
            {
                return true;
            }
            // For example a Cloudflare block page.
            if (!api.IsFromApi && api.StatusCode is (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
                return true;
            // Budget/contention failures are transient: the batch can succeed
            // once other observations are credited.
            return api.ErrorCode is CloudPlaytimeApiError.ReconciliationLimit
                or CloudPlaytimeApiError.IngestUnavailable;
        }
        if (ex is HttpRequestException requestError)
            return requestError.StatusCode == null;
        return ex is TaskCanceledException or IOException;
    }

    private static string GetPermanentEventErrorCode(Exception ex)
        => ex switch
        {
            CloudApiException apiError => apiError.ErrorCode,
            CloudProtocolException or JsonException => "protocol_error",
            _ => "invalid_event"
        };

    private static string GetErrorCode(Exception ex)
        => ex switch
        {
            CloudApiException api => api.ErrorCode,
            CloudAuthenticationException => "authentication_required",
            JsonException or CloudProtocolException => "protocol_error",
            _ => "network_error"
        };

    private static TimeSpan GetRetryDelay(CloudApiException error)
    {
        if (error.RateLimit.RetryAfter is TimeSpan retryAfter)
            return TimeSpan.FromSeconds(Math.Max(0, retryAfter.TotalSeconds));
        if (error.RateLimit.Reset is long reset)
        {
            long seconds = reset - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (seconds > 0) return TimeSpan.FromSeconds(seconds);
        }
        return ComputeBackoff(1);
    }

    internal static TimeSpan ComputeBackoff(int attempts)
    {
        int exponent = Math.Clamp(attempts - 1, 0, 10);
        double baseSeconds = Math.Min(BaseRetryDelay.TotalSeconds * Math.Pow(2, exponent), MaxRetryDelay.TotalSeconds);
        double jitter = RandomNumberGenerator.GetInt32(7500, 12501) / 10000.0;
        return TimeSpan.FromSeconds(baseSeconds * jitter);
    }

    public async Task StopAsync()
    {
        if (_stop.IsCancellationRequested) return;
        await _stop.CancelAsync();
        if (_loop != null)
        {
            try { await _loop; }
            catch (OperationCanceledException) { }
            _loop = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // don't wait for the loop: it resumes on the UI thread, which is what's running this on exit.
        // it may still release the lock after this, so that isn't disposed (neither needs to be, once cancelled)
        _stop.Cancel();
    }
}
