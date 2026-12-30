// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Clients.Providers;

internal sealed class SoberSettingsManager : JsonManager<SoberConfig>
{
    private static readonly JsonSerializerOptions _readOptions = new(JsonHelper.Options) { AllowTrailingCommas = true };

    public override string ClassName => nameof(SoberSettingsManager);
    public override string FileName => "config.json";
    public override string FileLocation => Path.Combine(Paths.Versions, Froststrap.Clients.Layouts.SoberLayout.DirectoryName, "config", "sober", FileName);

    /// <summary>Sober has written its config, so there is something to edit and save.</summary>
    public bool IsConfigured { get; private set; }

    protected override bool ResetFileOnLoadFailure => false;

    protected override bool CanSave => IsConfigured;

    protected override JsonSerializerOptions ReadOptions => _readOptions;

    public override bool Load(bool alertFailure = true)
    {
        IsConfigured = false;

        if (!File.Exists(FileLocation))
        {
            App.Logger.Warn($"{FileLocation} does not exist yet, Sober has not been run.");
            Prop = new();
            Loaded = true;
            MarkSaved();
            return false;
        }

        IsConfigured = base.Load(alertFailure);

        if (!IsConfigured)
            Prop = new();

        return IsConfigured;
    }
}
