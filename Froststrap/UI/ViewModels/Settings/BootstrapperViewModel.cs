// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using CommunityToolkit.Mvvm.Input;
using Froststrap.Enums.AppStoragePresets;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;

namespace Froststrap.UI.ViewModels.Settings
{
    internal sealed class BootstrapperViewModel : NotifyPropertyChangedViewModel
    {
        private List<string> _availableRegions = [];
        private bool _isLoadingRegions;

        private static string GetCachePath() => Path.Combine(Paths.Cache, "DataCentersCache.json");

        private static async Task SaveDatacentersToCacheAsync(Dictionary<int, string> datacenterMap)
        {
            try
            {
                var regionDict = new Dictionary<string, List<int>>();
                foreach (var kvp in datacenterMap)
                {
                    if (!regionDict.TryGetValue(kvp.Value, out var list))
                    {
                        list = [];
                        regionDict[kvp.Value] = list;
                    }
                    list.Add(kvp.Key);
                }

                var sortedDict = regionDict
                    .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

                var cache = new DatacentersCache
                {
                    Regions = sortedDict,
                    LastUpdated = DateTime.UtcNow
                };

                Directory.CreateDirectory(Paths.Cache);
                var json = JsonHelper.Serialize(cache);
                await File.WriteAllTextAsync(GetCachePath(), json);
            }
            catch { /* ignore */ }
        }

        internal static bool HasFreshRegionCache()
        {
            string path = GetCachePath();
            return File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddDays(-7);
        }

        private static async Task<(List<string> regions, Dictionary<int, string> datacenterMap)?> LoadDatacentersFromCacheAsync(bool allowExpired = false)
        {
            try
            {
                if (!File.Exists(GetCachePath())) return null;

                var json = await File.ReadAllTextAsync(GetCachePath());
                var cache = JsonHelper.Deserialize<DatacentersCache>(json);

                if (cache == null) return null;

                if (!allowExpired && cache.LastUpdated < DateTime.UtcNow.AddDays(-7))
                    return null;

                var map = new Dictionary<int, string>();
                var regions = new List<string>();

                foreach (var kvp in cache.Regions)
                {
                    regions.Add(kvp.Key);
                    foreach (var id in kvp.Value)
                        map[id] = kvp.Key;
                }

                return (regions, map);
            }
            catch
            {
                return null;
            }
        }

        public BootstrapperViewModel()
        {
            foreach (var hz in (App.Settings.Prop.VirtualDisplayHzModes ?? []).Distinct().Order())
                VirtualDisplayHzEntries.Add(new HzEntry(hz, RemoveVirtualDisplayHz));

            AddVirtualDisplayHzCommand = new RelayCommand(AddVirtualDisplayHz);

            App.Cookies.StateChanged += (_, state) =>
                CookieLoadingFailed = state is not (CookieState.Success or CookieState.Unknown);

            _ = LoadAvailableRegionsAsync();
        }

        public static IEnumerable<SoftKeyProfile> SoftKeyProfiles => Enum.GetValues<SoftKeyProfile>();

        public bool LaunchWithVirtualDisplay
        {
            get => App.Settings.Prop.LaunchWithVirtualDisplay;
            set
            {
                // First enable: mint the EDID serial from mouse entropy
                // before committing the toggle.
                if (value && App.Settings.Prop.VirtualDisplaySerial == 0)
                {
                    _ = GenerateVirtualDisplaySerialThenEnableAsync();
                    return;
                }

                App.Settings.Prop.LaunchWithVirtualDisplay = value;
                OnPropertyChanged(nameof(LaunchWithVirtualDisplay));
            }
        }

