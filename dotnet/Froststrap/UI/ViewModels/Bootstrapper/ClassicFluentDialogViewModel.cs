// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.UI.ViewModels.Bootstrapper
{
    internal sealed class ClassicFluentDialogViewModel(IBootstrapperDialog dialog) : BootstrapperDialogViewModel(dialog)
    {
        public static double FooterOpacity => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 0.4 : 1.0;
    }
}