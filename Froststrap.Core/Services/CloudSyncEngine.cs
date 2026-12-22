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

        var events = await _db.GetDueCloudEventsAsync(environment, accountId, now, 50, ct);
        int acknowledgedCount = 0;
        long acknowledgedSeconds = 0;
        int blockedCount = 0;
        if (events.Count > 0)
        {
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
                acknowledgedCount = response.Results.Count;
                acknowledgedSeconds = response.AcceptedSeconds;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (CloudApiException ex) when (CloudAccountStatuses.TryMapApiErrorCode(ex.ErrorCode, out string syncStatus, out _))
            {
                await SetStateAsync(environment, accountId, syncStatus, previousState?.LastSuccessfulSyncAt, ex.ErrorCode, ct);
                return new CloudSyncResult(0, 0, blockedCount);
            }
            catch (CloudApiException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                await SetStateAsync(environment, accountId, CloudAccountStatuses.ReauthenticationRequired, previousState?.LastSuccessfulSyncAt, ex.ErrorCode, ct);
                throw new CloudAuthenticationException($"Cloud device authentication failed ({ex.ErrorCode}).");
            }
            catch (CloudAuthenticationException)
            {
                await SetStateAsync(environment, accountId, CloudAccountStatuses.ReauthenticationRequired, previousState?.LastSuccessfulSyncAt, "authentication_required", ct);
                throw;
            }
            catch (Exception ex) when (IsPermanentEventFailure(ex))
            {
                string code = ex is CloudApiException apiError ? apiError.ErrorCode : "invalid_event";
                foreach (var item in events)
                {
                    await _db.RecordCloudEventFailureAsync(item.EventId, item.AttemptCount + 1, null, code, blocked: true, ct);
                    blockedCount++;
                }
                await SetStateAsync(environment, accountId, "events-blocked", previousState?.LastSuccessfulSyncAt, code, ct);
                return new CloudSyncResult(0, 0, blockedCount);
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
                await SetStateAsync(environment, accountId, "retrying", previousState?.LastSuccessfulSyncAt, GetErrorCode(ex), ct);
                return new CloudSyncResult(0, 0, 0);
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
            await SetStateAsync(environment, accountId, syncStatus, previousState?.LastSuccessfulSyncAt, ex.ErrorCode, ct);
        }
        catch (CloudApiException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            await SetStateAsync(environment, accountId, CloudAccountStatuses.ReauthenticationRequired, previousState?.LastSuccessfulSyncAt, ex.ErrorCode, ct);
        }
        catch (CloudAuthenticationException)
        {
            await SetStateAsync(environment, accountId, CloudAccountStatuses.ReauthenticationRequired, previousState?.LastSuccessfulSyncAt, "authentication_required", ct);
        }
        catch (Exception ex) when (IsRetryable(ex))
        {
            await SetStateAsync(environment, accountId, "totals-stale", previousState?.LastSuccessfulSyncAt, GetErrorCode(ex), ct);
        }

        return new CloudSyncResult(acknowledgedCount, acknowledgedSeconds, blockedCount);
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
        do
        {
            var page = await auth.GetPlaytimeAsync(account, 100, cursor, ct);
            var response = page.Value ?? throw new JsonException("Cloud playtime totals response was empty.");
            totals.AddRange(response.Totals.Select(item => new CloudTotalRecord(
                account.Environment,
                account.AccountId,
                item.UniverseId,
                item.TotalSeconds,
                item.FirstPlayedAt?.ToUnixTimeSeconds(),
                item.LastPlayedAt?.ToUnixTimeSeconds(),
                item.UpdatedAt.ToUnixTimeSeconds(),
                now)));
            cursor = response.NextCursor;
            if (cursor.HasValue && !cursors.Add(cursor.Value))
                throw new JsonException("Cloud playtime pagination repeated a cursor.");
        }
        while (cursor.HasValue);

        await _db.ReplaceCloudTotalsAsync(account.Environment, account.AccountId, totals, ct);
    }

    private async Task SetStateAsync(string environment, string accountId, string status, long? lastSuccess, string? error, CancellationToken ct)
    {
        var previous = await _db.GetCloudSyncStateAsync(environment, accountId, ct);
        await _db.SetCloudSyncStateAsync(new CloudSyncStateRecord(
            environment, accountId, lastSuccess ?? previous?.LastSuccessfulSyncAt,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), status, error), ct);
    }

    private static void ValidateAcknowledgement(List<CloudOutboxEvent> sent, CloudPlaytimeEventsResponse response)
    {
        if (response.Results.Count != sent.Count)
            throw new JsonException("Cloud acknowledgement did not include every submitted event.");
        var expected = sent.ToDictionary(item => item.EventId, StringComparer.Ordinal);
        var received = new HashSet<string>(StringComparer.Ordinal);
        int accepted = 0;
        int duplicates = 0;
        long acceptedSeconds = 0;
        foreach (var result in response.Results)
        {
            if (!expected.TryGetValue(result.EventId, out var item) || !received.Add(result.EventId))
                throw new JsonException("Cloud acknowledgement included an unknown or duplicate event ID.");
            if (string.Equals(result.Status, "accepted", StringComparison.Ordinal))
            {
                accepted++;
                acceptedSeconds += item.Seconds;
            }
            else if (string.Equals(result.Status, "duplicate", StringComparison.Ordinal))
            {
                duplicates++;
            }
            else
            {
                throw new JsonException("Cloud acknowledgement returned an unknown status.");
            }
        }
        if (accepted != response.Accepted || duplicates != response.Duplicates || acceptedSeconds != response.AcceptedSeconds)
            throw new JsonException("Cloud acknowledgement summary did not match its event results.");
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
        => ex is CloudApiException api
            && (api.StatusCode == HttpStatusCode.BadRequest
                || api.StatusCode == HttpStatusCode.RequestEntityTooLarge
                || api.StatusCode == HttpStatusCode.UnsupportedMediaType);

    private static bool IsRetryable(Exception ex)
    {
        if (ex is CloudApiException api && api.StatusCode is HttpStatusCode status)
            return (int)status >= 500 || status == HttpStatusCode.RequestTimeout || status == HttpStatusCode.TooManyRequests;
        if (ex is HttpRequestException requestError)
            return requestError.StatusCode == null;
        return ex is TaskCanceledException or IOException or JsonException;
    }

    private static string GetErrorCode(Exception ex)
        => ex is CloudApiException api ? api.ErrorCode : ex is CloudAuthenticationException ? "authentication_required" : "network_error";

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
        try { StopAsync().GetAwaiter().GetResult(); }
        finally
        {
            _disposed = true;
            _stop.Dispose();
            _syncLock.Dispose();
        }
    }
}