        private async Task GenerateVirtualDisplaySerialThenEnableAsync()
        {
            var serial = await UI.Elements.Settings.VirtualDisplayEntropyDialog.RequestAsync();

            if (serial is { } value)
            {
                App.Settings.Prop.VirtualDisplaySerial = value;
                App.Logger.Info("Virtual display identity generated from mouse entropy");
                // Re-enter the setter with the serial now stored.
                LaunchWithVirtualDisplay = true;
            }
            else
            {
                App.Logger.Info("Virtual display identity generation cancelled");
                // Snap the toggle back off.
                OnPropertyChanged(nameof(LaunchWithVirtualDisplay));
            }
        }
        public string VirtualDisplayName
        {
            get => App.Settings.Prop.VirtualDisplayName;
            set
            {
                App.Settings.Prop.VirtualDisplayName = value;
                OnPropertyChanged(nameof(VirtualDisplayName));
            }
        }
        public int VirtualDisplayWidth
        {
            get => App.Settings.Prop.VirtualDisplayWidth;
            set
            {
                App.Settings.Prop.VirtualDisplayWidth = value;
                OnPropertyChanged(nameof(VirtualDisplayWidth));
            }
        }

        public int VirtualDisplayHeight
        {
            get => App.Settings.Prop.VirtualDisplayHeight;
            set
            {
                App.Settings.Prop.VirtualDisplayHeight = value;
                OnPropertyChanged(nameof(VirtualDisplayHeight));
            }
        }

        public ObservableCollection<HzEntry> VirtualDisplayHzEntries { get; } = [];

        public bool HasVirtualDisplayHzEntries => VirtualDisplayHzEntries.Count > 0;

        public ICommand AddVirtualDisplayHzCommand { get; }

        private string _newVirtualDisplayHz = "";
        public string NewVirtualDisplayHz
        {
            get => _newVirtualDisplayHz;
            set
            {
                _newVirtualDisplayHz = value;
                OnPropertyChanged(nameof(NewVirtualDisplayHz));
            }
        }

        private void AddVirtualDisplayHz()
        {
            if (!double.TryParse(NewVirtualDisplayHz, NumberStyles.Float, CultureInfo.InvariantCulture, out var hz)
                || hz <= 0 || double.IsInfinity(hz))
                return;

            if (VirtualDisplayHzEntries.All(e => e.Value != hz))
            {
                int index = 0;
                while (index < VirtualDisplayHzEntries.Count && VirtualDisplayHzEntries[index].Value < hz)
                    index++;

                VirtualDisplayHzEntries.Insert(index, new HzEntry(hz, RemoveVirtualDisplayHz));
                SaveVirtualDisplayHz();
            }

            NewVirtualDisplayHz = "";
        }

        private void RemoveVirtualDisplayHz(HzEntry entry)
        {
            VirtualDisplayHzEntries.Remove(entry);
            SaveVirtualDisplayHz();
        }

        private void SaveVirtualDisplayHz()
        {
            App.Settings.Prop.VirtualDisplayHzModes = [.. VirtualDisplayHzEntries.Select(e => e.Value)];
            App.Settings.Save();
            OnPropertyChanged(nameof(HasVirtualDisplayHzEntries));
        }

        internal sealed class HzEntry
        {
            public double Value { get; }
            public string Display => $"{Value.ToString("0.##", CultureInfo.InvariantCulture)} Hz";
            public ICommand RemoveCommand { get; }

            public HzEntry(double value, Action<HzEntry> removeAction)
            {
                Value = value;
                RemoveCommand = new RelayCommand(() => removeAction(this));
            }
        }

        public bool SoftKeyEnabled
        {
            get => App.Settings.Prop.SoftKeyEnabled;
            set
            {
                App.Settings.Prop.SoftKeyEnabled = value;
                OnPropertyChanged(nameof(SoftKeyEnabled));
            }
        }

        public SoftKeyProfile SoftKeyProfile
        {
            get => App.Settings.Prop.SoftKeyProfile;
            set
            {
                App.Settings.Prop.SoftKeyProfile = value;
                OnPropertyChanged(nameof(SoftKeyProfile));
            }
        }

