// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Runtime.Versioning;
using System.Windows.Input;
using Avalonia;
using CommunityToolkit.Mvvm.Input;
using Froststrap.Clients.Model;
using Froststrap.Clients.Runtime;

namespace Froststrap.UI.ViewModels;

/// <summary>The one place the UI asks which OS it's on, and what that means for the window chrome.</summary>
internal static class GlobalViewModel
{
    [SupportedOSPlatformGuard("windows")]
    public static bool IsWindows { get; } = OperatingSystem.IsWindows();

    [SupportedOSPlatformGuard("macos")]
    public static bool IsMacOS { get; } = OperatingSystem.IsMacOS();

    [SupportedOSPlatformGuard("linux")]
    public static bool IsLinux { get; } = OperatingSystem.IsLinux();

    public static bool IsWindowsOrLinux => IsWindows || IsLinux;

    /// <summary>Hosts that use the Linux client setup (FreeBSD is detected as <see cref="HostPlatform.Linux"/>).</summary>
    public static bool IsLinuxOrFreeBSD { get; } = OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD();
    public static bool IsWindowsOrMacOS => IsWindows || IsMacOS;

    public static bool PlayerUsesDeploymentApi => App.Clients.Player.Capabilities.RequiresDeploymentApi;

    public static bool PlayerIsExternallyManaged => App.Clients.Player.Layout.Shape == ExecutableShape.ExternalManaged;

    /// <summary>Height of the custom titlebar; macOS is taller to fit the inset traffic lights.</summary>
    public static double TitlebarHeight { get; } = IsMacOS ? 52 : 40;

    public static double TitlebarButtonSize { get; } = IsMacOS ? 28 : 24;

    /// <summary>Example shell show as custom location placeholder</summary>
    public static string IntegrationLocationPlaceholder { get; } = IsWindows ? @"cmd.exe" : "/bin/sh";

    /// <summary>Example argument match <see cref="IntegrationLocationPlaceholder"/>.</summary>
    public static string IntegrationArgsPlaceholder =>
        $"{(IsWindows ? "/c" : "-c")} \"echo {Strings.Menu_Integrations_Custom_LaunchArgs_Placeholder}\"";

    public static double TitlebarTextSize { get; } = IsMacOS ? 18 : 13;

    public static double BreadcrumbChevronSize { get; } = Math.Round(TitlebarTextSize * 0.625);

    /// <summary>Space kept clear for the OS window controls: traffic lights on the left, caption buttons on the right.</summary>
    public static Thickness TitlebarInset { get; } = IsMacOS ? new Thickness(95, 0, 12, 0) : IsWindows ? new Thickness(8, 0, 140, 0) : new Thickness(8, 0);

    /// <summary>Lines the page title up with the page content when the sidebar is open.</summary>
    public static Thickness SidebarTitleMargin { get; } = IsMacOS ? new Thickness(56, 0, 0, 0) : new Thickness(155, 0, 0, 0);

    public static bool IsBackdropSupported(WindowsBackdrops backdrop)
    {
        if (IsMacOS)
            return backdrop is WindowsBackdrops.None or WindowsBackdrops.Blur;

        if (!IsWindows)
            return backdrop == WindowsBackdrops.None;

        return backdrop switch
        {
            WindowsBackdrops.Blur => false,
            WindowsBackdrops.Mica => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000),
            WindowsBackdrops.Acrylic => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763),
            _ => true
        };
    }

    /// <summary>The Player is Sober, whose own settings Froststrap edits.</summary>
    public static bool HasSoberSettingsPage => App.Clients.Player.SettingsSync is not null;

    /// <summary>Rosemary is a player runtime for Linux and FreeBSD; only shown while it's the selected Linux player runtime.</summary>
    public static bool HasRosemarySettingsPage =>
        IsLinuxOrFreeBSD && ClientEnvironment.EffectivePlayerRuntime == LinuxPlayerRuntime.Rosemary;

    /// <summary>Studio runs through a compatibility runtime (Wine).</summary>
    public static bool HasStudioSettingsPage => App.Clients.Studio.RuntimeEnvironment is not null;

    public static ICommand OpenWebpageCommand => new RelayCommand<string>(OpenWebpage);

    private static void OpenWebpage(string? location)
    {
        if (string.IsNullOrEmpty(location))
            return;

        Froststrap.Utility.Threading.ShellExecute(location);
    }
}
