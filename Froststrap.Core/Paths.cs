// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap;

static class Paths
{
    public static string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string RoamingAppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static string WindowsStartMenu => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");
    public static string Process
    {
        get
        {
            string? appImage = Environment.GetEnvironmentVariable("APPIMAGE");
            return (!string.IsNullOrEmpty(appImage) && File.Exists(appImage))
                ? appImage : Environment.ProcessPath!;
        }
    }

    public static StringComparison Comparison { get; } = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static StringComparer Comparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string ConfigRoot { get; private set; } = "";
    public static string DataRoot { get; private set; } = "";

    private static string WindowsDataRoot => Path.Combine(RoamingAppData, ProjectInfo.Name);
    public static string WindowsInstallRoot => Path.Combine(LocalAppData, ProjectInfo.Name);

    public static string Downloads { get; private set; } = "";
    public static string Cache { get; private set; } = "";
    public static string SavedFlagProfiles { get; private set; } = "";
    public static string Versions { get; private set; } = "";
    public static string Modifications { get; private set; } = "";
    public static string CustomThemes { get; private set; } = "";
    public static string CustomCursors { get; private set; } = "";

    public static string CustomFont => Path.Combine(Modifications, "content", "fonts", "CustomFont.ttf");

    public static string Logs
    {
        get
        {
            if (OperatingSystem.IsMacOS())
            {
                return Path.Combine(
                    Paths.UserProfile,
                    "Library", "Logs", ProjectInfo.Name
                );
            }
            if (UsesXdgDirectories)
            {
                var xdgState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
                var baseDir = string.IsNullOrEmpty(xdgState)
                ? Path.Combine(Paths.UserProfile, ".local", "state")
                : xdgState;
                return Path.Combine(baseDir, ProjectInfo.Name);
            }
            return Path.Combine(WindowsDataRoot, "Logs");
        }
    }

    public static string Base => DataRoot;

    private static bool UsesXdgDirectories => OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD();

    public static bool TryGetCustomThemeDirectory(string? name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? directory)
        => TryGetChildDirectory(CustomThemes, name, out directory);

    public static bool TryGetChildDirectory(string root, string? name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? directory)
    {
        directory = null;

        if (string.IsNullOrWhiteSpace(name)
            || name is "." or ".."
            || Utility.PathValidator.IsFileNameValid(name) != Utility.PathValidator.ValidationResult.Ok)
            return false;

        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(fullRoot, name)));

        if (!string.Equals(Path.GetDirectoryName(full), fullRoot, Comparison))
            return false;

        directory = full;
        return true;
    }
    public static bool Initialized => !String.IsNullOrEmpty(DataRoot);

    public static void Initialize()
    {
        if (OperatingSystem.IsWindows())
        {
            ConfigRoot = WindowsDataRoot;
            DataRoot = WindowsDataRoot;
        }
        else if (OperatingSystem.IsMacOS())
        {
            string libraryPath = Path.Combine(UserProfile, "Library");
            var rootPath = Path.Combine(libraryPath, "Application Support", ProjectInfo.Name);
            ConfigRoot = rootPath;
            DataRoot = rootPath;
        }
        else if (UsesXdgDirectories)
        {
            // Respect XDG Base Directory Specification when present
            string xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? Path.Combine(UserProfile, ".config");
            string xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(UserProfile, ".local", "share");
            string xdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") ?? Path.Combine(UserProfile, ".cache");
            string xdgBin = Environment.GetEnvironmentVariable("XDG_BIN_HOME") ?? Path.Combine(UserProfile, ".local", "bin");

            ConfigRoot = Path.Combine(xdgConfig, ProjectInfo.Name);
            DataRoot = Path.Combine(xdgData, ProjectInfo.Name);

            // Set cache and logs to XDG locations
            Cache = Path.Combine(xdgCache, ProjectInfo.Name);
        }

        SavedFlagProfiles = Path.Combine(ConfigRoot, "SavedFlagProfiles");
        CustomCursors = Path.Combine(ConfigRoot, "CustomCursorsSets");
        CustomThemes = Path.Combine(ConfigRoot, "CustomThemes");

        Downloads = Path.Combine(DataRoot, "Downloads");
        Versions = Path.Combine(DataRoot, "Versions");
        Modifications = Path.Combine(ConfigRoot, "Modifications");

        // Ensure cache have sensible defaults when not set by XDG above
        if (String.IsNullOrEmpty(Cache))
            Cache = Path.Combine(DataRoot, "Cache");

        string exeName = OperatingSystem.IsWindows() ? $"{ProjectInfo.Name}.exe" : ProjectInfo.Name;

        EnsureDirectory(ConfigRoot);
        EnsureDirectory(DataRoot);

        // Also ensure common per-user dirs exist
        EnsureDirectory(Path.GetDirectoryName(SavedFlagProfiles) ?? SavedFlagProfiles);
        EnsureDirectory(CustomCursors);
        EnsureDirectory(CustomThemes);
        EnsureDirectory(Modifications);
        EnsureDirectory(Downloads);
        EnsureDirectory(Versions);
        EnsureDirectory(Cache);
        EnsureDirectory(Logs);
    }

    /// <summary>
    /// Creates a directory, moving aside anything at the path that is not a directory
    /// (a file, a broken symlink or a macOS alias). Otherwise Directory.CreateDirectory
    /// throws "already exists" and the app crashes on startup.
    /// </summary>
    private static void EnsureDirectory(string path)
    {
        if (Directory.Exists(path))
            return;

        // File.Exists is false for a broken symlink, so check the entry itself too
        var entry = new FileInfo(path);
        if (entry.Exists || entry.LinkTarget is not null)
        {
            string backup = $"{path}.bak-{DateTime.Now:yyyyMMdd-HHmmss}";
            entry.MoveTo(backup);
        }

        Directory.CreateDirectory(path);
    }
}
