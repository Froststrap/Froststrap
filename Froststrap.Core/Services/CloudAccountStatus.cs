// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Services;

internal enum CloudAccountStatus
{
    NotLinked,
    Active,
    Suspended,
    DeletionPending,
    SessionExpired,
    Unavailable
}

internal static class CloudAccountStatuses
{
    public const string Suspended = "account-suspended";
    public const string DeletionPending = "account-deleted";
    public const string ReauthenticationRequired = "reauth-required";
    public const string Failed = "failed";

    public static bool IsTerminalSyncStatus(string? status)
        => string.Equals(status, Suspended, StringComparison.Ordinal)
            || string.Equals(status, DeletionPending, StringComparison.Ordinal)
            || string.Equals(status, ReauthenticationRequired, StringComparison.Ordinal);

    public static bool TryMapApiErrorCode(string? errorCode, out string syncStatus, out CloudAccountStatus status)
    {
        if (string.Equals(errorCode, "account_suspended", StringComparison.Ordinal))
        {
            syncStatus = Suspended;
            status = CloudAccountStatus.Suspended;
            return true;
        }

        if (string.Equals(errorCode, "account_deleted", StringComparison.Ordinal))
        {
            syncStatus = DeletionPending;
            status = CloudAccountStatus.DeletionPending;
            return true;
        }

        syncStatus = string.Empty;
        status = CloudAccountStatus.Active;
        return false;
    }

    public static CloudAccountStatus FromSyncState(CloudSyncStateRecord? state, bool hasAccount)
    {
        if (!hasAccount)
            return CloudAccountStatus.NotLinked;

        return state?.Status switch
        {
            Suspended => CloudAccountStatus.Suspended,
            DeletionPending => CloudAccountStatus.DeletionPending,
            ReauthenticationRequired => CloudAccountStatus.SessionExpired,
            "retrying" or "totals-stale" when IsAvailabilityErrorCode(state.LastErrorCode)
                => CloudAccountStatus.Unavailable,
            _ => CloudAccountStatus.Active
        };
    }

    private static bool IsAvailabilityErrorCode(string? errorCode)
        => string.Equals(errorCode, "network_error", StringComparison.Ordinal)
            || string.Equals(errorCode, "protocol_error", StringComparison.Ordinal);

    public static CloudAccountStatus FromException(Exception exception)
    {
        if (exception is CloudApiException apiError)
        {
            if (TryMapApiErrorCode(apiError.ErrorCode, out _, out CloudAccountStatus mapped))
                return mapped;
            return apiError is { IsFromApi: true, StatusCode: HttpStatusCode.Unauthorized }
                ? CloudAccountStatus.SessionExpired
                : CloudAccountStatus.Unavailable;
        }

        return exception is CloudAuthenticationException
            ? CloudAccountStatus.SessionExpired
            : CloudAccountStatus.Unavailable;
    }

    public static bool TryGetPersistedStatusForException(Exception exception, out string status)
    {
        if (exception is CloudApiException apiError && TryMapApiErrorCode(apiError.ErrorCode, out status, out _))
            return true;

        if (exception is CloudApiException { IsFromApi: true, StatusCode: HttpStatusCode.Unauthorized }
            || exception is CloudAuthenticationException)
        {
            status = ReauthenticationRequired;
            return true;
        }

        status = string.Empty;
        return false;
    }

    public static string? ErrorCodeForException(Exception exception)
        => exception switch
        {
            CloudApiException apiError => apiError.ErrorCode,
            CloudAuthenticationException => "authentication_required",
            HttpRequestException => "network_error",
            TaskCanceledException or TimeoutException or IOException => "network_error",
            _ => null
        };
}
