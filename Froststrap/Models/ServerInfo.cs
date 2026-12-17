// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Media.Imaging;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;

namespace Froststrap.Models;

internal sealed class ServerInfo : INotifyPropertyChanged
{
    private int _playing;
    private int _maxPlayers;
    private bool _hasPlayerData;
    private string _extraPlayersText = "";
    private bool _hasExtraPlayers;
    private bool _hasPlayerAvatars;

    public event PropertyChangedEventHandler? PropertyChanged;

    [JsonPropertyName("jobId")]
    public string JobId { get; set; } = "";

    [JsonPropertyName("region")]
    public string Region { get; set; } = "";

    [JsonPropertyName("joinedAt")]
    public DateTime JoinedAt { get; set; }

    [JsonPropertyName("isLatest")]
    public bool IsLatest { get; set; }

    [JsonPropertyName("playing")]
    public int Playing
    {
        get => _playing;
        set
        {
            if (SetProperty(ref _playing, value))
                OnPropertyChanged(nameof(PlayerCount));
        }
    }

    [JsonPropertyName("maxPlayers")]
    public int MaxPlayers
    {
        get => _maxPlayers;
        set
        {
            if (SetProperty(ref _maxPlayers, value))
                OnPropertyChanged(nameof(PlayerCount));
        }
    }

    [JsonIgnore]
    public string PlayerCount => $"{Playing}/{MaxPlayers}";

    [JsonIgnore]
    public bool HasPlayerData
    {
        get => _hasPlayerData;
        set => SetProperty(ref _hasPlayerData, value);
    }

    [JsonPropertyName("uptime")]
    public string Uptime { get; set; } = "";

    [JsonPropertyName("serverType")]
    public ServerType ServerType { get; set; } = ServerType.Public;

    [JsonPropertyName("timeLeft")]
    public DateTime? TimeLeft { get; set; }

    [JsonIgnore]
    public ObservableCollection<Bitmap> PlayerAvatarThumbnails { get; } = [];

    [JsonIgnore]
    public Collection<string> PlayerTokens { get; } = [];

    [JsonIgnore]
    public string ExtraPlayersText
    {
        get => _extraPlayersText;
        set => SetProperty(ref _extraPlayersText, value);
    }

    [JsonIgnore]
    public bool HasExtraPlayers
    {
        get => _hasExtraPlayers;
        set => SetProperty(ref _hasExtraPlayers, value);
    }

    [JsonIgnore]
    public bool HasPlayerAvatars
    {
        get => _hasPlayerAvatars;
        set => SetProperty(ref _hasPlayerAvatars, value);
    }

    public string DurationText
    {
        get
        {
            if (JoinedAt == default) return "";
            string start = JoinedAt.ToString("HH:mm", CultureInfo.InvariantCulture);
            string end = TimeLeft.HasValue
                ? TimeLeft.Value.ToString("HH:mm", CultureInfo.InvariantCulture)
                : "…";
            return $"From {start} to {end}";
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}