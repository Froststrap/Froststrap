// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Net;
using System.Net.Http;
using Froststrap.Localisation;
using Froststrap.Services;

namespace Froststrap.Tests;

public sealed class CloudAccountStatusTests
{
    [Theory]
    [InlineData("account_suspended", nameof(CloudAccountStatus.Suspended), CloudAccountStatuses.Suspended)]
    [InlineData("account_deleted", nameof(CloudAccountStatus.DeletionPending), CloudAccountStatuses.DeletionPending)]
    public void ApiStatusErrorCodes_MapToDistinctAccountStates(
        string errorCode,
        string expectedStatusName,
        string expectedSyncStatus)
    {
        CloudAccountStatuses.TryMapApiErrorCode(errorCode, out string syncStatus, out CloudAccountStatus status)
            .Should().BeTrue();

        status.ToString().Should().Be(expectedStatusName);
        syncStatus.Should().Be(expectedSyncStatus);
    }

    [Fact]
    public void UnknownOrNonAccountErrors_AreNotMappedAsAccountStatus()
    {
        CloudAccountStatuses.TryMapApiErrorCode("invalid_request", out _, out _).Should().BeFalse();
        CloudAccountStatuses.TryMapApiErrorCode("rate_limited", out _, out _).Should().BeFalse();
        CloudAccountStatuses.TryMapApiErrorCode(null, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void SyncStates_MapToUiStates()
    {
        CloudAccountStatuses.FromSyncState(null, hasAccount: false).Should().Be(CloudAccountStatus.NotLinked);
        CloudAccountStatuses.FromSyncState(null, hasAccount: true).Should().Be(CloudAccountStatus.Active);
        CloudAccountStatuses.FromSyncState(State("account-suspended"), true).Should().Be(CloudAccountStatus.Suspended);
        CloudAccountStatuses.FromSyncState(State("account-deleted"), true).Should().Be(CloudAccountStatus.DeletionPending);
        CloudAccountStatuses.FromSyncState(State("reauth-required", "refresh_token_reuse"), true).Should().Be(CloudAccountStatus.SessionExpired);
        CloudAccountStatuses.FromSyncState(State("retrying", "network_error"), true).Should().Be(CloudAccountStatus.Unavailable);
    }

    [Fact]
    public void Exceptions_AreClassifiedUsingStatusCodesAndApiErrorCodes()
    {
        CloudAccountStatuses.FromException(Api(HttpStatusCode.Forbidden, "account_suspended"))
            .Should().Be(CloudAccountStatus.Suspended);
        CloudAccountStatuses.FromException(Api(HttpStatusCode.Forbidden, "account_deleted"))
            .Should().Be(CloudAccountStatus.DeletionPending);
        CloudAccountStatuses.FromException(Api(HttpStatusCode.Unauthorized, "token_expired"))
            .Should().Be(CloudAccountStatus.SessionExpired);
        CloudAccountStatuses.FromException(Api(HttpStatusCode.ServiceUnavailable, "service_unavailable"))
            .Should().Be(CloudAccountStatus.Unavailable);
        CloudAccountStatuses.FromException(new CloudAuthenticationException("expired"))
            .Should().Be(CloudAccountStatus.SessionExpired);
        CloudAccountStatuses.FromException(new HttpRequestException("offline"))
            .Should().Be(CloudAccountStatus.Unavailable);
    }

    [Fact]
    public void OnlyTerminalErrors_ArePersistedAndBlockedFromRetry()
    {
        CloudAccountStatuses.TryGetPersistedStatusForException(
            Api(HttpStatusCode.Forbidden, "account_suspended"), out string suspended).Should().BeTrue();
        suspended.Should().Be(CloudAccountStatuses.Suspended);
        CloudAccountStatuses.TryGetPersistedStatusForException(
            Api(HttpStatusCode.Unauthorized, "token_expired"), out string reauth).Should().BeTrue();
        reauth.Should().Be(CloudAccountStatuses.ReauthenticationRequired);
        CloudAccountStatuses.TryGetPersistedStatusForException(new HttpRequestException("offline"), out _).Should().BeFalse();

        CloudAccountStatuses.IsTerminalSyncStatus(CloudAccountStatuses.Suspended).Should().BeTrue();
        CloudAccountStatuses.IsTerminalSyncStatus(CloudAccountStatuses.DeletionPending).Should().BeTrue();
        CloudAccountStatuses.IsTerminalSyncStatus(CloudAccountStatuses.ReauthenticationRequired).Should().BeTrue();
        CloudAccountStatuses.IsTerminalSyncStatus("retrying").Should().BeFalse();
    }

    [Fact]
    public void AccountPresentation_UsesDistinctMeaningfulLabelsAndMessages()
    {
        var statuses = Enum.GetValues<CloudAccountStatus>();
        var titles = statuses.Select(CloudAccountPresentation.Title).ToList();
        var messages = statuses.Select(CloudAccountPresentation.Message).ToList();

        titles.Should().OnlyHaveUniqueItems().And.OnlyContain(text => !string.IsNullOrWhiteSpace(text));
        messages.Should().OnlyHaveUniqueItems().And.OnlyContain(text => !string.IsNullOrWhiteSpace(text));
        CloudAccountPresentation.Title(CloudAccountStatus.Active).Should().Be("Active");
        CloudAccountPresentation.Message(CloudAccountStatus.Active).Should().Be("Your playtime is syncing normally.");
        CloudAccountPresentation.Message(CloudAccountStatus.DeletionPending).Should().Contain("30-day");
        CloudAccountPresentation.Message(CloudAccountStatus.Suspended).Should().Contain("suspended");
        CloudAccountPresentation.Message(CloudAccountStatus.SessionExpired).Should().Contain("expired");
        CloudAccountPresentation.Message(CloudAccountStatus.Unavailable).Should().Contain("can't be reached");
    }

    [Fact]
    public void AccountIdMasking_ShowsOnlySuffix()
    {
        CloudAccountPresentation.MaskAccountId("12345678-90AB-CDEF-1234-567890ABCDEF").Should().Be("••••••••••••CDEF");
        CloudAccountPresentation.MaskAccountId(null).Should().Be("—");
    }

    [Fact]
    public void DeviceCountAndRelativeTimeFormatting_HandlesEdgeCases()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

        CloudAccountPresentation.LinkedDeviceCount(0).Should().Be("0 devices");
        CloudAccountPresentation.LinkedDeviceCount(1).Should().Be("1 device");
        CloudAccountPresentation.LinkedDeviceCount(2).Should().Be("2 devices");
        CloudAccountPresentation.RelativeTime(now.AddSeconds(-10), now).Should().Be("just now");
        CloudAccountPresentation.RelativeTime(now.AddMinutes(-5), now).Should().Be("5 minutes ago");
        CloudAccountPresentation.RelativeTime(now.AddHours(-2), now).Should().Be("2 hours ago");
        CloudAccountPresentation.RelativeTime(now.AddDays(-3), now).Should().Be("3 days ago");
        CloudAccountPresentation.LastSuccessfulSync(null, now).Should().Be("Never");
        CloudAccountPresentation.LastSuccessfulSync(now.AddMinutes(-5).ToUnixTimeSeconds(), now).Should().Be("5 minutes ago");
    }

    [Fact]
    public void ErrorMessages_AreUserFriendlyForKnownApiAndNetworkFailures()
    {
        CloudErrorMessages.Describe(Api(HttpStatusCode.NotFound, "device_not_found"))
            .Should().Be(Strings.Menu_Integrations_Cloud_Error_DeviceNotFound);
        CloudErrorMessages.Describe(Api(HttpStatusCode.Forbidden, "account_suspended"))
            .Should().Be(Strings.Menu_Integrations_Cloud_Error_Suspended);
        CloudErrorMessages.Describe(Api(HttpStatusCode.Forbidden, "account_deleted"))
            .Should().Be(Strings.Menu_Integrations_Cloud_Error_Deleted);
        CloudErrorMessages.Describe(Api(HttpStatusCode.TooManyRequests, "rate_limited"))
            .Should().Be(Strings.Menu_Integrations_Cloud_Error_RateLimited);
        CloudErrorMessages.Describe(Api(HttpStatusCode.Conflict, "roblox_already_linked"))
            .Should().Be(Strings.Menu_Integrations_Cloud_OAuthAlreadyLinked);
        CloudErrorMessages.Describe(Api(HttpStatusCode.BadRequest, "state_expired"))
            .Should().Be(Strings.Menu_Integrations_Cloud_OAuthStateExpired);
        CloudErrorMessages.Describe(new CloudRobloxLinkException("roblox_identity_linked"))
            .Should().Be(Strings.Menu_Integrations_Cloud_OAuthIdentityLinked);
        CloudErrorMessages.Describe(new CloudRobloxLinkException("roblox_token_exchange_failed"))
            .Should().Contain("roblox_token_exchange_failed");
        CloudErrorMessages.Describe(new HttpRequestException("offline"))
            .Should().Be(Strings.Menu_Integrations_Cloud_Error_Network);
    }

    private static CloudSyncStateRecord State(string status, string? error = null)
        => new("staging", "account-id", null, 1, status, error);

    private static CloudApiException Api(HttpStatusCode status, string code)
        => new(status, code, "Message", "request-id", new CloudRateLimitInfo(null, null, null, null));
}
