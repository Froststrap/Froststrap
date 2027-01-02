// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Platform;
using System.Text.Json.Nodes;
using System.Reflection;

namespace Froststrap
{
    internal class JsonManager<T>(string? className = null) where T : class, new()
    {
        protected T _prop = new();

        public virtual T Prop
        {
            get => _prop;
            set => _prop = value;
        }

        public string? LastFileHash { get; private set; }

        public bool Loaded { get; protected set; }

        public virtual string ClassName { get; } = string.IsNullOrEmpty(className) ? typeof(T).Name : className;

        public virtual string ProfilesLocation => Path.Combine(Paths.Base, "Profiles.json");

        public virtual string FileName => $"{ClassName}.json";

        public virtual string FileLocation => Path.Combine(Paths.Base, FileName);

        public bool IsSaved => File.Exists(FileLocation);

        private JsonObject? _baseline;

        /// <summary>When the file can't be read, overwrite it with defaults. Turn off for files another program owns.</summary>
        protected virtual bool ResetFileOnLoadFailure => true;

        protected virtual bool CanSave => true;

        protected virtual JsonSerializerOptions? ReadOptions => null;

        protected virtual void OnBeforeSave() { }

        protected virtual void OnAfterSave() { }

        private JsonObject CurrentNode() => JsonHelper.SerializeToNode(Prop) as JsonObject ?? [];

        protected void MarkSaved() => _baseline = CurrentNode();

        public bool HasUnsavedChanges =>
            CanSave && (_baseline is null || !JsonNode.DeepEquals(_baseline, CurrentNode()));

        public string DescribeChanges()
        {
            if (_baseline is null) return "(no baseline)";
            try
            {
                var after = CurrentNode();
                var changed = _baseline.Select(p => p.Key).Union(after.Select(p => p.Key))
                    .Where(k => !JsonNode.DeepEquals(_baseline[k], after[k]))
                    .ToList();
                return changed.Count == 0 ? "(no key diff)" : string.Join(", ", changed);
            }
            catch (Exception ex) { return $"(diff failed: {ex.Message})"; }
        }

