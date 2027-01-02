// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.UI.ViewModels
{
    /// <summary>The better matchmaking toggle and its region list, shared by the settings and onboarding pages.</summary>
    internal abstract class RegionPickerViewModel : NotifyPropertyChangedViewModel
    {
        private const string AutoRegion = "Auto";
        private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);

        private static string CachePath => Path.Combine(Paths.Cache, "DataCentersCache.json");

        private List<string> _availableRegions = [];
        private string? _selectedRegion;
        private bool _isLoadingRegions;

        protected RegionPickerViewModel() => _ = LoadAvailableRegionsAsync();

        public bool EnableBetterMatchmaking
        {
            get => App.Settings.Prop.EnableBetterMatchmaking;
            set
            {
                App.Settings.Prop.EnableBetterMatchmaking = value;
                OnPropertyChanged(nameof(EnableBetterMatchmaking));
            }
        }

        // separate from the saved setting, as the dropdown can clear its selection when the region list changes
        public string? SelectedRegion
        {
            get => _selectedRegion;
            set
            {
                _selectedRegion = value;
                OnPropertyChanged(nameof(SelectedRegion));

                if (!string.IsNullOrEmpty(value))
                    App.Settings.Prop.SelectedRegion = value;
            }
        }

        public List<string> AvailableRegions
        {
            get => _availableRegions;
            private set => SetProperty(ref _availableRegions, value);
        }

        public bool IsLoadingRegions
        {
            get => _isLoadingRegions;
            private set => SetProperty(ref _isLoadingRegions, value);
        }

        internal static bool HasFreshRegionCache() =>
            File.Exists(CachePath) && File.GetLastWriteTimeUtc(CachePath) > DateTime.UtcNow - CacheLifetime;

        private async Task LoadAvailableRegionsAsync()
        {
            var regions = await LoadCachedRegionsAsync();

            if (regions is null)
            {
                IsLoadingRegions = true;

                try
                {
                    regions = await FetchRegionsAsync();
                }
                catch (Exception ex)
                {
                    App.Logger.Error(ex, "Failed to load available regions");
                }

                // an outdated list is better than none
                regions ??= await LoadCachedRegionsAsync(allowExpired: true);
                IsLoadingRegions = false;
            }

            string? saved = App.Settings.Prop.SelectedRegion?.Trim();

            List<string> list = [AutoRegion, .. (regions ?? []).Where(r => !IsSameRegion(r, AutoRegion))];
            if (!string.IsNullOrEmpty(saved) && !list.Exists(r => IsSameRegion(r, saved)))
                list.Add(saved);

            AvailableRegions = list;
            SelectedRegion = list.Find(r => IsSameRegion(r, saved)) ?? AutoRegion;
        }

        private static bool IsSameRegion(string region, string? other) =>
            string.Equals(region.Trim(), other, StringComparison.OrdinalIgnoreCase);

        private static async Task<List<string>?> FetchRegionsAsync()
        {
            if (await Integrations.RobloxServerFetcher.Shared.GetDatacentersAsync() is not { } result)
                return null;

            var datacenters = result.datacenterMap
                .Where(x => !string.IsNullOrEmpty(x.Value))
                .GroupBy(x => x.Value, x => x.Key, StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.ToList());

            try
            {
                Directory.CreateDirectory(Paths.Cache);
                await File.WriteAllTextAsync(CachePath, JsonHelper.Serialize(new DatacentersCache
                {
                    Regions = datacenters,
                    LastUpdated = DateTime.UtcNow
                }));
            }
            catch (Exception ex)
            {
                App.Logger.Warn($"Failed to cache the region list: {ex.Message}");
            }

            return [.. datacenters.Keys];
        }

        private static async Task<List<string>?> LoadCachedRegionsAsync(bool allowExpired = false)
        {
            try
            {
                if (!File.Exists(CachePath))
                    return null;

                var cache = JsonHelper.Deserialize<DatacentersCache>(await File.ReadAllTextAsync(CachePath));

                if (cache is null || (!allowExpired && cache.LastUpdated < DateTime.UtcNow - CacheLifetime))
                    return null;

                return [.. cache.Regions.Keys];
            }
            catch (Exception ex)
            {
                App.Logger.Warn($"Failed to read the cached region list: {ex.Message}");
                return null;
            }
        }
    }
}
