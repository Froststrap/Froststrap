// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Velopack;

namespace Froststrap.Startup;

internal static class VelopackSetup
{
    public static void Run()
    {
        if (!UpdaterManager.IsSupported)
            return;

        var builder = VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnUpdateFailed(UpdaterManager.RecordFailedUpdate);

        if (OperatingSystem.IsWindows())
        {
            builder = builder
                .OnAfterInstallFastCallback(_ => UriHandler.RegisterProtocolHandlers())
                .OnAfterUpdateFastCallback(_ => UriHandler.RegisterProtocolHandlers())
                .OnBeforeUninstallFastCallback(_ => UriHandler.UnregisterProtocolHandlers());
        }

        builder.Run();
    }
}
