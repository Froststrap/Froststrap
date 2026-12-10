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
internal sealed record CloudPlaytimeEventResult(string EventId, string Status);
internal sealed record CloudPlaytimeEventsResponse(
    int Accepted,
    int Duplicates,
    long AcceptedSeconds,
    IReadOnlyList<CloudPlaytimeEventResult> Results
);

internal sealed record CloudPlaytimeTotalsResponse(
    IReadOnlyList<CloudPlaytimeTotal> Totals,
    long? NextCursor
);

internal sealed record CloudPlaytimeTotal(
    long UniverseId,
    long TotalSeconds,
    DateTimeOffset? FirstPlayedAt,
    DateTimeOffset? LastPlayedAt,
    DateTimeOffset UpdatedAt
);

internal sealed record CloudHealthResponse(
    string Status,
    string Service,
    string Environment,
    DateTimeOffset Timestamp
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
[JsonSerializable(typeof(CloudPlaytimeTotalsResponse))]
[JsonSerializable(typeof(CloudHealthResponse))]
[JsonSerializable(typeof(CloudErrorEnvelope))]
[JsonSerializable(typeof(CloudTokenSet))]
internal partial class CloudApiJsonContext : JsonSerializerContext;
