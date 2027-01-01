// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Froststrap.Models.SettingTasks;
using Froststrap.UI.Elements.Base;
using Froststrap.UI.Elements.Onboarding.Pages;
using Froststrap.UI.Utility;
using Froststrap.UI.ViewModels.Onboarding;

namespace Froststrap.UI.Elements.Onboarding
{
    internal sealed partial class MainWindow : AvaloniaWindow
    {
        private static readonly Func<Control>[] Pages =
        [
            () => new Page1(),
            () => new Page2(),
            () => new Page3(),
            () => new Page4(),
            () => new Page5(),
            () => new Page6(),
            () => new Page7()
        ];

        public static MainWindow? Instance { get; private set; }

        public NextAction CloseAction { get; set; } = NextAction.Terminate;

        private readonly MainWindowViewModel _viewModel = new();

        // pages are created on their first visit, then kept so that going back to one finds it as it was left
        private readonly Control?[] _openedPages = new Control?[Pages.Length];
        private int _currentIndex;

        public MainWindow()
        {
            App.Logger.Debug("Initializing onboarding window");

            Instance = this;
            DataContext = _viewModel;
            InitializeComponent();

            RootNavigation.PageCount = Pages.Length;

            _viewModel.PageRequest += (_, type) =>
            {
                if (type == "next")
                    NextPage();
                else if (type == "back" && _currentIndex > 0)
                    Navigate(_currentIndex - 1);
            };

            ShowPage(0);
        }

        private void NextPage()
        {
            if (_currentIndex == Pages.Length - 1)
                Close();
            else
                Navigate(_currentIndex + 1);
        }

        private void Navigate(int index)
        {
            SaveChanges();

            RootFrame.PageTransition = new FluentSlideTransition
            {
                Direction = index > _currentIndex ? SlideDirection.Right : SlideDirection.Left,
                HorizontalOffset = 150,
                Duration = TimeSpan.FromMilliseconds(300)
            };

            ShowPage(index);
        }

        private void ShowPage(int index)
        {
            _currentIndex = index;
            RootFrame.Content = _openedPages[index] ??= Pages[index]();
            RootNavigation.CurrentIndex = index;

            _viewModel.IsLastPage = index == Pages.Length - 1;
            _viewModel.BackButtonEnabled = index > 0;
        }

        private static void SaveChanges()
        {
            App.Settings.Save();

            // toggling a shortcut only queues it, and the queue is otherwise only run when saving in the settings window
            foreach (var task in App.PendingSettingTasks.Values.OfType<ShortcutTask>().ToList())
            {
                App.PendingSettingTasks.Remove(task.Name);

                try
                {
                    App.Logger.Info($"Executing pending task '{task}'");
                    task.Execute();
                }
                catch (Exception ex)
                {
                    App.Logger.Error(ex, $"Failed to execute pending task '{task}'");
                }
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            Instance = null;
            SaveChanges();

            foreach (var page in _openedPages)
                (page?.DataContext as IDisposable)?.Dispose();

            base.OnClosed(e);
        }
    }
}
