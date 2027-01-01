// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Froststrap.UI.ViewModels.Onboarding;

namespace Froststrap.UI.Elements.Onboarding.Pages
{
    internal sealed partial class Page2 : UserControl
    {
        public Page2()
        {
            DataContext = new Page2ViewModel();
            InitializeComponent();
        }
    }
}
