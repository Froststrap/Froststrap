// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Froststrap.Extensions
{
    static class BootstrapperIconEx
    {
        public static IReadOnlyCollection<BootstrapperIcon> Selections =>
        [
            BootstrapperIcon.IconFroststrap,
            BootstrapperIcon.Icon2025,
            BootstrapperIcon.Icon2022,
            BootstrapperIcon.Icon2019,
            BootstrapperIcon.Icon2017,
            BootstrapperIcon.IconLate2015,
            BootstrapperIcon.IconEarly2015,
            BootstrapperIcon.Icon2011,
            BootstrapperIcon.Icon2008,
            BootstrapperIcon.IconFroststrapClassic,
            BootstrapperIcon.IconCustom
        ];

        private static readonly Dictionary<BootstrapperIcon, Bitmap> _cache = [];

        public static Bitmap GetIcon(this BootstrapperIcon icon)
        {
            if (_cache.TryGetValue(icon, out var cached))
                return cached;

            if (icon == BootstrapperIcon.IconCustom)
            {
                Bitmap? customIcon = null;
                string location = App.Settings.Prop.BootstrapperIconCustomLocation;

                if (string.IsNullOrEmpty(location))
                {
                    App.Logger.Warn("Custom icon is not set.");
                }
                else
                {
                    try
                    {
                        customIcon = LoadIconFromFile(location);
                    }
                    catch (Exception ex)
                    {
                        App.Logger.Error($"Failed to load custom icon! {ex}");
                    }
                }

                var result = customIcon ?? LoadFromResource("Froststrap");
                _cache[icon] = result;
                return result;
            }

            var bitmap = icon switch
            {
                BootstrapperIcon.IconFroststrap => LoadFromResource("Froststrap"),
                BootstrapperIcon.Icon2008 => LoadFromResource("2008"),
                BootstrapperIcon.Icon2011 => LoadFromResource("2011"),
                BootstrapperIcon.IconEarly2015 => LoadFromResource("Early2015"),
                BootstrapperIcon.IconLate2015 => LoadFromResource("Late2015"),
                BootstrapperIcon.Icon2017 => LoadFromResource("2017"),
                BootstrapperIcon.Icon2019 => LoadFromResource("2019"),
                BootstrapperIcon.Icon2022 => LoadFromResource("2022"),
                BootstrapperIcon.Icon2025 => LoadFromResource("2025"),
                BootstrapperIcon.IconFroststrapClassic => LoadFromResource("FroststrapClassic"),
                _ => LoadFromResource("Froststrap")
            };

            _cache[icon] = bitmap;
            return bitmap;
        }

        private static Bitmap LoadFromResource(string name)
        {
            var uri = new Uri($"avares://Froststrap/Resources/BootstrapperIcons/{name}.png");
            using var stream = AssetLoader.Open(uri);
            return new Bitmap(stream);
        }

        private static Bitmap LoadIconFromFile(string path)
        {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        }

        public static void InvalidateCustomIcon()
        {
            _cache.Remove(BootstrapperIcon.IconCustom);
        }
    }
}