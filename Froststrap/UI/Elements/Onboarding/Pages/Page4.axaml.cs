// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Froststrap.UI.ViewModels.Onboarding;

namespace Froststrap.UI.Elements.Onboarding.Pages
{
    internal sealed partial class Page4 : UserControl
    {
        public Page4()
        {
            DataContext = new Page4ViewModel();
            InitializeComponent();
        }
    }
}
