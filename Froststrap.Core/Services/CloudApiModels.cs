// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Text.Json.Serialization;

namespace Froststrap.Services;

internal enum CloudEnvironment
{
    Staging,
    Production
}

internal sealed record CloudTokenSet(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt
);

internal sealed record CloudRegisterRequest(
    string DeviceName,
    string Platform,
    string? AppVersion = null,
    string? RobloxUserId = null,
    string? LinkCode = null
);

internal sealed record CloudRefreshRequest(string RefreshToken);
internal sealed record CloudLinkCodeRequest;

internal sealed record CloudTokensResponse(
    string TokenType,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt
);

internal sealed record CloudAccountResponse(string Id, string? RobloxUserId);
internal sealed record CloudRegisteredDeviceResponse(string Id, string Name, string Platform, string? AppVersion);

internal sealed record CloudRegisterResponse(
    string AccountId,
    string DeviceId,
    CloudAccountResponse Account,
    CloudRegisteredDeviceResponse Device,
    CloudTokensResponse Tokens
);

internal sealed record CloudRefreshResponse(string AccountId, string DeviceId, CloudTokensResponse Tokens);
internal sealed record CloudLinkCodeResponse(string LinkCode, DateTimeOffset ExpiresAt);

internal sealed record CloudDevicesResponse(IReadOnlyList<CloudDeviceResponse> Devices);
internal sealed record CloudDeviceResponse(
    string Id,
    string Name,
    string Platform,
    string? AppVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    bool IsCurrent
);

internal sealed record CloudPlaytimeEventRequest(
    string EventId,
    long UniverseId,
    int Seconds,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt
);

internal sealed record CloudPlaytimeEventsRequest(IReadOnlyList<CloudPlaytimeEventRequest> Events);

// Event result statuses are defined by the API contract (see backend/docs/API.md):
// accepted, partially_credited, duplicate, rejected_overlap, rejected_daily_limit.
internal static class CloudPlaytimeEventStatus
{
    public const string Accepted = "accepted";
    public const string PartiallyCredited = "partially_credited";
    public const string Duplicate = "duplicate";
    public const string RejectedOverlap = "rejected_overlap";
    public const string RejectedDailyLimit = "rejected_daily_limit";

    private static readonly HashSet<string> KnownStatuses = new(StringComparer.Ordinal)
    {
        Accepted, PartiallyCredited, Duplicate, RejectedOverlap, RejectedDailyLimit
    };

    public static bool IsKnown(string? status)
        => status is not null && KnownStatuses.Contains(status);

    public static bool IsAcceptingCredit(string status)
        => string.Equals(status, Accepted, StringComparison.Ordinal)
            || string.Equals(status, PartiallyCredited, StringComparison.Ordinal);

    public static bool IsDuplicate(string status)
        => string.Equals(status, Duplicate, StringComparison.Ordinal);
}

// Trust states and eligibility rules from the playtime totals contract.
internal static class CloudPlaytimeTrustState
{
    public const string Normal = "normal";
    public const string ReviewedEligible = "reviewed_eligible";
    public const string PendingReview = "pending_review";
    public const string Disqualified = "disqualified";
    public const string LegacyUnverified = "legacy_unverified";

    public static bool IsEligible(string? trustState)
        => string.Equals(trustState, Normal, StringComparison.Ordinal)
            || string.Equals(trustState, ReviewedEligible, StringComparison.Ordinal);
}

// Error codes returned by the playtime ingest endpoints.
internal static class CloudPlaytimeApiError
{
    public const string ReconciliationLimit = "playtime_reconciliation_limit";
    public const string IngestUnavailable = "playtime_ingest_unavailable";
    public const string LegacyObservationConflict = "legacy_observation_conflict";
}

// Roblox OAuth error codes from the API contract.
internal static class CloudRobloxApiError
{
    public const string StateExpired = "state_expired";
    public const string InvalidState = "invalid_state";
    public const string AccessDenied = "roblox_access_denied";
    public const string AlreadyLinked = "roblox_already_linked";
    public const string IdentityLinked = "roblox_identity_linked";
    public const string LoginRevoked = "roblox_login_revoked";
    public const string NotLinked = "roblox_not_linked";
}

