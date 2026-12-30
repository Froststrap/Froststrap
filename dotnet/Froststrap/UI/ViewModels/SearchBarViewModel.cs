// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Froststrap.UI.ViewModels
{
    internal sealed class SearchBarViewModel : ObservableObject, IDisposable
    {
        private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(150) };

        private List<SearchBarItem> _searchIndex = [];
        private string _searchQuery = string.Empty;
        private string _appliedQuery = string.Empty;
        private IReadOnlyList<SearchBarItem> _results = [];
        private int _selectedIndex = -1;
        private bool _isIndexing;

        public SearchBarViewModel()
        {
            _debounce.Tick += (_, _) => RefreshSearchResults();
        }

        public event EventHandler<SearchBarItem>? SearchResultSelected;

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                if (!SetProperty(ref _searchQuery, value ?? string.Empty))
                    return;

                _debounce.Stop();

                if (string.IsNullOrWhiteSpace(_searchQuery))
                    RefreshSearchResults();
                else
                    _debounce.Start();
            }
        }

        public bool IsIndexing
        {
            get => _isIndexing;
            set
            {
                if (SetProperty(ref _isIndexing, value))
                    NotifyState();
            }
        }

        public IReadOnlyList<SearchBarItem> Results
        {
            get => _results;
            private set => SetProperty(ref _results, value);
        }

        public int SelectedIndex
        {
            get => _selectedIndex;
            set => SetProperty(ref _selectedIndex, value);
        }

        public bool ShowResults => Results.Count > 0 && !IsIndexing;

        public bool ShowEmpty => Results.Count == 0 && !IsIndexing;

        public string EmptyText => string.IsNullOrWhiteSpace(_appliedQuery)
            ? Strings.Menu_Overlay_SearchBar_Prompt
            : string.Format(Locale.CurrentCulture, Strings.Menu_Overlay_SearchBar_NoResults, _appliedQuery);

        public void SetSearchIndex(List<SearchBarItem> searchIndex)
        {
            _searchIndex = searchIndex ?? [];
            RefreshSearchResults();
        }

        public List<SearchBarItem> GetSearchIndex() => _searchIndex;

        public void RefreshSearchResults()
        {
            _debounce.Stop();
            _appliedQuery = SearchQuery.Trim();

            Results = _appliedQuery.Length == 0
                ? []
                : [.. _searchIndex
                    .Where(item => item.DisplayName.Contains(_appliedQuery, StringComparison.OrdinalIgnoreCase))
                    .GroupBy(item => item.PageTag)
                    .SelectMany(page => page)];

            SelectedIndex = Results.Count > 0 ? 0 : -1;
            NotifyState();
        }

        public void MoveSelection(int delta)
        {
            if (Results.Count > 0)
                SelectedIndex = (SelectedIndex + delta + Results.Count) % Results.Count;
        }

        public void OpenSelected()
        {
            if (_debounce.IsEnabled)
                RefreshSearchResults();

            if (SelectedIndex >= 0 && SelectedIndex < Results.Count)
                Open(Results[SelectedIndex]);
        }

        public void Open(SearchBarItem item)
        {
            Clear();
            SearchResultSelected?.Invoke(this, item);
        }

        public void Clear() => SearchQuery = string.Empty;

        public void Dispose() => _debounce.Stop();

        private void NotifyState()
        {
            OnPropertyChanged(nameof(ShowResults));
            OnPropertyChanged(nameof(ShowEmpty));
            OnPropertyChanged(nameof(EmptyText));
        }
    }
}
