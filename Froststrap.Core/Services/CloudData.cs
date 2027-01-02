// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Services;

internal sealed record CloudAccountRecord(
    string Environment,
    string AccountId,
    string DeviceId,
    string? RobloxUserId,
    string DeviceName,
    string Platform,
    string AppVersion,
    long UpdatedAt
);

internal sealed record CloudSyncStateRecord(
    string Environment,
    string AccountId,
    long? LastSuccessfulSyncAt,
    long? LastAttemptAt,
    string Status,
    string? LastErrorCode
);

internal sealed record CloudTotalRecord(
    string Environment,
    string AccountId,
    long UniverseId,
    long TotalSeconds,
    long? FirstPlayedAt,
    long? LastPlayedAt,
    long UpdatedAt,
    long CachedAt,
    long CreditedSeconds = 0,
    long ObservedSeconds = 0,
    long EligibleSeconds = 0,
    string? TrustState = null,
    bool? LeaderboardEligible = null
);

internal sealed record CloudOutboxStats(int EventCount, long Seconds, int BlockedEventCount);

internal sealed record CloudSessionExportProgress(
    string SessionId,
    int ExportedSeconds,
    string Environment,
    string AccountId
);

internal sealed record CloudSyncCandidate(
    string SessionId,
    long UserId,
    long UniverseId,
    long StartedAt,
    long EndedAt,
    int ExportedSeconds,
    string? Environment,
    string? AccountId
);

internal sealed record CloudOutboxEvent(
    string EventId,
    string Environment,
    string AccountId,
    long SourceUserId,
    long UniverseId,
    int Seconds,
    long StartedAt,
    long EndedAt,
    long CreatedAt,
    int AttemptCount = 0,
    long? NextAttemptAt = null,
    string? LastErrorCode = null,
    bool IsBlocked = false
);
