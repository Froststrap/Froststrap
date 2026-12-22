// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.Elements.Settings;
using Froststrap.UI.ViewModels.Dialogs;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>
/// Rosemary settings shared by the player and Studio pages. Each client keeps its own environment variables, so
/// these take the variables to read or change.
/// </summary>
internal static class RosemarySettings
{
    private const string SwapInterval = "ROSEMARY_SWAP_INTERVAL";
    private const string Decorations = "ROSEMARY_DECORATIONS";

    /// <summary>Variables owned by the dedicated Rosemary toggles, not by the custom variable list.</summary>
    public static IReadOnlySet<string> ManagedEnvironmentVariables { get; } =
        new HashSet<string>(StringComparer.Ordinal) { SwapInterval, Decorations };

    /// <summary>ROSEMARY_SWAP_INTERVAL=-1 disables vsync; absent means the runtime default. On by default.</summary>
    public static bool GetDisableVSync(Dictionary<string, string> variables) =>
        !variables.TryGetValue(SwapInterval, out var value) || value == "-1";

    public static void SetDisableVSync(Dictionary<string, string> variables, bool value)
    {
        if (value)
            variables[SwapInterval] = "-1";
        else
            variables.Remove(SwapInterval);
        App.Settings.Save();
    }

    /// <summary>ROSEMARY_DECORATIONS=server makes the compositor draw its own window decorations. Off by default.</summary>
    public static bool GetServerDrawnWindowDecoration(Dictionary<string, string> variables) =>
        variables.TryGetValue(Decorations, out var value) && value == "server";

    public static void SetServerDrawnWindowDecoration(Dictionary<string, string> variables, bool value)
    {
        if (value)
            variables[Decorations] = "server";
        else
            variables.Remove(Decorations);
        App.Settings.Save();
    }

    /// <summary>Opens the Rosemary version manager. The installed versions and the selected one are shared.</summary>
    public static void OpenVersionManagement()
    {
        if (MainWindow.Instance is not { } owner)
            return;

        var dialog = new RosemaryVersionDialog
        {
            DataContext = new RosemaryVersionDialogViewModel()
        };

        _ = dialog.ShowDialog(owner);
    }
}
