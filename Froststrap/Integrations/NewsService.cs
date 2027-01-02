// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Models;
using Froststrap.Utility;
using System.Text.Json;

namespace Froststrap.Integrations;

internal static class NewsService
{
    private const string FeedPath = "/blog/feed.json";

    private static string CachePath => Path.Combine(Paths.Cache, "BlogFeed.json");

#if DEBUG
    private static bool UseLocalDocs => App.Settings.Prop.UseLocalDocs;
#else
    private static bool UseLocalDocs => false;
#endif

    /// <summary>Raised when news should be reloaded because it now comes from a different site.</summary>
    public static event Action? SourceChanged;

    public static void NotifySourceChanged() => SourceChanged?.Invoke();

    /// <summary>The docs site whose blog is shown as news.</summary>
    private static Uri DocsUri => new(UseLocalDocs ? ProjectInfo.LocalDocsUrl : ProjectInfo.DocsUrl);

    /// <summary>News links must be https, except those pointing at the docs site currently in use.</summary>
    public static bool IsAllowedLink(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttps || DocsUri.IsBaseOf(uri));

    public static async Task<List<NewsEntry>> GetNewsAsync()
    {
        bool local = UseLocalDocs;
        Uri docsUri = DocsUri;

        try
        {
            var newsFile = await FetchAndParseAsync(docsUri, useCache: !local);
            if (newsFile?.News != null)
                return Prepare(newsFile.News, docsUri);
        }
        catch (Exception ex)
        {
            App.Logger.Error($"News fetch failed: {ex.Message}");
        }

        // The cache holds live posts, which would hide that the local site isn't running
        return local ? [] : LoadFromCache(docsUri);
    }

    internal static List<NewsEntry> Prepare(List<NewsEntry> news, Uri docsUri)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var currentVersion = GetAppVersion();

        var entries = news
            .Where(e => IsValidEntry(e, now, currentVersion))
            .OrderByDescending(e => e.Pinned)
            .ThenByDescending(e => e.Timestamp)
            .ToList();

        foreach (var entry in entries)
        {
            entry.Image = ResolveUrl(docsUri, entry.Image);

            foreach (var button in entry.Buttons)
                button.Link = ResolveUrl(docsUri, button.Link) ?? "";
        }

        return entries;
    }

    /// <summary>The feed uses site-relative URLs, so that it works from both the live and the local site.</summary>
    private static string? ResolveUrl(Uri docsUri, string? url) =>
        !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(docsUri, url, out Uri? resolved) ? resolved.AbsoluteUri : null;

    private static async Task<NewsFile?> FetchAndParseAsync(Uri docsUri, bool useCache)
    {
        try
        {
            Uri feedUri = new(docsUri, FeedPath);
            using var response = await App.HttpClient.GetAsync(feedUri);
            if (!response.IsSuccessStatusCode)
            {
                App.Logger.Warn($"News feed {feedUri} returned {(int)response.StatusCode}");
                return null;
            }

            var json = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(json))
                return null;

            var newsFile = JsonHelper.Deserialize<NewsFile>(json);
            if (newsFile != null && useCache)
            {
                await WriteCacheAsync(json);
            }
            return newsFile;
        }
        catch (Exception ex)
        {
            App.Logger.Warn($"Could not load news from {docsUri}: {ex.Message}");
            return null;
        }
    }

    private static async Task WriteCacheAsync(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            await File.WriteAllTextAsync(CachePath, json);
        }
        catch (Exception ex)
        {
            App.Logger.Error($"News cache write failed: {ex.Message}");
        }
    }

    private static List<NewsEntry> LoadFromCache(Uri docsUri)
    {
        try
        {
            if (!File.Exists(CachePath))
                return [];

            var json = File.ReadAllText(CachePath);
            var newsFile = JsonHelper.Deserialize<NewsFile>(json);
            if (newsFile?.News == null)
                return [];

            return Prepare(newsFile.News, docsUri);
        }
        catch (Exception ex)
        {
            App.Logger.Error($"News cache load failed: {ex.Message}");
            return [];
        }
    }

    private static bool IsValidEntry(NewsEntry entry, long now, Version currentVersion)
    {
        if (string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Title))
            return false;

        if (!entry.Enabled)
            return false;

        if (entry.Expires.HasValue && now > entry.Expires.Value)
            return false;

        if (!string.IsNullOrWhiteSpace(entry.MinVersion) && Version.TryParse(entry.MinVersion, out var minV))
        {
            if (currentVersion < minV)
                return false;
        }

        if (!string.IsNullOrWhiteSpace(entry.MaxVersion) && Version.TryParse(entry.MaxVersion, out var maxV))
        {
            if (currentVersion > maxV)
                return false;
        }

        var platform = OperatingSystem.IsWindows() ? "windows" :
                      OperatingSystem.IsLinux() ? "linux" :
                      OperatingSystem.IsMacOS() ? "macos" : "";

        if (entry.Platforms.Count > 0 && !entry.Platforms.Any(p => p.Equals(platform, StringComparison.OrdinalIgnoreCase)))
            return false;

        return true;
    }

    private static Version GetAppVersion()
    {
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            var ver = asm.GetName().Version;
            return ver ?? new Version(0, 0, 0);
        }
        catch
        {
            return new Version(0, 0, 0);
        }
    }
}