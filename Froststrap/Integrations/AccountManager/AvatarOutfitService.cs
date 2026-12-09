// SPDX-FileCopyrightText: 2026 Froststrap
// Copyright (C) Froststrap Team
//
// SPDX-License-Identifier: MPL-2.0

using System.Text.Json.Nodes;

namespace Froststrap.Integrations.AccountManager
{
    internal static class AvatarOutfitService
    {
        internal sealed record Outfit(long Id, string Name, string? ThumbnailUrl);

        private static string? _csrfToken;
        private static long _userId;

        public static long UserId => _userId;

        public static void ResetUser() => _userId = 0;

        private static async Task<long> GetUserIdAsync()
        {
            if (_userId != 0)
                return _userId;

            if (!App.Cookies.Loaded)
                return 0;

            _userId = (await App.Cookies.GetAuthenticated())?.Id ?? 0;

            return _userId;
        }

        public static async Task<List<Outfit>> GetOutfitsAsync()
        {
            var outfits = new List<Outfit>();

            long userId = await GetUserIdAsync();

            if (userId == 0)
                return outfits;

            var created = new List<OutfitSummary>();
            string? paginationToken = null;

            for (int page = 0; page < 20; page++)
            {
                var query = new StringBuilder($"itemsPerPage=50&outfitType=1&isEditable=true&page=1");

                if (paginationToken is not null)
                    query.Append("&paginationToken=").Append(Uri.EscapeDataString(paginationToken));

                Uri listUrl = new UriBuilder(UrlBuilder.BuildApiUrl("avatar", $"v2/avatar/users/{userId}/outfits"))
                {
                    Query = query.ToString()
                }.Uri;

                using HttpResponseMessage listResponse = await App.Cookies.AuthGet(listUrl);

                if (!listResponse.IsSuccessStatusCode)
                {
                    App.Logger.Error($"Failed to load outfits for {userId}: {(int)listResponse.StatusCode}");
                    break;
                }

                OutfitPageResponse? response = JsonHelper.Deserialize<OutfitPageResponse>(await listResponse.Content.ReadAsStringAsync());

                if (response?.Data is null)
                    break;

                created.AddRange(response.Data.Where(outfit => outfit.Id > 0 && outfit.IsEditable));

                paginationToken = response.PaginationToken;

                if (string.IsNullOrEmpty(paginationToken))
                    break;
            }

            if (created.Count == 0)
                return outfits;

            Dictionary<long, string> thumbnails = await GetOutfitThumbnailsAsync([.. created.Select(outfit => outfit.Id)]);

            foreach (OutfitSummary outfit in created)
            {
                thumbnails.TryGetValue(outfit.Id, out string? thumbnail);
                string name = string.IsNullOrWhiteSpace(outfit.Name) ? $"Outfit {outfit.Id}" : outfit.Name;
                outfits.Add(new Outfit(outfit.Id, name, thumbnail));
            }

            return outfits;
        }

