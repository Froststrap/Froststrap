// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Froststrap.UI.ViewModels;

namespace Froststrap.UI.Elements.Dialogs
{
    internal sealed partial class FluentMessageBox : Base.AvaloniaWindow
    {
        public MessageBoxResult Result = MessageBoxResult.None;

        protected override bool ApplyTopPadding => false;

        public FluentMessageBox()
        {
            InitializeComponent();
            RootPanel.Margin = new Thickness(18, GlobalViewModel.TitlebarHeight + 18, 18, 18);
        }

        public FluentMessageBox(string message, MessageBoxImage image, MessageBoxButton buttons, IReadOnlyList<string>? buttonLabels = null) : this()
        {
            MessageBoxIcon.Apply(IconImage, image);

            Title = ProjectInfo.Name;

            MessageMarkdownTextBlock.MarkdownText = message;

            ButtonOne.IsVisible = false;
            ButtonTwo.IsVisible = false;
            ButtonThree.IsVisible = false;

            switch (buttons)
            {
                case MessageBoxButton.YesNo:
                    SetButton(ButtonOne, MessageBoxResult.Yes);
                    SetButton(ButtonTwo, MessageBoxResult.No);
                    break;

                case MessageBoxButton.YesNoCancel:
                    SetButton(ButtonOne, MessageBoxResult.Yes);
                    SetButton(ButtonTwo, MessageBoxResult.No);
                    SetButton(ButtonThree, MessageBoxResult.Cancel);
                    break;

                case MessageBoxButton.OKCancel:
                    SetButton(ButtonOne, MessageBoxResult.OK);
                    SetButton(ButtonTwo, MessageBoxResult.Cancel);
                    break;

                case MessageBoxButton.OK:
                default:
                    SetButton(ButtonOne, MessageBoxResult.OK);
                    break;
            }

            if (buttonLabels is not null)
            {
                Button[] ordered = [ButtonOne, ButtonTwo, ButtonThree];
                for (int i = 0; i < ordered.Length && i < buttonLabels.Count; i++)
                {
                    if (ordered[i].IsVisible)
                        ordered[i].Content = buttonLabels[i];
                }
            }

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
        }

        public FluentMessageBox(string title, string message, string buttonText) : this()
        {
            Title = title;
            MessageMarkdownTextBlock.MarkdownText = message;
            ButtonOne.IsVisible = true;
            ButtonOne.Content = buttonText;
            ButtonOne.Click += (_, _) =>
            {
                Result = MessageBoxResult.OK;
                Close();
            };
        }

        private static string GetTextForResult(MessageBoxResult result)
        {
            switch (result)
            {
                case MessageBoxResult.OK:
                    return Strings.Common_OK;
                case MessageBoxResult.Cancel:
                    return Strings.Common_Cancel;
                case MessageBoxResult.Yes:
                    return Strings.Common_Yes;
                case MessageBoxResult.No:
                    return Strings.Common_No;
                default:
                    Debug.Assert(false);
                    return result.ToString();
            }
        }

        public void SetButton(Button button, MessageBoxResult result)
        {
            button.IsVisible = true;
            button.Content = GetTextForResult(result);
            button.Click += (_, _) =>
            {
                Result = result;
                Close();
            };
        }
    }
}
