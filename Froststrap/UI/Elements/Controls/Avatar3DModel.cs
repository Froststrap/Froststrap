// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Numerics;
using SkiaSharp;
using StbImageSharp;

namespace Froststrap.UI.Elements.Controls;

internal sealed class Avatar3DModel
{
    public required Vector3[] Vertices { get; init; }
    public required Vector2[] TexCoords { get; init; }
    public required Avatar3DTriangle[] Triangles { get; init; }
    public required Avatar3DMaterial[] Materials { get; init; }
    public required Vector3 Center { get; init; }
    public required float Radius { get; init; }
    public required Vector3 CameraDirection { get; init; }
    public required float FovDegrees { get; init; }

    public static async Task<Avatar3DModel?> LoadAsync(long userId, string? securityCookie)
    {
        try
        {
            string? thumbnailUrl = await Fetch3DThumbnailUrlAsync(userId, securityCookie);
            if (string.IsNullOrEmpty(thumbnailUrl))
                return null;

            Avatar3DManifest? manifest = await GetJsonAsync<Avatar3DManifest>(thumbnailUrl);
            if (manifest is null || string.IsNullOrEmpty(manifest.Obj) || string.IsNullOrEmpty(manifest.Mtl))
                return null;

            Task<byte[]?> objTask = DownloadCdnFileAsync(manifest.Obj);
            Task<byte[]?> mtlTask = DownloadCdnFileAsync(manifest.Mtl);
            Task<byte[]?>[] textureTasks = manifest.Textures.Select(DownloadCdnFileAsync).ToArray();

            await Task.WhenAll(textureTasks);
            await Task.WhenAll(objTask, mtlTask);

            byte[]? objBytes = await objTask;
            byte[]? mtlBytes = await mtlTask;
            if (objBytes is null || mtlBytes is null)
                return null;

            var textures = new Dictionary<string, Avatar3DTexture>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < textureTasks.Length; i++)
            {
                byte[]? bytes = await textureTasks[i];
                if (bytes is null)
                    continue;

                try
                {
                    ImageResult decoded = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
                    if (decoded.Width <= 0 || decoded.Height <= 0 || decoded.Data is null)
                        continue;

                    var pixels = new SKColor[decoded.Width * decoded.Height];
                    byte[] data = decoded.Data;
                    for (int p = 0; p < pixels.Length; p++)
                    {
                        int offset = p * 4;
                        pixels[p] = new SKColor(data[offset], data[offset + 1], data[offset + 2], data[offset + 3]);
                    }

                    textures[manifest.Textures[i]] = new Avatar3DTexture(decoded.Width, decoded.Height, pixels);
                }
                catch (Exception ex)
                {
                    App.Logger.Warn($"Avatar 3D texture decode failed: {ex.Message}");
                }
            }

            string objText = Encoding.UTF8.GetString(objBytes);
            string mtlText = Encoding.UTF8.GetString(mtlBytes);

            return Parse(objText, mtlText, textures, manifest);
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Avatar 3D load failed for user {userId}");
            App.Logger.Error(ex);
            return null;
        }
    }

    private static async Task<string?> Fetch3DThumbnailUrlAsync(long userId, string? securityCookie)
    {
        Uri url = UrlBuilder.BuildApiUrl("thumbnails", $"v1/users/avatar-3d?userId={userId}");

        for (int attempt = 0; attempt < 6; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(securityCookie))
                request.Headers.TryAddWithoutValidation("Cookie", $".ROBLOSECURITY={securityCookie}");

            using HttpResponseMessage response = await App.HttpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return null;

            string json = await response.Content.ReadAsStringAsync();
            ThumbnailResponse? thumbnail = JsonHelper.Deserialize<ThumbnailResponse>(json);

            if (thumbnail is { State: "Completed" } && !string.IsNullOrEmpty(thumbnail.ImageUrl))
                return thumbnail.ImageUrl;

            if (thumbnail?.State is not ("Pending" or "InReview"))
                return null;

            await Task.Delay(600);
        }

        return null;
    }

    private static async Task<T?> GetJsonAsync<T>(string url)
    {
        using HttpResponseMessage response = await App.HttpClient.GetAsync(new Uri(url));
        if (!response.IsSuccessStatusCode)
            return default;

        string json = await response.Content.ReadAsStringAsync();
        return JsonHelper.Deserialize<T>(json);
    }

    private static async Task<byte[]?> DownloadCdnFileAsync(string hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
            return null;

        int hashValue = 31;
        foreach (char c in hash)
            hashValue ^= c;

        int preferred = ((hashValue % 8) + 8) % 8;

        for (int attempt = 0; attempt < 8; attempt++)
        {
            int host = (preferred + attempt) % 8;

            try
            {
                using HttpResponseMessage response = await App.HttpClient.GetAsync(new Uri($"https://t{host}.rbxcdn.com/{hash}"));
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsByteArrayAsync();
            }
            catch
            {
                // Try the next CDN shard.
            }
        }

        return null;
    }

    private static Avatar3DModel? Parse(
        string objText,
        string mtlText,
        Dictionary<string, Avatar3DTexture> textures,
        Avatar3DManifest manifest)
    {
        var materialDefs = ParseMtl(mtlText);
        var materials = new List<Avatar3DMaterial>
        {
            new() { Color = SKColors.White }
        };
        var materialIndices = new Dictionary<string, int>(StringComparer.Ordinal);

        var vertices = new List<Vector3>();
        var texCoords = new List<Vector2>();
        var triangles = new List<Avatar3DTriangle>();
        int currentMaterial = 0;

        using var reader = new StringReader(objText);
        string? rawLine;

        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                string[] parts = SplitTokens(line);
                if (parts.Length >= 4
                    && TryFloat(parts[1], out float x)
                    && TryFloat(parts[2], out float y)
                    && TryFloat(parts[3], out float z))
                {
                    vertices.Add(new Vector3(x, y, z));
                }
            }
            else if (line.StartsWith("vt ", StringComparison.Ordinal))
            {
                string[] parts = SplitTokens(line);
                if (parts.Length >= 3
                    && TryFloat(parts[1], out float u)
                    && TryFloat(parts[2], out float v))
                {
                    texCoords.Add(new Vector2(u, v));
                }
            }
            else if (line.StartsWith("usemtl ", StringComparison.Ordinal))
            {
                string name = line.Substring(7).Trim();
                if (!materialIndices.TryGetValue(name, out currentMaterial))
                {
                    MaterialDef definition = materialDefs.GetValueOrDefault(name) ?? new MaterialDef();
                    materials.Add(new Avatar3DMaterial
                    {
                        Color = definition.Color,
                        Texture = FindTexture(textures, definition.TextureName)
                    });
                    currentMaterial = materials.Count - 1;
                    materialIndices[name] = currentMaterial;
                }
            }
            else if (line.StartsWith("f ", StringComparison.Ordinal))
            {
                string[] parts = SplitTokens(line);
                if (parts.Length < 4)
                    continue;

                var face = new List<(int Vertex, int TexCoord)>(parts.Length - 1);
                for (int i = 1; i < parts.Length; i++)
                {
                    if (TryParseFaceVertex(parts[i], vertices.Count, texCoords.Count, out var vertex))
                        face.Add(vertex);
                }

                for (int i = 1; i + 1 < face.Count; i++)
                {
                    triangles.Add(new Avatar3DTriangle(
                        face[0].Vertex, face[i].Vertex, face[i + 1].Vertex,
                        face[0].TexCoord, face[i].TexCoord, face[i + 1].TexCoord,
                        currentMaterial));
                }
            }
        }

        if (vertices.Count == 0 || triangles.Count == 0)
            return null;

        Vector3 min = vertices[0];
        Vector3 max = vertices[0];
        foreach (Vector3 vertex in vertices)
        {
            min = Vector3.Min(min, vertex);
            max = Vector3.Max(max, vertex);
        }

        Vector3 center = (min + max) * 0.5f;
        float radius = Vector3.Distance(min, max) * 0.5f;
        if (radius <= 0.0001f)
            radius = 1f;

        Vector3 cameraDirection = new(0, 0.15f, -1f);
        if (manifest.Camera?.Position is { } cameraPosition)
        {
            Vector3 offset = new Vector3(cameraPosition.X, cameraPosition.Y, cameraPosition.Z) - center;
            if (offset.LengthSquared() > 0.0001f)
                cameraDirection = Vector3.Normalize(offset);
        }

        float fov = Math.Clamp(manifest.Camera?.Fov ?? 28f, 20f, 45f);

        return new Avatar3DModel
        {
            Vertices = [.. vertices],
            TexCoords = [.. texCoords],
            Triangles = [.. triangles],
            Materials = [.. materials],
            Center = center,
            Radius = radius,
            CameraDirection = cameraDirection,
            FovDegrees = fov
        };
    }

    private static Dictionary<string, MaterialDef> ParseMtl(string mtlText)
    {
        var definitions = new Dictionary<string, MaterialDef>(StringComparer.Ordinal);
        MaterialDef? current = null;

        using var reader = new StringReader(mtlText);
        string? rawLine;

        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            if (line.StartsWith("newmtl ", StringComparison.Ordinal))
            {
                current = new MaterialDef();
                definitions[line.Substring(7).Trim()] = current;
            }
            else if (current is null)
            {
                continue;
            }
            else if (line.StartsWith("Kd ", StringComparison.Ordinal))
            {
                string[] parts = SplitTokens(line);
                if (parts.Length >= 4
                    && TryFloat(parts[1], out float r)
                    && TryFloat(parts[2], out float g)
                    && TryFloat(parts[3], out float b))
                {
                    current.Color = new SKColor(ToByte(r), ToByte(g), ToByte(b));
                }
            }
            else if (line.StartsWith("map_Kd ", StringComparison.Ordinal))
            {
                string[] parts = SplitTokens(line);
                if (parts.Length >= 2)
                    current.TextureName = parts[^1];
            }
        }

        return definitions;
    }

    private static Avatar3DTexture? FindTexture(Dictionary<string, Avatar3DTexture> textures, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        string fileName = Path.GetFileName(name.Trim());
        string stem = Path.GetFileNameWithoutExtension(fileName);

        if (textures.TryGetValue(fileName, out Avatar3DTexture? exact))
            return exact;
        if (textures.TryGetValue(stem, out Avatar3DTexture? exactStem))
            return exactStem;

        foreach ((string key, Avatar3DTexture value) in textures)
        {
            if (fileName.Contains(key, StringComparison.OrdinalIgnoreCase)
                || key.Contains(stem, StringComparison.OrdinalIgnoreCase))
                return value;
        }

        return textures.Count == 1 ? textures.Values.First() : null;
    }

    private static bool TryParseFaceVertex(string token, int vertexCount, int texCoordCount, out (int Vertex, int TexCoord) result)
    {
        result = default;
        string[] parts = token.Split('/');
        if (parts.Length == 0 || !TryInt(parts[0], out int vertexIndex))
            return false;

        if (vertexIndex > 0)
            vertexIndex--;
        else if (vertexIndex < 0)
            vertexIndex = vertexCount + vertexIndex;
        else
            return false;

        if (vertexIndex < 0 || vertexIndex >= vertexCount)
            return false;

        int texCoordIndex = -1;
        if (parts.Length > 1 && !string.IsNullOrEmpty(parts[1]) && TryInt(parts[1], out int texIndex))
        {
            texCoordIndex = texIndex > 0 ? texIndex - 1 : texIndex < 0 ? texCoordCount + texIndex : -1;

            if (texCoordIndex < 0 || texCoordIndex >= texCoordCount)
                texCoordIndex = -1;
        }

        result = (vertexIndex, texCoordIndex);
        return true;
    }

    private static string[] SplitTokens(string line) =>
        line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool TryFloat(string value, out float result) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);

    private static bool TryInt(string value, out int result) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

    private static byte ToByte(float value) =>
        (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);

    private sealed class MaterialDef
    {
        public SKColor Color { get; set; } = SKColors.White;
        public string? TextureName { get; set; }
    }
}

