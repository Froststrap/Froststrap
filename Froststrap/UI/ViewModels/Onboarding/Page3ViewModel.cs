// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Threading;

namespace Froststrap.UI.ViewModels.Onboarding
{
    internal sealed class Page3ViewModel : NotifyPropertyChangedViewModel, IDisposable
    {
        private bool _cookieLoadingFailed;

        public Page3ViewModel() => App.Cookies.StateChanged += OnCookieStateChanged;

        public void Dispose() => App.Cookies.StateChanged -= OnCookieStateChanged;

        // cookies are loaded on a background thread
        private void OnCookieStateChanged(object? sender, CookieState state) =>
            Dispatcher.UIThread.Post(() => CookieLoadingFailed = state is not (CookieState.Success or CookieState.Unknown));

        public bool CookieAccess
        {
            get => App.Settings.Prop.AllowCookieAccess;
            set
            {
                App.Settings.Prop.AllowCookieAccess = value;

                if (value)
                    Task.Run(App.Cookies.LoadCookies);
                else
                    CookieLoadingFailed = false;

                OnPropertyChanged(nameof(CookieAccess));
            }
        }

        public bool CookieLoadingFailed
        {
            get => _cookieLoadingFailed;
            set => SetProperty(ref _cookieLoadingFailed, value);
        }
    }
}
