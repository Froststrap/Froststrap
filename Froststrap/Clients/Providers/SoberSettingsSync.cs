// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Text.Json.Nodes;

using Froststrap.Clients.Contracts;

namespace Froststrap.Clients.Providers;

internal sealed class SoberSettingsSync : ISettingsSync
{
    public static SoberSettingsSync Shared { get; } = new();

    private readonly SoberSettingsManager _settings = new();
    private readonly Lock _gate = new();

    private SoberSettingsSync() { }

    public bool IsConfigured
    {
        get
        {
            lock (_gate)
                return _settings.IsConfigured;
        }
    }

    public bool HasUnsavedChanges
    {
        get
        {
            lock (_gate)
                return _settings.HasUnsavedChanges;
        }
    }

    public string DescribeChanges()
    {
        lock (_gate)
            return _settings.DescribeChanges();
    }

    public TValue Read<TValue>(Func<SoberConfig, TValue> read)
    {
        lock (_gate)
            return read(_settings.Prop);
    }

    public void Edit(Action<SoberConfig> edit)
    {
        lock (_gate)
            edit(_settings.Prop);
    }

    public void Load()
    {
        lock (_gate)
            _settings.Load(alertFailure: false);
    }

    /// <summary>Loads the config if it isn't loaded yet, or tries again if Sober hadn't written it last time.</summary>
    public void EnsureLoaded()
    {
        lock (_gate)
        {
            if (!_settings.IsConfigured)
                _settings.Load(alertFailure: false);
        }
    }

    public bool Save()
    {
        lock (_gate)
            return _settings.Save();
    }

    public bool TrySave(out Exception? error)
    {
        lock (_gate)
            return _settings.TrySave(out error);
    }

    public void SyncFastFlags(IReadOnlyDictionary<string, object> flags)
    {
        lock (_gate)
        {
            if (!_settings.IsConfigured)
                _settings.Load(alertFailure: false);

            if (!_settings.IsConfigured)
                return;

            var fflags = new JsonObject();

            foreach (var kvp in flags)
            {
                string val = kvp.Value?.ToString() ?? "";

                fflags[kvp.Key] =
                    bool.TryParse(val, out bool boolResult) ? JsonValue.Create(boolResult)
                    : long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long longResult) ? JsonValue.Create(longResult)
                    : double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleResult) ? JsonValue.Create(doubleResult)
                    : JsonValue.Create(val);
            }

            _settings.Prop.FFlags = fflags;

            if (_settings.TrySave(out Exception? error) || error is null)
                App.Logger.Info($"Synced {fflags.Count} flags to Sober.");
        }
    }
}
