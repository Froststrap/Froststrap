// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using NLog;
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
    private static readonly FroststrapLogger Logger = FroststrapLogger.For(typeof(Program).FullName!);

    internal static readonly Stopwatch StartupTimer = Stopwatch.StartNew();

    [UnmanagedCallersOnly(
        EntryPoint = "cslfroststrap_main",
        CallConvs = new[] { typeof(CallConvCdecl) }
    )]
    public static unsafe int NativeMain(int argc, byte** argv)
    {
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

        if (cli.ShowConsole)
            WindowsConsole.Allocate();

        Logging.Configure(Paths.Logs);
#if DEBUG
        Logger.Warn("Debug build! Expect shit performance due to use of debuggers.");
#endif

        if (OperatingSystem.IsLinux())
            LinuxDesktopEntry.EnsureInstalled();

        if (OperatingSystem.IsMacOS())
            _ = Task.Run(AppInitializer.RunMacSecurityDiagnostics);

        NativeLog.Register();

        if (!cli.TryCreateLaunchSettings(out var launchSettings, out int exitCode))
        {
            LogManager.Shutdown();
            return exitCode;
        }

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
        finally
        {
            LogManager.Shutdown();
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
            .LogToNLog(Avalonia.Logging.LogEventLevel.Warning)
            .ConfigurePlatformRendering();
}