        public static bool EnableRobloxBackgroundApp
        {
            get => App.Settings.Prop.EnableRobloxBackgroundApp;
            set => App.Settings.Prop.EnableRobloxBackgroundApp = value;
        }

        public IReadOnlyCollection<RobloxTheme> RobloxThemes { get; } = RobloxThemeEx.Selections;

        public static RobloxTheme RobloxTheme
        {
            get => App.Settings.Prop.RobloxTheme;
            set => App.Settings.Prop.RobloxTheme = value;
        }

        public static bool BackgroundUpdates
        {
            get => App.Settings.Prop.BackgroundUpdatesEnabled;
            set => App.Settings.Prop.BackgroundUpdatesEnabled = value;
        }

        public static bool CloseCrashHandler
        {
            get => App.Settings.Prop.AutoCloseCrashHandler;
            set => App.Settings.Prop.AutoCloseCrashHandler = value;
        }

        public static bool ConfirmLaunches
        {
            get => App.Settings.Prop.ConfirmLaunches;
            set => App.Settings.Prop.ConfirmLaunches = value;
        }
        public IEnumerable<FullscreenMode> FullscreenModes { get; } = Enum.GetValues<FullscreenMode>();

        public static FullscreenMode FullscreenMode
        {
            get => App.Settings.Prop.FullscreenMode;
            set
            {
                App.Settings.Prop.FullscreenMode = value;

                switch (value)
                {
                    case FullscreenMode.Exclusive:
                        if (App.FastFlags.GetPreset("Rendering.ManualFullscreen") != "False")
                            App.FastFlags.SetPreset("Rendering.ManualFullscreen", "False");
                        break;

                    case FullscreenMode.Borderless:
                        if (App.FastFlags.GetPreset("Rendering.ManualFullscreen") is not null)
                            App.FastFlags.SetPreset("Rendering.ManualFullscreen", null);
                        break;

                    case FullscreenMode.Normal:
                    default:
                        break;
                }

                App.FastFlags.Save();
            }
        }

        public static bool CookieLoadingFinished => true;

        public bool CookieAccess
        {
            get => App.Settings.Prop.AllowCookieAccess;
            set
            {
                App.Settings.Prop.AllowCookieAccess = value;
                if (value)
                    Task.Run(App.Cookies.LoadCookies);

                OnPropertyChanged(nameof(CookieAccess));
            }
        }

        private bool _cookieLoadingFailed;
        public bool CookieLoadingFailed
        {
            get => _cookieLoadingFailed;
            set
            {
                _cookieLoadingFailed = value;
                OnPropertyChanged(nameof(CookieLoadingFailed));
            }
        }

        public bool EnableBetterMatchmaking
        {
            get => App.Settings.Prop.EnableBetterMatchmaking;
            set
            {
                App.Settings.Prop.EnableBetterMatchmaking = value;
                OnPropertyChanged(nameof(EnableBetterMatchmaking));
            }
        }

        public string SelectedRegion
        {
            get => App.Settings.Prop.SelectedRegion;
            set
            {
                App.Settings.Prop.SelectedRegion = value;
                OnPropertyChanged(nameof(SelectedRegion));
            }
        }

        public List<string> AvailableRegions
        {
            get => _availableRegions;
            set
            {
                _availableRegions = value;
                OnPropertyChanged(nameof(AvailableRegions));
            }
        }

        public bool IsLoadingRegions
        {
            get => _isLoadingRegions;
            set
            {
                _isLoadingRegions = value;
                OnPropertyChanged(nameof(IsLoadingRegions));
            }
        }

