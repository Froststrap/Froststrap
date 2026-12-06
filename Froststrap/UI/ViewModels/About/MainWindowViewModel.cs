// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using CommunityToolkit.Mvvm.Input;
using LucideAvalonia.Enum;

namespace Froststrap.UI.ViewModels.About
{
    internal sealed partial class MainWindowViewModel : NotifyPropertyChangedViewModel
    {
        public static Thickness TitlebarPadding => Locale.RightToLeft
            ? new Thickness(GlobalViewModel.TitlebarInset.Right, 0, GlobalViewModel.TitlebarInset.Left, 0)
            : GlobalViewModel.TitlebarInset;

        private const double TitlebarContentOffset = 30;

        public static Thickness OpenSidebarTitleMargin
        {
            get
            {
                var baseMargin = Locale.RightToLeft
                    ? new Thickness(GlobalViewModel.SidebarTitleMargin.Left + GlobalViewModel.TitlebarInset.Left - GlobalViewModel.TitlebarInset.Right, 0, 0, 0)
                    : GlobalViewModel.SidebarTitleMargin;

                return new Thickness(Math.Max(0, baseMargin.Left - TitlebarContentOffset), 0, baseMargin.Right, baseMargin.Bottom);
            }
        }

        private object? _currentPage;
        public object? CurrentPage
        {
            get => _currentPage;
            set => SetProperty(ref _currentPage, value);
        }

        private string _selectedPage = "about";
        public string SelectedPage
        {
            get => _selectedPage;
            set
            {
                if (SetProperty(ref _selectedPage, value))
                {
                    OnPropertyChanged(nameof(CurrentPageTitle));
                    OnPropertyChanged(nameof(CurrentPageIcon));
                }
            }
        }

        public string CurrentPageTitle => SelectedPage == "licenses"
            ? Strings.About_Licenses_Title
            : Strings.Menu_About_Title;

        public LucideIconNames CurrentPageIcon => SelectedPage == "licenses"
            ? LucideIconNames.Copyright
            : LucideIconNames.CircleAlert;

        public IRelayCommand NavigateToAboutCommand { get; }
        public IRelayCommand NavigateToLicensesCommand { get; }

        public MainWindowViewModel()
        {
            NavigateToAboutCommand = new RelayCommand(NavigateToAbout);
            NavigateToLicensesCommand = new RelayCommand(NavigateToLicenses);

            NavigateToAbout();
        }

        private void NavigateToAbout()
        {
            try
            {
                SelectedPage = "about";
                CurrentPage = new AboutViewModel();
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to open the About page");
            }
        }

        private void NavigateToLicenses()
        {
            try
            {
                SelectedPage = "licenses";
                CurrentPage = new LicensesViewModel();
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to open the Licenses page");
            }
        }
    }
}
