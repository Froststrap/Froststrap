// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using Froststrap.Integrations.AccountManager;
using Froststrap.UI.Elements.Base;
using Froststrap.UI.Elements.Settings;
using Froststrap.UI.Elements.Bootstrapper;
using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.Localisation;
using System.IO.Compression;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;

namespace Froststrap.UI.ViewModels.Settings
{
    internal sealed partial class AppearanceViewModel : NotifyPropertyChangedViewModel
    {
        private static readonly string[] _zipFilter = ["*.zip"];
        private static readonly string[] JsonPatterns = ["*.json"];
        private static readonly JsonSerializerOptions SerializationOptions = new() { WriteIndented = true };
        private CustomThemeCycleSelectionWrapper? _selectedThemeWrapper;
        private CustomDialog? _customThemePreview;
        private Action? _themeReloadHandler;

        public ICommand PreviewBootstrapperCommand => new RelayCommand(PreviewBootstrapper);
        public ICommand PreviewCustomThemeCommand => new RelayCommand(() => PreviewCustomTheme());
        public IAsyncRelayCommand BrowseCustomIconLocationCommand => new AsyncRelayCommand<Control>(async c => await BrowseCustomIconLocation(c));
        public IAsyncRelayCommand BrowseCustomRobloxIconLocationCommand => new AsyncRelayCommand<Control>(async c => await BrowseCustomRobloxIconLocation(c));

        public ICommand AddCustomThemeCommand => new RelayCommand<Control>(async c => await AddCustomTheme(c));
        public ICommand EditCustomThemeCommand => new RelayCommand<Control>(async c => await EditCustomTheme(c));
        public ICommand ExportCustomThemeCommand => new RelayCommand<Control>(async c => await ExportCustomTheme(c));
        public IAsyncRelayCommand DeleteCustomThemeCommand => new AsyncRelayCommand(() => Task.Run(DeleteCustomTheme));
        public IAsyncRelayCommand RenameCustomThemeCommand => new AsyncRelayCommand(() => Task.Run(RenameCustomTheme));

        private async void PreviewBootstrapper()
        {
            App.FrostRPC?.SetDialog("Preview Launcher");

            IBootstrapperDialog dialog = await App.Settings.Prop.BootstrapperStyle.GetNew();

            dialog.Message = App.Settings.Prop.BootstrapperStyle == BootstrapperStyle.ByfronDialog
                ? Strings.Bootstrapper_StylePreview_ImageCancel
                : Strings.Bootstrapper_StylePreview_TextCancel;

            dialog.CancelEnabled = true;
            dialog.ShowBootstrapper();

            App.FrostRPC?.ClearDialog();
        }

