// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Enums.Overlay;
using Froststrap.Utility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Froststrap.RobloxInterfaces
{
    internal sealed class GameServers
    {
        private const int PageSize = 100;
        private const int DefaultStatsPages = 5;
        private const int EnrichStatsPages = 25;
        private const int MaxRegionPages = 3;
        private const int MaxFaces = 5;
        private const int DetailsBatchSize = 50;
        private const int DetailsReach = 100;
        private const int AvatarDecodeWidth = 112;
        private const int PrefetchConcurrency = 8;

        private static List<ServerRegion>? _regions;

        public static async Task<List<ServerRegion>> FetchRegionsAsync()
        {
            if (_regions is not null)
                return _regions;

            var regions = new List<ServerRegion> { AllRegions() };

            try
            {
                var result = await Integrations.RobloxServerFetcher.Shared.GetDatacentersAsync();
                if (result is not null)
                {
                    var (_, datacenterMap) = result.Value;

                    regions.AddRange(datacenterMap.Values
                        .Where(x => !String.IsNullOrEmpty(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(code => new ServerRegion { Code = code!, Name = RegionName(code!) })
                        .OrderBy(x => x.Name, StringComparer.Ordinal));

                    _regions = regions;
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to fetch datacenter regions");
                App.Logger.Error(ex);
            }

            return regions;
        }

        public static ServerRegion AllRegions() => new() { Code = String.Empty, Name = Strings.Menu_Overlay_Servers_AllRegions };

        private static string RegionName(string code)
        {
            try
            {
                return new RegionInfo(code).EnglishName;
            }
            catch (ArgumentException)
            {
                return code.ToUpperInvariant();
            }
        }

        public static async Task<List<GameServer>> FetchAsync(long placeId, string currentJobId, Order order, bool excludeFull, ServerRegion? region)
        {
            var servers = new List<GameServer>();

            if (placeId == 0)
                return servers;

            List<GameServerResponse> live = await FetchLiveAsync(placeId);

            var stats = new Dictionary<string, GameServerResponse>(StringComparer.OrdinalIgnoreCase);

            foreach (GameServerResponse server in live)
            {
                if (!String.IsNullOrEmpty(server.Id))
                    stats[server.Id] = server;
            }

            if (region is null || region.IsAll)
            {
                servers.AddRange(stats.Values.Select(x => new GameServer
                {
                    JobId = x.Id,
                    Playing = x.Playing,
                    MaxPlayers = x.MaxPlayers,
                    Fps = x.Fps,
                    PlayerTokens = x.PlayerTokens,
                    IsCurrent = x.Id.Equals(currentJobId, StringComparison.OrdinalIgnoreCase)
                }));
            }
            else
            {
                foreach (RoValraRegionServer server in await FetchRegionIndexAsync(placeId, region.Code))
                {
                    if (String.IsNullOrEmpty(server.ServerId))
                        continue;

                    stats.TryGetValue(server.ServerId, out GameServerResponse? stat);

                    servers.Add(new GameServer
                    {
                        JobId = server.ServerId,
                        Playing = stat?.Playing,
                        MaxPlayers = stat?.MaxPlayers,
                        Fps = stat?.Fps,
                        PlayerTokens = stat?.PlayerTokens ?? [],
                        City = server.City,
                        Region = server.Region,
                        StartedAt = server.FirstSeenUtc,
                        PlaceVersion = server.PlaceVersion,
                        IsCurrent = server.ServerId.Equals(currentJobId, StringComparison.OrdinalIgnoreCase)
                    });
                }
            }

            if (excludeFull)
                servers.RemoveAll(x => x.IsFull && !x.IsCurrent);

            servers = order == Order.Ascending
                ? [.. servers.OrderBy(x => x.HasStats ? 0 : 1).ThenBy(x => x.Playing ?? 0)]
                : [.. servers.OrderBy(x => x.HasStats ? 0 : 1).ThenByDescending(x => x.Playing ?? 0)];

            return servers;
        }

        public static async Task PopulateIconsAsync(IReadOnlyCollection<GameServer> servers)
        {
            if (servers.Count == 0)
                return;

            try
            {
                var tokens = new List<string>();
                var seenTokens = new HashSet<string>(StringComparer.Ordinal);

                foreach (GameServer server in servers)
                {
                    int take = Math.Min(server.PlayerTokens.Count, MaxFaces);

                    for (int i = 0; i < take; i++)
                    {
                        string token = server.PlayerTokens[i];

                        if (seenTokens.Add(token))
                            tokens.Add(token);
                    }
                }

                Dictionary<string, string> real = tokens.Count > 0
                    ? await PlayerThumbnails.FetchByTokenAsync(tokens)
                    : [];

                var facesByServer = new Dictionary<GameServer, List<string>>(servers.Count);
                bool needsPool = false;

                foreach (GameServer server in servers)
                {
                    List<string> faces = Faces(server, real);

                    facesByServer[server] = faces;

                    if (faces.Count == 0)
                        needsPool = true;
                }

                IReadOnlyList<string> pool = needsPool
                    ? await PlayerThumbnails.FetchPoolAsync()
                    : [];

                var pending = new List<string>();

                foreach (GameServer server in servers)
                {
                    server.PlayerIcons.Clear();

                    List<string> faces = facesByServer[server];

                    if (faces.Count > 0)
                    {
                        server.PlayerIcons.AddRange(faces);

                        foreach (string url in faces)
                            pending.Add(url);
                    }
                    else
                    {
                        foreach (string url in Filler(server, pool))
                        {
                            server.PlayerIcons.Add(url);
                            pending.Add(url);
                        }
                    }
                }

                await PrefetchAsync(pending);

                foreach (GameServer server in servers)
                    server.RaiseAllChanged();
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to resolve server thumbnails");
                App.Logger.Error(ex);
            }
        }

        private static async Task PrefetchAsync(IEnumerable<string> urls)
        {
            var unique = urls
                .Where(x => !String.IsNullOrEmpty(x))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (unique.Count == 0)
                return;

            var options = new ParallelOptions { MaxDegreeOfParallelism = PrefetchConcurrency };

            await Parallel.ForEachAsync(unique, options, async (url, _) =>
            {
                try
                {
                    await ImageLoader.LoadAsync(url, AvatarDecodeWidth).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    App.Logger.Warn($"Failed to prefetch avatar {url}");
                    App.Logger.Error(ex);
                }
            }).ConfigureAwait(false);
        }

        private static List<string> Faces(GameServer server, Dictionary<string, string> resolved)
        {
            var faces = new List<string>(Math.Min(server.PlayerTokens.Count, MaxFaces));

            int take = Math.Min(server.PlayerTokens.Count, MaxFaces);

            for (int i = 0; i < take; i++)
            {
                if (resolved.TryGetValue(server.PlayerTokens[i], out string? url) && !String.IsNullOrEmpty(url))
                    faces.Add(url);
            }

            return faces;
        }

        private static IEnumerable<string> Filler(GameServer server, IReadOnlyList<string> pool)
        {
            if (pool.Count == 0)
                return [];

            int count = Math.Clamp(server.Playing ?? MaxFaces, 1, MaxFaces);
            int offset = (StringComparer.Ordinal.GetHashCode(server.JobId) & Int32.MaxValue) % pool.Count;

            return Enumerable.Range(0, count).Select(i => pool[(offset + i) % pool.Count]);
        }

        public static async Task PopulateDetailsAsync(long placeId, IReadOnlyList<GameServer> servers)
        {
            var wanted = servers
                .Take(DetailsReach)
                .Where(x => (x.StartedAt is null || x.PlaceVersion is null || x.City is null) && !String.IsNullOrEmpty(x.JobId))
                .ToList();

            if (placeId == 0 || wanted.Count == 0)
                return;

            var byId = new Dictionary<string, GameServer>(StringComparer.OrdinalIgnoreCase);

            foreach (GameServer server in wanted)
                byId.TryAdd(server.JobId, server);

            async Task FetchBatch(GameServer[] batch)
            {
                try
                {
                    var response = await Http.GetJson<RoValraRegionResponse>(new Uri(
                        $"https://apis.rovalra.com/v1/servers/details?place_id={placeId}&server_ids={String.Join(',', batch.Select(x => x.JobId))}"));

                    foreach (RoValraRegionServer detail in response?.Servers ?? [])
                    {
                        if (String.IsNullOrEmpty(detail.ServerId))
                            continue;

                        if (!byId.TryGetValue(detail.ServerId, out GameServer? server))
                            continue;

                        server.StartedAt ??= detail.FirstSeenUtc;

                        server.PlaceVersion ??= detail.PlaceVersion;

                        if (String.IsNullOrEmpty(server.City))
                            server.City = detail.City;

                        if (String.IsNullOrEmpty(server.Region))
                            server.Region = detail.Region;
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to fetch details for {batch.Length} servers");
                    App.Logger.Error(ex);
                }
            }

            await Task.WhenAll(wanted.Chunk(DetailsBatchSize).Select(FetchBatch));

            foreach (GameServer server in wanted)
                server.RaiseAllChanged();
        }

        public static async Task<HashSet<string>> StillRunningAsync(long placeId, IEnumerable<string> jobIds)
        {
            var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var ids = jobIds
                .Where(x => !String.IsNullOrEmpty(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (placeId == 0 || ids.Count == 0)
                return running;

            foreach (string[] batch in ids.Chunk(DetailsBatchSize))
            {
                try
                {
                    var response = await Http.GetJson<RoValraRegionResponse>(new Uri(
                        $"https://apis.rovalra.com/v1/servers/details?place_id={placeId}&server_ids={String.Join(',', batch)}"));

                    foreach (RoValraRegionServer server in response?.Servers ?? [])
                    {
                        if (!String.IsNullOrEmpty(server.ServerId))
                            running.Add(server.ServerId);
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to check whether {batch.Length} servers are still running");
                    App.Logger.Error(ex);
                }
            }

            return running;
        }

        public static async Task<(string? JobId, bool AlreadyClosest)> FindClosestAsync(long placeId, string currentJobId)
        {
            if (placeId == 0)
                return (null, false);

            try
            {
                var response = await Http.AuthGetJson<ApiPageResponse<GameServerResponse>>(
                    UrlBuilder.BuildApiUrl("games",
                        $"v2/games/{placeId}/servers/Public?cursor=&sortOrder=Desc&excludeFullGames=true&orderBy=BestLatency"));

                GameServerResponse? best = response?.Data?
                    .FirstOrDefault(x => !String.IsNullOrEmpty(x.Id) && x.Playing < x.MaxPlayers);

                if (best is null)
                    return (null, false);

                if (best.Id.Equals(currentJobId, StringComparison.OrdinalIgnoreCase))
                    return (null, true);

                return (best.Id, false);
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to find the closest server for {placeId}");
                App.Logger.Error(ex);

                throw;
            }
        }

        public static GameServer? PickHopTarget(IEnumerable<GameServer> servers)
        {
            var open = servers.Where(x => !x.IsCurrent && !x.IsFull).ToList();

            var candidates = open.Where(x => x.HasStats && x.Playing > 0).ToList();

            if (candidates.Count == 0)
                candidates = open;

            return candidates.Count == 0 ? null : candidates[RandomNumberGenerator.GetInt32(candidates.Count)];
        }

        internal static Task<List<GameServerResponse>> FetchLiveAsync(long placeId) =>
            FetchLivePagesAsync(placeId, DefaultStatsPages);

        internal static async Task<List<GameServerResponse>> FetchLivePagesAsync(long placeId, int maxPages)
        {
            var servers = new List<GameServerResponse>();
            string? cursor = null;

            try
            {
                for (int page = 0; page < maxPages; page++)
                {
                    var response = await Http.GetJson<ApiPageResponse<GameServerResponse>>(
                        UrlBuilder.BuildApiUrl("games", $"v1/games/{placeId}/servers/Public?limit={PageSize}&sortOrder=Desc&cursor={cursor}"));

                    if (response is null || response.Data is null || response.Data.Count == 0)
                        break;

                    servers.AddRange(response.Data);

                    cursor = response.NextPageCursor;

                    if (String.IsNullOrEmpty(cursor))
                        break;
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to fetch the server list");
                App.Logger.Error(ex);
            }

            return servers;
        }

        internal static async Task EnrichAsync(long placeId, IReadOnlyList<GameServer> servers)
        {
            if (placeId == 0 || servers.Count == 0)
                return;

            int matched = 0;
            int totalLive = 0;

            try
            {
                List<GameServerResponse> live = await FetchLivePagesAsync(placeId, EnrichStatsPages).ConfigureAwait(false);

                var statsById = new Dictionary<string, GameServerResponse>(StringComparer.OrdinalIgnoreCase);

                foreach (GameServerResponse s in live)
                {
                    if (!String.IsNullOrEmpty(s.Id))
                        statsById[s.Id] = s;
                }

                totalLive = statsById.Count;

                foreach (GameServer server in servers)
                {
                    if (!statsById.TryGetValue(server.JobId, out GameServerResponse? stat))
                        continue;

                    server.Playing = stat.Playing;
                    server.MaxPlayers = stat.MaxPlayers;
                    server.Fps = stat.Fps;
                    server.PlayerTokens = stat.PlayerTokens ?? [];
                    matched++;
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to enrich server stats");
                App.Logger.Error(ex);
            }

            App.Logger.Info($"Enriched {matched}/{servers.Count} servers from {totalLive} live entries");

            await Task.WhenAll(
                PopulateIconsAsync(servers),
                PopulateDetailsAsync(placeId, servers)).ConfigureAwait(false);
        }

        private static async Task<List<RoValraRegionServer>> FetchRegionIndexAsync(long placeId, string region)
        {
            var index = new List<RoValraRegionServer>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int? cursor = null;

            try
            {
                for (int page = 0; page < MaxRegionPages; page++)
                {
                    string query = $"https://apis.rovalra.com/v1/servers/region?place_id={placeId}&region={region}";

                    if (cursor is not null)
                        query += $"&cursor={cursor}";

                    var response = await Http.GetJson<RoValraRegionResponse>(new Uri(query));

                    if (response?.Servers is null)
                        break;

                    foreach (RoValraRegionServer server in response.Servers)
                    {
                        if (!String.IsNullOrEmpty(server.ServerId) && seen.Add(server.ServerId))
                            index.Add(server);
                    }

                    cursor = response.NextCursor;

                    if (cursor is null)
                        break;
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to fetch the {region} server index for {placeId}");
                App.Logger.Error(ex);
            }

            return index;
        }

        public static void Join(long placeId, string? jobId = null, string? accessCode = null)
        {
            if (placeId == 0)
                return;

            string query = $"placeId={placeId}";

            if (!String.IsNullOrEmpty(accessCode))
                query += $"&accessCode={Uri.EscapeDataString(accessCode)}";
            else if (!String.IsNullOrEmpty(jobId))
                query += $"&gameInstanceId={Uri.EscapeDataString(jobId)}";

            App.Logger.Info($"Joining {placeId}");

            Launch(query);
        }

        public static void Launch(string query) => LaunchDeeplink($"roblox://experiences/start?{query}");

        public static void LaunchDeeplink(string deeplink)
        {
            App.Logger.Info($"Launching {deeplink}");

            try
            {
                if (App.Clients.Player.Processes.IsRunning())
                {
                    string executablePath = App.Clients.PlayerDeployment.ExecutablePath;

                    if (!String.IsNullOrEmpty(executablePath) && File.Exists(executablePath))
                    {
                        App.Logger.Info($"Roblox is running, handing the deeplink to {executablePath}");

                        using var process = Process.Start(new ProcessStartInfo
                        {
                            FileName = executablePath,
                            Arguments = deeplink,
                            UseShellExecute = true
                        });

                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to launch the deeplink through the running client: {ex.Message}");
            }

            Threading.ShellExecute(deeplink);
        }

        public static Uri GamePage(long placeId) => UrlBuilder.BuildApiUrl("www", $"games/{placeId}");

        public static void OpenGamePage(long placeId) => Threading.ShellExecute(GamePage(placeId).ToString());
    }
}