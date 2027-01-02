// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Froststrap.Utility
{
    internal static class ImageDiskCache
    {
        private const long MaxBytes = 64L * 1024 * 1024;
        private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

        private static readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> Pending = new(StringComparer.Ordinal);
        private static int _trimmed;

        private static string Folder => Path.Combine(Paths.Cache, "Images");

        public static async Task<byte[]?> GetAsync(string url, Func<Task<byte[]?>> download)
        {
            if (!IsCacheable(url))
                return await download();

            Lazy<Task<byte[]?>> request = Pending.GetOrAdd(url, _ => new(() => LoadAsync(url, download)));

            try
            {
                return await request.Value;
            }
            finally
            {
                Pending.TryRemove(new KeyValuePair<string, Lazy<Task<byte[]?>>>(url, request));
            }
        }

        public static void Forget(string url)
        {
            if (!IsCacheable(url))
                return;

            try
            {
                File.Delete(GetPath(url));
            }
            catch (Exception ex)
            {
                App.Logger.Warn($"Failed to remove a cached image: {ex.Message}");
            }
        }

        private static bool IsCacheable(string url) =>
            !String.IsNullOrEmpty(Paths.Cache)
            && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.EndsWith(".rbxcdn.com", StringComparison.OrdinalIgnoreCase);

        private static string GetPath(string url) =>
            Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))));

        private static async Task<byte[]?> LoadAsync(string url, Func<Task<byte[]?>> download)
        {
            string path = GetPath(url);

            try
            {
                if (File.Exists(path))
                {
                    byte[] stored = await File.ReadAllBytesAsync(path);

                    if (stored.Length > 0)
                    {
                        File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
                        return stored;
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.Warn($"Failed to read a cached image: {ex.Message}");
            }

            byte[]? bytes = await download();

            if (bytes is { Length: > 0 })
                await StoreAsync(path, bytes);

            return bytes;
        }

        private static async Task StoreAsync(string path, byte[] bytes)
        {
            string temporary = $"{path}.{Guid.NewGuid():N}.tmp";

            try
            {
                Directory.CreateDirectory(Folder);

                await File.WriteAllBytesAsync(temporary, bytes);
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception ex)
            {
                App.Logger.Warn($"Failed to cache an image: {ex.Message}");

                try { File.Delete(temporary); } catch { }
            }

            if (Interlocked.Exchange(ref _trimmed, 1) == 0)
                _ = Task.Run(Trim);
        }

        private static void Trim()
        {
            try
            {
                long total = 0;
                DateTime cutoff = DateTime.UtcNow - MaxAge;

                foreach (FileInfo file in new DirectoryInfo(Folder).GetFiles().OrderByDescending(x => x.LastAccessTimeUtc))
                {
                    total += file.Length;

                    if (total > MaxBytes || file.LastAccessTimeUtc < cutoff)
                        file.Delete();
                }
            }
            catch (Exception ex)
            {
                App.Logger.Warn($"Failed to trim the image cache: {ex.Message}");
            }
        }
    }
}
