// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Text.Json.Nodes;

namespace Froststrap.Clients.Providers;

/// <summary>
/// Sober's own config.json. Only the keys Froststrap edits are typed; everything else is kept as-is in <see cref="Other"/>.
/// Unset keys stay out of the file so Sober keeps its own defaults.
/// </summary>
internal sealed class SoberConfig
{
    [JsonPropertyName("allow_gamepad_permission")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllowGamepadPermission { get; set; }

    [JsonPropertyName("enable_gamemode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EnableGamemode { get; set; }

    [JsonPropertyName("enable_hidpi")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EnableHiDpi { get; set; }

    [JsonPropertyName("touch_mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TouchMode { get; set; }

    [JsonPropertyName("use_console_experience")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseConsoleExperience { get; set; }

    [JsonPropertyName("use_libsecret")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseLibsecret { get; set; }

    [JsonPropertyName("use_opengl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseOpengl { get; set; }

    [JsonPropertyName("server_location_indicator_enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ServerLocationIndicatorEnabled { get; set; }

    [JsonPropertyName("discord_rpc_enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DiscordRpcEnabled { get; set; }

    [JsonPropertyName("discord_rpc_show_join_button")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DiscordRpcShowJoinButton { get; set; }

    [JsonPropertyName("close_on_leave")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CloseOnLeave { get; set; }

    [JsonPropertyName("fflags")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? FFlags { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Other { get; set; }
}
