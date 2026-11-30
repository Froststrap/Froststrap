// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Froststrap.UI.Elements.Controls;
using System.Collections.ObjectModel;
using System.Xml.XPath;

namespace Froststrap.UI.Elements.Settings.Pages.GlobalSettings
{
    internal sealed partial class GlobalSettingsEditor : UserControl, IDisposable
    {
        // This all could of been done better but meh

        private readonly ObservableCollection<GlobalSetting> _globalSettingsList = [];
        private string _searchFilter = string.Empty;
        private CancellationTokenSource? _searchCancellationTokenSource;
        private bool _disposed;

        public GlobalSettingsEditor()
        {
            InitializeComponent();
            DataGrid.ItemsSource = _globalSettingsList;

            var columns = DataGrid.Columns;
            columns[0].SortKey = o => ((GlobalSetting)o!).Name;
            columns[1].SortKey = o => ((GlobalSetting)o!).Value;
            columns[2].SortKey = o => ((GlobalSetting)o!).VectorX;
            columns[3].SortKey = o => ((GlobalSetting)o!).VectorY;

            AttachedToVisualTree += (_, _) => { if (!MainWindow.IsStagingPages) App.FrostRPC?.SetPage("Global Settings Editor"); };
        }

        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);
            if (!App.GlobalSettings.Loaded) App.GlobalSettings.Load();
            ReloadList();
        }

        public void ReloadList()
        {
            _globalSettingsList.Clear();

            if (App.GlobalSettings.Document == null)
            {
                App.GlobalSettings.Load();
            }

            string rootPath = App.GlobalSettings.RootPaths["UserSettings"];
            var propertiesContainer = App.GlobalSettings.Document?.XPathSelectElement(rootPath);

            if (propertiesContainer == null) return;

            var allSettings = propertiesContainer.Elements().OrderBy(x => x.Attribute("name")?.Value);

            foreach (var element in allSettings)
            {
                string? rawName = element.Attribute("name")?.Value;
                if (string.IsNullOrEmpty(rawName)) continue;

                if (!string.IsNullOrEmpty(_searchFilter) &&
                    !rawName.Contains(_searchFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                var entry = new GlobalSetting { Name = rawName };

                if (element.Name.LocalName == "Vector2")
                {
                    entry.IsVector = true;
                    entry.VectorX = element.Element("X")?.Value ?? "0";
                    entry.VectorY = element.Element("Y")?.Value ?? "0";
                    entry.Value = string.Empty;
                }
                else
                {
                    entry.IsVector = false;
                    entry.Value = element.Value ?? string.Empty;
                    entry.VectorX = string.Empty;
                    entry.VectorY = string.Empty;
                }

                _globalSettingsList.Add(entry);
            }
        }

        private async void SearchTextBox_TextChanged(object? sender, TextChangedEventArgs e)
        {
            _searchCancellationTokenSource?.Cancel();
            _searchCancellationTokenSource = new CancellationTokenSource();

            try
            {
                await Task.Delay(70, _searchCancellationTokenSource.Token);
                _searchFilter = (sender as TextBox)?.Text?.Trim() ?? "";
                ReloadList();
            }
            catch (TaskCanceledException) { }
        }

        private void Value_Committed(object? sender, EditCommittedEventArgs e)
        {
            if (sender is EditableText { DataContext: GlobalSetting { IsVector: false } entry } cell)
                Save(entry, cell, "", text => entry.Value = text);
        }

        private void VectorX_Committed(object? sender, EditCommittedEventArgs e)
        {
            if (sender is EditableText { DataContext: GlobalSetting { IsVector: true } entry } cell)
                Save(entry, cell, "/X", text => entry.VectorX = text);
        }

        private void VectorY_Committed(object? sender, EditCommittedEventArgs e)
        {
            if (sender is EditableText { DataContext: GlobalSetting { IsVector: true } entry } cell)
                Save(entry, cell, "/Y", text => entry.VectorY = text);
        }

        private static void Save(GlobalSetting entry, EditableText cell, string child, Action<string> update)
        {
            string newText = cell.Text?.Trim() ?? string.Empty;
            update(newText);

            string dynamicPath = $"{App.GlobalSettings.RootPaths["UserSettings"]}/*[@name='{entry.Name}']{child}";
            App.GlobalSettings.Document?.XPathSelectElement(dynamicPath)?.SetValue(newText);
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