// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap;
using Avalonia;
using Avalonia.Media;
#if __linux__ || __FreeBSD__
using NLog;
#endif

namespace Froststrap.Startup;

internal static class AvaloniaBuilderExtensions
{
#if __linux__ || __FreeBSD__
    private static readonly FroststrapLogger Logger = FroststrapLogger.For(typeof(AvaloniaBuilderExtensions).FullName!);
#endif

    public static AppBuilder UsePlatform(this AppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

#if _WIN32
        builder = builder.UseWin32();
#elif __APPLE__
        builder = builder.UseAvaloniaNative();
#elif __linux__ || __FreeBSD__
        builder = builder.UseX11();
#else
#error Froststrap is built for Windows, Linux, FreeBSD or macOS
#endif


        return builder.UseSkia().UseHarfBuzz();
    }

    public static AppBuilder UseInterFont(this AppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder
            .ConfigureFonts(fontManager =>
            {
                fontManager.AddFontCollection(
                    new Avalonia.Media.Fonts.EmbeddedFontCollection(
                        new Uri("fonts:Inter"),
                        new Uri("avares://Froststrap/Resources/Fonts/Inter")));

                fontManager.AddFontCollection(
                    new Avalonia.Media.Fonts.EmbeddedFontCollection(
                        new Uri("fonts:Twemoji"),
                        new Uri("avares://Froststrap/Resources/Fonts/Twemoji")));
            })
            .With(new FontManagerOptions
            {
                DefaultFamilyName = "fonts:Inter#Inter",
                FontFallbacks =
                [
                    new FontFallback
                    {
                        FontFamily = new Avalonia.Media.FontFamily("fonts:Twemoji#Twemoji Mozilla"),
                        UnicodeRange = new UnicodeRange(0x200D, 0x10FFFF)
                    }
                ]
            });
    }

    public static AppBuilder ConfigurePlatformRendering(this AppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return Configure(builder);
    }

#if __APPLE__
    private static AppBuilder Configure(AppBuilder builder)
    {
        return builder.With(new AvaloniaNativePlatformOptions
        {
            // Remove render with deprecated Core OpenGL, want best experience for macOS.
            // https://developer.apple.com/library/archive/documentation/GraphicsImaging/Conceptual/OpenGL-MacProgGuide/opengl_pg_concepts/opengl_pg_concepts.html
            //
            // > Important: OpenGL was deprecated in macOS 10.14.
            // > To create high-performance code on GPUs, use the Metal framework instead.
            RenderingMode = new []
            {
                AvaloniaNativeRenderingMode.Metal,
                AvaloniaNativeRenderingMode.Software
            },
        });
    }
#endif

#if __linux__ || __FreeBSD__
    private static AppBuilder Configure(AppBuilder builder)
    {
        builder = builder.With(new X11PlatformOptions
        {
#if __FreeBSD__
            UseGLibMainLoop = true,
#endif
            // https://docs.avaloniaui.net/api/avalonia/x11platformoptions#uid-1eb188c693
            //
            // Add Vulkan as a possible method, possibly unstable?
            RenderingMode = new[]
            {
                X11RenderingMode.Glx,
                X11RenderingMode.Vulkan,
                X11RenderingMode.Software
            },
        });

        if (!string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable("FROSTSTRAP_FORCE_WAYLAND")))
        {
            Logger.Debug("Using Wayland backend (FROSTSTRAP_FORCE_WAYLAND)");

            builder = builder.UseWayland().With(new WaylandPlatformOptions
            {
                UseDmabufSwapchain = true
            });
        }

        return builder;
    }
#endif

#if _WIN32
    private static AppBuilder Configure(AppBuilder builder)
    {
        // https://docs.avaloniaui.net/docs/platform-specific-guides/windows#rendering-mode
        //
        // All options in here might actually be nice to have available.
        // `AngleGL` is noted to only work with `WinUIComposition` and `DirectComposition`
        // which possibly is dependents of the backdrops we have, haven't tested.
        var renderingModes = App.LaunchSettings?.NoGpuFlag.Active == true
            ? new[] { Win32RenderingMode.Software }
            : new[]
            {
                Win32RenderingMode.AngleEgl,
                Win32RenderingMode.Wgl,
                Win32RenderingMode.Vulkan,
                Win32RenderingMode.Software
            };

        return builder.With(new Win32PlatformOptions
        {
            RenderingMode = renderingModes
        });
    }
#endif
}
