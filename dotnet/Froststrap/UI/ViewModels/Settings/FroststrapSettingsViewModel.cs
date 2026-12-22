// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Froststrap-wide settings that used to live on the Deployment page.</summary>
internal sealed class FroststrapSettingsViewModel() : ChannelViewModel(loadPlayer: false, loadStudio: false);
