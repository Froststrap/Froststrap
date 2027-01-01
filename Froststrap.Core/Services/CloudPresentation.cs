// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Localisation;

namespace Froststrap.Services;

internal static class CloudAccountPresentation
{
    public static string Title(CloudAccountStatus status)
        => status switch
        {
            CloudAccountStatus.Active => Strings.Menu_Integrations_Cloud_Status_Active,
            CloudAccountStatus.Suspended => Strings.Menu_Integrations_Cloud_Status_Suspended,
            CloudAccountStatus.DeletionPending => Strings.Menu_Integrations_Cloud_Status_DeletionPending,
            CloudAccountStatus.SessionExpired => Strings.Menu_Integrations_Cloud_Status_SessionExpired,
            CloudAccountStatus.Unavailable => Strings.Menu_Integrations_Cloud_Status_Unavailable,
            _ => Strings.Menu_Integrations_Cloud_Status_NotLinked
        };

    public static string Message(CloudAccountStatus status)
        => status switch
        {
            CloudAccountStatus.Active => Strings.Menu_Integrations_Cloud_Message_Active,
            CloudAccountStatus.Suspended => Strings.Menu_Integrations_Cloud_Message_Suspended,
            CloudAccountStatus.DeletionPending => Strings.Menu_Integrations_Cloud_Message_DeletionPending,
            CloudAccountStatus.SessionExpired => Strings.Menu_Integrations_Cloud_Message_SessionExpired,
            CloudAccountStatus.Unavailable => Strings.Menu_Integrations_Cloud_Message_Unavailable,
            _ => Strings.Menu_Integrations_Cloud_Message_NotLinked
        };

    public static string MaskAccountId(string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return "—";

        string suffix = accountId.Length <= 4 ? accountId : accountId[^4..];
        return "••••••••••••" + suffix.ToUpperInvariant();
    }

    public static string LinkedDeviceCount(int count)
        => count == 1
            ? Strings.Menu_Integrations_Cloud_DeviceCount_One
            : string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_DeviceCount_Many, count);

    public static string RelativeTime(DateTimeOffset timestamp, DateTimeOffset? now = null)
    {
        TimeSpan elapsed = (now ?? DateTimeOffset.UtcNow) - timestamp;
        if (elapsed <= TimeSpan.FromSeconds(59))
            return Strings.Menu_Integrations_Cloud_JustNow;
        if (elapsed < TimeSpan.FromHours(1))
            return string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_MinutesAgo, Math.Max(1, (int)elapsed.TotalMinutes));
        if (elapsed < TimeSpan.FromDays(1))
            return string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_HoursAgo, Math.Max(1, (int)elapsed.TotalHours));
        return string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_DaysAgo, Math.Max(1, (int)elapsed.TotalDays));
    }

    public static string LastSuccessfulSync(long? unixSeconds, DateTimeOffset? now = null)
        => unixSeconds is long timestamp
            ? RelativeTime(DateTimeOffset.FromUnixTimeSeconds(timestamp), now)
            : Strings.Menu_Integrations_Cloud_Never;
}

internal static class CloudErrorMessages
{
    public static string Describe(Exception exception)
    {
        if (exception is CloudRobloxLinkException link)
            return DescribeRobloxError(link.ErrorCode) ?? RobloxLinkFailed(link.ErrorCode);

        if (exception is CloudApiException api)
        {
            return DescribeRobloxError(api.ErrorCode) ?? api.ErrorCode switch
            {
                "device_not_found" => Strings.Menu_Integrations_Cloud_Error_DeviceNotFound,
                "account_suspended" => Strings.Menu_Integrations_Cloud_Error_Suspended,
                "account_deleted" => Strings.Menu_Integrations_Cloud_Error_Deleted,
                "rate_limited" => Strings.Menu_Integrations_Cloud_Error_RateLimited,
                _ => string.IsNullOrWhiteSpace(api.Message) ? Strings.Menu_Integrations_Cloud_RevokeFailed : api.Message
            };
        }

        if (exception is CloudAuthenticationException)
            return Strings.Menu_Integrations_Cloud_ReauthRequired;

        if (exception is HttpRequestException or TaskCanceledException or TimeoutException or IOException)
            return Strings.Menu_Integrations_Cloud_Error_Network;

        return string.IsNullOrWhiteSpace(exception.Message)
            ? Strings.Menu_Integrations_Cloud_RevokeFailed
            : exception.Message;
    }

    private static string? DescribeRobloxError(string errorCode)
        => errorCode switch
        {
            CloudRobloxApiError.StateExpired => Strings.Menu_Integrations_Cloud_OAuthStateExpired,
            CloudRobloxApiError.InvalidState => Strings.Menu_Integrations_Cloud_OAuthInvalidState,
            CloudRobloxApiError.AccessDenied => Strings.Menu_Integrations_Cloud_OAuthCancelled,
            CloudRobloxApiError.AlreadyLinked => Strings.Menu_Integrations_Cloud_OAuthAlreadyLinked,
            CloudRobloxApiError.IdentityLinked => Strings.Menu_Integrations_Cloud_OAuthIdentityLinked,
            CloudRobloxApiError.LoginRevoked => Strings.Menu_Integrations_Cloud_ReauthRequired,
            _ => null
        };

    private static string RobloxLinkFailed(string errorCode)
        => string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_OAuthError, errorCode);
}