        public virtual bool Load(bool alertFailure = true)
        {
            App.Logger.Info($"Loading from {FileLocation}...");

            try
            {
                if (File.Exists(FileLocation))
                {
                    string contents = File.ReadAllText(FileLocation);

                    T settings = JsonHelper.Deserialize<T>(contents, ReadOptions)
                        ?? throw new InvalidOperationException($"{ClassName} deserialization returned null.");

                    _prop = settings;
                    Loaded = true;
                    LastFileHash = FastHash.FromString(contents);
                    MarkSaved();

                    App.Logger.Info("Loaded successfully!");
                    return true;
                }
                else
                {
                    App.Logger.Warn($"Could not find {FileLocation}.");
                    Loaded = true;
                    MarkSaved();
                    return false;
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to load!");
                App.Logger.Error(ex);

                if (alertFailure)
                {
                    string message = ClassName switch
                    {
                        nameof(Settings) => Strings.JsonManager_SettingsLoadFailed,
                        nameof(FastFlagManager) => Strings.JsonManager_FastFlagsLoadFailed,
                        _ => string.Empty
                    };

                    if (!string.IsNullOrEmpty(message))
                        _ = Frontend.ShowMessageBox($"{message}\n\n{ex.Message}", MessageBoxImage.Warning);

                    try
                    {
                        if (File.Exists(FileLocation))
                            File.Copy(FileLocation, FileLocation + ".bak", true);
                    }
                    catch (Exception copyEx)
                    {
                        App.Logger.Error($"Failed to create backup file: {FileLocation}.bak");
                        App.Logger.Error(copyEx);
                    }
                }

                Loaded = true;

                if (ResetFileOnLoadFailure)
                    Save();

                return false;
            }
        }

        /// <summary>Saves, showing a message box if writing fails.</summary>
        public bool Save()
        {
            bool saved = TrySave(out Exception? error);

            if (error is not null)
            {
                string errorMessage = string.Format(CultureInfo.InvariantCulture, Strings.Bootstrapper_JsonManagerSaveFailed, ClassName, error.Message);
                _ = Frontend.ShowMessageBox(errorMessage, MessageBoxImage.Warning);
            }

            return saved;
        }

        /// <summary>Saves without any UI. Returns true if the file was written; <paramref name="error"/> is set if writing failed.</summary>
        public bool TrySave(out Exception? error)
        {
            error = null;

            if (!CanSave)
            {
                App.Logger.Info($"{ClassName}: nothing to save to, skipping.");
                return false;
            }

            OnBeforeSave();

            if (!HasUnsavedChanges)
            {
                App.Logger.Info($"{ClassName}: no changes, skipping save.");
                return false;
            }

            App.Logger.Info($"Saving to {FileLocation}...");

            try
            {
                string contents = JsonHelper.Serialize(Prop);

                AtomicFile.WriteAllText(FileLocation, contents);

                LastFileHash = FastHash.FromString(contents);
                MarkSaved();
                App.Logger.Info("Save complete!");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                App.Logger.Error($"Failed to save {ClassName}");
                App.Logger.Error(ex);
                error = ex;
                return false;
            }

            OnAfterSave();
            return true;
        }

        /// <summary>
        /// Writes a single property straight to disk, leaving every other property in the file as it is.
        /// Other unsaved changes stay unsaved.
        /// </summary>
        public virtual void SaveSetting(string SettingName)
        {
            if (string.IsNullOrEmpty(SettingName))
            {
                Save();
                return;
            }

            App.Logger.Info($"Saving setting '{SettingName}' to {FileLocation}");

            try
            {
                JsonObject existingJson = [];
                if (File.Exists(FileLocation))
                {
                    string existingContent = File.ReadAllText(FileLocation);
                    if (!string.IsNullOrWhiteSpace(existingContent))
                        existingJson = JsonNode.Parse(existingContent, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip })?.AsObject() ?? [];
                }

                var currentJson = CurrentNode();

                if (!currentJson.TryGetPropertyValue(SettingName, out JsonNode? value))
                {
                    App.Logger.Error($"Setting '{SettingName}' not found – aborting save.");
                    return;
                }

                existingJson[SettingName] = value?.DeepClone();

                string contents = existingJson.ToJsonString(JsonHelper.Options);
                AtomicFile.WriteAllText(FileLocation, contents);
                LastFileHash = FastHash.FromString(contents);

                if (_baseline is not null)
                    _baseline[SettingName] = value?.DeepClone();

                App.Logger.Info($"Updated Setting '{SettingName}'");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                App.Logger.Error("Failed to save Setting");
                App.Logger.Error(ex);
            }
        }

        public virtual void Delete()
        {
            try
            {
                if (File.Exists(FileLocation))
                {
                    File.Delete(FileLocation);

                    Loaded = false;
                    App.Logger.Info("Delete complete!");
                }
                else
                {
                    App.Logger.Warn("File does not exist on disk");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.Error("Failed to delete");
                App.Logger.Error(ex);

                // should we notify?
            }
        }

        public async void SaveProfile(string name)
        {
            string BaseDir = Paths.SavedFlagProfiles;

            try
            {
                if (string.IsNullOrEmpty(name))
                    return;

                string FileDirectory = Path.Combine(BaseDir, name);

                if (!Directory.Exists(BaseDir))
                    Directory.CreateDirectory(BaseDir);

                App.Logger.Info($"Writing flag profile {name}");

                if (!File.Exists(FileDirectory))
                    File.Create(FileDirectory).Dispose();

                string FastFlagsJson = JsonHelper.Serialize(Prop);

                File.WriteAllText(FileDirectory, FastFlagsJson);
            }
            catch (Exception ex)
            {
                await Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Error);
            }
        }

