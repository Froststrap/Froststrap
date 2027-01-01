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

[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal Roblox linking failure always carries the API error code.")]
internal sealed class CloudRobloxLinkException(string errorCode) : Exception($"Roblox linking failed ({errorCode}).")
{
    public string ErrorCode { get; } = errorCode;
}

internal sealed class CloudAuthService
{
    private readonly PlaytimeDb _db;
    private readonly CloudApiClient _api;
    private readonly ICloudCredentialStore _credentials;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _refreshLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _credentialFailures = new(StringComparer.Ordinal);

    public CloudAuthService(PlaytimeDb db, CloudApiClient api, ICloudCredentialStore credentials)
    {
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

    // The server allows 30 checks per minute and keeps a link open for 10 minutes.
    internal TimeSpan RobloxPollInterval { get; init; } = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RobloxLinkMaxWait = TimeSpan.FromMinutes(11);

    public async Task<CloudRobloxOAuthStatusResponse> GetRobloxLinkAsync(CloudAccountRecord account, CancellationToken ct = default)
    {
        var result = await SendAuthenticatedAsync(account, token => _api.GetRobloxOAuthStatusAsync(token, ct), ct);
        return result.Value ?? throw new JsonException("Cloud API returned an empty Roblox status response.");
    }

    /// <summary>
    /// Links a Roblox account to a Cloud account. The user signs in to Roblox in their
    /// browser, so this only returns once they finish, the link expires, or
    /// <paramref name="ct"/> is cancelled.
    /// </summary>
    /// <param name="account">The Cloud account to link.</param>
    /// <param name="openBrowser">Opens the sign-in page in the user's browser.</param>
    /// <param name="ct">Stops waiting for the user.</param>
    public async Task<CloudRobloxOAuthStatusResponse> LinkRobloxAsync(CloudAccountRecord account, Action<Uri> openBrowser, CancellationToken ct = default)
    {
        var started = await SendAuthenticatedAsync(account, token => _api.StartRobloxOAuthAsync(token, ct), ct);
        var link = started.Value ?? throw new JsonException("Cloud API returned an empty Roblox linking response.");

        // The system opens this, so it must be a page on the API's own site.
        if (!Uri.TryCreate(link.HandoffUrl, UriKind.Absolute, out var handoffUrl) || !_api.IsApiUrl(handoffUrl))
            throw new CloudProtocolException("Cloud API returned an unexpected Roblox sign-in address.");

        ct.ThrowIfCancellationRequested();
        openBrowser(handoffUrl);

        // The server decides when the link expires, because the local clock may be wrong.
        // This limit only matters if the server can't be reached.
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < RobloxLinkMaxWait)
        {
            await Task.Delay(RobloxPollInterval, ct);

            CloudCompleteRobloxOAuthResponse? completion;
            try
            {
                completion = (await SendAuthenticatedAsync(account, token => _api.CompleteRobloxOAuthAsync(token, link.State, ct), ct)).Value;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && IsTemporaryFailure(ex))
            {
                continue;
            }

            if (completion is not { Completed: true })
                continue;
            if (!completion.Success)
                throw new CloudRobloxLinkException(completion.Error?.Code ?? "roblox_link_failed");
            return new CloudRobloxOAuthStatusResponse(true, completion.RobloxUserId, completion.RobloxUsername);
        }

        throw new CloudRobloxLinkException(CloudRobloxApiError.StateExpired);
    }

    public async Task UnlinkRobloxAsync(CloudAccountRecord account, CancellationToken ct = default)
    {
        try
        {
            await SendAuthenticatedAsync(account, token => _api.DeleteRobloxOAuthAsync(token, ct), ct);
        }
        catch (CloudApiException ex) when (ex.ErrorCode == CloudRobloxApiError.NotLinked)
        {
            // Already unlinked, for example from another device.
        }
    }

    private static bool IsTemporaryFailure(Exception ex) => ex switch
    {
        // "http_error" means the response didn't come from the API, such as a Cloudflare block page.
        CloudApiException api => api.ErrorCode == "http_error" || (int?)api.StatusCode >= 500,
        HttpRequestException or OperationCanceledException or IOException => true,
        _ => false
    };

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
                result = await _api.RefreshAsync(current.RefreshToken, ct);
            }
            catch (CloudApiException ex) when (CloudAccountStatuses.TryMapApiErrorCode(ex.ErrorCode, out string syncStatus, out _))
            {
                await MarkSyncStateAsync(account, syncStatus, ex.ErrorCode, ct);
                throw;
            }
            catch (Exception ex) when (IsTransientRefreshFailure(ex, ct))
            {
                throw;
            }
            catch (Exception ex)
            {
                // A failed refresh response may hide a successful server-side rotation. Never reuse that token.
                string errorCode = ex is CloudApiException apiError ? apiError.ErrorCode : "refresh_result_unknown";
                await InvalidateCredentialsAfterRefreshFailureAsync(account, errorCode, ct);
                throw new CloudAuthenticationException($"Cloud refresh failed ({errorCode}). Link this device again.");
            }

            var response = result.Value ?? throw new JsonException("Cloud refresh response was empty.");
            if (!string.Equals(response.AccountId, account.AccountId, StringComparison.Ordinal)
                || !string.Equals(response.DeviceId, account.DeviceId, StringComparison.Ordinal))
                throw new JsonException("Cloud refresh response identity did not match the stored account and device.");
            ValidateTokenResponse(response.Tokens);
            var rotated = ToTokenSet(response.Tokens);
            // Persist rotated pair before retrying. Never retry a refresh token after an uncertain rotation.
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

    private static bool IsTransientRefreshFailure(Exception ex, CancellationToken ct) => ex switch
    {
        OperationCanceledException => true,
        CloudApiException api => api.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)api.StatusCode >= 500,
        HttpRequestException => true,
        _ => false
    };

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
            || tokens.AccessTokenExpiresAt <= DateTimeOffset.UtcNow
            || tokens.RefreshTokenExpiresAt <= DateTimeOffset.UtcNow)
            throw new JsonException("Cloud API returned invalid token metadata.");
    }

    private static CloudTokenSet ToTokenSet(CloudTokensResponse tokens)
        => new(tokens.AccessToken, tokens.AccessTokenExpiresAt, tokens.RefreshToken, tokens.RefreshTokenExpiresAt);

    internal static string EnvironmentName(CloudEnvironment environment)
        => environment == CloudEnvironment.Staging ? "staging" : "production";
}
