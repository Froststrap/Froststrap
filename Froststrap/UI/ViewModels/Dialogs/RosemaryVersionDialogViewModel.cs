// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Froststrap.Clients;
using Froststrap.Clients.Runtimes;
using LucideAvalonia.Enum;

namespace Froststrap.UI.ViewModels.Dialogs;

/// <summary>Download state of one Rosemary version row.</summary>
internal enum RosemaryVersionDownloadState { Idle, Downloading, Downloaded, Error }

/// <summary>One row in the Rosemary version management table.</summary>
internal sealed class RosemaryVersionRow : NotifyPropertyChangedViewModel
{
    private readonly RosemaryVersionDialogViewModel _parent;

    public string Tag { get; }
    public bool IsLatest => string.IsNullOrEmpty(Tag);
    public string DisplayName { get; }
    public bool CanDelete => IsDownloaded && !IsLatest;

    private bool _isDownloaded;
    public bool IsDownloaded
    {
        get => _isDownloaded;
        set
        {
            if (SetProperty(ref _isDownloaded, value))
            {
                OnPropertyChanged(nameof(ActionText));
                OnPropertyChanged(nameof(ActionIcon));
                OnPropertyChanged(nameof(ActionCommand));
                OnPropertyChanged(nameof(CanDelete));
            }
        }
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value)
                _parent.SelectVersion(Tag);
        }
    }

    /// <summary>Sets selection without triggering a settings save (used while loading).</summary>
    internal void SetSelectedSilently(bool value) => SetProperty(ref _isSelected, value, nameof(IsSelected));

    private RosemaryVersionDownloadState _state;
    public RosemaryVersionDownloadState State
    {
        get => _state;
        set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(ActionIsEnabled));
            }
        }
    }

    public string StateText => State switch
    {
        RosemaryVersionDownloadState.Downloading => "Downloading…",
        RosemaryVersionDownloadState.Downloaded => "Downloaded",
        RosemaryVersionDownloadState.Error => "Download failed",
        _ => IsDownloaded ? "Downloaded" : "Not downloaded"
    };

    public string ActionText => IsDownloaded ? "Use" : "Download";

    public LucideIconNames? ActionIcon => IsDownloaded ? LucideIconNames.Check : LucideIconNames.Download;

    public ICommand ActionCommand => IsDownloaded ? (ICommand)SelectCommand : DownloadCommand;

    public bool ActionIsEnabled => State != RosemaryVersionDownloadState.Downloading;

    public ICommand SelectCommand { get; }
    public IAsyncRelayCommand DownloadCommand { get; }
    public ICommand DeleteCommand { get; }

    public RosemaryVersionRow(string tag, string displayName, RosemaryVersionDialogViewModel parent)
    {
        Tag = tag;
        DisplayName = displayName;
        _parent = parent;

        SelectCommand = new RelayCommand<string>(_ => _parent.SelectVersion(Tag));
        DownloadCommand = new AsyncRelayCommand<string>(async _ => await _parent.DownloadVersionAsync(Tag));
        DeleteCommand = new RelayCommand<string>(_ => _parent.DeleteVersion(Tag));
    }
}

internal sealed class RosemaryVersionDialogViewModel : NotifyPropertyChangedViewModel
{
    private bool _selecting;
    private RosemaryClient? _rosemary;

    public ObservableCollection<RosemaryVersionRow> Versions { get; } = [];

    public RosemaryVersionDialogViewModel()
    {
        _ = LoadAsync();
    }

    private RosemaryClient Rosemary =>
        _rosemary ??= App.Clients.Player as RosemaryClient ?? ClientCatalog.CreateStandaloneRosemaryClient();

    private async Task LoadAsync()
    {
        List<string> tags = [];

        try
        {
            tags = await RosemaryClient.GetStableVersionsAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            App.Logger.Warn($"Could not list Rosemary versions: {ex.Message}");
        }

        Versions.Clear();
        Versions.Add(new RosemaryVersionRow("", Strings.Common_Latest, this));

        foreach (string tag in tags)
            if (!Versions.Any(v => string.Equals(v.Tag, tag, StringComparison.Ordinal)))
                Versions.Add(new RosemaryVersionRow(tag, tag, this));

        string selected = App.Settings.Prop.RosemaryVersionTag?.Trim() ?? string.Empty;

        foreach (var row in Versions)
            row.SetSelectedSilently(string.Equals(row.Tag, selected, StringComparison.Ordinal));

        foreach (var row in Versions)
            row.IsDownloaded = Rosemary?.IsVersionInstalled(row.Tag) == true;
    }

    internal async Task DownloadVersionAsync(string tag)
    {
        var row = Versions.FirstOrDefault(r => string.Equals(r.Tag, tag, StringComparison.Ordinal));
        if (row is null || Rosemary is null) return;

        row.State = RosemaryVersionDownloadState.Downloading;

        try
        {
            string? result = await Rosemary.DownloadVersionAsync(tag, null);

            if (result is not null)
            {
                row.IsDownloaded = true;
                row.State = RosemaryVersionDownloadState.Downloaded;
            }
            else
            {
                row.State = RosemaryVersionDownloadState.Error;
            }
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, $"Failed to download Rosemary {tag}");
            row.State = RosemaryVersionDownloadState.Error;
        }
    }

    internal void DeleteVersion(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return; // never delete "latest"

        var row = Versions.FirstOrDefault(r => string.Equals(r.Tag, tag, StringComparison.Ordinal));
        if (row is null || !row.IsDownloaded || Rosemary is null) return;

        if (!Rosemary.UninstallVersion(tag)) return;

        row.IsDownloaded = false;
        row.State = RosemaryVersionDownloadState.Idle;

        string selected = App.Settings.Prop.RosemaryVersionTag?.Trim() ?? string.Empty;
        if (string.Equals(selected, tag, StringComparison.Ordinal))
            SelectVersion("");
    }

    internal void SelectVersion(string tag)
    {
        if (_selecting) return;
        _selecting = true;

        try
        {
            string current = App.Settings.Prop.RosemaryVersionTag?.Trim() ?? string.Empty;
            // clicking an already-ticked version clears the selection back to Latest
            string next = string.Equals(current, tag, StringComparison.Ordinal) ? string.Empty : tag ?? string.Empty;

            App.Settings.Prop.RosemaryVersionTag = next;
            App.Settings.SaveSetting(nameof(App.Settings.Prop.RosemaryVersionTag));

            foreach (var row in Versions)
                row.SetSelectedSilently(string.Equals(row.Tag, next, StringComparison.Ordinal));
        }
        finally
        {
            _selecting = false;
        }
    }
}
