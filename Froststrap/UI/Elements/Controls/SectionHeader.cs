// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Froststrap.UI.Elements.Controls
{
    // Standard settings page section heading: space above, bold title, optional markdown description.
    // Set Margin="0,0,0,4" on the first header of a page, since the page already has its own padding.
    internal sealed partial class SectionHeader : StackPanel
    {
        private readonly TextBlock _title = new()
        {
            FontSize = 20,
            FontWeight = FontWeight.Bold
        };

        private readonly MarkdownTextBlock _description = new()
        {
            Margin = new Thickness(0, 1, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        [GeneratedStyledProperty]
        public partial string? Title { get; set; }

        [GeneratedStyledProperty]
        public partial string? Description { get; set; }

        static SectionHeader()
        {
            TitleProperty.Changed.AddClassHandler<SectionHeader>((x, e) => x._title.Text = e.NewValue as string);
            DescriptionProperty.Changed.AddClassHandler<SectionHeader>((x, e) =>
            {
                var text = e.NewValue as string;
                x._description.MarkdownText = text ?? string.Empty;
                x._description.IsVisible = !string.IsNullOrEmpty(text);
            });
        }

        public SectionHeader()
        {
            Margin = new Thickness(0, 24, 0, 4);
            Children.Add(_title);
            Children.Add(_description);
        }
    }
}
