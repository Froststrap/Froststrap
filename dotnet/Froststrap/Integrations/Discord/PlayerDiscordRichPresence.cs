// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using DiscordRPC;
using DiscordRPC.IO;
using DiscordRPC.Logging;
using DiscordRPC.Message;
using RichPresence = DiscordRPC.RichPresence;
using Froststrap.Integrations.Discord;
using System.Net.Sockets;

namespace Froststrap.Integrations.Discord
{
    internal sealed class PlayerDiscordRichPresence : IDisposable
    {
        public const string ApplicationId = "363445589247131668";

        private readonly DiscordRpcClient? _rpcClient;
        private readonly ActivityWatcher.Watcher _activityWatcher;
        private readonly Queue<Message> _messageQueue = new();

        private RichPresence? _currentPresence;
        private RichPresence? _originalPresence;

        private readonly FixedSizeList<ThumbnailCacheEntry> _thumbnailCache = new(20);

        private ulong? _smallImgBeingFetched;
        private ulong? _largeImgBeingFetched;
        private CancellationTokenSource? _fetchThumbnailsToken;

        private bool _visible = true;
        private bool _disposed;

        public PlayerDiscordRichPresence(ActivityWatcher.Watcher activityWatcher)
        {
            INamedPipeClient? pipeClient = DiscordIpcPipeClient.Create();
            try
            {
                _rpcClient = new DiscordRpcClient(ApplicationId, -1, new NullLogger(), true, pipeClient);
                pipeClient = null;
            }
            finally
            {
                pipeClient?.Dispose();
            }

            _activityWatcher = activityWatcher;

            ActivityWatcher.Events.OnGameJoin += OnGameChanged;
            ActivityWatcher.Events.OnGameLeave += OnGameChanged;
            ActivityWatcher.Events.OnRPCMessage += OnRPCMessage;

            _rpcClient.OnReady += (_, e) => App.Logger.Info($"Received ready from user {e.User} ({e.User.ID})");

            _rpcClient.OnPresenceUpdate += (_, e) =>
                App.Logger.Info("Presence updated");

            _rpcClient.OnError += (_, e) =>
                App.Logger.Error($"An RPC error occurred - {e.Message}");

            _rpcClient.OnConnectionEstablished += (_, e) =>
                App.Logger.Info("Established connection with Discord RPC");

            _rpcClient.OnClose += (_, e) =>
                App.Logger.Error($"Lost connection to Discord RPC - {e.Reason} ({e.Code})");

            // Discord invite features (join/party) work on all platforms
            // On Windows/macOS: use IPC event subscription (Subscribe)
            // On Linux: use URI scheme activation (handled in LaunchHandler)
            bool supportsInvites = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();
            bool registered = false;

            if (supportsInvites)
            {
                _rpcClient.OnJoin += (_, e) => DiscordInvites.Join(e.Secret);
                _rpcClient.OnJoinRequested += (_, e) => Task.Run(() => RespondToJoinRequest(e));

                registered = DiscordInvites.Register(_rpcClient);
            }

            try
            {
                _rpcClient.Initialize();
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to init RPC: {ex.Message}");
            }

            // Subscribe to Discord invite events on Windows/macOS only
            // On Linux, we use URI scheme activation instead of IPC events
            if (supportsInvites && registered && !OperatingSystem.IsLinux())
            {
                try
                {
                    _rpcClient.Subscribe(App.Settings.Prop.AllowDiscordInvites ? EventType.Join | EventType.JoinRequest : EventType.Join);
                }
                catch (Exception ex)
                {
                    App.Logger.Warn($"Failed to subscribe to Discord invite events (non-fatal): {ex.Message}");
                    registered = false; // Disable invite features but keep basic presence working
                }
            }
        }

        private static bool CanHost(ActivityData? activity) =>
            activity is not null && DiscordInvites.CanHost(activity);

