// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Media.Imaging;
using Froststrap.UI.ViewModels;

namespace Froststrap.Models.APIs.Config
{
    internal sealed partial class CommunityMod : NotifyPropertyChangedViewModel
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = null!;

        [JsonPropertyName("name")]
        public string Name { get; set; } = null!;

        [JsonPropertyName("download")]
        public string DownloadUrl { get; set; } = null!;

        [JsonPropertyName("sha256")]
        public string? Sha256 { get; set; }

        [JsonPropertyName("gradient")]
        public List<GradientStop>? GradientStops { get; set; }

        [JsonPropertyName("angle")]
        public double? GradientAngle { get; set; }

        [JsonPropertyName("author")]
        public string Author { get; set; } = null!;

        [JsonPropertyName("description")]
        public string Description { get; set; } = null!;

        [JsonPropertyName("thumbnail")]
        public string ThumbnailUrl { get; set; } = null!;

        [JsonPropertyName("modtype")]
        public ModType ModType { get; set; } = ModType.ColorMod;

        private bool _isDownloading;

        [JsonIgnore]
        public bool IsDownloading
        {
            get => _isDownloading;
            set => SetProperty(ref _isDownloading, value);
        }

        private double _downloadProgress;
        [JsonIgnore]
        public double DownloadProgress
        {
            get => _downloadProgress;
            set => SetProperty(ref _downloadProgress, value);
        }

        private object? _downloadCommand;
        [JsonIgnore]
        public object? DownloadCommand
        {
            get => _downloadCommand;
            set => SetProperty(ref _downloadCommand, value);
        }

        [JsonIgnore]
        public bool IsCustomTheme => ModType == ModType.CustomTheme;

        [JsonIgnore]
        public bool IsColorMod => ModType == ModType.ColorMod;

        [JsonIgnore]
        public string ModTypeDisplay => ModType switch
        {
            ModType.MiscMod => "Misc Mod",
            ModType.ColorMod => "Color Mod",
            ModType.SkyBox => "SkyBox",
            ModType.Cursor => "Cursor",
            ModType.AvatarEditor => "Avatar Editor",
            ModType.CustomTheme => "Custom Theme",
            _ => "Unknown"
        };

        private Bitmap? _thumbnail;
        [JsonIgnore]
        public Bitmap? Thumbnail
        {
            get => _thumbnail;
            set => SetProperty(ref _thumbnail, value);
        }

        private string GetCacheFilePath()
        {
            string cacheDir = Path.Combine(Paths.Cache, "CommunityMods");
            Directory.CreateDirectory(cacheDir);
            return Path.Combine(cacheDir, $"{Id}.png");
        }

        private Task? thumbnailLoad;
        private int thumbnailGeneration;

        public Task LoadThumbnailAsync()
        {
            if (Thumbnail != null || string.IsNullOrEmpty(ThumbnailUrl))
                return Task.CompletedTask;

            return thumbnailLoad ??= LoadThumbnailCoreAsync(thumbnailGeneration);
        }

        public void ReleaseThumbnail()
        {
            thumbnailGeneration++;
            thumbnailLoad = null;

            if (Thumbnail is not { } bitmap)
                return;

            Thumbnail = null;
            Avalonia.Threading.DispatcherTimer.RunOnce(bitmap.Dispose, TimeSpan.FromSeconds(1));
        }

        private async Task LoadThumbnailCoreAsync(int generation)
        {
            try
            {
                var bitmap = await DecodeThumbnailAsync();
                if (bitmap == null)
                    return;

                if (generation != thumbnailGeneration)
                {
                    bitmap.Dispose();
                    return;
                }

                Thumbnail = bitmap;
            }
            finally
            {
                if (generation == thumbnailGeneration)
                    thumbnailLoad = null;
            }
        }

        private async Task<Bitmap?> DecodeThumbnailAsync()
        {
            string cachePath = GetCacheFilePath();

            if (File.Exists(cachePath))
            {
                try
                {
                    return await Task.Run(() =>
                    {
                        using var fs = File.OpenRead(cachePath);
                        return Bitmap.DecodeToWidth(fs, 600);
                    });
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to load cached thumbnail: {ex.Message}");
                    try { File.Delete(cachePath); } catch { }
                }
            }

            try
            {
                using var response = await App.HttpClient.GetAsync(new Uri(ThumbnailUrl));
                if (!response.IsSuccessStatusCode) return null;

                await using var stream = await response.Content.ReadAsStreamAsync();
                var bitmap = await Task.Run(() => Bitmap.DecodeToWidth(stream, 600));

                await Task.Run(() =>
                {
                    using var fs = File.Create(cachePath);
                    bitmap.Save(fs, PngBitmapEncoderOptions.Default);
                });

                return bitmap;
            }
            catch (Exception ex)
            {
                App.Logger.Error(ex, "Failed to load community mod thumbnail");
                return null;
            }
        }
    }
}
