// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http;

namespace Froststrap.Utility
{
    internal static class ImageLoader
    {
        private static readonly ConcurrentDictionary<string, Bitmap?> Memory = new();
        private static readonly ConcurrentDictionary<string, Task<Bitmap?>> InFlight = new();
        private static readonly ConcurrentQueue<string> MemoryOrder = new();
        private static readonly Lock MemoryLock = new();
        private static long _cachedBytes;

        private const int MaxCachedImages = 192;
        private const long MaxCachedBytes = 24L * 1024 * 1024;
        private const int MaxRetries = 3;
        private const int MaxConcurrentDownloads = 8;
        private static readonly TimeSpan BaseRetryDelay = TimeSpan.FromSeconds(1);
        private static readonly SemaphoreSlim DownloadGate = new(MaxConcurrentDownloads);

        public static async Task<Bitmap?> LoadAsync(string? url, int decodeWidth = 0, string? cachePath = null, bool highPriority = false)
        {
            if (String.IsNullOrEmpty(url))
                return null;

            if (Memory.TryGetValue(url, out Bitmap? cached))
            {
                if (IsUsable(cached))
                    return cached;

                // A bitmap that was disposed by a caller must not be handed out again.
                Memory.TryRemove(url, out Bitmap? _);
            }

            return await InFlight.GetOrAdd(url, _ => LoadCoreAsync(url, decodeWidth, cachePath, highPriority));
        }

        public static async Task LoadAndSetAsync(string? url, int decodeWidth, Action<Bitmap?> setter, bool highPriority = false)
        {
            if (String.IsNullOrEmpty(url))
            {
                setter(null);
                return;
            }

            Bitmap? bitmap = await LoadAsync(url, decodeWidth, highPriority: highPriority);

            if (bitmap is null)
                return;

            await Dispatcher.UIThread.InvokeAsync(() => setter(bitmap));
        }

        private static async Task<Bitmap?> LoadCoreAsync(string url, int decodeWidth, string? cachePath, bool highPriority)
        {
            if (!highPriority)
                await DownloadGate.WaitAsync();

            try
            {
                byte[]? bytes = null;

                // Try to read from cache first
                if (!String.IsNullOrEmpty(cachePath) && File.Exists(cachePath))
                {
                    try
                    {
                        bytes = await File.ReadAllBytesAsync(cachePath);
                    }
                    catch (Exception ex)
                    {
                        App.Logger.Error($"Failed to read cached image {cachePath}: {ex.Message}");
                        try { File.Delete(cachePath); } catch { }
                    }
                }

                if (bytes is null)
                {
                    // Download with retry logic for transient network errors
                    bytes = await DownloadWithRetryAsync(url, cachePath);
                    
                    if (bytes is null)
                        return null;
                }

                try
                {
                    Bitmap? bitmap = await Task.Run(() => Decode(bytes, decodeWidth));

                    Remember(url, bitmap);

                    return bitmap;
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to decode image from {url}: {ex.Message}");
                    return null;
                }
                finally
                {
                    InFlight.TryRemove(url, out _);
                }
            }
            finally
            {
                if (!highPriority)
                    DownloadGate.Release();
            }
        }

