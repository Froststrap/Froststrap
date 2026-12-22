// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.UI.Localisation;

namespace Froststrap.UI.ViewModels.Onboarding
{
    internal sealed class Page1ViewModel : NotifyPropertyChangedViewModel
    {
        public Page1ViewModel() { }

        public static IReadOnlyList<LanguageOption> Languages => LanguageOption.All;

        public LanguageOption SelectedLanguage
        {
            get => LanguageOption.Find(App.Settings.Prop.Locale);
            set
            {
                if (value is null || value.Identifier == App.Settings.Prop.Locale)
                    return;

                string identifier = value.Identifier;

                App.Settings.Prop.Locale = identifier;
                OnPropertyChanged(nameof(SelectedLanguage));

                Locale.Set(identifier);
                App.LoadRemoteTranslations();
            }
        }
    }
}
