// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Froststrap.Enums;
using Froststrap.Enums.Overlay;
using Froststrap.Integrations;
using Froststrap.Integrations.Overlay;
using Froststrap.Integrations.OverlayModules;
using Froststrap.Models.APIs.RealtimeMessaging;
using Froststrap.Models.APIs.Roblox;
using Froststrap.Models.APIs.RobloxParty;
using Froststrap.Models.APIs.RobloxParty.Events;
using Froststrap.Models.Overlay;
using Froststrap.RobloxInterfaces;
using Froststrap.Utility;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace Froststrap.UI.ViewModels.Overlay.Controls
{
    internal enum FriendSortMode
    {
        Presence,
        LatestConversation,
        Alphabetical,
        ReverseAlphabetical
    }

    internal sealed class FriendSortOption : NotifyPropertyChangedViewModel
    {
        public FriendSortMode Mode { get; init; }

        public string Label { get; init; } = String.Empty;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }

    internal sealed class FriendActivityViewModel : NotifyPropertyChangedViewModel, IDisposable
    {
        private const int DetailsBatch = 100;
        private const int DetailConcurrency = 3;
        private const int HistoryPrefetch = 25;
        private const string OneToOne = "one_to_one";

        private static readonly TimeSpan GroupGap = TimeSpan.FromMinutes(5);
        private static readonly SemaphoreSlim DetailLock = new(DetailConcurrency, DetailConcurrency);

        private readonly IOverlayHost? _overlay;
        private readonly RobloxParty? _party;
        private readonly FriendPresence? _presence;

        private readonly Dictionary<long, ChatFriend> _people = [];
        private readonly List<ChatFriend> _groups = [];
        private readonly Dictionary<FriendSection, FriendListHeader> _headers;

        private readonly Lock _presenceLock = new();
        private readonly HashSet<long> _pendingPresence = [];
        private bool _presenceQueued;

        private AuthenticatedUser? _me;
        private string? _myAvatar;
        private string? _listStatus;

        private bool _loading;
        private bool _loaded;
        private bool _requested;
        private bool _disposed;
        private int _unreadCount = -1;

        public int UnreadCount => _people.Values.Count(x => x.Unread > 0) + _groups.Count(x => x.Unread > 0);

        public BulkObservableCollection<object> Rows { get; } = [];

        public ObservableCollection<ChatTab> Tabs { get; } = [];

        public ObservableCollection<FriendSortOption> SortOptions { get; } = [];

        public event EventHandler? MessagesAdded;

        private ChatTab? _selectedTab;
        public ChatTab? SelectedTab
        {
            get => _selectedTab;
            private set
            {
                if (_selectedTab == value)
                    return;

                _selectedTab?.IsSelected = false;

                _selectedTab = value;

                if (value is not null)
                {
                    value.IsSelected = true;

                    if (value.Friend.Unread > 0)
                    {
                        value.Friend.Unread = 0;

                        if (value.Loaded)
                            MarkAsRead(value);
                    }
                }

                OnPropertyChanged(nameof(SelectedTab));
                OnPropertyChanged(nameof(HasTab));
                OnPropertyChanged(nameof(ShowPlaceholder));
                OnPropertyChanged(nameof(ShowTabLoading));

                RefreshUnread();
            }
        }

        private const int FriendPageSize = 50;

        private int _visibleLimit = FriendPageSize;
        private bool _hasMoreFriends;

        private FriendSortMode _sortMode = FriendSortMode.Presence;
        public FriendSortMode SortMode
        {
            get => _sortMode;
            private set
            {
                if (_sortMode == value)
                    return;

                _sortMode = value;

                foreach (FriendSortOption option in SortOptions)
                    option.IsSelected = option.Mode == value;

                OnPropertyChanged(nameof(SortMode));
                OnPropertyChanged(nameof(SortLabel));

                ResetPagination();
                Rebuild();
            }
        }

        public string SortLabel => SortOptions.FirstOrDefault(x => x.Mode == _sortMode)?.Label ?? String.Empty;

        private bool _isSortDropdownOpen;
        public bool IsSortDropdownOpen
        {
            get => _isSortDropdownOpen;
            private set => SetProperty(ref _isSortDropdownOpen, value);
        }

        private void MarkAsRead(ChatTab tab)
        {
            if (_party is null || String.IsNullOrEmpty(tab.Friend.ConversationId))
                return;

            _ = RobloxParty.MarkAsRead(tab.Friend.ConversationId);
        }

        public bool HasTab => _selectedTab is not null;

        public bool ShowTabLoading => _selectedTab?.IsLoading == true;

        public bool ShowPlaceholder => _selectedTab is null && _loaded;

        private string _searchText = String.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText == value)
                    return;

                _searchText = value;

                OnPropertyChanged(nameof(SearchText));

                ResetPagination();
                Rebuild();
            }
        }

        public string MyName { get; private set; } = String.Empty;

        public string MyHandle { get; private set; } = String.Empty;

        public string? MyAvatar => _myAvatar;

        private Bitmap? _myAvatarBitmap;
        public Bitmap? MyAvatarBitmap
        {
            get => _myAvatarBitmap;
            private set
            {
                if (_myAvatarBitmap == value)
                    return;

                _myAvatarBitmap = value;

                OnPropertyChanged(nameof(MyAvatarBitmap));
            }
        }

        public string ListStatus => _listStatus ?? String.Empty;

        public bool ShowListStatus => !String.IsNullOrEmpty(_listStatus);

        public ICommand OpenChatCommand { get; }
        public ICommand SelectTabCommand { get; }
        public ICommand CloseTabCommand { get; }
        public ICommand ToggleSectionCommand { get; }
        public ICommand SendCommand { get; }
        public ICommand JoinCommand { get; }
        public ICommand SetSortCommand { get; }
        public ICommand ToggleSortDropdownCommand { get; }

        public FriendActivityViewModel(IOverlayHost? overlay)
        {
            _overlay = overlay;
            _party = overlay?.Messaging.Party;
            _presence = overlay?.Friends;

            _headers = new Dictionary<FriendSection, FriendListHeader>
            {
                [FriendSection.InGame] = new() { Section = FriendSection.InGame, Title = Strings.Menu_Overlay_Messages_SectionInGame },
                [FriendSection.InStudio] = new() { Section = FriendSection.InStudio, Title = Strings.Menu_Overlay_Messages_SectionInStudio },
                [FriendSection.Online] = new() { Section = FriendSection.Online, Title = Strings.Menu_Overlay_Messages_SectionOnline },
                [FriendSection.Offline] = new() { Section = FriendSection.Offline, Title = Strings.Menu_Overlay_Messages_SectionOffline },
                [FriendSection.Groups] = new() { Section = FriendSection.Groups, Title = Strings.Menu_Overlay_Messages_SectionGroups }
            };

            BuildSortOptions();

            OpenChatCommand = new AsyncRelayCommand<ChatFriend>(OpenChatAsync);
            SelectTabCommand = new RelayCommand<ChatTab>(tab => SelectedTab = tab);
            CloseTabCommand = new RelayCommand<ChatTab>(CloseTab);
            ToggleSectionCommand = new RelayCommand<FriendListHeader>(ToggleSection);
            SendCommand = new AsyncRelayCommand(SendAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
            JoinCommand = new RelayCommand(Join);

            ToggleSortDropdownCommand = new RelayCommand(() => IsSortDropdownOpen = !IsSortDropdownOpen);

            SetSortCommand = new RelayCommand<FriendSortOption>(option =>
            {
                if (option is null)
                    return;

                SortMode = option.Mode;
                IsSortDropdownOpen = false;
            });

            if (_party is not null)
            {
                _party.IncomingMessage += OnIncomingMessage;
                _party.ChannelRead += OnChannelRead;
                _party.ChannelMetadataChanged += OnChannelMetadataChanged;
            }

            _presence?.Updated += OnPresenceUpdated;

            App.Cookies.WatchAccount(this, static vm => vm.OnAccountChanged());

            RealtimeMessaging.AnyFriendshipChanged += OnFriendshipChanged;
        }

        private void BuildSortOptions()
        {
            SortOptions.Add(new FriendSortOption
            {
                Mode = FriendSortMode.Presence,
                Label = Strings.Menu_Overlay_Messages_Sort_Current,
                IsSelected = true
            });

            SortOptions.Add(new FriendSortOption
            {
                Mode = FriendSortMode.LatestConversation,
                Label = Strings.Menu_Overlay_Messages_Sort_Latest
            });

            SortOptions.Add(new FriendSortOption
            {
                Mode = FriendSortMode.Alphabetical,
                Label = Strings.Menu_Overlay_Messages_Sort_Alphabetical
            });

            SortOptions.Add(new FriendSortOption
            {
                Mode = FriendSortMode.ReverseAlphabetical,
                Label = Strings.Menu_Overlay_Messages_Sort_ReverseAlphabetical
            });
        }

        private void OnAccountChanged() => Dispatcher.UIThread.Post(() =>
        {
            _me = null;
            _myAvatar = null;
            _loaded = false;

            OnPropertyChanged(nameof(ShowPlaceholder));

            _people.Clear();
            _groups.Clear();

            Tabs.Clear();
            Rows.ReplaceAll([]);

            SelectedTab = null;

            RefreshUnread();

            MyName = String.Empty;
            MyHandle = String.Empty;
            MyAvatarBitmap = null;

            OnPropertyChanged(nameof(MyName));
            OnPropertyChanged(nameof(MyHandle));
            OnPropertyChanged(nameof(MyAvatar));

            SetListStatus(null);

            if (_requested)
                _ = LoadAsync(true);
        });

        public async Task LoadAsync(bool force = false)
        {
            _requested = true;

            if (_loading || (_loaded && !force) || _disposed)
                return;

            if (!App.Settings.Prop.AllowCookieAccess)
            {
                SetListStatus(Strings.Menu_Overlay_Messages_NeedsCookies);
                return;
            }

            _loading = true;

            if (_people.Count == 0)
                SetListStatus(Strings.Menu_Overlay_Messages_Loading);

            try
            {
                if (!await App.Cookies.EnsureLoadedAsync())
                {
                    SetListStatus(Strings.Menu_Overlay_Messages_NeedsCookies);
                    return;
                }

                _me = App.Cookies.CurrentUser;

                if (_me is null)
                {
                    SetListStatus(Strings.Menu_Overlay_Messages_NeedsCookies);
                    return;
                }

                _overlay?.WatchFriendsForPanel();

                Task<List<Conversation>> conversationsTask = _party is null
                    ? Task.FromResult(new List<Conversation>())
                    : RobloxParty.GetAllConversations();

                if (_presence is not null)
                {
                    try
                    {
                        await _presence.PollAsync();
                    }
                    catch (Exception ex)
                    {
                        App.Logger.Warn("Failed to load friends, continuing with conversations");
                        App.Logger.Error(ex);
                    }
                }

                var ids = new HashSet<long>(_presence?.FriendIds ?? []) { _me.Id };

                if (ids.Count == 1)
                {
                    try
                    {
                        foreach (long id in await People.FetchAllFriendIdsAsync(_me.Id))
                            ids.Add(id);
                    }
                    catch (Exception ex)
                    {
                        App.Logger.Warn("Failed to load the friend list, continuing with conversations");
                        App.Logger.Error(ex);
                    }
                }

                Task<Dictionary<long, UserDetails>> detailsTask = FetchDetailsAsync([.. ids]);

                await Task.WhenAll(conversationsTask, detailsTask);

                if (_disposed)
                    return;

                List<Conversation> conversations = await conversationsTask;
                Dictionary<long, UserDetails> details = await detailsTask;

                var strangers = new HashSet<long>();

                foreach (Conversation conversation in conversations.Where(IsOneToOne))
                {
                    long other = conversation.Participants.FirstOrDefault(x => x != _me.Id);

                    if (other > 0 && ids.Add(other))
                        strangers.Add(other);
                }

                if (strangers.Count > 0)
                {
                    foreach (var (id, user) in await FetchDetailsAsync([.. strangers]))
                        details[id] = user;
                }

                details.TryGetValue(_me.Id, out UserDetails? mine);

                _myAvatar = mine?.Thumbnail?.ImageUrl;

                MyName = mine?.Data.DisplayName ?? _me.DisplayName;
                MyHandle = $"@{mine?.Data.Name ?? _me.Username}";

                OnPropertyChanged(nameof(MyName));
                OnPropertyChanged(nameof(MyHandle));
                OnPropertyChanged(nameof(MyAvatar));

                _ = LoadMyAvatarBitmapAsync();

                ids.Remove(_me.Id);

                foreach (long id in ids)
                {
                    if (_people.ContainsKey(id))
                        continue;

                    details.TryGetValue(id, out UserDetails? person);

                    _people[id] = new ChatFriend
                    {
                        UserId = id,
                        DisplayName = person?.Data.DisplayName ?? person?.Data.Name ?? id.ToString(Locale.CurrentCulture),
                        Username = person?.Data.Name ?? String.Empty,
                        Headshot = person?.Thumbnail?.ImageUrl
                    };
                }

                _groups.Clear();

                foreach (Conversation conversation in conversations)
                {
                    DateTime last = conversation.UpdatedAt == default
                        ? conversation.PreviewMessage?.CreatedAt ?? DateTime.MinValue
                        : conversation.UpdatedAt;

                    if (IsOneToOne(conversation))
                    {
                        long other = conversation.Participants.FirstOrDefault(x => x != _me.Id);

                        if (_people.TryGetValue(other, out ChatFriend? friend))
                        {
                            friend.ConversationId = conversation.Id;
                            friend.Unread = conversation.UnreadMessagesCount;
                            friend.LastMessageAt = last;
                        }

                        continue;
                    }

                    _groups.Add(new ChatFriend
                    {
                        IsGroup = true,
                        DisplayName = String.IsNullOrWhiteSpace(conversation.Name) ? Strings.Menu_Overlay_Messages_UnnamedGroup : conversation.Name,
                        MemberCount = conversation.Participants.Length,
                        ConversationId = conversation.Id,
                        Unread = conversation.UnreadMessagesCount,
                        LastMessageAt = last
                    });
                }

                _loaded = true;

                OnPropertyChanged(nameof(ShowPlaceholder));

                RefreshUnread();

                SetListStatus(null);

                ApplyPresence(null);
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to load friends and conversations");
                App.Logger.Error(ex);

                if (_people.Count == 0)
                    SetListStatus(Strings.Menu_Overlay_Messages_LoadFailed);
            }
            finally
            {
                _loading = false;

                OnPropertyChanged(nameof(ShowPlaceholder));
            }
        }

        private async Task LoadMyAvatarBitmapAsync()
        {
            if (String.IsNullOrEmpty(_myAvatar))
            {
                MyAvatarBitmap = null;
                return;
            }

            Bitmap? bitmap = await ImageLoader.LoadAsync(_myAvatar, 84);

            if (bitmap is not null && !_disposed)
                MyAvatarBitmap = bitmap;
        }

        private static bool IsOneToOne(Conversation conversation) =>
            conversation.Type == OneToOne || conversation.Participants.Length <= 2;

        private static async Task<Dictionary<long, UserDetails>> FetchDetailsAsync(List<long> ids)
        {
            var details = new ConcurrentDictionary<long, UserDetails>();

            async Task FetchBatch(long[] batch)
            {
                await DetailLock.WaitAsync();

                try
                {
                    foreach (var (id, user) in await UserDetails.FetchBatch([.. batch]))
                        details[id] = user;
                }
                catch (Exception ex)
                {
                    App.Logger.Error("Failed to fetch a batch of user details");
                    App.Logger.Error(ex);
                }
                finally
                {
                    DetailLock.Release();
                }
            }

            await Task.WhenAll(ids.Chunk(DetailsBatch).Select(FetchBatch));

            return new Dictionary<long, UserDetails>(details);
        }

        private void OnPresenceUpdated(object? sender, IReadOnlyCollection<long> changed)
        {
            if (changed.Count == 0)
                return;

            lock (_presenceLock)
            {
                foreach (long id in changed)
                    _pendingPresence.Add(id);

                if (_presenceQueued)
                    return;

                _presenceQueued = true;
            }

            Dispatcher.UIThread.Post(FlushPresence, DispatcherPriority.Background);
        }

        private void FlushPresence()
        {
            long[] ids;

            lock (_presenceLock)
            {
                ids = [.. _pendingPresence];
                _pendingPresence.Clear();
                _presenceQueued = false;
            }

            if (ids.Length == 0)
                return;

            ApplyPresence(ids);
        }

        private void ApplyPresence(IReadOnlyCollection<long>? ids)
        {
            if (ids is null)
            {
                foreach ((long id, ChatFriend friend) in _people)
                    friend.Update(_presence?.GetPresence(id));

                Rebuild();
                return;
            }

            bool any = false;

            foreach (long id in ids)
            {
                if (_people.TryGetValue(id, out ChatFriend? friend) && friend.Update(_presence?.GetPresence(id)))
                    any = true;
            }

            if (any)
                Rebuild();
        }

        private void OnFriendshipChanged(object? sender, FriendshipNotification note)
        {
            if (note.EventArgs is not { } args || note.Type is null)
                return;

            long me = _me?.Id ?? App.Cookies.CurrentUser?.Id ?? 0;

            if (me == 0)
                return;

            long other = args.UserId1 == me ? args.UserId2 : args.UserId1;
            bool byMe  = (args.UserId1 == me &&  args.UserId1IsActor)
                      || (args.UserId2 == me && !args.UserId1IsActor);

            if (other == 0 || other == me)
                return;

            string type = note.Type;

            Dispatcher.UIThread.Post(() => _ = ApplyFriendshipChangeAsync(other, type, byMe));
        }

        private async Task ApplyFriendshipChangeAsync(long other, string type, bool byMe)
        {
            if (_disposed)
                return;

            switch (type)
            {
                case FriendshipNotification.CreatedType:
                {
                    if (_people.ContainsKey(other))
                        return;

                    UserDetails? person = null;

                    try
                    {
                        foreach (var (id, user) in await UserDetails.FetchBatch([other]))
                        {
                            if (id == other)
                            {
                                person = user;
                                break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        App.Logger.Warn("Friend activity: failed to fetch new friend details");
                        App.Logger.Error(ex);
                    }

                    if (_disposed || _people.ContainsKey(other))
                        return;

                    var friend = new ChatFriend
                    {
                        UserId = other,
                        DisplayName = person?.Data.DisplayName ?? person?.Data.Name ?? other.ToString(Locale.CurrentCulture),
                        Username = person?.Data.Name ?? String.Empty,
                        Headshot = person?.Thumbnail?.ImageUrl
                    };

                    friend.Update(_presence?.GetPresence(other));

                    _people[other] = friend;

                    Rebuild();

                    App.Logger.Info($"Friend activity: {(byMe ? "added" : "was added by")} {other}");
                    break;
                }

                case FriendshipNotification.DestroyedType:
                {
                    if (!_people.Remove(other))
                        return;

                    ChatTab? tab = Tabs.FirstOrDefault(x => x.Friend.UserId == other);

                    if (tab is not null)
                        CloseTab(tab);

                    Rebuild();
                    RefreshUnread();

                    App.Logger.Info($"Friend activity: {(byMe ? "removed" : "lost")} friend {other}");
                    break;
                }

                case FriendshipNotification.RequestedType:
                    App.Logger.Info($"Friend activity: friend request event for {other}");
                    break;

                default:
                    App.Logger.Info($"Friend activity: unhandled friendship type {type}");
                    break;
            }
        }

        private void OnChannelRead(object? sender, ChannelMarkedRead note)
        {
            long me = _me?.Id ?? App.Cookies.CurrentUser?.Id ?? 0;

            if (me == 0 || note.Actor?.UserId != me)
                return;

            if (String.IsNullOrEmpty(note.ChannelId))
                return;

            Dispatcher.UIThread.Post(() => ClearUnread(note.ChannelId));
        }

        private void OnChannelMetadataChanged(object? sender, ChannelMetadataUpdate note)
        {
            if (!String.Equals(note.MetadataUpdateType, ChannelMetadataUpdate.UnreadMetadataType, StringComparison.Ordinal))
                return;

            long me = _me?.Id ?? App.Cookies.CurrentUser?.Id ?? 0;

            if (me == 0 || note.Actor?.UserId != me)
                return;

            if (String.IsNullOrEmpty(note.ChannelId))
                return;

            Dispatcher.UIThread.Post(() => ClearUnread(note.ChannelId));
        }

        private void ClearUnread(string channelId)
        {
            if (_disposed)
                return;

            foreach (ChatTab tab in Tabs)
            {
                if (tab.Friend.ConversationId == channelId)
                {
                    tab.Friend.Unread = 0;
                    RefreshUnread();
                    return;
                }
            }

            foreach (ChatFriend friend in _people.Values)
            {
                if (friend.ConversationId == channelId)
                {
                    friend.Unread = 0;
                    RefreshUnread();
                    return;
                }
            }

            foreach (ChatFriend group in _groups)
            {
                if (group.ConversationId == channelId)
                {
                    group.Unread = 0;
                    RefreshUnread();
                    return;
                }
            }
        }

        private IEnumerable<ChatFriend> Order(IEnumerable<ChatFriend> people)
        {
            return _sortMode switch
            {
                FriendSortMode.LatestConversation => people
                    .OrderByDescending(x => x.LastMessageAt ?? DateTime.MinValue)
                    .ThenBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase),

                FriendSortMode.Alphabetical => people
                    .OrderBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase),

                FriendSortMode.ReverseAlphabetical => people
                    .OrderByDescending(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase),

                _ => people.OrderBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            };
        }

        private void Rebuild()
        {
            string search = _searchText.Trim();

            bool Shown(ChatFriend friend) => search.Length == 0 || friend.Matches(search);

            List<object> rows;

            if (_sortMode == FriendSortMode.Presence)
            {
                var inGame   = new List<ChatFriend>();
                var inStudio = new List<ChatFriend>();
                var online   = new List<ChatFriend>();
                var offline  = new List<ChatFriend>();

                foreach (ChatFriend friend in _people.Values)
                {
                    if (!Shown(friend))
                        continue;

                    if (friend.IsInGame) inGame.Add(friend);
                    else if (friend.IsInStudio) inStudio.Add(friend);
                    else if (friend.IsOnline) online.Add(friend);
                    else if (friend.Status == UserPresenceType.Offline) offline.Add(friend);
                }

                var groups = new List<ChatFriend>();

                foreach (ChatFriend group in _groups)
                {
                    if (Shown(group))
                        groups.Add(group);
                }

                var sections = new (FriendSection Section, List<ChatFriend> People)[]
                {
                    (FriendSection.InGame, inGame),
                    (FriendSection.InStudio, inStudio),
                    (FriendSection.Online, online),
                    (FriendSection.Offline, offline),
                    (FriendSection.Groups, groups)
                };

                rows = [];

                int budget = Math.Max(0, _visibleLimit);
                bool hasMore = false;

                foreach ((FriendSection section, List<ChatFriend> people) in sections)
                {
                    if (people.Count == 0)
                        continue;

                    FriendListHeader header = _headers[section];
                    header.Count = people.Count;

                    rows.Add(header);

                    if (!header.IsExpanded)
                        continue;

                    List<ChatFriend> ordered = [.. people.OrderBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)];

                    if (ordered.Count > budget)
                    {
                        hasMore = true;
                        ordered = ordered.GetRange(0, budget);
                    }

                    rows.AddRange(ordered);
                    budget -= ordered.Count;
                }

                _hasMoreFriends = hasMore;
            }
            else
            {
                var visible = new List<ChatFriend>(_people.Count + _groups.Count);

                foreach (ChatFriend friend in _people.Values)
                {
                    if (Shown(friend))
                        visible.Add(friend);
                }

                foreach (ChatFriend group in _groups)
                {
                    if (Shown(group))
                        visible.Add(group);
                }

                List<ChatFriend> ordered = [.. Order(visible)];

                _hasMoreFriends = ordered.Count > _visibleLimit;

                rows = [.. ordered.Take(_visibleLimit).Cast<object>()];
            }

            if (!rows.SequenceEqual(Rows))
                Rows.ReplaceAll(rows);

            if (!_loaded)
                return;

            if (rows.Count > 0)
                SetListStatus(null);
            else if (search.Length > 0)
                SetListStatus(String.Format(Locale.CurrentCulture, Strings.Menu_Overlay_Messages_NoMatches, search));
            else
                SetListStatus(Strings.Menu_Overlay_Messages_Empty);
        }

        public void LoadMoreFriends()
        {
            if (!_hasMoreFriends)
                return;

            _visibleLimit += FriendPageSize;
            Rebuild();
        }

        private void ResetPagination() => _visibleLimit = FriendPageSize;

        private void ToggleSection(FriendListHeader? header)
        {
            if (header is null)
                return;

            header.IsExpanded = !header.IsExpanded;

            Rebuild();
        }

        private void SetListStatus(string? status)
        {
            if (_listStatus == status)
                return;

            _listStatus = status;

            OnPropertyChanged(nameof(ListStatus));
            OnPropertyChanged(nameof(ShowListStatus));
        }

        private void RefreshUnread()
        {
            int count = _people.Values.Count(x => x.Unread > 0) + _groups.Count(x => x.Unread > 0);

            if (count == _unreadCount)
                return;

            _unreadCount = count;

            OnPropertyChanged(nameof(UnreadCount));
        }

        private async Task OpenChatAsync(ChatFriend? friend)
        {
            if (friend is null)
                return;

            ChatTab? tab = Tabs.FirstOrDefault(x => x.Friend == friend);

            if (tab is null)
            {
                tab = new ChatTab { Friend = friend };
                Tabs.Add(tab);
            }

            SelectedTab = tab;

            if (!tab.Loaded && !tab.IsLoading)
                await RefreshTabAsync(tab);
        }

        private void CloseTab(ChatTab? tab)
        {
            if (tab is null)
                return;

            int index = Tabs.IndexOf(tab);

            Tabs.Remove(tab);

            if (_selectedTab == tab)
                SelectedTab = Tabs.Count == 0 ? null : Tabs[Math.Clamp(index, 0, Tabs.Count - 1)];
        }

        private async Task RefreshTabAsync(ChatTab tab)
        {
            if (_party is null || String.IsNullOrEmpty(tab.Friend.ConversationId) || _disposed)
            {
                tab.Loaded = true;
                return;
            }

            tab.IsLoading = !tab.Loaded;

            try
            {
                UserMessagesPage? page = await RobloxParty.GetMessages(tab.Friend.ConversationId);

                if (page is null || _disposed)
                    return;

                if (!tab.Loaded)
                {
                    tab.NextCursor = page.NextCursor ?? String.Empty;
                    tab.HasMoreHistory = !String.IsNullOrEmpty(tab.NextCursor);
                }

                bool added = false;
                int loadedCount = 0;
                DateTime? latest = null;

                foreach (UserMessage message in Enumerable.Reverse(page.Messages))
                {
                    if (String.IsNullOrEmpty(message.Id) || !tab.KnownMessages.Add(message.Id))
                        continue;

                    if (!String.IsNullOrEmpty(message.Visibility) && message.Visibility != "visible")
                        continue;

                    long sender = message.Sender ?? UserMessage.SystemSenderId;

                    if (sender == UserMessage.SystemSenderId)
                        AddSystemLine(tab, message.Content, message.CreatedAt);
                    else
                        AddLine(tab, sender, message.Content, message.CreatedAt);

                    if (message.CreatedAt is DateTime at && (latest is null || at > latest))
                        latest = at;

                    added = true;
                    loadedCount++;
                }

                if (!tab.Loaded)
                {
                    tab.IsLoadingHistory = true;

                    try
                    {
                        while (loadedCount < HistoryPrefetch && !String.IsNullOrEmpty(tab.NextCursor))
                        {
                            UserMessagesPage? olderPage = await RobloxParty.GetMessages(tab.Friend.ConversationId, tab.NextCursor);

                            if (olderPage is null || _disposed)
                                break;

                            tab.NextCursor = olderPage.NextCursor ?? String.Empty;
                            tab.HasMoreHistory = !String.IsNullOrEmpty(tab.NextCursor);

                            var older = new List<UserMessage>();

                            foreach (UserMessage message in Enumerable.Reverse(olderPage.Messages))
                            {
                                if (String.IsNullOrEmpty(message.Id) || !tab.KnownMessages.Add(message.Id))
                                    continue;

                                if (!String.IsNullOrEmpty(message.Visibility) && message.Visibility != "visible")
                                    continue;

                                older.Add(message);
                                loadedCount++;
                            }

                            if (older.Count == 0)
                                break;

                            PrependMessages(tab, older);
                            added = true;
                        }
                    }
                    finally
                    {
                        tab.IsLoadingHistory = false;
                    }
                }

                tab.Loaded = true;

                if (latest is not null && (tab.Friend.LastMessageAt is null || latest > tab.Friend.LastMessageAt))
                    tab.Friend.LastMessageAt = latest;

                if (tab == _selectedTab && added)
                    MarkAsRead(tab);

                if (added)
                    MessagesAdded?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to load a conversation");
                App.Logger.Error(ex);
            }
            finally
            {
                tab.IsLoading = false;
            }
        }

        public async Task<bool> LoadOlderHistoryAsync()
        {
            ChatTab? tab = _selectedTab;

            if (tab is null || _party is null || _disposed
                || tab.IsLoadingHistory || !tab.HasMoreHistory
                || String.IsNullOrEmpty(tab.Friend.ConversationId)
                || String.IsNullOrEmpty(tab.NextCursor))
            {
                return false;
            }

            tab.IsLoadingHistory = true;

            try
            {
                UserMessagesPage? page = await RobloxParty.GetMessages(tab.Friend.ConversationId, tab.NextCursor);

                if (page is null || _disposed || tab != _selectedTab)
                    return false;

                var older = new List<UserMessage>();

                foreach (UserMessage message in Enumerable.Reverse(page.Messages))
                {
                    if (String.IsNullOrEmpty(message.Id) || !tab.KnownMessages.Add(message.Id))
                        continue;

                    if (!String.IsNullOrEmpty(message.Visibility) && message.Visibility != "visible")
                        continue;

                    older.Add(message);
                }

                tab.NextCursor = page.NextCursor ?? String.Empty;
                tab.HasMoreHistory = !String.IsNullOrEmpty(tab.NextCursor);

                if (older.Count == 0)
                    return false;

                PrependMessages(tab, older);

                return true;
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to load older messages");
                App.Logger.Error(ex);
                return false;
            }
            finally
            {
                tab.IsLoadingHistory = false;
            }
        }

        private void PrependMessages(ChatTab tab, List<UserMessage> messagesOldestFirst)
        {
            var rows = new List<object>();
            DateTime? divider = null;

            foreach (UserMessage message in messagesOldestFirst)
            {
                long sender = message.Sender ?? UserMessage.SystemSenderId;

                if (sender == UserMessage.SystemSenderId)
                {
                    AddDividerTo(rows, message.CreatedAt, ref divider);
                    rows.Add(new ChatSystemLine(message.Content));
                }
                else
                {
                    AddLineTo(rows, tab, sender, message.Content, message.CreatedAt, ref divider);
                }
            }

            if (rows.Count == 0)
                return;

            ChatDayDivider? addedDivider = rows.OfType<ChatDayDivider>().LastOrDefault();

            if (addedDivider is not null
                && tab.Rows.Count > 0
                && tab.Rows[0] is ChatDayDivider existing
                && existing.Day == addedDivider.Day)
            {
                tab.Rows.RemoveAt(0);
            }

            for (int i = rows.Count - 1; i >= 0; i--)
                tab.Rows.Insert(0, rows[i]);
        }

        private static void AddSystemLine(ChatTab tab, string text, DateTime? at)
        {
            DateTime? divider = tab.LastDividerDay;

            AddDividerTo(tab.Rows, at, ref divider);

            tab.LastDividerDay = divider;
            tab.Rows.Add(new ChatSystemLine(text));
        }

        private ChatLine AddLine(ChatTab tab, long sender, string text, DateTime? at)
        {
            DateTime? divider = tab.LastDividerDay;

            ChatLine line = AddLineTo(tab.Rows, tab, sender, text, at, ref divider);

            tab.LastDividerDay = divider;

            return line;
        }

        private ChatLine AddLineTo(IList<object> rows, ChatTab tab, long sender, string text, DateTime? at, ref DateTime? lastDividerDay)
        {
            bool mine = _me is not null && sender == _me.Id;

            AddDividerTo(rows, at, ref lastDividerDay);

            var group = rows.LastOrDefault() as ChatMessageGroup;

            bool continues = group is not null
                && group.SenderId == sender
                && (at is null || group.LastAt is null || at.Value - group.LastAt.Value <= GroupGap);

            if (!continues)
            {
                ChatFriend? author = mine ? null : _people.GetValueOrDefault(sender);

                group = new ChatMessageGroup
                {
                    SenderId = sender,
                    IsMine = mine,
                    Sender = mine ? Strings.Menu_Overlay_Messages_You : author?.DisplayName ?? tab.Friend.DisplayName,
                    Avatar = mine ? _myAvatar : author?.Headshot ?? (tab.Friend.IsGroup ? null : tab.Friend.Headshot),
                    StartedAt = at
                };

                rows.Add(group);

                _ = group.LoadAvatarAsync();
            }

            group!.LastAt = at ?? group.LastAt;

            var line = new ChatLine { Text = text };

            group.Lines.Add(line);

            return line;
        }

        private static void AddDividerTo(IList<object> rows, DateTime? at, ref DateTime? lastDividerDay)
        {
            if (at is not DateTime time)
                return;

            DateTime day = time.ToLocalTime().Date;

            if (lastDividerDay == day)
                return;

            lastDividerDay = day;

            rows.Add(new ChatDayDivider(day, DayText(day)));
        }

        private static string DayText(DateTime day)
        {
            if (day == DateTime.Today)
                return Strings.Menu_Overlay_Messages_Today;

            if (day == DateTime.Today.AddDays(-1))
                return Strings.Menu_Overlay_Messages_Yesterday;

            return day.ToString("D", Locale.CurrentCulture);
        }

        private async Task SendAsync()
        {
            ChatTab? tab = _selectedTab;

            if (tab is null || _party is null || _me is null || !tab.CanSend)
                return;

            string text = tab.Draft.Trim();

            tab.Draft = String.Empty;

            ChatLine line = AddLine(tab, _me.Id, text, DateTime.UtcNow);
            line.State = ChatLineState.Pending;

            MessagesAdded?.Invoke(this, EventArgs.Empty);

            try
            {
                if (String.IsNullOrEmpty(tab.Friend.ConversationId))
                {
                    Conversation? created = tab.Friend.IsGroup ? null : await RobloxParty.CreateConversation(tab.Friend.UserId);

                    if (created is null)
                    {
                        Fail(line, String.Format(Locale.CurrentCulture, Strings.Menu_Overlay_Messages_CouldntStart, tab.Friend.DisplayName));
                        return;
                    }

                    tab.Friend.ConversationId = created.Id;
                }

                UserMessage? sent = await RobloxParty.SendMessage(tab.Friend.ConversationId!, text);

                if (!String.IsNullOrEmpty(sent?.Id))
                    tab.KnownMessages.Add(sent.Id);

                tab.Friend.LastMessageAt = DateTime.UtcNow;

                line.State = ChatLineState.Sent;

                Rebuild();
            }
            catch (MessageModeratedException)
            {
                Fail(line, Strings.Menu_Overlay_Messages_Moderated);
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to send a message");
                App.Logger.Error(ex);

                Fail(line, Strings.Menu_Overlay_Messages_NotSent);
            }
        }

        private static void Fail(ChatLine line, string reason)
        {
            line.Failure = reason;
            line.State = ChatLineState.Failed;
        }

        private void OnIncomingMessage(object? sender, MessageEvent message)
        {
            if (message.IsTyping is not null)
                return;

            _ = Dispatcher.UIThread.InvokeAsync(async () =>
            {
                ChatTab? tab = null;

                foreach (ChatTab candidate in Tabs)
                {
                    if (candidate.Friend.ConversationId == message.ConversationId)
                    {
                        tab = candidate;
                        break;
                    }
                }

                if (tab is not null)
                {
                    await RefreshTabAsync(tab);

                    if (tab != _selectedTab)
                        tab.Friend.Unread++;

                    Rebuild();
                    RefreshUnread();

                    return;
                }

                ChatFriend? owner = null;

                foreach (ChatFriend friend in _people.Values)
                {
                    if (friend.ConversationId == message.ConversationId)
                    {
                        owner = friend;
                        break;
                    }
                }

                if (owner is null)
                {
                    foreach (ChatFriend group in _groups)
                    {
                        if (group.ConversationId == message.ConversationId)
                        {
                            owner = group;
                            break;
                        }
                    }
                }

                if (owner is not null)
                {
                    owner.Unread++;
                    owner.LastMessageAt = DateTime.UtcNow;

                    Rebuild();
                    RefreshUnread();
                }
                else
                {
                    await LoadAsync(true);
                }
            });
        }

        private void Join()
        {
            ChatFriend? friend = _selectedTab?.Friend;

            if (friend is null)
                return;

            try
            {
                if (friend.CanJoin)
                {
                    App.Logger.Info("Joining a friend from their chat");

                    GameServers.Join(friend.PlaceId, friend.ServerId!);
                }
                else if (friend.CanViewGame)
                {
                    long place = friend.RootPlaceId > 0 ? friend.RootPlaceId : friend.PlaceId;

                    Threading.ShellExecute(GameServers.GamePage(place).ToString());
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to follow a friend");
                App.Logger.Error(ex);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            if (_party is not null)
            {
                _party.IncomingMessage -= OnIncomingMessage;
                _party.ChannelRead -= OnChannelRead;
                _party.ChannelMetadataChanged -= OnChannelMetadataChanged;
            }

                _presence?.Updated -= OnPresenceUpdated;

            RealtimeMessaging.AnyFriendshipChanged -= OnFriendshipChanged;

            GC.SuppressFinalize(this);
        }
    }
}