        private static async Task<byte[]?> DownloadWithRetryAsync(string url, string? cachePath)
        {
            Exception? lastException = null;

            for (int attempt = 0; attempt <= MaxRetries; attempt++)
            {
                try
                {
                    using var response = await App.HttpClient.GetAsync(new Uri(url));

                    if (!response.IsSuccessStatusCode)
                    {
                        if (response.StatusCode == HttpStatusCode.TooManyRequests)
                            throw new HttpRequestException($"Server returned {response.StatusCode}");

                        // Don't retry on 4xx client errors
                        if ((int)response.StatusCode >= 400 && (int)response.StatusCode < 500)
                        {
                            App.Logger.Warn($"Image request failed with {response.StatusCode}: {url}");
                            return null;
                        }
                        
                        // For 5xx server errors, throw to trigger retry
                        throw new HttpRequestException($"Server returned {response.StatusCode}");
                    }

                    byte[] bytes = await response.Content.ReadAsByteArrayAsync();

                    if (!String.IsNullOrEmpty(cachePath))
                    {
                        try
                        {
                            string? dir = Path.GetDirectoryName(cachePath);

                            if (!String.IsNullOrEmpty(dir))
                                Directory.CreateDirectory(dir);

                            await File.WriteAllBytesAsync(cachePath, bytes);
                        }
                        catch (Exception ex)
                        {
                            App.Logger.Error($"Failed to cache image {cachePath}: {ex.Message}");
                        }
                    }

                    return bytes;
                }
                catch (Exception ex) when (IsTransientException(ex))
                {
                    lastException = ex;
                    
                    if (attempt < MaxRetries)
                    {
                        TimeSpan delay = TimeSpan.FromSeconds(BaseRetryDelay.TotalSeconds * Math.Pow(2, attempt));
                        App.Logger.Warn($"Image download failed (attempt {attempt + 1}/{MaxRetries + 1}), retrying in {delay.TotalSeconds}s: {url} - {ex.Message}");
                        await Task.Delay(delay);
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    // Non-transient exception, log and return null
                    App.Logger.Error($"Failed to load image from {url}: {ex.Message}");
                    return null;
                }
            }

            App.Logger.Error($"Failed to load image from {url} after {MaxRetries + 1} attempts: {lastException?.Message}");
            return null;
        }

        private static bool IsTransientException(Exception ex)
        {
            return ex switch
            {
                HttpRequestException => true,
                TaskCanceledException => true,
                TimeoutException => true,
                WebException webEx => webEx.Status switch
                {
                    WebExceptionStatus.Timeout => true,
                    WebExceptionStatus.ConnectionClosed => true,
                    WebExceptionStatus.ReceiveFailure => true,
                    WebExceptionStatus.SendFailure => true,
                    WebExceptionStatus.PipelineFailure => true,
                    _ => false
                },
                IOException ioEx => IsTransientIOException(ioEx),
                _ => false
            };
        }

        private static bool IsTransientIOException(IOException ex)
        {
            // Check for common transient socket errors
            return ex.HResult switch
            {
                unchecked((int)0x80004005) => true, // E_FAIL - often network related
                unchecked((int)0x80070057) => true, // E_INVALIDARG - can happen with streams
                unchecked((int)0x80131500) => true, // COR_E_IO - generic IO exception
                _ => false
            };
        }

        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Evicted bitmaps stay owned by the views that display them; only the cache reference is dropped")]
        private static void Remember(string url, Bitmap? bitmap)
        {
            lock (MemoryLock)
            {
                if (Memory.TryRemove(url, out Bitmap? previous))
                    _cachedBytes -= EstimateBytes(previous);

                Memory[url] = bitmap;
                MemoryOrder.Enqueue(url);
                _cachedBytes += EstimateBytes(bitmap);

                while ((Memory.Count > MaxCachedImages || _cachedBytes > MaxCachedBytes)
                    && MemoryOrder.TryDequeue(out string? oldest))
                {
                    if (Memory.TryRemove(oldest, out Bitmap? dropped))
                        _cachedBytes -= EstimateBytes(dropped);
                }
            }
        }

        private static bool IsUsable(Bitmap? bitmap)
        {
            if (bitmap is null)
                return true;

            try
            {
                _ = bitmap.PixelSize;
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        private static long EstimateBytes(Bitmap? bitmap)
        {
            if (bitmap is null)
                return 0;

            try
            {
                var size = bitmap.PixelSize;
                return (long)size.Width * size.Height * 4;
            }
            catch (ObjectDisposedException)
            {
                return 0;
            }
        }

        private static Bitmap Decode(byte[] bytes, int decodeWidth)
        {
            using var stream = new MemoryStream(bytes);

            return decodeWidth > 0
                ? Bitmap.DecodeToWidth(stream, decodeWidth)
                : new Bitmap(stream);
        }
    }
}