        private static async Task<Dictionary<long, string>> GetOutfitThumbnailsAsync(List<long> outfitIds)
        {
            var result = new Dictionary<long, string>();

            const int batchSize = 50;

            for (int i = 0; i < outfitIds.Count; i += batchSize)
            {
                string ids = string.Join(',', outfitIds.Skip(i).Take(batchSize));

                Uri url = new UriBuilder(UrlBuilder.BuildApiUrl("thumbnails", "v1/users/outfits"))
                {
                    Query = $"userOutfitIds={ids}&size=150x150&format=Png"
                }.Uri;

                try
                {
                    var response = await Http.GetJson<ApiArrayResponse<ThumbnailResponse>>(url);

                    if (response?.Data is null)
                        continue;

                    foreach (ThumbnailResponse item in response.Data)
                    {
                        if (item.TargetId > 0 && !string.IsNullOrEmpty(item.ImageUrl))
                            result[item.TargetId] = item.ImageUrl;
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to load outfit thumbnails: {ex.Message}");
                }
            }

            return result;
        }

        public static async Task<Dictionary<long, string>> GetPlaceNamesAsync(IEnumerable<long> placeIds)
        {
            var names = new Dictionary<long, string>();

            List<long> ids = [.. placeIds.Where(id => id > 0).Distinct()];

            if (ids.Count == 0 || !App.Cookies.Loaded)
                return names;

            const int batchSize = 50;

            for (int i = 0; i < ids.Count; i += batchSize)
            {
                string chunk = string.Join(',', ids.Skip(i).Take(batchSize));

                try
                {
                    List<PlaceDetailsResponse> places = await Http.AuthGetJson<List<PlaceDetailsResponse>>(
                        UrlBuilder.BuildApiUrl("games", $"v1/games/multiget-place-details?placeIds={chunk}"));

                    foreach (PlaceDetailsResponse place in places)
                    {
                        if (place.PlaceId > 0 && !string.IsNullOrWhiteSpace(place.Name))
                            names[place.PlaceId] = place.Name;
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to load place names: {ex.Message}");
                }
            }

            return names;
        }

        public static async Task ApplyForPlaceAsync(long? placeId)
        {
            if (placeId is not long id || !App.Settings.Prop.EnableAutoOutfit)
                return;

            long userId = await GetUserIdAsync();

            if (userId == 0)
                return;

            if (!App.Settings.Prop.AutoOutfitPlaceOutfits.TryGetValue($"{userId}:{id}", out long outfitId) || outfitId == 0)
                return;

            if (!App.Cookies.Loaded)
            {
                App.Logger.Warn("Skipping avatar outfit change, cookie access is not available");
                return;
            }

            App.Logger.Info($"Wearing outfit {outfitId} for place {id}");

            if (!await WearOutfitAsync(outfitId))
                App.Logger.Error($"Failed to wear outfit {outfitId}");
        }

        private static async Task<bool> WearOutfitAsync(long outfitId)
        {
            JsonNode? details = await GetOutfitDetailsAsync(outfitId);

            if (details is null)
                return false;

            string? avatarType = FindField(details, "playerAvatarType") is JsonValue typeValue
                && typeValue.TryGetValue(out string? type)
                ? type
                : null;

            var writes = new List<(string Endpoint, string Body)>();

            if (FindField(details, "bodyColor3s", "bodyColors") is JsonObject bodyColors)
                writes.Add(("v2/avatar/set-body-colors", bodyColors.ToJsonString()));

            if (FindField(details, "assets") is JsonArray assets && BuildAssets(assets) is JsonArray assetIds)
                writes.Add(("v2/avatar/set-wearing-assets", new JsonObject { ["assets"] = assetIds }.ToJsonString()));

            if (FindField(details, "scale", "scales") is JsonObject scales)
                writes.Add(("v1/avatar/set-scales", scales.ToJsonString()));

            if (writes.Count == 0)
            {
                App.Logger.Error($"Outfit {outfitId} has no wearable data: {details.ToJsonString()}");
                return false;
            }

            if (avatarType is not null)
            {
                using HttpResponseMessage typeResponse = await SendAsync(
                    HttpMethod.Post,
                    UrlBuilder.BuildApiUrl("avatar", "v1/avatar/set-player-avatar-type"),
                    new JsonObject { ["playerAvatarType"] = avatarType }.ToJsonString());

                if (!typeResponse.IsSuccessStatusCode)
                {
                    App.Logger.Error($"Failed to set avatar type for outfit {outfitId}: {(int)typeResponse.StatusCode}");
                    return false;
                }
            }

            bool ok = true;

            foreach ((string endpoint, string body) in writes)
            {
                using HttpResponseMessage response = await SendAsync(
                    HttpMethod.Post,
                    UrlBuilder.BuildApiUrl("avatar", endpoint),
                    body);

                if (!response.IsSuccessStatusCode)
                {
                    App.Logger.Error($"Failed to wear outfit {outfitId} ({endpoint}): {(int)response.StatusCode}");
                    ok = false;
                }
            }

            if (ok)
                App.Logger.Info($"Wearing outfit {outfitId}");

            return ok;
        }

        private static async Task<JsonNode?> GetOutfitDetailsAsync(long outfitId)
        {
            foreach (string version in (string[])["v3", "v4"])
            {
                Uri url = new UriBuilder(UrlBuilder.BuildApiUrl("avatar", $"{version}/outfits/{outfitId}/details"))
                {
                    Query = "checkAssetAvailability=true"
                }.Uri;

                using HttpResponseMessage response = await SendAsync(HttpMethod.Get, url);

                if (!response.IsSuccessStatusCode)
                    continue;

                if (JsonNode.Parse(await response.Content.ReadAsStringAsync()) is JsonNode details)
                    return details;
            }

            App.Logger.Error($"Failed to read outfit {outfitId}");
            return null;
        }

        private static JsonNode? FindField(JsonNode? node, params string[] names)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (string name in names)
                    {
                        if (obj.TryGetPropertyValue(name, out JsonNode? value) && value is not null)
                            return value;
                    }

                    foreach ((string _, JsonNode? child) in obj)
                    {
                        JsonNode? found = FindField(child, names);

                        if (found is not null)
                            return found;
                    }

                    break;

                case JsonArray array:
                    foreach (JsonNode? child in array)
                    {
                        JsonNode? found = FindField(child, names);

                        if (found is not null)
                            return found;
                    }

                    break;
            }

            return null;
        }

