// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.ComponentModel;
using System.Runtime.CompilerServices;
using Froststrap.Localisation;

namespace Froststrap
{
    internal class NotifyPropertyChangedViewModel : INotifyPropertyChanged, ILanguageAware
    {
        public NotifyPropertyChangedViewModel() => LanguageObservers.Track(this);

        public event PropertyChangedEventHandler? PropertyChanged;
        public void OnPropertyChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        protected void SetText(ref LocalizedText field, LocalizedText value, [CallerMemberName] string? propertyName = null)
        {
            field = value;
            OnPropertyChanged(propertyName);
        }

        /// <summary>Properties whose text comes from translations, raised again when the language changes.</summary>
        protected virtual string[] LocalizedProperties => [];

        public virtual void OnLanguageChanged()
        {
            foreach (var name in LocalizedProperties)
                OnPropertyChanged(name);
        }
    }
}
