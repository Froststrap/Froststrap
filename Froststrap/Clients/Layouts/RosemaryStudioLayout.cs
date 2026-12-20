// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Clients.Model;

namespace Froststrap.Clients.Layouts;

/// <summary>The macOS Studio bundle, run through Rosemary. Mirrors <see cref="RosemaryPlayerLayout"/>.</summary>
internal sealed class RosemaryStudioLayout : MacBundleStudioLayout
{
    public override string ClientId => "rosemary-studio";

    public override string? SigningTeamId => null;

    public override IReadOnlyList<string> ProcessNames => ["rosemary"];

    // the player runs as `rosemary` too, so only processes launched with the Studio bundle are Studio
    public override string? ProcessCommandLineMarker => ExecutableName;

    public override string? CrashHandlerProcessName => null;

    public override CookieFormat CookieFormat => CookieFormat.RosemaryJar;

    public override ChannelStore ChannelStore => ChannelStore.PreferencesPlist;

    public override ClientInstall Resolve(ClientResolveContext context) => base.Resolve(context) with
    {
        CookiesDirectory = Path.Combine(context.UserProfile, "Library", "Cookies")
    };
}
