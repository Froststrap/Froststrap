// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace Froststrap.UI.ViewModels.Onboarding
{
    internal sealed class MainWindowViewModel : NotifyPropertyChangedViewModel
    {
        protected override string[] LocalizedProperties => [nameof(NextButtonText), nameof(ButtonWidth)];

        private bool _isLastPage;
        public bool IsLastPage
        {
            get => _isLastPage;
            set
            {
                if (SetProperty(ref _isLastPage, value))
                    OnPropertyChanged(nameof(NextButtonText));
            }
        }

        public string NextButtonText => IsLastPage ? Strings.Common_Finish : Strings.Common_Next;
        private bool _backButtonEnabled;
        public bool BackButtonEnabled
        {
            get => _backButtonEnabled;
            set
            {
                _backButtonEnabled = value;
                OnPropertyChanged(nameof(BackButtonEnabled));
            }
        }
        public static int ButtonWidth => Locale.CurrentCulture.Name.StartsWith("bg", StringComparison.Ordinal) ? 112 : 96;

        public ICommand BackPageCommand => new RelayCommand(BackPage);

        public ICommand NextPageCommand => new RelayCommand(NextPage);

        public event EventHandler<string>? PageRequest;

        private void BackPage() => PageRequest?.Invoke(this, "back");

        private void NextPage() => PageRequest?.Invoke(this, "next");
    }
}