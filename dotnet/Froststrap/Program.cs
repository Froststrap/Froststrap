// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Froststrap;
using Froststrap.Backend;
using Froststrap.Startup;
using Froststrap.Cli;
using Froststrap.Utility;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Froststrap;

sealed class Program
{
    private static readonly FroststrapLogger Logger = new();

    internal static readonly Stopwatch StartupTimer = Stopwatch.StartNew();

    [UnmanagedCallersOnly(
        EntryPoint = "cslfroststrap_main",
        CallConvs = new[] { typeof(CallConvCdecl) }
    )]
    public static unsafe int NativeMain(int argc, byte** argv, HostApi* host)
    {
        HostLog.Initialize(host);
        HostConsole.Initialize(host);

        string[] args = new string[argc];

        for (int i = 0; i < argc; i++)
            args[i] = Marshal.PtrToStringUTF8((IntPtr)argv[i]) ?? "";

        return Main(args);
    }

    public static int Main(string[] args)
    {
        AppInitializer.InitializeNativeResolvers();
        VelopackSetup.Run();

        var cli = CliInvocation.Parse(args);

#if DEBUG
        Logger.Warn("Debug build! Expect shit performance due to use of debuggers.");
#endif

        if (OperatingSystem.IsLinux())
            LinuxDesktopEntry.EnsureInstalled();

        if (OperatingSystem.IsMacOS())
            _ = Task.Run(AppInitializer.RunMacSecurityDiagnostics);

        HostLog.RegisterNativeLibraries();

        if (!cli.TryCreateLaunchSettings(out var launchSettings, out int exitCode))
            return exitCode;

        App.LaunchSettings = launchSettings;

        Logger.Debug($"Log file: {Logging.FileLocation}");

        try
        {
            NativeNotify.Init(ProjectInfo.BundleId);
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Logger.Fatal(ex, "Unhandled exception during startup");
            throw;
        }

        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatform()
            .With(new Avalonia.SkiaOptions
            {
                MaxGpuResourceSizeBytes = 16 * 1024 * 1024
            })
            .UseInterFont()
#if DEBUG
            .WithDeveloperTools()
#endif
            .LogToHost(Avalonia.Logging.LogEventLevel.Warning)
            .ConfigurePlatformRendering();
}
