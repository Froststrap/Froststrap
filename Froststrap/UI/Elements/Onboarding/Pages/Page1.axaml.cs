// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Froststrap.UI.ViewModels.Onboarding;

namespace Froststrap.UI.Elements.Onboarding.Pages
{
    internal sealed partial class Page1 : UserControl
    {
        public Page1()
        {
            DataContext = new Page1ViewModel();
            InitializeComponent();
        }
    }
}