        public async void LoadProfile(string? name, bool? clearFlags)
        {
            string BaseDir = Paths.SavedFlagProfiles;

            if (string.IsNullOrEmpty(name))
                return;

            try
            {
                if (!Directory.Exists(BaseDir))
                    Directory.CreateDirectory(BaseDir);

                string[] Files = Directory.GetFiles(BaseDir);
                string FoundFile = Files.FirstOrDefault(f => Path.GetFileName(f) == name) ?? string.Empty;

                if (string.IsNullOrEmpty(FoundFile))
                    return;

                string SavedClientSettings = File.ReadAllText(FoundFile);

                App.Logger.Info($"Loading {SavedClientSettings}");

                T settings = JsonHelper.Deserialize<T>(SavedClientSettings)
                    ?? throw new JsonException($"Failed to deserialize profile: {name}");

                App.FastFlags.suspendUndoSnapshot = true;
                App.FastFlags.SaveUndoSnapshot();

                if (clearFlags == true)
                {
                    Prop = settings;
                }
                else
                {
                    if (settings is IDictionary<string, object> settingsDict && Prop is IDictionary<string, object> propDict)
                    {
                        foreach (var kvp in settingsDict)
                        {
                            if (kvp.Value != null)
                                propDict[kvp.Key] = kvp.Value;
                        }
                    }
                }

                App.FastFlags.suspendUndoSnapshot = false;
                App.FastFlags.Save();
            }
            catch (Exception ex)
            {
                await Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Error);
            }
        }

        public async Task LoadPresetProfile(string? name, bool? clearFlags)
        {
            if (string.IsNullOrEmpty(name))
                return;

            try
            {
                string profileJson;

                var presetAssets = AssetLoader.GetAssets(new Uri("avares://Froststrap/Resources/PresetFlags/"), null);
                var targetUri = presetAssets.FirstOrDefault(u =>
                    string.Equals(Uri.UnescapeDataString(Path.GetFileName(u.AbsolutePath)), name, StringComparison.OrdinalIgnoreCase));

                if (targetUri != null)
                {
                    using Stream stream = AssetLoader.Open(targetUri);
                    using StreamReader reader = new(stream);
                    profileJson = await reader.ReadToEndAsync();

                    App.Logger.Info($"Loading embedded preset profile {name}");
                }
                else
                {
                    // Load from disk (user profiles)
                    string baseDir = Paths.SavedFlagProfiles;

                    if (!Directory.Exists(baseDir))
                        Directory.CreateDirectory(baseDir);

                    string[] files = Directory.GetFiles(baseDir);
                    string foundFile = files.FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;

                    if (string.IsNullOrEmpty(foundFile))
                        throw new FileNotFoundException($"Profile file '{name}' not found.");

                    profileJson = await File.ReadAllTextAsync(foundFile);

                    App.Logger.Info($"Loading user profile from file {name}");
                }

                // Deserialize the profile JSON
                T settings = JsonHelper.Deserialize<T>(profileJson)
                    ?? throw new ArgumentNullException(nameof(name), "Deserialization returned null");

                App.FastFlags.suspendUndoSnapshot = true;
                App.FastFlags.SaveUndoSnapshot();

                if (clearFlags == true)
                {
                    Prop = settings;
                }
                else
                {
                    if (settings is IDictionary<string, object> settingsDict && Prop is IDictionary<string, object> propDict)
                    {
                        foreach (var kvp in settingsDict)
                        {
                            if (kvp.Value != null)
                                propDict[kvp.Key] = kvp.Value;
                        }
                    }
                }

                App.FastFlags.suspendUndoSnapshot = false;

                App.FastFlags.Save();
            }
            catch (Exception ex)
            {
                await Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Is the file on disk different to the one deserialised during this session?
        /// </summary>
        public bool HasFileOnDiskChanged()
        {
            // file was deleted after being loaded
            if (!File.Exists(FileLocation))
                return !string.IsNullOrEmpty(LastFileHash);

            // check if a file has been created since launch
            if (string.IsNullOrEmpty(LastFileHash) && File.Exists(FileLocation))
                return true;

            return LastFileHash != FastHash.FromFile(FileLocation);
        }
    }

    /// <summary>
    /// <see cref="JsonManager{T}"/> that will automatically load in the JSON if it has not been already
    /// </summary>
    /// <typeparam name="T">Class</typeparam>
    internal sealed class LazyJsonManager<T>(string? className) : JsonManager<T>(className) where T : class, new()
    {
        private readonly object _loadSync = new();

        public override T Prop
        {
            get
            {
                if (Loaded)
                    return _prop;

                lock (_loadSync)
                {
                    if (!Loaded)
                        Load();

                    return _prop;
                }
            }
            set
            {
                _prop = value;
                Loaded = true;
            }
        }
    }
}
