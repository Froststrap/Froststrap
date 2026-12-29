// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Net.Http.Headers;

namespace Froststrap.Integrations
{
    internal sealed class RobloxServerFetcher : IDisposable
    {
        private readonly HttpClient _client;
        private Dictionary<int, string>? _datacenterIdToRegion;
        private List<string>? _regionList;
        private List<DatacenterEntry>? _datacenterEntries;

        private IPInfoResponse? _ipinfoCache;
        private DateTime _ipinfoCachedAtUtc;
        private string? _dialogCookie;
        private bool _dialogSourceResolved;
        private bool _useRoValraDialogSource;

        private const string DatacenterUrl = "https://apis.rovalra.com/v1/datacenters/list";
        private const string RegionServersUrl = "https://apis.rovalra.com/v1/servers/region";
        private const string NewestServersUrl = "https://apis.rovalra.com/v1/servers/newest";
        private const string ServerDetailsUrl = "https://apis.rovalra.com/v1/servers/details";
        private const string IpInfoUrl = "https://ipinfo.io/json";

        private static readonly TimeSpan IpInfoCacheDuration = TimeSpan.FromHours(6);
        private static readonly TimeSpan MatchmakingTimeout = TimeSpan.FromSeconds(20);

        private bool _disposed;

        internal sealed class ServerSelectionResult
        {
            public string? ServerId { get; set; }
            public string? Region { get; set; }
            public int Rank { get; set; }
            public DateTime? FirstSeen { get; set; }
            public bool Found => !string.IsNullOrEmpty(ServerId);
        }

        private static readonly char[] _regionSeparators = [','];

        public RobloxServerFetcher()
        {
            SocketsHttpHandler? handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 20
            };

            try
            {
                _client = new HttpClient(handler);
                handler = null;
            }
            finally
            {
                handler?.Dispose();
            }

            _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            _client.DefaultRequestHeaders.UserAgent.ParseAdd("Roblox/Froststrap");
        }

        private static string BuildRegionKey(string? city, string? country)
        {
            if (string.IsNullOrWhiteSpace(city) && string.IsNullOrWhiteSpace(country))
                return "Unknown";

            return $"{city}, {country}".Trim().Trim(',', ' ');
        }

        public async Task<(List<string> regions, Dictionary<int, string> datacenterMap)?> GetDatacentersAsync(CancellationToken cancellationToken = default)
        {
            if (_datacenterIdToRegion != null && _regionList != null)
                return (_regionList, _datacenterIdToRegion);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var json = await _client.GetStringAsync(new Uri(DatacenterUrl), cancellationToken);
                var datacenterEntries = JsonHelper.Deserialize<List<DatacenterEntry>>(json);

                if (datacenterEntries == null) return null;

                var map = new Dictionary<int, string>();
                var regions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in datacenterEntries)
                {
                    string regionKey = BuildRegionKey(entry.Location?.City, entry.Location?.Country);
                    regions.Add(regionKey);

                    foreach (var id in entry.DataCenterIds)
                    {
                        map[id] = regionKey;
                    }
                }

                _regionList = [.. regions.OrderBy(r => r, StringComparer.OrdinalIgnoreCase)];
                _datacenterIdToRegion = map;
                _datacenterEntries = datacenterEntries;