        private static JsonArray? BuildAssets(JsonArray assets)
        {
            var result = new JsonArray();

            foreach (JsonNode? asset in assets)
            {
                JsonNode? idNode = asset?["id"] ?? asset;

                if (idNode is not JsonValue value || !value.TryGetValue(out long id) || id == 0)
                    continue;

                result.Add((JsonNode)new JsonObject { ["id"] = JsonValue.Create(id) });
            }

            return result.Count == 0 ? null : result;
        }

        public static async Task<bool> RenameOutfitAsync(long outfitId, string name)
        {
            if (outfitId == 0 || string.IsNullOrWhiteSpace(name))
                return false;

            if (!App.Cookies.Loaded)
            {
                App.Logger.Warn("Skipping outfit rename, cookie access is not available");
                return false;
            }

            string body = new JsonObject
            {
                ["updateTypes"] = new JsonArray(JsonValue.Create("UpdateName")),
                ["outfitDefinition"] = new JsonObject
                {
                    ["updateOutfitModel"] = new JsonObject { ["name"] = name.Trim() }
                }
            }.ToJsonString();

            using HttpResponseMessage response = await SendAsync(
                HttpMethod.Patch,
                UrlBuilder.BuildApiUrl("avatar", $"v4/outfits/{outfitId}"),
                body);

            if (!response.IsSuccessStatusCode)
            {
                App.Logger.Error($"Failed to rename outfit {outfitId}: {(int)response.StatusCode}");
                return false;
            }

            App.Logger.Info($"Renamed outfit {outfitId} to {name.Trim()}");
            return true;
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, string? json = null)
        {
            async Task<HttpResponseMessage> SendAsync(string? csrfToken)
            {
                using var request = new HttpRequestMessage(method, url);

                if (csrfToken is not null)
                    request.Headers.Add("X-CSRF-TOKEN", csrfToken);

                if (json is not null)
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");

                return await App.Cookies.AuthRequest(request);
            }

            HttpResponseMessage response = await SendAsync(_csrfToken);

            if (response.StatusCode != HttpStatusCode.Forbidden)
                return response;

            if (!response.Headers.TryGetValues("x-csrf-token", out var values) || values.FirstOrDefault() is not { Length: > 0 } token)
                return response;

            response.Dispose();
            _csrfToken = token;

            return await SendAsync(token);
        }
    }
}