internal sealed class Avatar3DMaterial
{
    public SKColor Color { get; init; } = SKColors.White;
    public Avatar3DTexture? Texture { get; init; }
}

internal sealed class Avatar3DTexture
{
    private sealed class Level
    {
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required SKColor[] Pixels { get; init; }
    }

    private readonly List<Level> _levels = [];

    public Avatar3DTexture(int width, int height, SKColor[] pixels)
    {
        Width = width;
        Height = height;

        if (width <= 0 || height <= 0 || pixels.Length < width * height)
            return;

        var level = new Level { Width = width, Height = height, Pixels = pixels };
        _levels.Add(level);

        while (level.Width > 1 || level.Height > 1)
        {
            level = Downsample(level);
            _levels.Add(level);
        }
    }

    public int Width { get; }
    public int Height { get; }

    public SKColor Sample(float u, float v, int mipLevel)
    {
        if (_levels.Count == 0)
            return SKColors.White;

        Level level = _levels[Math.Clamp(mipLevel, 0, _levels.Count - 1)];

        u -= MathF.Floor(u);
        v -= MathF.Floor(v);

        float tx = u * (level.Width - 1);
        float ty = (1f - v) * (level.Height - 1);

        int x0 = Math.Clamp((int)tx, 0, level.Width - 1);
        int y0 = Math.Clamp((int)ty, 0, level.Height - 1);
        int x1 = Math.Min(x0 + 1, level.Width - 1);
        int y1 = Math.Min(y0 + 1, level.Height - 1);

        float fx = tx - x0;
        float fy = ty - y0;

        SKColor c00 = level.Pixels[y0 * level.Width + x0];
        SKColor c10 = level.Pixels[y0 * level.Width + x1];
        SKColor c01 = level.Pixels[y1 * level.Width + x0];
        SKColor c11 = level.Pixels[y1 * level.Width + x1];

        float w00 = (1f - fx) * (1f - fy) * c00.Alpha;
        float w10 = fx * (1f - fy) * c10.Alpha;
        float w01 = (1f - fx) * fy * c01.Alpha;
        float w11 = fx * fy * c11.Alpha;
        float weightSum = w00 + w10 + w01 + w11;

        if (weightSum <= 0.0001f)
        {
            w00 = (1f - fx) * (1f - fy);
            w10 = fx * (1f - fy);
            w01 = (1f - fx) * fy;
            w11 = fx * fy;
            weightSum = 1f;
        }

        byte r = (byte)Math.Clamp((int)((c00.Red * w00 + c10.Red * w10 + c01.Red * w01 + c11.Red * w11) / weightSum), 0, 255);
        byte g = (byte)Math.Clamp((int)((c00.Green * w00 + c10.Green * w10 + c01.Green * w01 + c11.Green * w11) / weightSum), 0, 255);
        byte b = (byte)Math.Clamp((int)((c00.Blue * w00 + c10.Blue * w10 + c01.Blue * w01 + c11.Blue * w11) / weightSum), 0, 255);

        return new SKColor(r, g, b);
    }