        private async Task LoadAvailableRegionsAsync()
        {
            List<string> baseRegions;

            var cacheResult = await LoadDatacentersFromCacheAsync();
            if (cacheResult != null)
            {
                baseRegions = cacheResult.Value.regions;
                AvailableRegions = BuildAvailableRegionsWithCurrent(baseRegions);
                await SyncSelectedRegionAfterLoad();
                return;
            }

            IsLoadingRegions = true;

            try
            {
                var result = await Integrations.RobloxServerFetcher.Shared.GetDatacentersAsync();

                if (result is not null)
                {
                    var regions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var map = new Dictionary<int, string>();

                    foreach (var region in result.Value.datacenterMap.Values)
                    {
                        if (!string.IsNullOrEmpty(region))
                            regions.Add(region);
                    }

                    foreach (var kvp in result.Value.datacenterMap)
                        map[kvp.Key] = kvp.Value;

                    baseRegions = [.. regions.OrderBy(r => r, StringComparer.OrdinalIgnoreCase)];
                    await SaveDatacentersToCacheAsync(map);
                }
                else
                {
                    baseRegions = [];
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to load available regions");

                var stale = await LoadDatacentersFromCacheAsync(allowExpired: true);
                if (stale != null)
                {
                    baseRegions = stale.Value.regions;
                }
                else
                {
                    baseRegions = [];
                }
            }
            finally
            {
                IsLoadingRegions = false;
            }

            AvailableRegions = BuildAvailableRegionsWithCurrent(baseRegions);
            await SyncSelectedRegionAfterLoad();
        }

        private List<string> BuildAvailableRegionsWithCurrent(IEnumerable<string> baseRegions)
        {
            var list = new List<string>
            {
                "Auto"
            };

            foreach (var region in baseRegions)
            {
                if (!string.Equals(region, "Auto", StringComparison.OrdinalIgnoreCase))
                    list.Add(region);
            }

            string current = SelectedRegion;
            if (!string.IsNullOrEmpty(current) &&
                !string.Equals(current, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                bool exists = list.Any(r => string.Equals(r?.Trim(), current?.Trim(),
                    StringComparison.OrdinalIgnoreCase));
                if (!exists)
                {
                    list.Add(current);
                }
            }

            return list;
        }

        private async Task SyncSelectedRegionAfterLoad()
        {
            await Task.Delay(50);

            string current = SelectedRegion;

            if (!AvailableRegions.Any(r => string.Equals(r?.Trim(), current?.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                SelectedRegion = AvailableRegions.FirstOrDefault() ?? string.Empty;
            }
            else
            {
                var match = AvailableRegions.FirstOrDefault(r =>
                    string.Equals(r?.Trim(), current?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null && match != current)
                {
                    SelectedRegion = match;
                }
                else
                {
                    var original = SelectedRegion;
                    SelectedRegion = null!;
                    await Task.Delay(10);
                    SelectedRegion = original;
                }
            }
        }

        public static CleanerOptions SelectedCleanUpMode
        {
            get => App.Settings.Prop.CleanerOptions;
            set => App.Settings.Prop.CleanerOptions = value;
        }

        public IEnumerable<CleanerOptions> CleanerOptions { get; } = CleanerOptionsEx.Selections;

        public static CleanerOptions CleanerOption
        {
            get => App.Settings.Prop.CleanerOptions;
            set
            {
                App.Settings.Prop.CleanerOptions = value;
            }
        }

        private readonly List<string> CleanerItems = App.Settings.Prop.CleanerDirectories;

        public bool CleanerLogs
        {
            get => CleanerItems.Contains("RobloxLogs");
            set
            {
                if (value)
                    CleanerItems.Add("RobloxLogs");
                else
                    CleanerItems.Remove("RobloxLogs");
            }
        }

        public bool CleanerCache
        {
            get => CleanerItems.Contains("RobloxCache");
            set
            {
                if (value)
                    CleanerItems.Add("RobloxCache");
                else
                    CleanerItems.Remove("RobloxCache");
            }
        }

        public bool CleanerFroststrap
        {
            get => CleanerItems.Contains("FroststrapLogs");
            set
            {
                if (value)
                    CleanerItems.Add("FroststrapLogs");
                else
                    CleanerItems.Remove("FroststrapLogs");
            }
        }
    }
}