        private async Task BrowseCustomIconLocation(Control? control)
        {
            if (control is null) return;

            var topLevel = TopLevel.GetTopLevel(control);
            if (topLevel is not Window parentWindow) return;

            var storageProvider = parentWindow.StorageProvider;

            var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select Icon File",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.ico", "*.png", "*.jpg", "*.jpeg", "*.bmp"] }]
            });

            if (files.Count > 0)
            {
                CustomIconLocation = files[0].Path.LocalPath;
                OnPropertyChanged(nameof(CustomIconLocation));
            }
        }

        private async Task BrowseCustomRobloxIconLocation(Control? control)
        {
            if (control is null) return;

            var topLevel = TopLevel.GetTopLevel(control);
            if (topLevel is not Window parentWindow) return;

            var storageProvider = parentWindow.StorageProvider;

            var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select Roblox Icon File",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.ico", "*.png", "*.jpg", "*.jpeg", "*.bmp"] }]
            });

            if (files.Count > 0)
            {
                CustomRobloxIconLocation = files[0].Path.LocalPath;
                OnPropertyChanged(nameof(CustomRobloxIconLocation));
            }
        }

        public static IReadOnlyList<LanguageOption> Languages => LanguageOption.All;

        public LanguageOption SelectedLanguage
        {
            get => LanguageOption.Find(App.Settings.Prop.Locale);
            set
            {
                if (value is null || value.Identifier == App.Settings.Prop.Locale)
                    return;

                string identifier = value.Identifier;

                App.Settings.Prop.Locale = identifier;
                OnPropertyChanged(nameof(SelectedLanguage));

                Locale.Set(identifier);
                App.LoadRemoteTranslations();
            }
        }

        public ObservableCollection<BootstrapperIconEntry> Icons { get; set; } = [];

        public BootstrapperIcon Icon
        {
            get => App.Settings.Prop.BootstrapperIcon;
            set
            {
                App.Settings.Prop.BootstrapperIcon = value;
                OnPropertyChanged(nameof(IsCustomIconSelected));
            }
        }

        public static bool IsCustomIconSelected => App.Settings.Prop.BootstrapperIcon == BootstrapperIcon.IconCustom;

        public ObservableCollection<RobloxIconEntry> RobloxIcons { get; set; } = [];

        public RobloxIcon RobloxIcon
        {
            get => App.Settings.Prop.RobloxIcon;
            set
            {
                App.Settings.Prop.RobloxIcon = value;
                OnPropertyChanged(nameof(IsCustomRobloxIconSelected));
            }
        }

        public static bool IsCustomRobloxIconSelected => App.Settings.Prop.RobloxIcon == RobloxIcon.IconCustom;

        public static bool DisableAnimations
        {
            get => App.Settings.Prop.DisableAnimations;
            set
            {
                App.Settings.Prop.DisableAnimations = value;
                if (value)
                    App.ApplyAnimationSettings();
                else
                    App.RemoveAnimationSettings();
            }
        }

        public static IEnumerable<WindowsBackdrops> BackdropOptions => Enum.GetValues<WindowsBackdrops>().Where(GlobalViewModel.IsBackdropSupported);

        public WindowsBackdrops SelectedBackdrop
        {
            get => App.Settings.Prop.SelectedBackdrop;
            set
            {
                var newValue = GlobalViewModel.IsBackdropSupported(value) ? value : WindowsBackdrops.None;
                if (App.Settings.Prop.SelectedBackdrop != newValue)
                {
                    App.Settings.Prop.SelectedBackdrop = newValue;
                    OnPropertyChanged(nameof(SelectedBackdrop));
                    AvaloniaWindow.UpdateBackdropForAllWindows();
                }
            }
        }

        public static string Title
        {
            get => App.Settings.Prop.BootstrapperTitle;
            set => App.Settings.Prop.BootstrapperTitle = value;
        }

        public static bool ShowInfo
        {
            get => App.Settings.Prop.BootstrapperShowInfo;
            set => App.Settings.Prop.BootstrapperShowInfo = value;
        }

        public string CustomIconLocation
        {
            get => App.Settings.Prop.BootstrapperIconCustomLocation;
            set
            {
                if (string.IsNullOrEmpty(value))
                {
                    if (App.Settings.Prop.BootstrapperIcon == BootstrapperIcon.IconCustom)
                        App.Settings.Prop.BootstrapperIcon = BootstrapperIcon.IconFroststrap;
                }
                else
                {
                    App.Settings.Prop.BootstrapperIcon = BootstrapperIcon.IconCustom;
                }

                App.Settings.Prop.BootstrapperIconCustomLocation = value;
                BootstrapperIconEx.InvalidateCustomIcon();

                var customEntry = Icons.FirstOrDefault(e => e.IconType == BootstrapperIcon.IconCustom);
                customEntry?.RefreshImage();

                OnPropertyChanged(nameof(Icon));
                OnPropertyChanged(nameof(Icons));

                if (!App.Settings.Prop.EnableActivityTracking && App.Settings.Prop.EnableWindowManipulation)
                {
                    App.Settings.Prop.EnableWindowManipulation = true;
                    WindowManipulationEnabled = false;
                }
            }
        }

        public bool WindowManipulationEnabled
        {
            get => ActivityTrackingEnabled && App.Settings.Prop.EnableWindowManipulation;
            set
            {
                if (value && !ActivityTrackingEnabled)
                    return;

                if (App.Settings.Prop.EnableWindowManipulation == value)
                    return;

                App.Settings.Prop.EnableWindowManipulation = value;

                if (!value)
                {
                    App.Settings.Prop.RobloxTitle = "Roblox";
                    App.Settings.Prop.RobloxIcon = RobloxIcon.IconDefault;
                    App.Settings.Prop.RobloxIconCustomLocation = "";
                    App.Settings.Prop.AutoChangeTitle = false;
                    App.Settings.Prop.AutoChangeTitleWithPlayerCount = false;
                    App.Settings.Prop.AutoChangeIcon = false;

                    OnPropertyChanged(nameof(WindowTitle));
                    OnPropertyChanged(nameof(RobloxIcon));
                    OnPropertyChanged(nameof(CustomRobloxIconLocation));
                    OnPropertyChanged(nameof(IsCustomRobloxIconSelected));
                    OnPropertyChanged(nameof(AutoChangeTitle));
                    OnPropertyChanged(nameof(AutoChangeTitlePlayerCounter));
                    OnPropertyChanged(nameof(AutoChangeIcon));
                }

                OnPropertyChanged(nameof(WindowManipulationEnabled));
            }
        }

        public bool ActivityTrackingEnabled
        {
            get => App.Settings.Prop.EnableActivityTracking;
            set
            {
                if (App.Settings.Prop.EnableActivityTracking == value)
                    return;

                App.Settings.Prop.EnableActivityTracking = value;
                OnPropertyChanged(nameof(ActivityTrackingEnabled));
                OnPropertyChanged(nameof(WindowManipulationEnabled));
            }
        }

        public string CustomRobloxIconLocation
        {
            get => App.Settings.Prop.RobloxIconCustomLocation;
            set
            {
                if (string.IsNullOrEmpty(value))
                {
                    if (App.Settings.Prop.RobloxIcon == RobloxIcon.IconCustom)
                        App.Settings.Prop.RobloxIcon = RobloxIcon.IconDefault;
                }
                else
                {
                    App.Settings.Prop.RobloxIcon = RobloxIcon.IconCustom;
                }

                App.Settings.Prop.RobloxIconCustomLocation = value;
                RobloxIconEx.InvalidateCustomIcon();

                var customEntry = RobloxIcons.FirstOrDefault(e => e.IconType == RobloxIcon.IconCustom);
                customEntry?.RefreshImage();

                OnPropertyChanged(nameof(RobloxIcon));
                OnPropertyChanged(nameof(RobloxIcons));
            }
        }

        public string WindowTitle
        {
            get => App.Settings.Prop.RobloxTitle;
            set
            {
                App.Settings.Prop.RobloxTitle = value;
                OnPropertyChanged(nameof(WindowTitle));
            }
        }

        public AppearanceViewModel()
        {
            foreach (var entry in BootstrapperIconEx.Selections)
                Icons.Add(new() { IconType = entry });

            foreach (var entry in RobloxIconEx.Selections)
                RobloxIcons.Add(new() { IconType = entry });

            PopulateCustomThemes();
            InitializeGradientStops();

            RefreshAssignedPlaces();
            App.Cookies.StateChanged += OnCookieStateChanged;

            if (HasAccount)
                _ = LoadAutoOutfitsAsync();
        }

        private void OnCookieStateChanged(object? sender, CookieState state)
        {
            if (state == CookieState.Success)
                AvatarOutfitService.ResetUser();

            _hasAccount = App.Cookies.Loaded;
            _userId = AvatarOutfitService.UserId;
            _placeNames.Clear();
            _placeUniverses.Clear();
            OutfitOptions.Clear();
            _autoOutfitsLoaded = false;
            SyncSelection();
            RefreshAssignedPlaces();
            OnPropertyChanged(nameof(HasAccount));
            OnPropertyChanged(nameof(AutoOutfitEnabled));

            if (_hasAccount)
                _ = LoadAutoOutfitsAsync();
        }

        public bool AutoChangeTitle
        {
            get => App.Settings.Prop.AutoChangeTitle;
            set
            {
                App.Settings.Prop.AutoChangeTitle = value;

                if (!value)
                {
                    AutoChangeTitlePlayerCounter = false;
                    OnPropertyChanged(nameof(AutoChangeTitlePlayerCounter));
                }

                OnPropertyChanged(nameof(AutoChangeTitle));
            }
        }

        public bool AutoChangeTitlePlayerCounter
        {
            get => App.Settings.Prop.AutoChangeTitleWithPlayerCount;
            set
            {
                App.Settings.Prop.AutoChangeTitleWithPlayerCount = value;
                OnPropertyChanged(nameof(AutoChangeTitlePlayerCounter));
            }
        }

        public bool AutoChangeIcon
        {
            get => App.Settings.Prop.AutoChangeIcon;
            set
            {
                App.Settings.Prop.AutoChangeIcon = value;
                OnPropertyChanged(nameof(AutoChangeIcon));
            }
        }

        private string _autoOutfitPlaceId = "";
        private AutoOutfitOption _selectedAutoOutfit = new() { Id = 0, Name = Strings.Menu_Appearance_AutoOutfit_None };
        private AutoOutfitPlaceEntry? _selectedPlace;
        private readonly Dictionary<long, string> _placeNames = [];
        private readonly Dictionary<long, long> _placeUniverses = [];
        private bool _hasAccount = App.Cookies.Loaded;
        private long _userId = AvatarOutfitService.UserId;
        private bool _autoOutfitsLoaded;
        private bool _autoOutfitsError;
        private bool _isAutoOutfitsLoading;

        public ObservableCollection<AutoOutfitOption> OutfitOptions { get; } = [];

        public ObservableCollection<AutoOutfitPlaceEntry> AssignedPlaces { get; } = [];

        public ICommand OpenOutfitPickerCommand => new RelayCommand<Control>(async control => await OpenOutfitPickerAsync(control));

        public ICommand RemoveSelectedPlaceCommand => new RelayCommand(() => _selectedPlace?.RemoveCommand.Execute(null));

        public bool IsAutoOutfitsLoading
        {
            get => _isAutoOutfitsLoading;
            private set => SetProperty(ref _isAutoOutfitsLoading, value);
        }

        public bool HasAccount => _hasAccount;

        private string PlaceKey(long placeId) => $"{_userId}:{placeId}";

        private IEnumerable<(long PlaceId, long OutfitId)> EnumeratePlaceOutfits()
        {
            if (_userId == 0)
                yield break;

            string prefix = $"{_userId}:";

            foreach ((string key, long outfitId) in App.Settings.Prop.AutoOutfitPlaceOutfits.ToArray())
            {
                if (!key.StartsWith(prefix, StringComparison.Ordinal))
                    continue;

                if (!long.TryParse(key.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long placeId))
                    continue;

                yield return (placeId, outfitId);
            }
        }

        public bool AutoOutfitEnabled
        {
            get => HasAccount && App.Settings.Prop.EnableAutoOutfit;
            set
            {
                if (!HasAccount)
                {
                    OnPropertyChanged(nameof(AutoOutfitEnabled));
                    return;
                }

                App.Settings.Prop.EnableAutoOutfit = value;
                OnPropertyChanged(nameof(AutoOutfitEnabled));

                if (value && !_autoOutfitsLoaded)
                    _ = LoadAutoOutfitsAsync();
            }
        }

        public string AutoOutfitPlaceId
        {
            get => _autoOutfitPlaceId;
            set
            {
                if (_autoOutfitPlaceId == value)
                    return;

                _autoOutfitPlaceId = value;
                OnPropertyChanged(nameof(AutoOutfitPlaceId));
                OnPropertyChanged(nameof(HasSelectedPlace));
                SyncSelection();

                _selectedPlace = AssignedPlaces.FirstOrDefault(place => place.PlaceId == PlaceIdValue);
                OnPropertyChanged(nameof(SelectedPlace));
                OnPropertyChanged(nameof(HasSelectedEntry));
            }
        }

        public AutoOutfitPlaceEntry? SelectedPlace
        {
            get => _selectedPlace;
            set
            {
                _selectedPlace = value;
                OnPropertyChanged(nameof(SelectedPlace));
                OnPropertyChanged(nameof(HasSelectedEntry));

                if (value is null)
                    return;

                _suppressGameSearch = true;
                try
                {
                    GameSearchQuery = value.GameName;
                }
                finally
                {
                    _suppressGameSearch = false;
                }

                _gameSearchGeneration++;
                IsGameSearchFlyoutOpen = false;
                AutoOutfitPlaceId = value.PlaceId.ToString(CultureInfo.InvariantCulture);
            }
        }

        public AutoOutfitOption? SelectedAutoOutfit
        {
            get => _selectedAutoOutfit;
            set
            {
                if (value is null || ReferenceEquals(_selectedAutoOutfit, value))
                    return;

                _selectedAutoOutfit = value;
                OnPropertyChanged(nameof(SelectedAutoOutfit));

                foreach (AutoOutfitOption option in OutfitOptions)
                    option.IsSelected = ReferenceEquals(option, value);

                long placeId = PlaceIdValue;
                if (placeId == 0)
                    return;

                _ = AssignOutfitAsync(placeId, value);
            }
        }

        private async Task AssignOutfitAsync(long placeId, AutoOutfitOption option)
        {
            Dictionary<string, long> stored = App.Settings.Prop.AutoOutfitPlaceOutfits;

            if (option.IsNone)
            {
                stored.Remove(PlaceKey(placeId));
            }
            else
            {
                long universeId = await GetUniverseIdAsync(placeId);
                List<long> replaced = [];

                foreach ((long other, long _) in EnumeratePlaceOutfits())
                {
                    if (other == placeId)
                        continue;

                    long otherUniverse = await GetUniverseIdAsync(other);

                    bool sameGame = universeId != 0 && otherUniverse == universeId;

                    if (!sameGame
                        && universeId == 0
                        && _placeNames.TryGetValue(placeId, out string? mine)
                        && _placeNames.TryGetValue(other, out string? theirs))
                    {
                        sameGame = string.Equals(mine, theirs, StringComparison.OrdinalIgnoreCase);
                    }

                    if (sameGame)
                        replaced.Add(other);
                }

                foreach (long other in replaced)
                    stored.Remove(PlaceKey(other));

                stored[PlaceKey(placeId)] = option.Id;
            }

            App.Settings.SaveSetting(nameof(App.Settings.Prop.AutoOutfitPlaceOutfits));
            await RefreshAssignedPlacesAsync();
        }

        private async Task<long> GetUniverseIdAsync(long placeId)
        {
            if (_placeUniverses.TryGetValue(placeId, out long cached))
                return cached;

            long universeId = 0;

            try
            {
                universeId = await UniverseDetails.ResolveUniverseId(placeId) ?? 0;
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to resolve universe for place {placeId}: {ex.Message}");
            }

            _placeUniverses[placeId] = universeId;
            return universeId;
        }

        public async Task RenameOutfitAsync(AutoOutfitOption? option, string? name)
        {
            if (option is null || option.IsNone || string.IsNullOrWhiteSpace(name))
                return;

            if (await AvatarOutfitService.RenameOutfitAsync(option.Id, name.Trim()))
                await LoadAutoOutfitsAsync();
        }

        private void RemovePlace(long placeId)
        {
            App.Settings.Prop.AutoOutfitPlaceOutfits.Remove(PlaceKey(placeId));
            App.Settings.SaveSetting(nameof(App.Settings.Prop.AutoOutfitPlaceOutfits));

            RefreshAssignedPlaces();
            SyncSelection();
        }

        public bool AutoOutfitsError
        {
            get => _autoOutfitsError;
            private set
            {
                _autoOutfitsError = value;
                OnPropertyChanged(nameof(AutoOutfitsError));
            }
        }

        private long PlaceIdValue =>
            long.TryParse(_autoOutfitPlaceId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long placeId) ? placeId : 0;

        public bool HasSelectedPlace => PlaceIdValue != 0;

        public bool HasSelectedEntry => _selectedPlace is not null;

        private long AssignedOutfitId
        {
            get
            {
                long placeId = PlaceIdValue;

                if (placeId == 0)
                    return 0;

                return App.Settings.Prop.AutoOutfitPlaceOutfits.TryGetValue(PlaceKey(placeId), out long outfitId) ? outfitId : 0;
            }
        }

        private void SyncSelection()
        {
            long assigned = AssignedOutfitId;
            AutoOutfitOption? match = OutfitOptions.FirstOrDefault(option => option.Id == assigned)
                ?? OutfitOptions.FirstOrDefault();

            if (match is not null)
                _selectedAutoOutfit = match;

            OnPropertyChanged(nameof(SelectedAutoOutfit));

            foreach (AutoOutfitOption option in OutfitOptions)
                option.IsSelected = ReferenceEquals(option, _selectedAutoOutfit);
        }

        private void RefreshAssignedPlaces() => _ = RefreshAssignedPlacesAsync();

        private async Task RefreshAssignedPlacesAsync()
        {
            List<long> places = [.. EnumeratePlaceOutfits().Select(entry => entry.PlaceId)];

            List<long> missing = [.. places.Where(placeId => !_placeNames.ContainsKey(placeId))];

            if (missing.Count > 0)
            {
                Dictionary<long, string> fetched = await AvatarOutfitService.GetPlaceNamesAsync(missing);

                foreach ((long placeId, string name) in fetched)
                    _placeNames[placeId] = name;
            }

            AssignedPlaces.Clear();

            foreach ((long placeId, long outfitId) in EnumeratePlaceOutfits().OrderBy(entry => entry.PlaceId))
            {
                string gameName = _placeNames.TryGetValue(placeId, out string? name) ? name : $"Place {placeId}";
                string outfitName = OutfitOptions.FirstOrDefault(option => option.Id == outfitId)?.Name ?? $"Outfit {outfitId}";
                AssignedPlaces.Add(new AutoOutfitPlaceEntry(placeId, gameName, outfitName, RemovePlace));
            }

            _selectedPlace = AssignedPlaces.FirstOrDefault(place => place.PlaceId == PlaceIdValue);
            OnPropertyChanged(nameof(SelectedPlace));
            OnPropertyChanged(nameof(HasSelectedEntry));
        }

        private async Task RemoveDeletedOutfitsAsync()
        {
            HashSet<long> known = [.. OutfitOptions.Select(option => option.Id)];
            long[] deleted = [.. EnumeratePlaceOutfits()
                .Where(entry => !known.Contains(entry.OutfitId))
                .Select(entry => entry.PlaceId)];

            if (deleted.Length == 0)
                return;

            List<long> unknown = [.. deleted.Where(placeId => !_placeNames.ContainsKey(placeId))];

            if (unknown.Count > 0)
            {
                Dictionary<long, string> fetched = await AvatarOutfitService.GetPlaceNamesAsync(unknown);

                foreach ((long placeId, string name) in fetched)
                    _placeNames[placeId] = name;
            }

            string[] games =
            [
                .. deleted.Select(placeId => _placeNames.TryGetValue(placeId, out string? game) ? game : $"Place {placeId}")
            ];

            foreach (long placeId in deleted)
                App.Settings.Prop.AutoOutfitPlaceOutfits.Remove(PlaceKey(placeId));

            App.Settings.SaveSetting(nameof(App.Settings.Prop.AutoOutfitPlaceOutfits));

            MainWindow.ShowGlobalNotification(
                Strings.Menu_Appearance_AutoOutfit_Deleted_Title,
                string.Format(CultureInfo.InvariantCulture, Strings.Menu_Appearance_AutoOutfit_Deleted_Message, string.Join(", ", games)),
                FAInfoBarSeverity.Warning);
        }

        private async Task OpenOutfitPickerAsync(Control? control)
        {
            Window? owner = TopLevel.GetTopLevel(control) as Window
                ?? (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

            if (owner is null)
                return;

            await LoadAutoOutfitsAsync();
            await new OutfitPickerDialog(this).ShowDialog(owner);
        }

        private async Task LoadAutoOutfitsAsync()
        {
            if (!App.Cookies.Loaded)
            {
                AutoOutfitsError = false;
                return;
            }

            try
            {
                IsAutoOutfitsLoading = true;

                List<AvatarOutfitService.Outfit> outfits =
                    await AvatarOutfitService.GetOutfitsAsync();

                _userId = AvatarOutfitService.UserId;

                OutfitOptions.Clear();
                OutfitOptions.Add(new AutoOutfitOption { Id = 0, Name = Strings.Menu_Appearance_AutoOutfit_None });

                foreach (var outfit in outfits)
                {
                    OutfitOptions.Add(new AutoOutfitOption
                    {
                        Id = outfit.Id,
                        Name = outfit.Name,
                        ThumbnailUrl = outfit.ThumbnailUrl
                    });
                }

                _autoOutfitsLoaded = true;
                AutoOutfitsError = false;

                await RemoveDeletedOutfitsAsync();
                SyncSelection();
                await RefreshAssignedPlacesAsync();
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to load saved outfits: {ex.Message}");
                AutoOutfitsError = true;
            }
            finally
            {
                IsAutoOutfitsLoading = false;
            }
        }

        private string _gameSearchQuery = "";
        private int _gameSearchGeneration;
        private bool _isGameSearchLoading;
        private bool _isGameSearchFlyoutOpen;
        private bool _suppressGameSearch;

        public ObservableCollection<OmniSearchContent> GameSearchResults { get; } = [];

        public bool IsGameSearchLoading
        {
            get => _isGameSearchLoading;
            private set => SetProperty(ref _isGameSearchLoading, value);
        }

        public bool IsGameSearchFlyoutOpen
        {
            get => _isGameSearchFlyoutOpen;
            set => SetProperty(ref _isGameSearchFlyoutOpen, value);
        }

        public string GameSearchQuery
        {
            get => _gameSearchQuery;
            set
            {
                if (_gameSearchQuery == value)
                    return;

                _gameSearchQuery = value;
                OnPropertyChanged(nameof(GameSearchQuery));

                if (_suppressGameSearch)
                    return;

                _ = RunGameSearchAsync();
            }
        }

        public void SelectGameResult(OmniSearchContent result)
        {
            _suppressGameSearch = true;
            try
            {
                GameSearchQuery = result.Name ?? "";
            }
            finally
            {
                _suppressGameSearch = false;
            }

            _gameSearchGeneration++;

            if (result.RootPlaceId > 0 && !string.IsNullOrWhiteSpace(result.Name))
                _placeNames[result.RootPlaceId] = result.Name;

            AutoOutfitPlaceId = result.RootPlaceId.ToString(CultureInfo.InvariantCulture);
            IsGameSearchFlyoutOpen = false;
            ClearGameSearchResults();
        }

        private async Task RunGameSearchAsync()
        {
            int generation = ++_gameSearchGeneration;

            try
            {
                await Task.Delay(500);

                if (generation != _gameSearchGeneration)
                    return;

                string query = _gameSearchQuery.Trim();
                if (query.Length < 3)
                    return;

                IsGameSearchLoading = true;

                List<OmniSearchContent> results = await FindGamesAsync(query);
                if (generation != _gameSearchGeneration)
                    return;

                await LoadGameThumbnailsAsync(results);
                if (generation != _gameSearchGeneration)
                    return;

                ClearGameSearchResults();

                foreach (OmniSearchContent result in results)
                    GameSearchResults.Add(result);

                IsGameSearchFlyoutOpen = GameSearchResults.Count > 0;
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Game search failed: {ex.Message}");
            }
            finally
            {
                if (generation == _gameSearchGeneration)
                    IsGameSearchLoading = false;
            }
        }

        private static async Task<List<OmniSearchContent>> FindGamesAsync(string query)
        {
            if (long.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out long placeId) && placeId > 0)
            {
                try
                {
                    long? universeId = await UniverseDetails.ResolveUniverseId(placeId);

                    if (universeId is not null)
                    {
                        await UniverseDetails.FetchSingle(universeId.Value);

                        if (UniverseDetails.LoadFromCache(universeId.Value)?.Data is { } game)
                        {
                            return
                            [
                                new OmniSearchContent
                                {
                                    UniverseId = universeId.Value,
                                    RootPlaceId = game.RootPlaceId != 0 ? game.RootPlaceId : placeId,
                                    Name = game.Name
                                }
                            ];
                        }
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to look up place {placeId}: {ex.Message}");
                }
            }

            return await GameSearching.GetGameSearchResultsAsync(query);
        }

        private static async Task LoadGameThumbnailsAsync(List<OmniSearchContent> results)
        {
            var requests = results.Select(result => new ThumbnailRequest
            {
                TargetId = (ulong)result.RootPlaceId,
                Type = ThumbnailType.PlaceIcon,
                Size = ThumbnailSize.Large,
                Format = ThumbnailFormat.Png
            }).ToList();

            string?[]? urls = await Thumbnails.GetThumbnailUrlsAsync(requests, default);
            if (urls is null)
                return;

            for (int i = 0; i < results.Count && i < urls.Length; i++)
            {
                if (string.IsNullOrEmpty(urls[i]))
                    continue;

                try
                {
                    byte[] bytes = await App.HttpClient.GetByteArrayAsync(new Uri(urls[i]!));
                    using var stream = new MemoryStream(bytes);
                    results[i].ThumbnailBitmap = new Bitmap(stream);
                }
                catch (Exception ex)
                {
                    App.Logger.Warn($"Failed to load game icon: {ex.Message}");
                }
            }
        }

        private void ClearGameSearchResults()
        {
            foreach (OmniSearchContent result in GameSearchResults)
                result.ThumbnailBitmap?.Dispose();

            GameSearchResults.Clear();
        }

        public IEnumerable<BootstrapperStyle> Dialogs { get; } = BootstrapperStyleEx.Selections;

        public BootstrapperStyle Dialog
        {
            get => App.Settings.Prop.BootstrapperStyle;
            set
            {
                App.Settings.Prop.BootstrapperStyle = value;
                OnPropertyChanged(nameof(CustomThemesExpanded));
            }
        }

        public static bool CustomThemesExpanded => App.Settings.Prop.BootstrapperStyle == BootstrapperStyle.CustomDialog;

        public bool IsThemeCyclingEnabled
        {
            get => App.Settings.Prop.CycleEnabled;
            set
            {
                App.Settings.Prop.CycleEnabled = value;
                OnPropertyChanged(nameof(IsThemeCyclingEnabled));
            }
        }

        public static IEnumerable<CycleFrequency> CycleFrequencies => Enum.GetValues<CycleFrequency>();

        public CycleFrequency SelectedCycleFrequency
        {
            get => App.Settings.Prop.CycleFrequency;
            set
            {
                App.Settings.Prop.CycleFrequency = value;
                OnPropertyChanged(nameof(SelectedCycleFrequency));
                OnPropertyChanged(nameof(IsIntervalValueVisible));
            }
        }

        public int CycleIntervalValue
        {
            get => App.Settings.Prop.CycleIntervalValue;
            set
            {
                App.Settings.Prop.CycleIntervalValue = value;
                OnPropertyChanged(nameof(CycleIntervalValue));
            }
        }

        public bool IsIntervalValueVisible => SelectedCycleFrequency != CycleFrequency.EveryLaunch;

        public ObservableCollection<CustomThemeCycleSelectionWrapper> CustomThemeSelections { get; set; } = [];

        public void InitializeCustomThemeSelections()
        {
            foreach (var w in CustomThemeSelections)
                w.PropertyChanged -= OnCycleSelectionPropertyChanged;

            CustomThemeSelections.Clear();
            var savedList = App.Settings.Prop.CycleEnabledCustomThemes;

            foreach (var themeName in CustomThemes)
            {
                var selection = new CustomThemeCycleSelectionWrapper
                {
                    ThemeName = themeName,
                    IsSelected = savedList.Contains(themeName)
                };
                selection.PropertyChanged += OnCycleSelectionPropertyChanged;
                CustomThemeSelections.Add(selection);
            }
        }

        public CustomThemeCycleSelectionWrapper? SelectedThemeWrapper
        {
            get => _selectedThemeWrapper;
            set
            {
                if (_selectedThemeWrapper != value)
                {
                    _selectedThemeWrapper = value;
                    OnPropertyChanged();
                    SelectedCustomTheme = value?.ThemeName;
                }
            }
        }

        private void OnCycleSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is CustomThemeCycleSelectionWrapper wrapper && e.PropertyName == nameof(wrapper.IsSelected))
            {
                var savedList = App.Settings.Prop.CycleEnabledCustomThemes;
                if (wrapper.IsSelected)
                {
                    if (!savedList.Contains(wrapper.ThemeName))
                        savedList.Add(wrapper.ThemeName);
                }
                else
                {
                    savedList.Remove(wrapper.ThemeName);
                }
            }
        }

        private static string GetThemeDirectoryOrThrow(string name)
            => Paths.TryGetCustomThemeDirectory(name, out string? directory)
                ? directory
                : throw new InvalidOperationException($"'{name}' is not a valid custom theme name");

        private static void DeleteCustomThemeStructure(string name)
        {
            string dir = GetThemeDirectoryOrThrow(name);

            // the preview watcher holds a handle on the theme folder
            ThemeFileWatcher.Stop();

            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }

        private static void RenameCustomThemeStructure(string oldName, string newName)
        {
            string oldDir = GetThemeDirectoryOrThrow(oldName);
            string newDir = GetThemeDirectoryOrThrow(newName);

            ThemeFileWatcher.Stop();
            Directory.Move(oldDir, newDir);
        }

        private async Task AddCustomTheme(Control? control)
        {
            var topLevel = TopLevel.GetTopLevel(control) ??
                           (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

            if (topLevel is not Window parentWindow)
            {
                App.Logger.Info("No parent window found.");
                return;
            }

            App.FrostRPC?.SetDialog("Add Custom Launcher");

            var dialog = new AddCustomThemeDialog();
            await dialog.ShowDialog(parentWindow);

            App.FrostRPC?.ClearDialog();

            if (dialog.Created)
            {
                CustomThemes.Add(dialog.ThemeName);
                var wrapper = new CustomThemeCycleSelectionWrapper { ThemeName = dialog.ThemeName, IsSelected = false };
                wrapper.PropertyChanged += OnCycleSelectionPropertyChanged;
                CustomThemeSelections.Add(wrapper);

                SelectedThemeWrapper = wrapper;
                SelectedCustomThemeIndex = CustomThemes.IndexOf(dialog.ThemeName);
                OnPropertyChanged(nameof(SelectedCustomThemeIndex));

                if (dialog.OpenEditor)
                    await EditCustomTheme(control);
            }
        }

        private async Task EditCustomTheme(Control? control)
        {
            if (SelectedCustomTheme is null) return;

            string themePath = Paths.TryGetCustomThemeDirectory(SelectedCustomTheme, out string? directory)
                ? Path.Combine(directory, "Theme.xml")
                : SelectedCustomTheme;

            if (directory is null || !File.Exists(themePath))
            {
                await Frontend.ShowMessageBox(
                    string.Format(CultureInfo.InvariantCulture, Strings.CustomTheme_Errors_FileNotFound, themePath),
                    MessageBoxImage.Error,
                    MessageBoxButton.OK);
                return;
            }

            if (!ExternalEditor.OpenTheme(SelectedCustomTheme))
            {
                await Frontend.ShowMessageBox(
                    string.Format(CultureInfo.InvariantCulture, Strings.CustomTheme_Editor_Errors_OpenFailed, directory),
                    MessageBoxImage.Error,
                    MessageBoxButton.OK);
            }
        }

        /// <param name="reload">
        /// Live-reload after a file change: errors are expected mid-edit so they're only logged, and the new
        /// window takes the old one's place without stealing focus from the user's editor.
        /// </param>
        private void PreviewCustomTheme(bool reload = false)
        {
            if (SelectedCustomTheme is null) return;

            try
            {
                string directory = GetThemeDirectoryOrThrow(SelectedCustomTheme);

                CustomDialog dialog = new();
                dialog.ApplyCustomTheme(SelectedCustomTheme);

                dialog.Closed += (_, _) =>
                {
                    if (!ReferenceEquals(_customThemePreview, dialog))
                        return;

                    // nothing left to live-reload, so release the folder
                    _customThemePreview = null;
                    ThemeFileWatcher.Stop();
                };

                CustomDialog? previous = _customThemePreview;

                if (reload && previous is not null)
                {
                    dialog.ShowActivated = false;
                    dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                    dialog.Position = previous.Position;
                }

                // swap before closing so the old dialog's Closed handler doesn't stop the watcher
                _customThemePreview = dialog;

                dialog.Message = Strings.Bootstrapper_StylePreview_TextCancel;
                dialog.CancelEnabled = true;
                dialog.ShowBootstrapper();

                // close the old one only once the new one is up, so there's no gap/flicker
                previous?.CloseBootstrapper();

                WatchSelectedTheme(directory);
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to preview custom theme");

                if (!reload)
                {
                    _ = Frontend.ShowMessageBox(
                        string.Format(CultureInfo.InvariantCulture, Strings.CustomTheme_Editor_Errors_PreviewFailed, ex.Message),
                        MessageBoxImage.Error,
                        MessageBoxButton.OK);
                }
            }
        }

        private void WatchSelectedTheme(string directory)
        {
            if (!Directory.Exists(directory))
                return;

            _themeReloadHandler ??= () => Avalonia.Threading.Dispatcher.UIThread.Post(ReloadCustomThemePreview);
            ThemeFileWatcher.Watch(directory, _themeReloadHandler);
        }

        private void ReloadCustomThemePreview()
        {
            if (_customThemePreview == null)
                return;

            PreviewCustomTheme(reload: true);
        }

        private async Task ExportCustomTheme(Control? control)
        {
            if (SelectedCustomTheme is null) return;

            var topLevel = TopLevel.GetTopLevel(control);
            if (topLevel is not Window parentWindow) return;

            var file = await parentWindow.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Theme",
                SuggestedFileName = $"{SelectedCustomTheme}.zip",
                FileTypeChoices = [new FilePickerFileType("Zip Archive") { Patterns = _zipFilter }]
            });

            if (file is null)
                return;

            if (!Paths.TryGetCustomThemeDirectory(SelectedCustomTheme, out string? themeDir))
                return;

            await Task.Run(async () =>
            {
                using var outputStream = await file.OpenWriteAsync();
                using var archive = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: false);

                foreach (var filePath in Directory.EnumerateFiles(themeDir, "*.*", SearchOption.AllDirectories))
                {
                    string relativePath = Path.GetRelativePath(themeDir, filePath).Replace('\\', '/');

                    if (relativePath.StartsWith(".vscode/", StringComparison.OrdinalIgnoreCase)
                        || relativePath.StartsWith(".zed/", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var entry = archive.CreateEntry(relativePath, CompressionLevel.Optimal);
                    entry.LastWriteTime = DateTimeOffset.Now;

                    await using var entryStream = await entry.OpenAsync();
                    using var fileStream = File.OpenRead(filePath);
                    await fileStream.CopyToAsync(entryStream);
                }
            });

            Froststrap.Utility.Threading.ShellExecute(file.Path.LocalPath, select: true);
        }

        private async void DeleteCustomTheme()
        {
            if (SelectedCustomTheme is null) return;

            var themeToDelete = SelectedCustomTheme;

            try
            {
                DeleteCustomThemeStructure(themeToDelete);
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to delete custom theme");
                await Frontend.ShowMessageBox(string.Format(CultureInfo.InvariantCulture, Strings.Menu_Appearance_CustomThemes_DeleteFailed, themeToDelete, ex.Message), MessageBoxImage.Error);
                return;
            }

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                var wrapperToDelete = CustomThemeSelections.FirstOrDefault(w => w.ThemeName == themeToDelete);

                App.Settings.Prop.CycleEnabledCustomThemes.Remove(themeToDelete);

                if (wrapperToDelete != null)
                {
                    wrapperToDelete.PropertyChanged -= OnCycleSelectionPropertyChanged;
                    CustomThemeSelections.Remove(wrapperToDelete);
                }

                int idx = CustomThemes.IndexOf(themeToDelete);
                if (idx >= 0) CustomThemes.RemoveAt(idx);

                if (CustomThemes.Count > 0)
                {
                    var newSelectedWrapper = CustomThemeSelections.LastOrDefault();
                    SelectedThemeWrapper = newSelectedWrapper;
                    SelectedCustomThemeIndex = CustomThemes.Count - 1;
                }
                else
                {
                    SelectedThemeWrapper = null;
                    SelectedCustomTheme = null;
                    SelectedCustomThemeIndex = -1;
                }

                OnPropertyChanged(nameof(IsCustomThemeSelected));
                OnPropertyChanged(nameof(SelectedCustomThemeIndex));
            });
        }

        private async void RenameCustomTheme()
        {
            if (SelectedCustomTheme is null || SelectedCustomTheme == SelectedCustomThemeName)
                return;

            if (string.IsNullOrEmpty(SelectedCustomThemeName))
            {
                await Frontend.ShowMessageBox(Strings.CustomTheme_Add_Errors_NameEmpty, MessageBoxImage.Error);
                return;
            }

            var validationResult = PathValidator.IsFileNameValid(SelectedCustomThemeName);
            if (validationResult != PathValidator.ValidationResult.Ok)
            {
                string errorString = validationResult switch
                {
                    PathValidator.ValidationResult.IllegalCharacter => Strings.CustomTheme_Add_Errors_NameIllegalCharacters,
                    PathValidator.ValidationResult.ReservedFileName => Strings.CustomTheme_Add_Errors_NameReserved,
                    _ => Strings.CustomTheme_Add_Errors_Unknown
                };
                await Frontend.ShowMessageBox(errorString, MessageBoxImage.Error);
                return;
            }

            string path = Path.Combine(Paths.CustomThemes, SelectedCustomThemeName, "Theme.xml");
            if (File.Exists(path))
            {
                await Frontend.ShowMessageBox(Strings.CustomTheme_Add_Errors_NameTaken, MessageBoxImage.Error);
                return;
            }

            try
            {
                RenameCustomThemeStructure(SelectedCustomTheme, SelectedCustomThemeName);
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to rename custom theme");
                await Frontend.ShowMessageBox("Rename failed", MessageBoxImage.Error);
                return;
            }

            string newName = SelectedCustomThemeName;
            string oldName = SelectedCustomTheme;

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                int idx = CustomThemes.IndexOf(oldName);
                if (idx >= 0) CustomThemes[idx] = newName;

                var wrapper = CustomThemeSelections.FirstOrDefault(w => w.ThemeName == oldName);
                if (wrapper != null)
                {
                    wrapper.ThemeName = newName;
                    if (App.Settings.Prop.CycleEnabledCustomThemes.Remove(oldName))
                    {
                        App.Settings.Prop.CycleEnabledCustomThemes.Add(newName);
                    }
                }

                SelectedThemeWrapper = wrapper;
                SelectedCustomTheme = newName;
                SelectedCustomThemeIndex = idx;

                OnPropertyChanged(nameof(SelectedCustomThemeIndex));
                OnPropertyChanged(nameof(SelectedCustomTheme));
                OnPropertyChanged(nameof(SelectedCustomThemeName));
            });
        }

        private void PopulateCustomThemes()
        {
            string? selected = App.Settings.Prop.SelectedCustomTheme;
            CustomThemes.Clear();

            if (!Directory.Exists(Paths.CustomThemes))
                Directory.CreateDirectory(Paths.CustomThemes);

            foreach (string directory in Directory.GetDirectories(Paths.CustomThemes))
            {
                if (!File.Exists(Path.Combine(directory, "Theme.xml")))
                    continue;
                CustomThemes.Add(Path.GetFileName(directory));
            }

            InitializeCustomThemeSelections();

            if (!string.IsNullOrEmpty(selected))
            {
                var wrapper = CustomThemeSelections.FirstOrDefault(w => w.ThemeName == selected);
                if (wrapper != null)
                {
                    SelectedThemeWrapper = wrapper;
                    SelectedCustomThemeIndex = CustomThemes.IndexOf(selected);
                    SelectedCustomThemeName = selected;
                    OnPropertyChanged(nameof(SelectedCustomThemeIndex));
                    OnPropertyChanged(nameof(SelectedCustomThemeName));
                }
            }
        }

        public string? SelectedCustomTheme
        {
            get => App.Settings.Prop.SelectedCustomTheme;
            set
            {
                if (App.Settings.Prop.SelectedCustomTheme != value)
                {
                    App.Settings.Prop.SelectedCustomTheme = value;
                    SelectedCustomThemeName = value ?? string.Empty;

                    if (value != null)
                        SelectedThemeWrapper = CustomThemeSelections.FirstOrDefault(w => w.ThemeName == value);
                    else
                        SelectedThemeWrapper = null;

                    if (value != null && App.Settings.Prop.CycleEnabledCustomThemes.Contains(value))
                    {
                        App.Settings.Prop.CycleCurrentIndex = App.Settings.Prop.CycleEnabledCustomThemes.IndexOf(value);
                    }

                    OnPropertyChanged(nameof(SelectedCustomTheme));
                    OnPropertyChanged(nameof(SelectedCustomThemeName));
                    OnPropertyChanged(nameof(IsCustomThemeSelected));
                }
            }
        }

        public string SelectedCustomThemeName { get; set; } = "";
        public int SelectedCustomThemeIndex { get; set; }
        public ObservableCollection<string> CustomThemes { get; set; } = [];
        public bool IsCustomThemeSelected => SelectedCustomTheme is not null;

        #region Custom App Themes
        public IEnumerable<Theme> Themes { get; } = Enum.GetValues<Theme>();

        public Theme Theme
        {
            get => App.Settings.Prop.Theme;
            set
            {
                App.Settings.Prop.Theme = value;

                if (value == Theme.Custom && GradientStops.Count == 0)
                    AddDefaultGradientStops();

                OnPropertyChanged(nameof(Theme));
                OnPropertyChanged(nameof(CustomThemeExpanded));
                OnPropertyChanged(nameof(IsColorTheme));
                OnPropertyChanged(nameof(IsImageTheme));
                OnPropertyChanged(nameof(CanRemoveGradientStop));
                ApplyThemeUpdate();
            }
        }

        public static bool CustomThemeExpanded => App.Settings.Prop.Theme is Theme.Custom or Theme.Image;

        public IEnumerable<BackgroundStretch> BackgroundStretches { get; } = Enum.GetValues<BackgroundStretch>();

        public BackgroundStretch BackgroundStretch
        {
            get => App.Settings.Prop.BackgroundStretch;
            set
            {
                App.Settings.Prop.BackgroundStretch = value;
                OnPropertyChanged(nameof(BackgroundStretch));
                ApplyThemeUpdate();
            }
        }

        public double BackgroundOpacity
        {
            get => App.Settings.Prop.BackgroundOpacity;
            set
            {
                App.Settings.Prop.BackgroundOpacity = value;
                OnPropertyChanged(nameof(BackgroundOpacity));
                ApplyThemeUpdate();
            }
        }

        public string BackgroundImagePath
        {
            get => App.Settings.Prop.BackgroundImagePath ?? string.Empty;
            set
            {
                App.Settings.Prop.BackgroundImagePath = value;
                OnPropertyChanged(nameof(BackgroundImagePath));
                ApplyThemeUpdate();
            }
        }

        public bool IsColorTheme => this.Theme == Enums.Theme.Custom;
        public bool IsImageTheme => this.Theme == Enums.Theme.Image;

        #region Accent Color
        public IEnumerable<AccentColorMode> AccentColorModes { get; } = Enum.GetValues<AccentColorMode>();

        public static bool AccentColorExpanded => App.Settings.Prop.AccentColorMode == AccentColorMode.Custom;

        public bool IsCustomAccentColor => AccentColorMode == AccentColorMode.Custom;

        public AccentColorMode AccentColorMode
        {
            get => App.Settings.Prop.AccentColorMode;
            set
            {
                if (App.Settings.Prop.AccentColorMode == value)
                    return;

                App.Settings.Prop.AccentColorMode = value;
                OnPropertyChanged(nameof(AccentColorMode));
                OnPropertyChanged(nameof(AccentColorExpanded));
                OnPropertyChanged(nameof(IsCustomAccentColor));
                AvaloniaWindow.ApplyTheme();
            }
        }

        public string CustomAccentColor
        {
            get => App.Settings.Prop.CustomAccentColor;
            set
            {
                App.Settings.Prop.CustomAccentColor = value;
                OnPropertyChanged(nameof(CustomAccentColor));
                AvaloniaWindow.ApplyTheme();
            }
        }

        private ICommand? _openAccentColorPickerCommand;
        public ICommand OpenAccentColorPickerCommand => _openAccentColorPickerCommand ??= new RelayCommand<Control>(async control =>
        {
            if (control is null) return;

            var topLevel = TopLevel.GetTopLevel(control);
            if (topLevel is not Window parentWindow) return;

            var dialog = new ColorPickerDialog(App.Settings.Prop.CustomAccentColor);
            var result = await dialog.ShowDialog<string>(parentWindow);

            if (!string.IsNullOrWhiteSpace(result))
                CustomAccentColor = result;
        });
        #endregion
        public double? GradientAngle
        {
            get => App.Settings.Prop.GradientAngle;
            set
            {
                if (!value.HasValue || value.Value < 0 || value.Value > 360)
                    return;

                if (App.Settings.Prop.GradientAngle == value)
                    return;

                App.Settings.Prop.GradientAngle = value.Value;
                OnPropertyChanged(nameof(GradientAngle));
                ApplyThemeUpdate();
            }
        }

        public ObservableCollection<GradientStops> GradientStops { get; } = [];
        public bool CanRemoveGradientStop => GradientStops.Count > 1;

        private ICommand? _addGradientStopCommand;
        public ICommand AddGradientStopCommand => _addGradientStopCommand ??= new RelayCommand(async () => await AddGradientStop());

        private ICommand? _resetGradientCommand;
        public ICommand ResetGradientCommand => _resetGradientCommand ??= new RelayCommand(ResetGradient);

        private ICommand? _removeGradientStopCommand;
        public ICommand RemoveGradientStopCommand => _removeGradientStopCommand ??= new RelayCommand<GradientStops>(stop =>
        {
            if (stop != null)
                RemoveGradientStop(stop);
        });

        private ICommand? _exportGradientCommand;
        public ICommand ExportGradientCommand => _exportGradientCommand ??= new RelayCommand<TopLevel>(async topLevel =>
        {
            if (topLevel != null)
                await ExportGradient(topLevel);
        });

        private ICommand? _importGradientCommand;
        public ICommand ImportGradientCommand => _importGradientCommand ??= new RelayCommand<TopLevel>(async topLevel =>
        {
            if (topLevel != null)
                await ImportGradient(topLevel);
        });

        private ICommand? _selectImageCommand;
        public ICommand SelectImageCommand => _selectImageCommand ??= new RelayCommand<TopLevel>(async tl =>
        {
            if (tl == null) return;

            var files = await tl.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select Background Image",
                FileTypeFilter = [FilePickerFileTypes.ImageAll],
                AllowMultiple = false
            });

            if (files.Count > 0)
            {
                BackgroundImagePath = files[0].Path.LocalPath;
            }
        });

        private ICommand? _clearImageCommand;
        public ICommand ClearImageCommand => _clearImageCommand ??= new RelayCommand(() =>
        {
            BackgroundImagePath = string.Empty;
        });

        private ICommand? _openColorPickerCommand;
        public ICommand OpenColorPickerCommand => _openColorPickerCommand ??= new RelayCommand<Control>(async control =>
        {
            if (control?.DataContext is not GradientStops stop) return;

            var topLevel = TopLevel.GetTopLevel(control);
            if (topLevel is not Window parentWindow) return;

            var dialog = new ColorPickerDialog(stop.Color);
            var result = await dialog.ShowDialog<string>(parentWindow);

            if (!string.IsNullOrWhiteSpace(result))
            {
                stop.Color = result;
            }
        });

        private void OnGradientStopPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            ApplyThemeUpdate();
        }

        private async Task AddGradientStop()
        {
            GradientStops newStop = new() { Offset = 0.5, Color = "#FFFFFF" };
            newStop.PropertyChanged += OnGradientStopPropertyChanged;
            GradientStops.Add(newStop);
            OnPropertyChanged(nameof(CanRemoveGradientStop));
            ApplyThemeUpdate();
        }

        private void RemoveGradientStop(GradientStops stop)
        {
            if (stop == null || GradientStops.Count <= 1) return;
            stop.PropertyChanged -= OnGradientStopPropertyChanged;
            GradientStops.Remove(stop);
            OnPropertyChanged(nameof(CanRemoveGradientStop));
            ApplyThemeUpdate();
        }

        private void AddDefaultGradientStops()
        {
            List<GradientStops> defaultStops =
            [
                new() { Offset = 0.0, Color = "#8025304A" },
                new() { Offset = 0.5, Color = "#80272F48" },
                new() { Offset = 1.0, Color = "#80202C36" }
            ];

            foreach (var stop in defaultStops)
            {
                stop.PropertyChanged += OnGradientStopPropertyChanged;
                GradientStops.Add(stop);
            }

            OnPropertyChanged(nameof(CanRemoveGradientStop));
        }

        private void ResetGradient()
        {
            foreach (var stop in GradientStops) stop.PropertyChanged -= OnGradientStopPropertyChanged;
            GradientStops.Clear();

            AddDefaultGradientStops();

            GradientAngle = 0;
            OnPropertyChanged(nameof(GradientAngle));

            ApplyThemeUpdate();
        }

        private async Task ExportGradient(TopLevel topLevel)
        {
            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Gradient",
                FileTypeChoices = [new FilePickerFileType("JSON Files") { Patterns = JsonPatterns }],
                SuggestedFileName = "Froststrap Gradient Background.json"
            });

            if (file == null) return;

            var data = new GradientExport
            {
                GradientStops = [.. GradientStops.Select(s => new Models.GradientStops { Offset = s.Offset, Color = s.Color })],
                GradientAngle = GradientAngle
            };

            using var stream = await file.OpenWriteAsync();
            await JsonHelper.SerializeAsync(stream, data, SerializationOptions);
        }

        private async Task ImportGradient(TopLevel topLevel)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import Gradient",
                FileTypeFilter = [new FilePickerFileType("JSON Files") { Patterns = JsonPatterns }],
                AllowMultiple = false
            });

            if (files.Count == 0) return;
            var file = files[0];

            try
            {
                using var stream = await file.OpenReadAsync();
                using var document = await JsonDocument.ParseAsync(stream);
                var root = document.RootElement;

                foreach (var s in GradientStops) s.PropertyChanged -= OnGradientStopPropertyChanged;
                GradientStops.Clear();

                if (root.TryGetProperty(nameof(GradientStops), out var stopsElement))
                {
                    foreach (var stop in stopsElement.EnumerateArray())
                    {
                        GradientStops newStop = new()
                        {
                            Offset = stop.GetProperty("Offset").GetDouble(),
                            Color = stop.GetProperty("Color").GetString() ?? "#FFFFFF"
                        };
                        newStop.PropertyChanged += OnGradientStopPropertyChanged;
                        GradientStops.Add(newStop);
                    }
                }

                if (root.TryGetProperty(nameof(GradientAngle), out var angleElement))
                {
                    GradientAngle = angleElement.GetDouble();
                }

                if (GradientStops.Count == 0)
                    AddDefaultGradientStops();

                OnPropertyChanged(nameof(CanRemoveGradientStop));
                ApplyThemeUpdate();
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to import gradient");
            }
        }

        private void ApplyThemeUpdate()
        {
            App.Settings.Prop.CustomGradientStops = [.. GradientStops.Select(x => new GradientStops
            {
                Offset = x.Offset,
                Color = x.Color
            })];

            App.Settings.Prop.GradientAngle = GradientAngle;

            AvaloniaWindow.ApplyTheme();
        }

        private void InitializeGradientStops()
        {
            foreach (var s in GradientStops) s.PropertyChanged -= OnGradientStopPropertyChanged;
            GradientStops.Clear();

            var savedStops = App.Settings.Prop.CustomGradientStops;
            if (savedStops != null && savedStops.Count > 0)
            {
                foreach (var stop in savedStops)
                {
                    GradientStops newStop = new()
                    {
                        Offset = stop.Offset,
                        Color = stop.Color
                    };

                    newStop.PropertyChanged += OnGradientStopPropertyChanged;
                    GradientStops.Add(newStop);
                }
            }
            else if (App.Settings.Prop.Theme == Theme.Custom)
            {
                ResetGradient();
            }

            OnPropertyChanged(nameof(CanRemoveGradientStop));
        }
        #endregion
    }

    internal sealed class CustomThemeCycleSelectionWrapper : NotifyPropertyChangedViewModel
    {
        private bool _isSelected;
        private string _themeName = string.Empty;

        public string ThemeName
        {
            get => _themeName;
            set
            {
                if (_themeName != value)
                {
                    _themeName = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }
}