    private static Level Downsample(Level source)
    {
        int width = Math.Max(1, source.Width / 2);
        int height = Math.Max(1, source.Height / 2);
        var pixels = new SKColor[width * height];

        for (int y = 0; y < height; y++)
        {
            int sy0 = Math.Min(y * 2, source.Height - 1);
            int sy1 = Math.Min(sy0 + 1, source.Height - 1);

            for (int x = 0; x < width; x++)
            {
                int sx0 = Math.Min(x * 2, source.Width - 1);
                int sx1 = Math.Min(sx0 + 1, source.Width - 1);

                SKColor c00 = source.Pixels[sy0 * source.Width + sx0];
                SKColor c10 = source.Pixels[sy0 * source.Width + sx1];
                SKColor c01 = source.Pixels[sy1 * source.Width + sx0];
                SKColor c11 = source.Pixels[sy1 * source.Width + sx1];

                int alphaSum = c00.Alpha + c10.Alpha + c01.Alpha + c11.Alpha;
                int rSum = c00.Red * c00.Alpha + c10.Red * c10.Alpha + c01.Red * c01.Alpha + c11.Red * c11.Alpha;
                int gSum = c00.Green * c00.Alpha + c10.Green * c10.Alpha + c01.Green * c01.Alpha + c11.Green * c11.Alpha;
                int bSum = c00.Blue * c00.Alpha + c10.Blue * c10.Alpha + c01.Blue * c01.Alpha + c11.Blue * c11.Alpha;

                if (alphaSum == 0)
                {
                    alphaSum = 4;
                    rSum = c00.Red + c10.Red + c01.Red + c11.Red;
                    gSum = c00.Green + c10.Green + c01.Green + c11.Green;
                    bSum = c00.Blue + c10.Blue + c01.Blue + c11.Blue;
                }

                pixels[y * width + x] = new SKColor(
                    (byte)Math.Clamp((rSum + alphaSum / 2) / alphaSum, 0, 255),
                    (byte)Math.Clamp((gSum + alphaSum / 2) / alphaSum, 0, 255),
                    (byte)Math.Clamp((bSum + alphaSum / 2) / alphaSum, 0, 255),
                    (byte)Math.Clamp((c00.Alpha + c10.Alpha + c01.Alpha + c11.Alpha + 2) / 4, 0, 255));
            }
        }

        return new Level { Width = width, Height = height, Pixels = pixels };
    }

    private static byte Lerp(byte a, byte b, float t) =>
        (byte)Math.Clamp((int)(a + (b - a) * t), 0, 255);
}

internal readonly record struct Avatar3DTriangle(
    int I0, int I1, int I2,
    int T0, int T1, int T2,
    int Material);