        private void RespondToJoinRequest(JoinRequestMessage request)
        {
            if (_disposed) return;

            App.Logger.Info("Received a request to join");

            bool accepted = DiscordInvites.AskToJoin(request);

            App.Logger.Info(accepted ? "Accepted the request" : "Declined the request");

            try
            {
                _rpcClient?.Respond(request, accepted);
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to respond to the join request");
            }
        }

        public void ProcessRPCMessage(Message message, bool implicitUpdate = true)
        {
            if (_disposed) return;

            if (message.Command != "SetRichPresence" && message.Command != "SetLaunchData")
                return;

            if (_currentPresence is null || _originalPresence is null)
            {
                App.Logger.Info("Presence is not set, enqueuing message");
                _messageQueue.Enqueue(message);
                return;
            }

            try
            {
                if (message.Command == "SetLaunchData")
                {
                    _currentPresence.Buttons = GetButtons();
                }
                else if (message.Command == "SetRichPresence")
                {
                    ProcessSetRichPresence(message, implicitUpdate);
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to process rich presence message: {ex.Message}");
                return;
            }

            if (implicitUpdate)
                UpdatePresence();
        }

        private void AddToThumbnailCache(ulong id, string? url)
        {
            if (url != null)
                _thumbnailCache.Add(new ThumbnailCacheEntry { Id = id, Url = url });
        }

        private async Task UpdatePresenceIconsAsync(ulong? smallImg, ulong? largeImg, bool implicitUpdate, CancellationToken token)
        {
            if (_disposed) return;

            Debug.Assert(smallImg != null || largeImg != null);

            if (smallImg != null && largeImg != null)
            {
                string?[] urls = await Thumbnails.GetThumbnailUrlsAsync(
                [
                    new()
                    {
                        TargetId = (ulong)smallImg,
                        Type = ThumbnailType.Asset,
                        Size = ThumbnailSize.Cyberpunk,
                        IsCircular = false
                    },
                    new()
                    {
                        TargetId = (ulong)largeImg,
                        Type = ThumbnailType.Asset,
                        Size = ThumbnailSize.Cyberpunk,
                        IsCircular = false
                    }
                ], token);

                string? smallUrl = urls[0];
                string? largeUrl = urls[1];

                AddToThumbnailCache((ulong)smallImg, smallUrl);
                AddToThumbnailCache((ulong)largeImg, largeUrl);

                if (_currentPresence != null)
                {
                    _currentPresence.Assets.SmallImageKey = smallUrl ?? string.Empty;
                    _currentPresence.Assets.LargeImageKey = largeUrl ?? string.Empty;
                }
            }
            else if (smallImg != null)
            {
                string? url = await Thumbnails.GetThumbnailUrlAsync(new()
                {
                    TargetId = (ulong)smallImg,
                    Type = ThumbnailType.Asset,
                    Size = ThumbnailSize.Cyberpunk,
                    IsCircular = false
                }, token);

                AddToThumbnailCache((ulong)smallImg, url);

                _currentPresence?.Assets.SmallImageKey = url ?? string.Empty;
            }
            else if (largeImg != null)
            {
                string? url = await Thumbnails.GetThumbnailUrlAsync(new()
                {
                    TargetId = (ulong)largeImg,
                    Type = ThumbnailType.Asset,
                    Size = ThumbnailSize.Cyberpunk,
                    IsCircular = false
                }, token);

                AddToThumbnailCache((ulong)largeImg, url);

                _currentPresence?.Assets.LargeImageKey = url ?? string.Empty;
            }

            _smallImgBeingFetched = null;
            _largeImgBeingFetched = null;

            if (implicitUpdate)
                UpdatePresence();
        }

        private void ProcessSetRichPresence(Message message, bool implicitUpdate)
        {
            if (_disposed) return;

            Models.BloxstrapRPC.RichPresence? presenceData;

            Debug.Assert(_currentPresence is not null);
            Debug.Assert(_originalPresence is not null);

            _currentPresence.Timestamps ??= new Timestamps();
            _currentPresence.Assets ??= new Assets();
            _originalPresence.Assets ??= new Assets();

            _fetchThumbnailsToken?.Cancel();
            _fetchThumbnailsToken = null;

            try
            {
                presenceData = JsonHelper.Deserialize<Models.BloxstrapRPC.RichPresence>(message.Data);
            }
            catch (Exception)
            {
                App.Logger.Error("Failed to parse message! (JSON deserialization threw an exception)");
                return;
            }

            if (presenceData is null)
            {
                App.Logger.Error("Failed to parse message! (JSON deserialization returned null)");
                return;
            }

            if (presenceData.Details is not null)
            {
                if (presenceData.Details.Length > 128)
                    App.Logger.Error($"Details cannot be longer than 128 characters");
                else if (presenceData.Details == "<reset>")
                    _currentPresence.Details = _originalPresence.Details;
                else
                    _currentPresence.Details = presenceData.Details;
            }

            if (presenceData.State is not null)
            {
                if (presenceData.State.Length > 128)
                    App.Logger.Error($"State cannot be longer than 128 characters");
                else if (presenceData.State == "<reset>")
                    _currentPresence.State = _originalPresence.State;
                else
                    _currentPresence.State = presenceData.State;
            }

            if (presenceData.TimestampStart == 0)
                _currentPresence.Timestamps.Start = null;
            else if (presenceData.TimestampStart is not null)
                _currentPresence.Timestamps.StartUnixMilliseconds = presenceData.TimestampStart * 1000;

            if (presenceData.TimestampEnd == 0)
                _currentPresence.Timestamps.End = null;
            else if (presenceData.TimestampEnd is not null)
                _currentPresence.Timestamps.EndUnixMilliseconds = presenceData.TimestampEnd * 1000;

            // set these to start fetching
            ulong? smallImgFetch = null;
            ulong? largeImgFetch = null;

            if (presenceData.SmallImage is not null && !App.Settings.Prop.ShowAccountOnRichPresence)
            {
                if (presenceData.SmallImage.Clear)
                {
                    _currentPresence.Assets.SmallImageKey = _originalPresence.Assets.SmallImageKey;
                    _currentPresence.Assets.SmallImageText = _originalPresence.Assets.SmallImageText;
                    _smallImgBeingFetched = null;
                }
                else if (presenceData.SmallImage.Reset)
                {
                    _currentPresence.Assets.SmallImageText = _originalPresence.Assets.SmallImageText;
                    _currentPresence.Assets.SmallImageKey = _originalPresence.Assets.SmallImageKey;
                    _smallImgBeingFetched = null;
                }
                else
                {
                    if (presenceData.SmallImage.AssetId is not null)
                    {
                        ThumbnailCacheEntry? entry = _thumbnailCache.FirstOrDefault(x => x.Id == presenceData.SmallImage.AssetId);

                        if (entry == null)
                        {
                            smallImgFetch = presenceData.SmallImage.AssetId;
                        }
                        else
                        {
                            _currentPresence.Assets.SmallImageKey = entry.Url ?? string.Empty;
                            _smallImgBeingFetched = null;
                        }
                    }

                    if (presenceData.SmallImage.HoverText is not null)
                        _currentPresence.Assets.SmallImageText = DiscordPresenceHelper.Truncate(presenceData.SmallImage.HoverText, 128);
                }
            }

            if (presenceData.LargeImage is not null)
            {
                if (presenceData.LargeImage.Clear)
                {
                    _currentPresence.Assets.LargeImageKey = _originalPresence.Assets.LargeImageKey;
                    _currentPresence.Assets.LargeImageText = _originalPresence.Assets.LargeImageText;
                    _largeImgBeingFetched = null;
                }
                else if (presenceData.LargeImage.Reset)
                {
                    _currentPresence.Assets.LargeImageText = _originalPresence.Assets.LargeImageText;
                    _currentPresence.Assets.LargeImageKey = _originalPresence.Assets.LargeImageKey;
                    _largeImgBeingFetched = null;
                }
                else
                {
                    if (presenceData.LargeImage.AssetId is not null)
                    {
                        ThumbnailCacheEntry? entry = _thumbnailCache.FirstOrDefault(x => x.Id == presenceData.LargeImage.AssetId);

                        if (entry == null)
                        {
                            largeImgFetch = presenceData.LargeImage.AssetId;
                        }
                        else
                        {
                            _currentPresence.Assets.LargeImageKey = entry.Url ?? string.Empty;
                            _largeImgBeingFetched = null;
                        }
                    }

                    if (presenceData.LargeImage.HoverText is not null)
                        _currentPresence.Assets.LargeImageText = DiscordPresenceHelper.Truncate(presenceData.LargeImage.HoverText, 128);
                }
            }

            _smallImgBeingFetched = smallImgFetch;
            _largeImgBeingFetched = largeImgFetch;

            if (_smallImgBeingFetched != null || _largeImgBeingFetched != null)
            {
                _fetchThumbnailsToken = new CancellationTokenSource();
                Task.Run(() => UpdatePresenceIconsAsync(_smallImgBeingFetched, _largeImgBeingFetched, implicitUpdate, _fetchThumbnailsToken.Token));
            }
        }

        public void SetVisibility(bool visible)
        {
            if (_disposed) return;

            App.Logger.Info($"Setting presence visibility ({visible})");

            _visible = visible;

            if (_visible)
                UpdatePresence();
            else if (_rpcClient?.IsInitialized == true)
                _rpcClient.ClearPresence();
        }

        public async Task<bool> SetCurrentGame()
        {
            if (_disposed) return false;

            if (!_activityWatcher.InGame)
            {
                App.Logger.Info("Not in game, clearing presence");
                _currentPresence = _originalPresence = null;
                _messageQueue.Clear();
                UpdatePresence();
                return true;
            }

            var activity = _activityWatcher.Data;
            if (activity == null)
            {
                App.Logger.Warn("Activity data is null; skipping presence update.");
                return false;
            }

            App.Logger.Info($"Setting presence for Place ID {activity.PlaceId}");

            var timeStarted = activity.RootActivity?.TimeJoined ?? activity.TimeJoined;

            if (activity.UniverseDetails is null)
            {
                try
                {
                    await UniverseDetails.FetchSingle(activity.UniverseId);
                    activity.UniverseDetails = UniverseDetails.LoadFromCache(activity.UniverseId);
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to fetch universe details: {ex}");
                    return false;
                }
            }

            var universeDetails = activity.UniverseDetails;
            if (universeDetails == null)
            {
                App.Logger.Error($"Universe details not available for UniverseId {activity.UniverseId}");
                return false;
            }

            if (!_activityWatcher.InGame || activity.PlaceId != _activityWatcher.Data.PlaceId)
                return false;

            string icon = universeDetails.Thumbnail.ImageUrl ?? "roblox";
            string smallImage = "roblox";
            string smallImageText = "Roblox";

            if (App.Settings.Prop.ShowAccountOnRichPresence)
            {
                var userDetails = await UserDetails.Fetch(activity.UserId);
                smallImage = userDetails.Thumbnail?.ImageUrl ?? "roblox";
                smallImageText = $"Playing on {userDetails.Data.DisplayName} (@{userDetails.Data.Name})";
            }

            string status = activity.ServerType switch
            {
                ServerType.Private => "In a Private server",
                ServerType.Reserved => "In a Reserved server",
                _ => $"by {universeDetails.Data.Creator.Name}" + (universeDetails.Data.Creator.HasVerifiedBadge ? " ☑️" : ""),
            };

            string universeName = universeDetails.Data.Name;
            if (universeName.Length < 2) universeName = $"{universeName}\x2800\x2800\x2800";

            _currentPresence = new RichPresence
            {
                Details = DiscordPresenceHelper.Truncate(universeName, 128),
                StatusDisplay = App.Settings.Prop.EnableCustomStatusDisplay ? StatusDisplayType.Details : StatusDisplayType.Name,
                State = DiscordPresenceHelper.Truncate(status, 128),
                Timestamps = new Timestamps { Start = timeStarted.ToUniversalTime() },
                Buttons = GetButtons(),
                Assets = new Assets
                {
                    LargeImageKey = icon,
                    LargeImageText = DiscordPresenceHelper.Truncate(universeDetails.Data.Name, 128),
                    SmallImageKey = smallImage,
                    SmallImageText = DiscordPresenceHelper.Truncate(smallImageText, 128)
                }
            };

            if (CanHost(activity))
            {
                App.Logger.Info("Letting Discord friends join this server");

                _currentPresence.Name = DiscordPresenceHelper.Truncate(universeName, 128);
                _currentPresence.Party = DiscordInvites.CreateParty(activity);
                _currentPresence.Secrets = DiscordInvites.CreateSecrets(activity);
            }

            _originalPresence = _currentPresence.Clone();

            if (_messageQueue.TryDequeue(out var queuedMessage))
            {
                App.Logger.Info("Processing queued messages");
                ProcessRPCMessage(queuedMessage, false);
            }

            UpdatePresence();
            return true;
        }

        public Button[]? GetButtons()
        {
            List<Button> buttons = [];

            var data = _activityWatcher.Data;

            if (CanHost(data))
                return null;

            if (!App.Settings.Prop.HideRPCButtons)
            {
                bool show = false;

                if (data.ServerType == ServerType.Public)
                    show = true;
                else if (data.ServerType == ServerType.Reserved && !string.IsNullOrEmpty(data.RPCLaunchData))
                    show = true;

                if (show)
                {
                    buttons.Add(new Button
                    {
                        Label = "Join server",
                        Url = data.GetInviteDeeplink()
                    });
                }
            }

            buttons.Add(new Button
            {
                Label = "See game page",
                Url = $"https://www.roblox.com/games/{data.PlaceId}"
            });

            return [.. buttons];
        }

        public void UpdatePresence()
        {
            if (_disposed || _rpcClient == null) return;

            if (!_rpcClient.IsInitialized)
                return;

            try
            {
                if (_visible)
                {
                    if (_currentPresence != null)
                    {
                        _currentPresence.Assets ??= new Assets();
                        App.Logger.Info("Updating presence");
                        _rpcClient.SetPresence(_currentPresence);
                    }
                    else
                    {
                        App.Logger.Info("Clearing presence (no current presence)");
                        _rpcClient.ClearPresence();
                    }
                }
                else
                {
                    _rpcClient.ClearPresence();
                }
            }
            catch (IOException ex) when (ex.InnerException is SocketException)
            {
                App.Logger.Error("Socket interrupted (Operation Canceled).");
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex);
            }
        }

        private void OnGameChanged(object? sender, EventArgs e) => Task.Run(() => SetCurrentGame());
        private void OnRPCMessage(object? sender, Message message) => ProcessRPCMessage(message);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            ActivityWatcher.Events.OnGameJoin -= OnGameChanged;
            ActivityWatcher.Events.OnGameLeave -= OnGameChanged;
            ActivityWatcher.Events.OnRPCMessage -= OnRPCMessage;

            App.Logger.Info("Cleaning up Discord RPC and Presence");

            if (_rpcClient != null)
            {
                try
                {
                    _fetchThumbnailsToken?.Cancel();
                    _fetchThumbnailsToken?.Dispose();

                    if (_rpcClient.IsInitialized)
                    {
                        try { _rpcClient.ClearPresence(); } catch (IOException) { }
                    }

                    _rpcClient.Dispose();
                }
                catch (IOException ex) when (ex.InnerException is SocketException) { }
                catch (Exception ex)
                {
                    App.Logger.Error(ex);
                }
            }

            GC.SuppressFinalize(this);
        }
    }
}
