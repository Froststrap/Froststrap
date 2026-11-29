// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Froststrap.UI.Elements.Controls;
using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.Utility;
using LucideAvalonia.Enum;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Froststrap.UI.Elements.Settings.Pages.FastFlags
{
    internal sealed partial class FastFlagEditor : UserControl, INotifyPropertyChanged, IDisposable, ILanguageAware
    {
        private readonly ResettableObservableCollection<FastFlag> _fastFlagList = [];
        private bool _showPresets = true;
        private bool _disposed;
        private string _searchFilter = string.Empty;
        private CancellationTokenSource? _searchCancellationTokenSource;

        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private AotDataGrid? _dataGrid;

        public new event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        public FastFlagEditor()
        {
            InitializeComponent();
            LanguageObservers.Track(this);

            DataGrid.Columns[1].SortKey = o => ((FastFlag)o!).Name;
            DataGrid.Columns[2].SortKey = o => ((FastFlag)o!).Value;

            AttachedToVisualTree += (_, _) => { if (!MainWindow.IsStagingPages) App.FrostRPC?.SetPage("FastFlag Editor"); };
        }

        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);
            _dataGrid = this.FindControl<AotDataGrid>("DataGrid");

            this.Focus();

            ReloadList();
        }

        public void ReloadList()
        {
            if (_dataGrid is null) return;

            var presetFlags = FastFlagManager.PresetFlags.Values.ToHashSet(StringComparer.Ordinal);

            _fastFlagList.ReplaceAll(App.FastFlags.Prop
                .Where(pair => pair.Key.Contains(_searchFilter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(pair => pair.Key)
                .Select(pair => new FastFlag
                {
                    Name = pair.Key,
                    Value = pair.Value?.ToString() ?? "",
                    Preset = presetFlags.Contains(pair.Key)
                        ? LucideIconNames.CircleCheck
                        : LucideIconNames.CircleX
                }));

            _dataGrid.ItemsSource ??= _fastFlagList;

            EmptyTextBlock.IsVisible = _fastFlagList.Count == 0 && App.FastFlags.Prop.Count == 0;

            DeleteSelectedButton?.IsEnabled = false;

            UpdateTotalFlagsCount();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                switch (e.Key)
                {
                    case Key.Z:
                        App.FastFlags.Undo();
                        ReloadList();
                        e.Handled = true;
                        break;

                    case Key.Y:
                        App.FastFlags.Redo();
                        ReloadList();
                        e.Handled = true;
                        break;
                }
            }
        }

        public void OnLanguageChanged() => UpdateTotalFlagsCount();

        public void UpdateTotalFlagsCount()
        {
            int count = _fastFlagList.Count;
            TotalFlagsTextBlock.Text = $"{Strings.Menu_FastFlagEditor_TotalFlags}: {count}";
        }

        private async void AddButton_Click(object sender, RoutedEventArgs e)
        {
            App.FrostRPC?.SetDialog("Add FastFlag");

            ShowAddDialog();
        }

        private async void ShowAddDialog()
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is not Window parentWindow) return;

            App.FrostRPC?.SetDialog("Add FastFlag");

            var dialog = new AddFastFlagDialog();
            await dialog.ShowDialog(parentWindow);

            App.FrostRPC?.ClearDialog();

            if (dialog.Result != MessageBoxResult.OK)
                return;

            if (dialog.Tabs.SelectedIndex == 0)
            {
                await AddSingle(dialog.FlagNameTextBox.Text?.Trim() ?? string.Empty, dialog.FlagValueTextBox.Text ?? string.Empty);
            }
            else if (dialog.Tabs.SelectedIndex == 1)
            {
                await ImportJSON(dialog.JsonTextBox.Text ?? string.Empty);
            }
        }

        private async Task AddSingle(string name, string value)
        {
            FastFlag? entry;

            if (App.FastFlags.GetValue(name) is null)
            {
                entry = new FastFlag
                {
                    Name = name,
                    Value = value
                };

                if (!name.Contains(_searchFilter, StringComparison.OrdinalIgnoreCase))
                    ClearSearch();

                App.FastFlags.SetValue(entry.Name, entry.Value);
                _fastFlagList.Add(entry);
            }
            else
            {
                _ = Frontend.ShowMessageBox(Strings.Menu_FastFlagEditor_AlreadyExists, MessageBoxImage.Information, MessageBoxButton.OK);

                bool refresh = false;

                if (!_showPresets && FastFlagManager.PresetFlags.Values.Contains(name))
                {
                    TogglePresetsButton.IsChecked = true;
                    _showPresets = true;
                    refresh = true;
                }

                if (!name.Contains(_searchFilter, StringComparison.OrdinalIgnoreCase))
                {
                    ClearSearch(false);
                    refresh = true;
                }

                if (refresh)
                    ReloadList();

                entry = _fastFlagList.FirstOrDefault(x => x.Name == name);
            }

            var remoteManager = new RemoteDataManager();
            await remoteManager.LoadData();
            var base64Flags = DecodeBase64Flags(remoteManager.Prop.AllowedFastFlags);

            if (!base64Flags.Contains(name))
            {
                var result = await Frontend.ShowMessageBox(
                    string.Format(CultureInfo.InvariantCulture, Strings.Menu_FastFlagEditor_NotInWhiteList, name),
                    MessageBoxImage.Warning,
                    MessageBoxButton.YesNo);

                if (result == MessageBoxResult.Yes)
                {
                    App.FastFlags.SetValue(name, null);

                    if (entry != null)
                        _fastFlagList.Remove(entry);
                    else
                        ReloadList();

                    UpdateTotalFlagsCount();
                    return;
                }
            }

            if (entry != null)
            {
                DataGrid.SelectedItem = entry;
                DataGrid.ScrollIntoView(entry);
            }

            UpdateTotalFlagsCount();

            // Force a full refresh to update presets
            ReloadList();
        }

        private async Task ImportJSON(string json)
        {
            Dictionary<string, object>? list = null;
            json = json.Trim();

            if (!json.StartsWith('{')) json = '{' + json;
            if (!json.EndsWith('}'))
            {
                int lastIndex = json.LastIndexOf('}');
                json = lastIndex == -1 ? json + '}' : json[..(lastIndex + 1)];
            }

            try
            {
                list = JsonHelper.Deserialize<Dictionary<string, object>>(json, _jsonOptions);
                _ = list ?? throw new InvalidOperationException("JSON returned null");
            }
            catch (Exception ex)
            {
                _ = Frontend.ShowMessageBox(
                    string.Format(CultureInfo.InvariantCulture, Strings.Menu_FastFlagEditor_InvalidJSON, ex.Message),
                    MessageBoxImage.Error,
                    MessageBoxButton.OK
                );
                ShowAddDialog();
                return;
            }

            App.FastFlags.suspendUndoSnapshot = true;
            App.FastFlags.SaveUndoSnapshot();

            var conflictingFlags = App.FastFlags.Prop.Where(x => list.ContainsKey(x.Key)).Select(x => x.Key).ToList();
            bool overwriteConflicting = false;

            if (conflictingFlags.Count > 0)
            {
                string message = string.Format(
                    CultureInfo.InvariantCulture,
                    Strings.Menu_FastFlagEditor_ConflictingImport,
                    conflictingFlags.Count,
                    string.Join(", ", conflictingFlags.Take(25))
                );

                if (conflictingFlags.Count > 25) message += "...";

                var result = await Frontend.ShowMessageBox(message, MessageBoxImage.Question, MessageBoxButton.YesNo);
                overwriteConflicting = result == MessageBoxResult.Yes;
            }

            foreach (var pair in list)
            {
                if (App.FastFlags.Prop.ContainsKey(pair.Key) && !overwriteConflicting)
                    continue;

                string? val = pair.Value?.ToString();
                if (val != null)
                    App.FastFlags.SetValue(pair.Key, val);
            }

            App.FastFlags.suspendUndoSnapshot = false;

            var remoteManager = new RemoteDataManager();
            await remoteManager.LoadData();
            var base64Flags = DecodeBase64Flags(remoteManager.Prop.AllowedFastFlags);

            var invalidFlags = list.Keys.Where(flag => !base64Flags.Contains(flag)).ToList();
            if (invalidFlags.Count > 0)
            {
                var result = await Frontend.ShowMessageBox(
                    string.Format(CultureInfo.InvariantCulture, Strings.Menu_FastFlagEditor_NotInWhiteList, invalidFlags.Count),
                    MessageBoxImage.Warning,
                    MessageBoxButton.YesNo);

                if (result == MessageBoxResult.Yes)
                {
                    foreach (var flagName in invalidFlags)
                        App.FastFlags.SetValue(flagName, null);
                }
            }

            ClearSearch();
            ReloadList();
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_dataGrid is null) return;

            App.FastFlags.SaveUndoSnapshot();
            App.FastFlags.suspendUndoSnapshot = true;

            var tempList = new List<FastFlag>();

            foreach (FastFlag entry in _dataGrid.SelectedItems?.OfType<FastFlag>() ?? [])
                tempList.Add(entry);

            foreach (FastFlag entry in tempList)
            {
                _fastFlagList.Remove(entry);
                App.FastFlags.SetValue(entry.Name, null);
            }

            App.FastFlags.suspendUndoSnapshot = false;
            ReloadList();
        }

        private async void DeleteAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(_fastFlagList.Count > 0 || App.FastFlags.Prop.Count > 0))
            {
                await Frontend.ShowMessageBox(
                    Strings.Menu_FastFlagEditor_NoFlagDelete,
                    MessageBoxImage.Information);
                return;
            }

            if (await Frontend.ShowMessageBox(Strings.Menu_FastFlagEditor_ConfirmDeleteAll, MessageBoxImage.Warning,
                MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                App.FastFlags.SaveUndoSnapshot();
                App.FastFlags.suspendUndoSnapshot = true;
                _fastFlagList.Clear();

                foreach (var key in App.FastFlags.Prop.Keys.ToList())
                {
                    App.FastFlags.SetValue(key, null);
                }

                App.FastFlags.suspendUndoSnapshot = false;
                ReloadList();
            }
            catch (Exception ex)
            {
                await Frontend.ShowMessageBox($"An error occurred:\n{ex.Message}", MessageBoxImage.Error);
            }
        }

        private async void CopyJSONButton_Click(object sender, RoutedEventArgs e)
        {
            var json = BuildFormattedJSON();
            try
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard != null)
                {
                    await clipboard.SetTextAsync(json);
                }
            }
            catch (Exception ex)
            {
                await Frontend.ShowMessageBox($"An error occurred:\n{ex.Message}", MessageBoxImage.Error);
            }
        }

        private void ExportJSONButton_Click(object sender, RoutedEventArgs e)
        {
            var json = BuildFormattedJSON();
            SaveJSONToFile(json);
        }

        private static string BuildFormattedJSON()
        {
            var flags = App.FastFlags.Prop;

            var groupedFlags = flags
                .GroupBy(kvp =>
                {
                    var match = Regex.Match(kvp.Key, @"^[A-Z]+[a-z]*");
                    return match.Success ? match.Value : "Other";
                })
                .OrderBy(g => g.Key);

            var formattedJson = new StringBuilder();
            formattedJson.AppendLine("{");

            int totalItems = flags.Count;
            int writtenItems = 0;
            int groupIndex = 0;

            foreach (var group in groupedFlags)
            {
                if (groupIndex > 0)
                    formattedJson.AppendLine();

                var sortedGroup = group
                    .OrderByDescending(kvp => kvp.Key.Length + (kvp.Value?.ToString()?.Length ?? 0));

                foreach (var kvp in sortedGroup)
                {
                    writtenItems++;
                    bool isLast = (writtenItems == totalItems);
                    string line = $"    \"{kvp.Key}\": \"{kvp.Value}\"";

                    if (!isLast)
                        line += ",";

                    formattedJson.AppendLine(line);
                }

                groupIndex++;
            }

            formattedJson.AppendLine("}");
            return formattedJson.ToString();
        }

        private async void SaveJSONToFile(string json)
        {
            try
            {
                var topLevel = TopLevel.GetTopLevel(this);
                if (topLevel is null) return;

                var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "ESave JSON or TXT File",
                    SuggestedFileName = "FroststrapExport.json",
                    DefaultExtension = "json",
                    FileTypeChoices =
                    [
                        new FilePickerFileType("JSON Files") { Patterns = ["*.json"] },
                        new FilePickerFileType("TXT Files") { Patterns = ["*.txt"] }
                    ]
                });

                if (file is not null)
                {
                    await using var stream = await file.OpenWriteAsync();
                    using var writer = new StreamWriter(stream);
                    await writer.WriteAsync(json);

                    await Frontend.ShowMessageBox(
                        Strings.Menu_FastFlagEditor_Exported,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                await Frontend.ShowMessageBox($"An error occurred while saving:\n{ex.Message}", MessageBoxImage.Error);
            }
        }

        private async void FlagProfiles_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is not Window parentWindow) return;

            App.FrostRPC?.SetDialog("Profiles");

            var dialog = new FlagProfilesDialog();

            await dialog.ShowDialog(parentWindow);

            App.FrostRPC?.ClearDialog();

            if (dialog.Result != MessageBoxResult.OK)
                return;

            if (dialog.Tabs.SelectedIndex == 0)
            {
                string profileName = dialog.SaveProfile.Text?.Trim() ?? string.Empty;

                if (string.IsNullOrWhiteSpace(profileName))
                    return;

                App.FastFlags.SaveProfile(profileName);
            }
            else if (dialog.Tabs.SelectedIndex == 1)
            {
                var selectedValue = dialog.LoadProfile.SelectedValue?.ToString();
                if (string.IsNullOrEmpty(selectedValue))
                    return;

                App.FastFlags.LoadProfile(selectedValue, dialog.ClearFlags.IsChecked ?? false);
            }

            await Task.Delay(1000);
            ReloadList();
        }

        private async void CleanListButton_Click(object sender, RoutedEventArgs e)
        {
            App.FrostRPC?.SetDialog("Dialog: Cleaning List");
            App.FastFlags.suspendUndoSnapshot = true;
            App.FastFlags.SaveUndoSnapshot();

            try
            {
                var remoteManager = new RemoteDataManager();
                await remoteManager.LoadData();

                var base64Flags = DecodeBase64Flags(remoteManager.Prop.AllowedFastFlags);
                App.Logger.Info($"Loaded {base64Flags.Count} allowed flags.");

                var allFlags = App.FastFlags.GetAllFlags();
                var invalidRemoved = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                foreach (var flag in allFlags)
                {
                    var name = flag.Name.Trim();
                    if (!base64Flags.Contains(name))
                    {
                        invalidRemoved[name] = flag.Value;
                        App.FastFlags.SetValue(name, null);
                    }
                }

                int totalChanges = invalidRemoved.Count;
                if (totalChanges == 0)
                {
                    await Frontend.ShowMessageBox(Strings.Menu_FastFlagEditor_NoInvalid, MessageBoxImage.Information);
                    return;
                }

                await Frontend.ShowMessageBox(
                    string.Format(CultureInfo.InvariantCulture, Strings.Menu_FastFlagEditor_HaveBeenRemoved, totalChanges),
                    MessageBoxImage.Information);

                ReloadList();
            }
            catch (Exception ex)
            {
                await Frontend.ShowMessageBox($"An error occurred during FastFlag cleanup: {ex.Message}", MessageBoxImage.Error);
            }
            finally
            {
                App.FastFlags.suspendUndoSnapshot = false;
                App.FrostRPC?.ClearDialog();
            }
        }

        private static HashSet<string> DecodeBase64Flags(string? base64)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(base64))
                return result;

            try
            {
                var cleanBase64 = base64.Trim().Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal);
                var bytes = Convert.FromBase64String(cleanBase64);
                var jsonText = Encoding.UTF8.GetString(bytes);

                using var doc = JsonDocument.Parse(jsonText);
                if (doc.RootElement.TryGetProperty("Allowed", out var allowed))
                {
                    foreach (var flagElem in allowed.EnumerateArray())
                    {
                        var flag = flagElem.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(flag))
                            result.Add(flag);
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to decode Base64: {ex.Message}");
            }

            return result;
        }

        private void ToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleButton tb)
                return;

            _showPresets = tb.IsChecked ?? true;
            DataGrid.Columns[0].IsVisible = _showPresets;
            ReloadList();
        }

        private void Cell_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (sender is not Panel panel)
                return;

            if (panel.Children.OfType<TextBox>().FirstOrDefault() is not TextBox textBox)
                return;

            textBox.IsHitTestVisible = true;
            textBox.Focusable = true;
            textBox.Focus();
            textBox.SelectAll();
            e.Handled = true;
        }

        private void NameTextBox_LostFocus(object? sender, RoutedEventArgs e)
        {
            if (sender is TextBox textBox)
            {
                CommitName(textBox);
                textBox.Focusable = false;
                textBox.IsHitTestVisible = false;
            }
        }

        private void NameTextBox_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || sender is not TextBox textBox)
                return;

            CommitName(textBox);
            textBox.Focusable = false;
            textBox.IsHitTestVisible = false;
            Focus();
            e.Handled = true;
        }

        private void CommitName(TextBox textBox)
        {
            if (textBox.DataContext is not FastFlag entry)
                return;

            string newText = textBox.Text?.Trim() ?? string.Empty;
            string oldName = entry.Name;

            if (newText == oldName || string.IsNullOrEmpty(newText))
            {
                textBox.Text = oldName;
                return;
            }

            if (App.FastFlags.GetValue(newText) is not null)
            {
                _ = Frontend.ShowMessageBox(Strings.Menu_FastFlagEditor_AlreadyExists, MessageBoxImage.Information);
                textBox.Text = oldName;
                return;
            }

            App.FastFlags.suspendUndoSnapshot = true;
            App.FastFlags.SaveUndoSnapshot();

            App.FastFlags.SetValue(oldName, null);
            App.FastFlags.SetValue(newText, entry.Value);

            entry.Name = newText;

            var presetFlags = FastFlagManager.PresetFlags.Values;
            entry.Preset = presetFlags.Contains(newText) ? LucideIconNames.CircleCheck : LucideIconNames.CircleX;

            App.FastFlags.suspendUndoSnapshot = false;

            if (!newText.Contains(_searchFilter, StringComparison.OrdinalIgnoreCase))
                ClearSearch();
            else
                ReloadList();
        }

        private void ValueTextBox_LostFocus(object? sender, RoutedEventArgs e)
        {
            if (sender is TextBox textBox)
            {
                CommitValue(textBox);
                textBox.Focusable = false;
                textBox.IsHitTestVisible = false;
            }
        }

        private void ValueTextBox_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || sender is not TextBox textBox)
                return;

            CommitValue(textBox);
            textBox.Focusable = false;
            textBox.IsHitTestVisible = false;
            Focus();
            e.Handled = true;
        }

        private static void CommitValue(TextBox textBox)
        {
            if (textBox.DataContext is not FastFlag entry)
                return;

            string newValue = textBox.Text?.Trim() ?? string.Empty;
            if (newValue == entry.Value)
                return;

            App.FastFlags.suspendUndoSnapshot = true;
            App.FastFlags.SaveUndoSnapshot();

            entry.Value = newValue;
            App.FastFlags.SetValue(entry.Name, newValue);

            App.FastFlags.suspendUndoSnapshot = false;
        }

        private void DataGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_dataGrid is null || DeleteSelectedButton is null) return;

            DeleteSelectedButton.IsEnabled = _dataGrid.SelectedItems?.Count > 0;
        }

        private void ClearSearch(bool refresh = true)
        {
            SearchTextBox.Text = "";
            _searchFilter = "";

            if (refresh)
                ReloadList();
        }

        private async void SearchTextBox_TextChanged(object? sender, TextChangedEventArgs e)
        {
            string newSearch = SearchTextBox.Text?.Trim() ?? "";

            _searchCancellationTokenSource?.Cancel();
            _searchCancellationTokenSource = new CancellationTokenSource();

            try
            {
                await Task.Delay(70, _searchCancellationTokenSource.Token);

                _searchFilter = newSearch;
                ReloadList();
                ShowSearchSuggestion(newSearch);
            }
            catch (TaskCanceledException) { }
        }

        private void SuggestionTextBlock_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            var suggestion = SuggestionKeywordRun.Text;
            if (!string.IsNullOrEmpty(suggestion))
            {
                SearchTextBox.Text = suggestion;
                SearchTextBox.CaretIndex = suggestion.Length;
            }
        }

        private void ShowSearchSuggestion(string searchFilter)
        {
            if (string.IsNullOrWhiteSpace(searchFilter))
            {
                return;
            }

            var bestMatch = App.FastFlags.Prop.Keys
                .Where(flag => flag.Contains(searchFilter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(flag => !flag.StartsWith(searchFilter, StringComparison.OrdinalIgnoreCase))
                .ThenBy(flag => flag.IndexOf(searchFilter, StringComparison.OrdinalIgnoreCase))
                .ThenBy(flag => flag.Length)
                .FirstOrDefault();

            if (string.IsNullOrEmpty(bestMatch))
            {
                SuggestionKeywordRun.Text = bestMatch;
            }
        }

        private void OnDragEnter(object? sender, DragEventArgs e)
        {
            if (e.DataTransfer.Contains(DataFormat.File))
                DragOverlay.IsVisible = true;
        }

        private void OnDragLeave(object? sender, DragEventArgs e)
        {
            DragOverlay.IsVisible = false;
        }

        private async void OnDrop(object? sender, DragEventArgs e)
        {
            DragOverlay.IsVisible = false;

            var files = e.DataTransfer.TryGetFiles();
            if (files == null) return;

            var supportedExtensions = new[] { ".json", ".txt" };
            var filePaths = files
                .Select(f => f.TryGetLocalPath())
                .Where(p => !string.IsNullOrEmpty(p))
                .Select(p => p!)
                .Where(p => supportedExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase))
                .ToList();

            if (filePaths.Count == 0)
            {
                await Frontend.ShowMessageBox(Strings.Menu_FastFlagEditor_FileExtensionWarning, MessageBoxImage.Information);
                return;
            }

            foreach (var path in filePaths)
            {
                try
                {
                    string content = await File.ReadAllTextAsync(path);
                    await ImportJSON(content);
                }
                catch (Exception ex)
                {
                    await Frontend.ShowMessageBox($"Failed to read/import '{Path.GetFileName(path!)}': {ex.Message}", MessageBoxImage.Error);
                }
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool disposing)
        {
            if (_disposed)
                return;

            if (disposing)
            {
                _searchCancellationTokenSource?.Cancel();
                _searchCancellationTokenSource?.Dispose();
                _searchCancellationTokenSource = null;
            }

            _disposed = true;
        }
    }
}
