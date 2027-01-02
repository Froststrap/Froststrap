// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;

namespace Froststrap.UI.ViewModels.Settings
{
    internal sealed class AutoOutfitPlaceEntry
    {
        public AutoOutfitPlaceEntry(long placeId, string gameName, string outfitName, Action<long> remove)
        {
            PlaceId = placeId;
            GameName = gameName;
            OutfitName = outfitName;
            RemoveCommand = new RelayCommand(() => remove(placeId));
        }

        public long PlaceId { get; }

        public string GameName { get; }

        public string OutfitName { get; }

        public ICommand RemoveCommand { get; }
    }
}
