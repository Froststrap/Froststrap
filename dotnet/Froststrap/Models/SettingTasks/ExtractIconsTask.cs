// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Froststrap.Utility;

namespace Froststrap.Models.SettingTasks
{
    internal sealed class ExtractIconsTask : BoolBaseTask
    {
        private static string IconPath => Path.Combine(Paths.Base, Strings.Paths_Icons);

        // List of embedded icon resource names to extract
        private static readonly string[] AllowedIconNames =
        [
            "Icon2008",
            "Icon2011",
            "Icon2017",
            "Icon2019",
            "Icon2022",
            "Icon2025",
            "IconFroststrap",
            "IconEarly2015",
            "IconLate2015"
        ];

        public ExtractIconsTask() : base("ExtractIcons")
        {
            OriginalState = Directory.Exists(IconPath);
        }

        public override void Execute()
        {
            if (NewState)
            {
                Directory.CreateDirectory(IconPath);

                foreach (string iconName in AllowedIconNames)
                {
                    var assetUri = new Uri($"avares://Froststrap/Resources/BootstrapperIcons/{iconName[4..]}.png");

                    if (!AssetLoader.Exists(assetUri))
                        continue;

                    WriteIconFile(assetUri, Path.Combine(IconPath, $"{iconName}.ico"));
                }
            }
            else if (Directory.Exists(IconPath))
            {
                Directory.Delete(IconPath, true);
            }

            OriginalState = NewState;
        }

        private static void WriteIconFile(Uri assetUri, string filePath)
        {
            Filesystem.AssertReadOnly(filePath);

            using var stream = AssetLoader.Open(assetUri);
            using var bitmap = new Bitmap(stream);
            using var fileStream = File.Create(filePath);

            IcoWriter.Write(bitmap, fileStream);
        }
    }
}