internal sealed record CloudPlaytimeCreditedSegment(
    DateTimeOffset StartedAt = default,
    DateTimeOffset EndedAt = default,
    long Seconds = 0
);

internal sealed record CloudPlaytimeEventResult(
    string EventId = "",
    string Status = "",
    long ObservedSeconds = 0,
    long CreditedSeconds = 0,
    string? CreditStatus = null,
    IReadOnlyList<CloudPlaytimeCreditedSegment>? CreditedSegments = null,
    bool? PayloadMismatch = null
);

internal sealed record CloudPlaytimeEventsResponse(
    int Accepted,
    int Duplicates,
    long AcceptedSeconds,
    IReadOnlyList<CloudPlaytimeEventResult> Results
);

internal sealed record CloudPlaytimeTotal(
    long UniverseId = 0,
    long TotalSeconds = 0,
    DateTimeOffset? FirstPlayedAt = null,
    DateTimeOffset? LastPlayedAt = null,
    DateTimeOffset UpdatedAt = default,
    long? CreditedSeconds = null,
    long? ObservedSeconds = null,
    long? EligibleSeconds = null
);

internal sealed record CloudPlaytimeEligibility(
    string TrustState = "",
    bool LeaderboardEligible = false
);

internal sealed record CloudStartRobloxOAuthResponse(
    string HandoffUrl,
    string State,
    DateTimeOffset ExpiresAt
);

internal sealed record CloudCompleteRobloxOAuthResponse(
    bool Completed = false,
    bool Success = false,
    string? RobloxUserId = null,
    string? RobloxUsername = null,
    CloudErrorBody? Error = null
);

internal sealed record CloudRobloxOAuthStatusResponse(
    bool Linked = false,
    string? RobloxUserId = null,
    string? RobloxUsername = null
);

internal sealed record CloudPlaytimeTotalsResponse(
    IReadOnlyList<CloudPlaytimeTotal> Totals,
    long? NextCursor,
    CloudPlaytimeEligibility? Eligibility = null
);

internal sealed record CloudErrorEnvelope(CloudErrorBody Error);
internal sealed record CloudErrorBody(string Code, string Message, string? RequestId);

internal sealed record CloudRateLimitInfo(
    long? Limit,
    long? Remaining,
    long? Reset,
    TimeSpan? RetryAfter
);

internal sealed record CloudApiResult<T>(
    T? Value,
    string? RequestId,
    CloudRateLimitInfo RateLimit
);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = false)]
[JsonSerializable(typeof(CloudRegisterRequest))]
[JsonSerializable(typeof(CloudRefreshRequest))]
[JsonSerializable(typeof(CloudLinkCodeRequest))]
[JsonSerializable(typeof(CloudRegisterResponse))]
[JsonSerializable(typeof(CloudRefreshResponse))]
[JsonSerializable(typeof(CloudLinkCodeResponse))]
[JsonSerializable(typeof(CloudDevicesResponse))]
[JsonSerializable(typeof(CloudPlaytimeEventsRequest))]
[JsonSerializable(typeof(CloudPlaytimeEventsResponse))]
[JsonSerializable(typeof(CloudPlaytimeEventResult))]
[JsonSerializable(typeof(CloudPlaytimeCreditedSegment))]
[JsonSerializable(typeof(CloudPlaytimeTotalsResponse))]
[JsonSerializable(typeof(CloudPlaytimeTotal))]
[JsonSerializable(typeof(CloudPlaytimeEligibility))]
[JsonSerializable(typeof(CloudErrorEnvelope))]
[JsonSerializable(typeof(CloudTokenSet))]
[JsonSerializable(typeof(CloudStartRobloxOAuthResponse))]
[JsonSerializable(typeof(CloudCompleteRobloxOAuthResponse))]
[JsonSerializable(typeof(CloudRobloxOAuthStatusResponse))]
internal partial class CloudApiJsonContext : JsonSerializerContext;
