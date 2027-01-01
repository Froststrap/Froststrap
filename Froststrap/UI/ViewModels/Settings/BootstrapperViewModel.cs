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
    internal sealed class BootstrapperViewModel : RegionPickerViewModel
    {
        public BootstrapperViewModel()
        {
            foreach (var hz in (App.Settings.Prop.VirtualDisplayHzModes ?? []).Distinct().Order())
                VirtualDisplayHzEntries.Add(new HzEntry(hz, RemoveVirtualDisplayHz));

            AddVirtualDisplayHzCommand = new RelayCommand(AddVirtualDisplayHz);

            App.Cookies.StateChanged += (_, state) =>
                CookieLoadingFailed = state is not (CookieState.Success or CookieState.Unknown);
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
