// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.UI.ViewModels.Settings
{
    internal sealed class AutoOutfitOption : NotifyPropertyChangedViewModel
    {
        private bool _isSelected;

        public long Id { get; init; }

        public string Name { get; init; } = "";

        public string? ThumbnailUrl { get; init; }

        public bool IsNone => Id == 0;

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }
}
