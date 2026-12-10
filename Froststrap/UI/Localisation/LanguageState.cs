// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.ComponentModel;
using Avalonia.Threading;
using Froststrap.UI.Elements.Base;

namespace Froststrap.UI.Localisation;

/// <summary>Pushes a language change out to everything on screen, on the UI thread.</summary>
sealed class LanguageState : INotifyPropertyChanged
{
    public static LanguageState Instance { get; } = new();

    /// <summary>Changes on every language change, so a binding can re-run its converter.</summary>
    public int Version { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static void Initialise() =>
        Localizer.StringsChanged += (_, _) => Dispatcher.UIThread.Post(Instance.Refresh);

    void Refresh()
    {
        AvaloniaWindow.ApplyLocaleToAll();
        LanguageObservers.Notify();

        Version++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Version)));
    }
}
