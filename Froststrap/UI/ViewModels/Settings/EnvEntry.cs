// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>One editable environment variable row, written straight into its owning settings dictionary.</summary>
internal sealed class EnvEntry : NotifyPropertyChangedViewModel
{
    private readonly Dictionary<string, string> owner;
    private string key;
    private string value;
    private string originalKey;

    public string Key
    {
        get => key;
        set
        {
            if (key == value) return;
            var oldKey = key;
            key = value;
            OnPropertyChanged();
            UpdateDictionary(oldKey);
        }
    }

    public string Value
    {
        get => value;
        set
        {
            if (this.value == value) return;
            this.value = value;
            OnPropertyChanged();
            UpdateDictionary(key);
        }
    }

    public ICommand RemoveCommand { get; }

    public EnvEntry(Dictionary<string, string> owner, string key, string value, Action<EnvEntry> removeAction)
    {
        this.owner = owner;
        this.key = key;
        originalKey = key;
        this.value = value;
        RemoveCommand = new RelayCommand(() => removeAction(this));
    }

    public void Remove() => owner.Remove(key);

    private void UpdateDictionary(string currentKey)
    {
        if (!string.IsNullOrEmpty(originalKey) && originalKey != currentKey)
            owner.Remove(originalKey);

        if (!string.IsNullOrWhiteSpace(currentKey))
            owner[currentKey] = Value;
        else
            owner.Remove(currentKey);

        originalKey = currentKey;
        App.Settings.Save();
    }
}

/// <summary>The environment variable list behind one settings dictionary.</summary>
internal sealed class EnvEntryList : NotifyPropertyChangedViewModel
{
    public EnvEntryList(Dictionary<string, string> owner, IReadOnlySet<string>? reservedKeys = null)
    {
        foreach (var kv in owner)
        {
            if (reservedKeys?.Contains(kv.Key) == true)
                continue;

            Entries.Add(new EnvEntry(owner, kv.Key, kv.Value, Remove));
        }

        AddCommand = new RelayCommand(() =>
        {
            Entries.Add(new EnvEntry(owner, "", "", Remove));
            OnPropertyChanged(nameof(HasEntries));
        });
    }

    public ObservableCollection<EnvEntry> Entries { get; } = [];

    public bool HasEntries => Entries.Count > 0;

    public ICommand AddCommand { get; }

    private void Remove(EnvEntry entry)
    {
        entry.Remove();
        Entries.Remove(entry);
        App.Settings.Save();
        OnPropertyChanged(nameof(HasEntries));
    }
}
