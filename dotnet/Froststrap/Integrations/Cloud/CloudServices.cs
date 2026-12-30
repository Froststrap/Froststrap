// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Concurrent;
using Froststrap.Services;

namespace Froststrap.Integrations.Cloud;

internal sealed class CloudServices : IDisposable
{
    private readonly PlaytimeDb _db;
    private readonly HttpClient _httpClient;
    private readonly ICloudCredentialStore _credentialStore;
    private readonly ConcurrentDictionary<CloudEnvironment, CloudApiClient> _clients = new();
    private readonly ConcurrentDictionary<CloudEnvironment, CloudAuthService> _auth = new();

    public CloudServices(PlaytimeDb db, HttpClient httpClient, ICloudCredentialStore? credentialStore = null, Func<bool>? syncEnabled = null)
    {
        _db = db;
        _httpClient = httpClient;
        _credentialStore = credentialStore ?? new CloudCredentialStore();
        PlaytimeEvents = new PlaytimeCloudEventQueue(db, syncEnabled);
        SyncEngine = new CloudSyncEngine(
            db,
            Auth,
            ex => App.Logger.Error(ex, "Cloud synchronization failed"),
            syncEnabled,
            environmentFilter: CloudEnvironment.Production);
    }

    public PlaytimeCloudEventQueue PlaytimeEvents { get; }
    public CloudSyncEngine SyncEngine { get; }

    public void SetActiveAccount(CloudAccountRecord? account)
        => PlaytimeEvents.SetActiveAccount(account);

    public CloudApiClient Api(CloudEnvironment environment)
        => _clients.GetOrAdd(environment, key => new CloudApiClient(_httpClient, key));

    public CloudAuthService Auth(CloudEnvironment environment)
        => _auth.GetOrAdd(environment, key => new CloudAuthService(_db, Api(key), _credentialStore));

    public void Dispose()
    {
        SyncEngine.Dispose();
        PlaytimeEvents.Dispose();
        _auth.Clear();
        _clients.Clear();
    }
}