                return (_regionList, _datacenterIdToRegion);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to fetch datacenters");
                return null;
            }
        }

        private static (string? city, string? country) ParseRegionString(string region)
        {
            if (string.IsNullOrEmpty(region))
                return (null, null);

            var parts = region.Split(_regionSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                string city = parts[0].Trim();
                string country = parts[1].Trim();
                return (city, country);
            }

            if (region.Length == 2 && region.All(char.IsLetter))
                return (null, region.ToUpperInvariant());

            return (null, null);
        }

        public async Task<(List<ServerInstance> Servers, int? NextCursor)> FetchServersByRegionAsync(
            long placeId, string region, int? cursor = null, int limit = 100, CancellationToken cancellationToken = default)
        {
            var results = new List<ServerInstance>();

            try
            {
                var (city, country) = ParseRegionString(region);
                var query = $"place_id={placeId}&limit={limit}";

                if (!string.IsNullOrEmpty(city))
                    query += $"&city={Uri.EscapeDataString(city)}";
                else if (!string.IsNullOrEmpty(country) && country.Length == 2)
                    query += $"&country={Uri.EscapeDataString(country)}";
                else if (!string.IsNullOrEmpty(country))
                    query += $"&region={Uri.EscapeDataString(country)}";
                else if (!string.IsNullOrEmpty(region))
                    query += $"&region={Uri.EscapeDataString(region)}";

                if (cursor.HasValue)
                    query += $"&cursor={cursor.Value}";

                var url = new UriBuilder(RegionServersUrl) { Query = query }.Uri;

                var response = await _client.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode) return (results, null);

                var content = await response.Content.ReadAsStringAsync(cancellationToken);
                var regionResponse = JsonHelper.Deserialize<RoValraRegionResponse>(content);

                if (regionResponse?.Servers == null) return (results, null);

                foreach (var s in regionResponse.Servers)
                {
                    string displayRegion = ResolveRegionDisplay(s.DatacenterId, s.City, s.RegionCode, s.Country);

                    var server = new ServerInstance
                    {
                        Id = s.ServerId!,
                        Region = displayRegion,
                        DataCenterId = s.DatacenterId,
                        FirstSeen = s.FirstSeen,
                        Playing = 0,
                        MaxPlayers = 0,
                        PlayerTokens = []
                    };
                    results.Add(server);
                }

                return (results, regionResponse.NextCursor);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Error fetching servers for region {region}: {ex}");
                return (results, null);
            }
        }

        public async Task<(List<ServerInstance> Servers, int? NextCursor)> FetchNewestServersAsync(
            long placeId, int? cursor = null, int limit = 100, CancellationToken cancellationToken = default)
        {
            var results = new List<ServerInstance>();

            try
            {
                var query = $"place_id={placeId}&limit={limit}";
                if (cursor.HasValue)
                    query += $"&cursor={cursor.Value}";

                var url = new UriBuilder(NewestServersUrl) { Query = query }.Uri;

                var response = await _client.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode) return (results, null);

                var content = await response.Content.ReadAsStringAsync(cancellationToken);
                var newestResponse = JsonHelper.Deserialize<RoValraRegionResponse>(content);

                if (newestResponse?.Servers == null) return (results, null);

                foreach (var s in newestResponse.Servers)
                {
                    if (string.IsNullOrEmpty(s.ServerId)) continue;

                    string displayRegion = ResolveRegionDisplay(s.DatacenterId, s.City, s.RegionCode, s.Country);

                    results.Add(new ServerInstance
                    {
                        Id = s.ServerId,
                        Region = displayRegion,
                        DataCenterId = s.DatacenterId,
                        FirstSeen = s.FirstSeen,
                        Playing = 0,
                        MaxPlayers = 0,
                        PlayerTokens = []
                    });
                }

                return (results, newestResponse.NextCursor);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Error fetching newest servers for place {placeId}: {ex}");
                return (results, null);
            }
        }

        public Task<(List<ServerInstance> Servers, int? NextCursor)> FetchServersAsync(
            long placeId, string? region, int? cursor = null, int limit = 100, CancellationToken cancellationToken = default)
        {
            bool allRegions = string.IsNullOrEmpty(region)
                || region.Equals(Strings.Common_Auto, StringComparison.OrdinalIgnoreCase)
                || region.Equals(Strings.Common_All, StringComparison.OrdinalIgnoreCase);

            return allRegions
                ? FetchNewestServersAsync(placeId, cursor, limit, cancellationToken)
                : FetchServersByRegionAsync(placeId, region!, cursor, limit, cancellationToken);
        }

        public void ResetDialogServerSource()
        {
            _dialogCookie = null;
            _dialogSourceResolved = false;
            _useRoValraDialogSource = false;
        }

        public async Task<(List<ServerInstance> Servers, string? NextCursor)> FetchDialogServersAsync(
            long placeId, string? region, string? cursor = null, int limit = 100, CancellationToken cancellationToken = default)
        {
            if (!_dialogSourceResolved)
            {
                _dialogCookie = await ResolveCookieAsync();
                _dialogSourceResolved = true;
            }

            if (!_useRoValraDialogSource)
            {
                var (result, succeeded) = await FetchRobloxServersPageAsync(
                    placeId, _dialogCookie, cursor, limit, cancellationToken);

                if (!succeeded && !string.IsNullOrWhiteSpace(_dialogCookie))
                {
                    (result, succeeded) = await FetchRobloxServersPageAsync(
                        placeId, null, cursor, limit, cancellationToken);
                    if (succeeded)
                        _dialogCookie = null;
                }

                if (succeeded && result?.Servers is { } servers)
                {
                    await EnrichServerRegionsAsync(placeId, servers, cancellationToken);

                    bool allRegions = string.IsNullOrEmpty(region)
                        || region.Equals(Strings.Common_Auto, StringComparison.OrdinalIgnoreCase)
                        || region.Equals(Strings.Common_All, StringComparison.OrdinalIgnoreCase);
                    if (!allRegions)
                        servers = [.. servers.Where(server => server.Region.Equals(region, StringComparison.OrdinalIgnoreCase))];

                    return (servers, result.NextCursor);
                }

                if (!string.IsNullOrEmpty(cursor))
                    return ([], null);

                _useRoValraDialogSource = true;
            }

            int? roValraCursor = int.TryParse(cursor, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCursor)
                ? parsedCursor
                : null;
            var (roValraServers, nextRoValraCursor) = await FetchServersAsync(
                placeId, region, roValraCursor, limit, cancellationToken);
            return (roValraServers, nextRoValraCursor?.ToString(CultureInfo.InvariantCulture));
        }

        private async Task<(FetchResult? Result, bool Succeeded)> FetchRobloxServersPageAsync(
            long placeId, string? cookie, string? cursor, int limit, CancellationToken cancellationToken)
        {
            try
            {
                bool authenticated = !string.IsNullOrWhiteSpace(cookie);
                string apiVersion = authenticated ? "v2" : "v1";
                string query = $"sortOrder=Desc&limit={limit}&excludeFullGames=true";
                if (authenticated)
                    query += "&orderBy=BestLatency";
                if (!string.IsNullOrEmpty(cursor))
                    query += $"&cursor={Uri.EscapeDataString(cursor)}";

                var url = new UriBuilder(UrlBuilder.BuildApiUrl(
                    "games", $"{apiVersion}/games/{placeId}/servers/Public", secure: true))
                {
                    Query = query
                }.Uri;

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (authenticated)
                    request.Headers.Add("Cookie", $".ROBLOSECURITY={cookie}");

                using var response = await _client.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    App.Logger.Warn($"Failed to fetch Roblox servers for place {placeId}: HTTP {(int)response.StatusCode}");
                    return (null, false);
                }

                string content = await response.Content.ReadAsStringAsync(cancellationToken);
                var result = JsonHelper.Deserialize<FetchResult>(content);
                return (result, result?.Servers != null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, $"Failed to fetch Roblox servers for place {placeId}");
                return (null, false);
            }
        }

        private async Task EnrichServerRegionsAsync(
            long placeId, List<ServerInstance> servers, CancellationToken cancellationToken)
        {
            if (servers.Count == 0)
                return;

            await GetDatacentersAsync(cancellationToken);

            const int batchSize = 50;
            for (int offset = 0; offset < servers.Count; offset += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var chunk = servers.Skip(offset).Take(batchSize).ToList();
                string ids = string.Join(",", chunk.Select(server => server.Id));
                var url = new UriBuilder(ServerDetailsUrl)
                {
                    Query = $"place_id={placeId}&server_ids={Uri.EscapeDataString(ids)}"
                }.Uri;

                try
                {
                    using var response = await _client.GetAsync(url, cancellationToken);
                    if (!response.IsSuccessStatusCode)
                    {
                        App.Logger.Warn($"Failed to fetch RoValra region details for place {placeId}: HTTP {(int)response.StatusCode}");
                        continue;
                    }

                    string content = await response.Content.ReadAsStringAsync(cancellationToken);
                    var details = JsonHelper.Deserialize<RoValraRegionResponse>(content);
                    if (details?.Servers == null)
                        continue;

                    var detailsById = details.Servers
                        .Where(detail => !string.IsNullOrWhiteSpace(detail.ServerId))
                        .GroupBy(detail => detail.ServerId!, StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

                    foreach (var server in chunk)
                    {
                        if (!detailsById.TryGetValue(server.Id, out var detail))
                        {
                            server.Region = "Unknown";
                            continue;
                        }

                        server.DataCenterId = detail.DatacenterId;
                        server.FirstSeen = detail.FirstSeen == default ? null : detail.FirstSeen;
                        server.Region = ResolveRegionDisplay(
                            detail.DatacenterId,
                            detail.City,
                            detail.RegionCode,
                            detail.Country);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    App.Logger.Error(ex, $"Failed to fetch RoValra region details for place {placeId}");
                }
            }
        }

        public async Task<string?> GetServerRegionAsync(long placeId, string jobId, CancellationToken cancellationToken = default)
        {
            if (placeId <= 0 || string.IsNullOrWhiteSpace(jobId))
                return null;

            try
            {
                var query = $"place_id={placeId}&server_ids={Uri.EscapeDataString(jobId)}";
                var url = new UriBuilder(ServerDetailsUrl) { Query = query }.Uri;

                var response = await _client.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode) return null;

                var content = await response.Content.ReadAsStringAsync(cancellationToken);
                var details = JsonHelper.Deserialize<RoValraRegionResponse>(content);
                var server = details?.Servers?.FirstOrDefault();

                if (server == null) return null;

                if (!string.IsNullOrEmpty(server.City) &&
                    !string.IsNullOrEmpty(server.Region) &&
                    !server.City.Equals(server.Region, StringComparison.OrdinalIgnoreCase))
                    return $"{server.City}, {server.Region}, {server.Country}";

                if (!string.IsNullOrEmpty(server.City))
                    return $"{server.City}, {server.Country}";

                if (!string.IsNullOrEmpty(server.Region))
                    return $"{server.Region}, {server.Country}";

                return string.IsNullOrEmpty(server.Country) ? null : server.Country;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to resolve server region for {jobId}: {ex.Message}");
                return null;
            }
        }

        private string ResolveRegionDisplay(int datacenterId, string? city, string? regionCode, string? country)
        {
            if (_datacenterIdToRegion != null && _datacenterIdToRegion.TryGetValue(datacenterId, out var cachedRegion))
                return cachedRegion;

            if (!string.IsNullOrEmpty(city) && !string.IsNullOrEmpty(regionCode))
                return $"{city}, {regionCode}";

            if (!string.IsNullOrEmpty(country))
                return country;

            return "Unknown";
        }

        private async Task<HttpResponseMessage> SendJoinRequestWithRetriesAsync(long placeId, string jobId, string roblosecurity, CancellationToken cancellationToken = default)
        {
            int attempt = 0;
            const int maxAttempts = 3;

            while (true)
            {
                attempt++;
                using var joinReq = new HttpRequestMessage(HttpMethod.Post, UrlBuilder.BuildApiUrl("gamejoin", "v1/join-game-instance", secure: true));
                joinReq.Headers.Add("Referer", $"https://roblox.com/games/{placeId}");
                joinReq.Headers.Add("Origin", "https://roblox.com");
                joinReq.Headers.Add("Cookie", $".ROBLOSECURITY={roblosecurity}");

                joinReq.Content = new StringContent(JsonHelper.Serialize(new JoinGameInstanceRequest
                {
                    PlaceId = placeId,
                    IsTeleport = false,
                    GameId = jobId,
                    GameJoinAttemptId = jobId
                }), Encoding.UTF8, "application/json");

                try
                {
                    var resp = await _client.SendAsync(joinReq, cancellationToken).ConfigureAwait(false);

                    if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                        return resp;

                    if (((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500) && attempt < maxAttempts)
                    {
                        resp.Dispose();
                        await Task.Delay(500 * attempt, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    return resp;
                }
                catch (HttpRequestException) when (attempt < maxAttempts)
                {
                    await Task.Delay(250 * attempt, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public async Task<bool> ValidateCookieAsync(string roblosecurityCookie)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(roblosecurityCookie)) return false;

                using var request = new HttpRequestMessage(HttpMethod.Get, UrlBuilder.BuildApiUrl("users", "v1/users/authenticated", secure: true));
                request.Headers.Add("Cookie", $".ROBLOSECURITY={roblosecurityCookie}");

                using var response = await _client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.OK;
            }
            catch
            {
                return false;
            }
        }

        private static Task<string?> GetCookieFromAccountManagerAsync()
        {
            try
            {
                var active = AccountManager.AccountManager.Shared?.ActiveAccount;

                if (active != null && !string.IsNullOrWhiteSpace(active.SecurityToken))
                    return Task.FromResult<string?>(active.SecurityToken);
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to get cookie from account manager");
            }

            return Task.FromResult<string?>(null);
        }

        private static Task<string?> GetCookieFromCookiesManagerAsync()
        {
            try
            {
                if (App.Cookies != null)
                    return Task.FromResult<string?>(App.Cookies.GetAuthCookie());
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to get cookie from cookies manager");
            }
            return Task.FromResult<string?>(null);
        }

        public async Task<string?> ResolveCookieAsync()
        {
            var accountManagerCookie = await GetCookieFromAccountManagerAsync();
            if (!string.IsNullOrWhiteSpace(accountManagerCookie) && await ValidateCookieAsync(accountManagerCookie))
            {
                App.Logger.Info("Using valid cookie from Account Manager.");
                return accountManagerCookie;
            }

            var cookiesManagerCookie = await GetCookieFromCookiesManagerAsync();
            if (!string.IsNullOrWhiteSpace(cookiesManagerCookie) && await ValidateCookieAsync(cookiesManagerCookie))
            {
                App.Logger.Info("Using valid cookie from Cookies Manager.");
                return cookiesManagerCookie;
            }

            App.Logger.Warn("No valid .ROBLOSECURITY cookie could be resolved.");
            return null;
        }

        public async Task<bool> IsServerAliveAsync(long placeId, string jobId, string roblosecurity, CancellationToken cancellationToken)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromMilliseconds(1500));

                using var response = await SendJoinRequestWithRetriesAsync(placeId, jobId, roblosecurity, cts.Token);

                if (response.StatusCode == HttpStatusCode.Unauthorized ||
                    response.StatusCode == HttpStatusCode.Forbidden)
                    return false;

                if ((int)response.StatusCode == 429)
                    return true;

                if (!response.IsSuccessStatusCode)
                    return false;

                string body;
                try
                {
                    body = await response.Content.ReadAsStringAsync(cts.Token);
                }
                catch
                {
                    return false;
                }

                using var doc = JsonDocument.Parse(body);

                if (!doc.RootElement.TryGetProperty("status", out var statusProp) ||
                    statusProp.ValueKind != JsonValueKind.Number ||
                    !statusProp.TryGetInt32(out int status))
                    return false;

                return status == 2;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static double Deg2Rad(double deg) => deg * (Math.PI / 180.0);

        private static double GetDistance(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371;
            double dLat = Deg2Rad(lat2 - lat1);
            double dLon = Deg2Rad(lon2 - lon1);
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                      Math.Cos(Deg2Rad(lat1)) * Math.Cos(Deg2Rad(lat2)) *
                      Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
            return R * c;
        }

        private async Task<IPInfoResponse?> GetIpInfoCachedAsync(CancellationToken cancellationToken)
        {
            if (_ipinfoCache != null && DateTime.UtcNow - _ipinfoCachedAtUtc < IpInfoCacheDuration)
                return _ipinfoCache;

            try
            {
                var ipinfoJson = await _client.GetStringAsync(new Uri(IpInfoUrl), cancellationToken);
                _ipinfoCache = JsonHelper.Deserialize<IPInfoResponse>(ipinfoJson);
                _ipinfoCachedAtUtc = DateTime.UtcNow;
                return _ipinfoCache;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to resolve IP info:");
                return _ipinfoCache;
            }
        }

        public async Task<List<string>> GetClosestRegionsForAutoModeAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var datacentersResult = await GetDatacentersAsync(cancellationToken);
                if (datacentersResult == null || _datacenterEntries == null || _datacenterEntries.Count == 0)
                    return [];

                var ipinfo = await GetIpInfoCachedAsync(cancellationToken);
                if (string.IsNullOrEmpty(ipinfo?.Loc))
                    return [];

                string[] location = ipinfo.Loc.Split(',');
                if (location.Length < 2) return [];

                if (!double.TryParse(location[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double userLat) ||
                    !double.TryParse(location[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double userLon))
                    return [];

                var regionDistances = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

                foreach (var dc in _datacenterEntries)
                {
                    if (dc.Location == null || dc.Location.LatLong == null || dc.Location.LatLong.Length < 2)
                        continue;

                    if (!double.TryParse(dc.Location.LatLong[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) ||
                        !double.TryParse(dc.Location.LatLong[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                        continue;

                    double distance = GetDistance(userLat, userLon, lat, lon);

                    string regionKey = BuildRegionKey(dc.Location.City, dc.Location.Country);
                    if (string.IsNullOrEmpty(regionKey) || regionKey.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!regionDistances.TryGetValue(regionKey, out double existingDistance) || distance < existingDistance)
                        regionDistances[regionKey] = distance;
                }

                var sortedRegions = regionDistances
                    .OrderBy(kvp => kvp.Value)
                    .Select(kvp => kvp.Key)
                    .ToList();

                App.Logger.Info($"Sorted {sortedRegions.Count} regions by distance: {string.Join(", ", sortedRegions.Take(5))}...");
                return sortedRegions;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to get closest regions for auto mode");
                return [];
            }
        }

        public async Task<ServerSelectionResult> FindBestServerInRegionAsync(
            long placeId,
            List<string> regions,
            CancellationToken cancellationToken = default)
        {
            var startedAtUtc = DateTime.UtcNow;

            try
            {
                App.Logger.Info($"Searching for alive server across {regions.Count} regions (timeout {MatchmakingTimeout.TotalSeconds}s)");

                string? cookie = await ResolveCookieAsync();
                if (string.IsNullOrEmpty(cookie))
                    App.Logger.Warn("No valid cookie for server liveliness checks.");

                var regionRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < regions.Count; i++)
                    regionRank[regions[i]] = i + 1;

                int probesDone = 0;

                foreach (var region in regions)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (DateTime.UtcNow - startedAtUtc >= MatchmakingTimeout)
                    {
                        App.Logger.Warn($"Matchmaking timeout reached after {probesDone} probe(s).");
                        return new ServerSelectionResult();
                    }

                    var (servers, _) = await FetchServersByRegionAsync(placeId, region, null, cancellationToken: cancellationToken);
                    if (servers.Count == 0) continue;

                    var sorted = servers.OrderBy(s => s.FirstSeen).ToList();

                    if (string.IsNullOrEmpty(cookie))
                    {
                        var best = sorted[0];
                        return new ServerSelectionResult
                        {
                            ServerId = best.Id,
                            Region = best.Region,
                            Rank = regionRank.TryGetValue(best.Region, out int r) ? r : int.MaxValue,
                            FirstSeen = best.FirstSeen
                        };
                    }

                    foreach (var server in sorted)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        if (DateTime.UtcNow - startedAtUtc >= MatchmakingTimeout)
                        {
                            App.Logger.Warn($"Matchmaking timeout reached after {probesDone} probe(s).");
                            return new ServerSelectionResult();
                        }

                        probesDone++;
                        bool alive = await IsServerAliveAsync(placeId, server.Id, cookie, cancellationToken);
                        if (alive)
                        {
                            App.Logger.Info($"Found alive server after {probesDone} probe(s) in {(DateTime.UtcNow - startedAtUtc).TotalSeconds:F1}s.");
                            return new ServerSelectionResult
                            {
                                ServerId = server.Id,
                                Region = server.Region,
                                Rank = regionRank.TryGetValue(server.Region, out int r) ? r : int.MaxValue,
                                FirstSeen = server.FirstSeen
                            };
                        }
                    }
                }

                App.Logger.Warn($"No alive server found after {probesDone} probe(s) across {regions.Count} regions.");
                return new ServerSelectionResult();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to find best server in region");
                return new ServerSelectionResult();
            }
        }

        public async Task<ServerSelectionResult> FindBestServerInSelectedRegionAsync(
            long placeId,
            string selectedRegion,
            CancellationToken cancellationToken = default)
        {
            var startedAtUtc = DateTime.UtcNow;

            try
            {
                if (string.IsNullOrEmpty(selectedRegion))
                    return new ServerSelectionResult();

                App.Logger.Info($"Searching for alive server in {selectedRegion} (timeout {MatchmakingTimeout.TotalSeconds}s)");

                string? cookie = await ResolveCookieAsync();
                if (string.IsNullOrEmpty(cookie))
                    App.Logger.Warn("No valid cookie for server liveliness checks.");

                var (servers, _) = await FetchServersByRegionAsync(placeId, selectedRegion, null, cancellationToken: cancellationToken);
                if (servers.Count == 0)
                    return new ServerSelectionResult();

                var sorted = servers.OrderBy(s => s.FirstSeen).ToList();

                if (string.IsNullOrEmpty(cookie))
                {
                    var best = sorted[0];
                    return new ServerSelectionResult
                    {
                        ServerId = best.Id,
                        Region = best.Region,
                        Rank = 1,
                        FirstSeen = best.FirstSeen
                    };
                }

                int probesDone = 0;
                foreach (var server in sorted)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (DateTime.UtcNow - startedAtUtc >= MatchmakingTimeout)
                    {
                        App.Logger.Warn($"Matchmaking timeout reached in {selectedRegion} after {probesDone} probe(s).");
                        return new ServerSelectionResult();
                    }

                    probesDone++;
                    bool alive = await IsServerAliveAsync(placeId, server.Id, cookie, cancellationToken);
                    if (alive)
                    {
                        App.Logger.Info($"Found alive server in {selectedRegion} after {probesDone} probe(s) in {(DateTime.UtcNow - startedAtUtc).TotalSeconds:F1}s.");
                        return new ServerSelectionResult
                        {
                            ServerId = server.Id,
                            Region = server.Region,
                            Rank = 1,
                            FirstSeen = server.FirstSeen
                        };
                    }
                }

                App.Logger.Warn($"No alive server found in {selectedRegion} after {probesDone} probe(s).");
                return new ServerSelectionResult();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to find best server in selected region");
                return new ServerSelectionResult();
            }
        }

        public async Task<bool> JoinBestServerAsync(
            long placeId,
            bool showConfirmation = true,
            CancellationToken cancellationToken = default)
        {
            try
            {
                string selectedRegion = App.Settings.Prop.SelectedRegion ?? "";

                if (!string.IsNullOrEmpty(selectedRegion) &&
                    !selectedRegion.Equals(Strings.Common_Auto, StringComparison.OrdinalIgnoreCase))
                {
                    var result = await FindBestServerInSelectedRegionAsync(
                        placeId,
                        selectedRegion,
                        cancellationToken);

                    if (result.Found)
                    {
                        if (showConfirmation)
                        {
                            var confirmResult = await Frontend.ShowMessageBox(
                                $"Found server in {result.Region}.\nDo you want to join?",
                                MessageBoxImage.Question,
                                MessageBoxButton.YesNo);
                            if (confirmResult != MessageBoxResult.Yes)
                                return false;
                        }

                        string robloxUri = $"roblox://experiences/start?placeId={placeId}&gameInstanceId={result.ServerId}";
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = robloxUri,
                            UseShellExecute = true
                        });
                        return true;
                    }
                }

                var topRegions = await GetClosestRegionsForAutoModeAsync(cancellationToken);
                if (topRegions.Count == 0)
                {
                    await Frontend.ShowMessageBox("Could not determine your location for Auto mode. Please try again later.", MessageBoxImage.Warning);
                    return false;
                }

                var autoResult = await FindBestServerInRegionAsync(
                    placeId,
                    topRegions,
                    cancellationToken);

                if (!autoResult.Found)
                {
                    await Frontend.ShowMessageBox($"Could not find a suitable server within {MatchmakingTimeout.TotalSeconds} seconds.", MessageBoxImage.Information);
                    return false;
                }

                if (showConfirmation)
                {
                    var confirmResult = await Frontend.ShowMessageBox(
                        $"Found server in {autoResult.Region}.\nDo you want to join?",
                        MessageBoxImage.Question,
                        MessageBoxButton.YesNo);
                    if (confirmResult != MessageBoxResult.Yes)
                        return false;
                }

                string robloxUriAuto = $"roblox://experiences/start?placeId={placeId}&gameInstanceId={autoResult.ServerId}";
                Process.Start(new ProcessStartInfo
                {
                    FileName = robloxUriAuto,
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to join best server");
                return false;
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    _client?.Dispose();
                }
                _disposed = true;
            }
        }
    }
}
