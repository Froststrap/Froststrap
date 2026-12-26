// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;

namespace Froststrap.UI.Elements.Controls
{
    internal sealed partial class Hyperlink : Button
    {
        [GeneratedStyledProperty]
        public partial string? Url { get; set; }

        public string? Text
        {
            get => Content as string;
            set => Content = value;
        }

        public Hyperlink() { }

        public Hyperlink(string text, string url)
        {
            Content = text;
            Url = url;
        }

        protected override void OnClick()
        {
            base.OnClick();
            if (!string.IsNullOrEmpty(Url))
            {
                Froststrap.Utility.Threading.ShellExecute(Url);
            }
        }
    }
}
