// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Models.APIs.Roblox;

internal sealed class Avatar3DManifest
{
    [JsonPropertyName("camera")]
    public Avatar3DCamera? Camera { get; set; }

    [JsonPropertyName("aabb")]
    public Avatar3DBounds? Bounds { get; set; }

    [JsonPropertyName("mtl")]
    public string Mtl { get; set; } = string.Empty;

    [JsonPropertyName("obj")]
    public string Obj { get; set; } = string.Empty;

    [JsonPropertyName("textures")]
    public List<string> Textures { get; set; } = [];
}

internal sealed class Avatar3DCamera
{
    [JsonPropertyName("position")]
    public Avatar3DVector3? Position { get; set; }

    [JsonPropertyName("fov")]
    public float Fov { get; set; } = 28;
}

internal sealed class Avatar3DBounds
{
    [JsonPropertyName("min")]
    public Avatar3DVector3? Min { get; set; }

    [JsonPropertyName("max")]
    public Avatar3DVector3? Max { get; set; }
}

internal sealed class Avatar3DVector3
{
    [JsonPropertyName("x")]
    public float X { get; set; }

    [JsonPropertyName("y")]
    public float Y { get; set; }

    [JsonPropertyName("z")]
    public float Z { get; set; }
}
