// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Froststrap.Services;

internal interface ICloudCredentialStore
{
    Task<CloudTokenSet?> GetAsync(string environment, string accountId, string deviceId, CancellationToken ct = default);
    Task StoreAsync(string environment, string accountId, string deviceId, CloudTokenSet tokens, CancellationToken ct = default);
    Task DeleteAsync(string environment, string accountId, string deviceId, CancellationToken ct = default);
}

[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal Cloud auth failure has one safe message-only constructor.")]
internal sealed class CloudAuthenticationException(string message) : Exception(message);

internal sealed class CloudAuthService
{
    // The server repeats its answer to a refresh for 30 seconds, in case the first
    // response was lost. After that, the old token ends the login. These limits keep
    // every attempt inside that window.
    private const int MaxRefreshAttempts = 3;
    private static readonly TimeSpan RefreshAttemptTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RefreshRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RefreshCancelGrace = TimeSpan.FromSeconds(2);

    private readonly PlaytimeDb _db;
    private readonly CloudApiClient _api;
    private readonly ICloudCredentialStore _credentials;
    private readonly TimeSpan _refreshAttemptTimeout;
    private readonly TimeSpan _refreshRetryDelay;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _refreshLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _credentialFailures = new(StringComparer.Ordinal);

    // In-memory tracking of active Roblox OAuth transactions.
    // Keyed by state parameter; values disposed on completion/failure/cancellation.
    private readonly ConcurrentDictionary<string, CloudStartRobloxOAuthResponse> _oauthTransactions = new(StringComparer.Ordinal);

    public CloudAuthService(
        PlaytimeDb db,
        CloudApiClient api,
        ICloudCredentialStore credentials,
        TimeSpan? refreshAttemptTimeout = null,
        TimeSpan? refreshRetryDelay = null)
    {
        _refreshAttemptTimeout = refreshAttemptTimeout ?? RefreshAttemptTimeout;
        _refreshRetryDelay = refreshRetryDelay ?? RefreshRetryDelay;
        _db = db;
        _api = api;
        _credentials = credentials;
    }

    public async Task<CloudAccountRecord> RegisterDeviceAsync(
        CloudEnvironment environment,
        CloudRegisterRequest request,
        CancellationToken ct = default)
    {
        ValidateRegisterRequest(request);
        if (environment != _api.Environment)
            throw new ArgumentException("Cloud environment does not match the configured API client.", nameof(environment));

        var result = await _api.RegisterDeviceAsync(request, ct);
        var response = result.Value ?? throw new JsonException("Cloud registration response was empty.");
        var account = new CloudAccountRecord(
            EnvironmentName(environment), response.AccountId, response.DeviceId,
            response.Account.RobloxUserId, response.Device.Name, response.Device.Platform,
            response.Device.AppVersion ?? string.Empty, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        ValidateTokenResponse(response.Tokens);
        await _db.SaveCloudAccountAsync(account, ct);
        await _credentials.StoreAsync(environment: account.Environment, account.AccountId, account.DeviceId,
            ToTokenSet(response.Tokens), ct);
        _credentialFailures.TryRemove(CredentialKey(account), out _);
        return account;
    }

    public Task<CloudApiResult<CloudPlaytimeEventsResponse>> UploadEventsAsync(CloudAccountRecord account, IReadOnlyList<CloudPlaytimeEventRequest> events, CancellationToken ct = default)
        => SendAuthenticatedAsync(account, token => _api.UploadEventsAsync(token, events, ct), ct);

    public Task<CloudApiResult<CloudPlaytimeTotalsResponse>> GetPlaytimeAsync(CloudAccountRecord account, int limit, long? cursor, CancellationToken ct = default)
        => SendAuthenticatedAsync(account, token => _api.GetPlaytimeAsync(token, limit, cursor, ct), ct);

    public Task<CloudApiResult<CloudLinkCodeResponse>> CreateLinkCodeAsync(CloudAccountRecord account, CancellationToken ct = default)
        => SendAuthenticatedAsync(account, token => _api.CreateLinkCodeAsync(token, ct), ct);

    public Task<CloudApiResult<CloudDevicesResponse>> GetDevicesAsync(CloudAccountRecord account, CancellationToken ct = default)
        => SendAuthenticatedAsync(account, token => _api.GetDevicesAsync(token, ct), ct);

    public async Task RevokeDeviceAsync(CloudAccountRecord account, string deviceId, CancellationToken ct = default)
    {
        await SendAuthenticatedAsync(account, token => _api.RevokeDeviceAsync(token, deviceId, ct), ct);
        if (string.Equals(deviceId, account.DeviceId, StringComparison.Ordinal))
        {
            try
            {
                await _credentials.DeleteAsync(account.Environment, account.AccountId, account.DeviceId, ct);
            }
            catch
            {
                _credentialFailures.TryAdd(CredentialKey(account), 0);
                await MarkReauthenticationRequiredAsync(account, "credential_cleanup_failed", ct);
                throw new CloudAuthenticationException("Device was revoked, but local credential cleanup failed.");
            }
            await MarkReauthenticationRequiredAsync(account, "device_revoked", ct);
        }
    }

    public async Task LogoutAsync(CloudAccountRecord account, CancellationToken ct = default)
    {
        await SendAuthenticatedAsync(account, token => _api.LogoutAsync(token, ct), ct);
        try
        {
            await _credentials.DeleteAsync(account.Environment, account.AccountId, account.DeviceId, ct);
        }
        catch
        {
            _credentialFailures.TryAdd(CredentialKey(account), 0);
            await MarkReauthenticationRequiredAsync(account, "credential_cleanup_failed", ct);
            throw new CloudAuthenticationException("Cloud session was revoked, but local credential cleanup failed.");
        }
    }

    /// <summary>
    /// Starts a new Roblox OAuth linking flow.
    /// </summary>
    public async Task<CloudStartRobloxOAuthResponse> StartRobloxOAuthAsync(CancellationToken ct = default)
    {
        if (!_oauthTransactions.IsEmpty)
        {
            var existingState = _oauthTransactions.Keys.First();
            throw new CloudAuthenticationException($"A Roblox linking flow is already in progress (state: {existingState}).");
        }

        var result = await _api.StartRobloxOAuthAsync(ct);
        var response = result.Value ?? throw new JsonException("Cloud API returned empty StartRobloxOAuth response.");

        // Store the transaction state in memory only.
        _oauthTransactions[response.State] = response;

        return response;
    }

    /// <summary>
    /// Polls the completion endpoint for a Roblox OAuth transaction.
    /// </summary>
    /// <param name="state">The transaction state from StartRobloxOAuth.</param>
    /// <param name="ct">Cancellation token; the polling loop respects this.</param>
    /// <returns>The completion result, or null if the transaction was cancelled/expired.</returns>
    public async Task<CloudCompleteRobloxOAuthResponse?> PollRobloxOAuthCompletionAsync(string state, CancellationToken ct)
    {
        if (!_oauthTransactions.ContainsKey(state))
        {
            return null;
        }

        for (int attempt = 0; attempt < 60; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var result = await _api.CompleteRobloxOAuthAsync(state, ct);
                return result.Value;
            }
            catch (CloudApiException ex) when (ex.ErrorCode == CloudRobloxApiError.StateExpired
                                                || ex.ErrorCode == CloudRobloxApiError.Forbidden
                                                || ex.ErrorCode == CloudRobloxApiError.InvalidState
                                                || ex.ErrorCode == CloudRobloxApiError.RateLimited)
            {
                // Terminal error - stop polling.
                return new CloudCompleteRobloxOAuthResponse(
                    Status: ex.ErrorCode,
                    Identity: null,
                    ErrorCode: ex.ErrorCode
                );
            }
            catch (CloudApiException)
            {
                // Non-terminal error or unknown error; retry.
                await Task.Delay(2000, ct);
            }
            catch (Exception)
            {
                // Unexpected error; stop polling.
                return null;
            }
        }

        // Max attempts reached - stop polling.
        return new CloudCompleteRobloxOAuthResponse(
            Status: CloudRobloxApiError.RateLimited,
            Identity: null,
            ErrorCode: CloudRobloxApiError.RateLimited
        );
    }

    /// <summary>
    /// Retrieves the verified linked Roblox identity for a given state.
    /// </summary>
    public async Task<CloudRobloxOAuthStatusResponse> GetRobloxOAuthStatusAsync(string state, CancellationToken ct = default)
    {
        var result = await _api.GetRobloxOAuthStatusAsync(ct);
        var response = result.Value ?? throw new JsonException("Cloud API returned empty GetRobloxOAuthStatus response.");

        // Remove the transaction state now that we've retrieved the status.
        _oauthTransactions.TryRemove(state, out _);

        return response;
    }

    /// <summary>
    /// Revokes a previously linked Roblox OAuth connection.
    /// </summary>
    public async Task RevokeRobloxLinkAsync(string? state, CancellationToken ct = default)
    {
        // Clear the in-memory OAuth transaction state.
        if (state is not null)
        {
            _oauthTransactions.TryRemove(state, out _);
        }

        // Call the server-side revocation endpoint.
        var result = await _api.DeleteRobloxOAuthAsync(ct);
        // Server response is ignored; state is cleared in memory regardless.
    }

    public async Task<CloudApiResult<T>> SendAuthenticatedAsync<T>(
        CloudAccountRecord account,
        Func<string, Task<CloudApiResult<T>>> send,
        CancellationToken ct = default)
    {
        var tokens = await GetTokensAsync(account, ct)
            ?? throw new CloudAuthenticationException("Cloud credentials are unavailable. Register or link this device again.");
        try
        {
            return await send(tokens.AccessToken);
        }
        catch (CloudApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            var refreshed = await RefreshOnceAsync(account, tokens, ct);
            return await send(refreshed.AccessToken);
        }
    }

    public async Task<CloudTokenSet?> GetTokensAsync(CloudAccountRecord account, CancellationToken ct = default)
    {
        if (_credentialFailures.ContainsKey(CredentialKey(account))) return null;
        var state = await _db.GetCloudSyncStateAsync(account.Environment, account.AccountId, ct);
        if (string.Equals(state?.Status, CloudAccountStatuses.ReauthenticationRequired, StringComparison.Ordinal)) return null;
        return await _credentials.GetAsync(account.Environment, account.AccountId, account.DeviceId, ct);
    }

    public async Task<CloudTokenSet> RefreshOnceAsync(CloudAccountRecord account, CloudTokenSet usedTokens, CancellationToken ct = default)
    {
        string lockKey = $"{account.Environment}:{account.AccountId}:{account.DeviceId}";
        var semaphore = _refreshLocks.GetOrAdd(lockKey, static _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct);
        try
        {
            var current = await GetTokensAsync(account, ct);
            if (current is null)
                throw new CloudAuthenticationException("Cloud credentials are unavailable. Register or link this device again.");

            if (!string.Equals(current.RefreshToken, usedTokens.RefreshToken, StringComparison.Ordinal)
                && current.AccessTokenExpiresAt > DateTimeOffset.UtcNow)
                return current;

            CloudApiResult<CloudRefreshResponse> result;
            try
            {
                result = await RefreshWithRetryAsync(current.RefreshToken, ct);
            }
            catch (CloudApiException ex) when (CloudAccountStatuses.TryMapApiErrorCode(ex.ErrorCode, out string syncStatus, out _))
            {
                await MarkSyncStateAsync(account, syncStatus, ex.ErrorCode, ct);
                throw;
            }
            catch (CloudApiException ex) when (IsRefreshRejected(ex))
            {
                await InvalidateCredentialsAfterRefreshFailureAsync(account, ex.ErrorCode, ct);
                throw new CloudAuthenticationException($"Cloud refresh failed ({ex.ErrorCode}). Link this device again.");
            }

            // The old token is already replaced on the server, so the new one must be
            // saved even if the caller has given up.
            ct = CancellationToken.None;

            var response = result.Value ?? throw new JsonException("Cloud refresh response was empty.");
            if (!string.Equals(response.AccountId, account.AccountId, StringComparison.Ordinal)
                || !string.Equals(response.DeviceId, account.DeviceId, StringComparison.Ordinal))
                throw new JsonException("Cloud refresh response identity did not match the stored account and device.");
            ValidateTokenResponse(response.Tokens);
            var rotated = ToTokenSet(response.Tokens);
            // Persist the rotated pair before it is used.
            try
            {
                await _credentials.StoreAsync(account.Environment, account.AccountId, account.DeviceId, rotated, ct);
            }
            catch
            {
                _credentialFailures.TryAdd(CredentialKey(account), 0);
                try { await _credentials.DeleteAsync(account.Environment, account.AccountId, account.DeviceId, ct); } catch { }
                await MarkReauthenticationRequiredAsync(account, "token_storage_failed", ct);
                throw new CloudAuthenticationException("Rotated Cloud credentials could not be saved securely. Link this device again.");
            }
            return rotated;
        }
        finally
        {
            semaphore.Release();
        }
    }

    private async Task<CloudApiResult<CloudRefreshResponse>> RefreshWithRetryAsync(string refreshToken, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var timeout = new CancellationTokenSource(_refreshAttemptTimeout);
            // Give a request that is already on its way a moment to finish, because
            // dropping its response can lose the login.
            using var onCancel = ct.Register(() => timeout.CancelAfter(RefreshCancelGrace));
            try
            {
                return await _api.RefreshAsync(refreshToken, timeout.Token);
            }
            catch (Exception ex) when (attempt < MaxRefreshAttempts && MayHaveLostRefreshResponse(ex))
            {
                await Task.Delay(_refreshRetryDelay * attempt, ct);
            }
            catch (Exception ex) when (ex is OperationCanceledException or JsonException or IOException)
            {
                ct.ThrowIfCancellationRequested();
                throw new HttpRequestException("Cloud refresh response was not received.", ex);
            }
        }
    }

    private static bool MayHaveLostRefreshResponse(Exception ex) => ex switch
    {
        CloudApiException api => (int?)api.StatusCode >= 500 || api.StatusCode == HttpStatusCode.RequestTimeout,
        // The request never reached the server.
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError } => false,
        HttpRequestException or OperationCanceledException or JsonException or IOException => true,
        _ => false
    };

    // Only the API itself can say that a login is over.
    private static bool IsRefreshRejected(CloudApiException ex)
        => ex.IsFromApi
            && (int?)ex.StatusCode is >= 400 and < 500
            && ex.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests);

    private Task MarkReauthenticationRequiredAsync(CloudAccountRecord account, string errorCode, CancellationToken ct)
        => MarkSyncStateAsync(account, CloudAccountStatuses.ReauthenticationRequired, errorCode, ct);

    private async Task MarkSyncStateAsync(CloudAccountRecord account, string status, string errorCode, CancellationToken ct)
    {
        var previous = await _db.GetCloudSyncStateAsync(account.Environment, account.AccountId, ct);
        await _db.SetCloudSyncStateAsync(new CloudSyncStateRecord(
            account.Environment, account.AccountId, previous?.LastSuccessfulSyncAt,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), status, errorCode), ct);
    }

    private async Task InvalidateCredentialsAfterRefreshFailureAsync(CloudAccountRecord account, string errorCode, CancellationToken ct)
    {
        _credentialFailures.TryAdd(CredentialKey(account), 0);
        try { await _credentials.DeleteAsync(account.Environment, account.AccountId, account.DeviceId, ct); } catch { }
        await MarkReauthenticationRequiredAsync(account, errorCode, ct);
    }

    private static string CredentialKey(CloudAccountRecord account)
        => $"{account.Environment}:{account.AccountId}:{account.DeviceId}";

    private static void ValidateRegisterRequest(CloudRegisterRequest request)
    {
        if (string.IsNullOrEmpty(request.DeviceName) || request.DeviceName.Length > 64 || request.DeviceName.Any(char.IsControl))
            throw new ArgumentException("Device name must contain 1–64 non-control characters.", nameof(request));
        if (string.IsNullOrEmpty(request.Platform) || request.Platform.Length > 32
            || request.Platform.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            throw new ArgumentException("Platform must contain 1–32 letters, digits, dots, underscores, or hyphens.", nameof(request));
        if (request.AppVersion is { } appVersion
            && (appVersion.Length is < 1 or > 32 || appVersion.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '+' or '-'))))
            throw new ArgumentException("App version contains invalid characters or length.", nameof(request));
        if (request.RobloxUserId is { } robloxUserId
            && (robloxUserId.Length is < 1 or > 20 || robloxUserId.Any(c => !char.IsAsciiDigit(c))))
            throw new ArgumentException("Roblox user ID must contain 1–20 digits.", nameof(request));
        if (!string.IsNullOrEmpty(request.LinkCode) && !string.IsNullOrEmpty(request.RobloxUserId))
            throw new ArgumentException("Roblox user ID cannot be combined with a link code.", nameof(request));
    }

    private static void ValidateTokenResponse(CloudTokensResponse tokens)
    {
        if (!string.Equals(tokens.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(tokens.AccessToken)
            || string.IsNullOrWhiteSpace(tokens.RefreshToken)
            // Not compared with the local clock, which may be wrong.
            || tokens.AccessTokenExpiresAt == default
            || tokens.RefreshTokenExpiresAt == default)
            throw new JsonException("Cloud API returned invalid token metadata.");
    }

    private static CloudTokenSet ToTokenSet(CloudTokensResponse tokens)
        => new(tokens.AccessToken, tokens.AccessTokenExpiresAt, tokens.RefreshToken, tokens.RefreshTokenExpiresAt);

    internal static string EnvironmentName(CloudEnvironment environment)
        => environment == CloudEnvironment.Staging ? "staging" : "production";
}
