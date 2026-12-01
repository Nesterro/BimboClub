using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.Revit.DB;
using BimboClub;
using Color = System.Windows.Media.Color;

namespace DuctWallOpenings
{
    internal sealed class OpeningWallTypeWindow : Window
    {
        internal HashSet<(Document Document, ElementId TypeId)> SelectedWallTypes { get; private set; }

        internal OpeningWallTypeWindow(Document document, HashSet<(Document Document, ElementId TypeId)> selection)
        {
            Title = "Типы стен";
            Width = 565;
            Height = 490;
            MinWidth = 395;
            MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = new SolidColorBrush(Color.FromRgb(25, 25, 30));
            Foreground = Brushes.White;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            UiThemeHelper.ApplyDarkTheme(this);

            var layout = new DockPanel { Margin = new Thickness(16) };
            Content = layout;

            var searchLabel = new TextBlock { Text = "Поиск по типу стены или модели" };
            var search = new TextBox
            {
                Padding = new Thickness(7, 4, 7, 4),
                Margin = new Thickness(0, 5, 0, 10),
                Background = new SolidColorBrush(Color.FromRgb(45, 45, 53)),
                Foreground = Brushes.White,
                CaretBrush = Brushes.White
            };
            AutomationProperties.SetName(search, searchLabel.Text);
            var header = new StackPanel();
            header.Children.Add(searchLabel);
            header.Children.Add(search);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);

            var selectAll = new Button { Content = "Выбрать все", Margin = new Thickness(0, 0, 8, 0) };
            var clear = new Button { Content = "Снять выбор" };
            var bulkActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            bulkActions.Children.Add(selectAll);
            bulkActions.Children.Add(clear);
            DockPanel.SetDock(bulkActions, Dock.Top);
            layout.Children.Add(bulkActions);

            var apply = new Button { Content = "Применить", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Отмена", IsCancel = true };
            var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            footer.Children.Add(status);
            footer.Children.Add(apply);
            footer.Children.Add(cancel);
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);

            var list = new StackPanel();
            layout.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

            var types = OpeningsRunner.CollectWalls(document)
                .Select(host => ((Wall)host.Element).WallType)
                .GroupBy(type => (type.Document, type.Id))
                .Select(group => group.First())
                .OrderBy(type => type.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(type => type.Document.Title, StringComparer.CurrentCultureIgnoreCase);
            var choices = new List<(CheckBox Box, string Label)>();
            var selected = new HashSet<(Document, ElementId)>();

            void UpdateStatus()
            {
                status.Text = $"Выбрано {selected.Count} из {choices.Count}";
                apply.IsEnabled = selected.Count > 0;
            }

            foreach (var type in types)
            {
                var key = (type.Document, type.Id);
                string source = document.Equals(type.Document) ? "Текущий проект" : type.Document.Title;
                string label = $"{type.Name} · {source}";
                var choice = new CheckBox
                {
                    Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                    Foreground = Brushes.White,
                    Margin = new Thickness(3, 4, 3, 4),
                    IsChecked = selection == null || selection.Contains(key)
                };
                AutomationProperties.SetName(choice, label);
                if (choice.IsChecked == true)
                    selected.Add(key);
                choice.Checked += (s, e) => { selected.Add(key); UpdateStatus(); };
                choice.Unchecked += (s, e) => { selected.Remove(key); UpdateStatus(); };
                choices.Add((choice, label));
                list.Children.Add(choice);
            }

            if (choices.Count == 0)
                list.Children.Add(new TextBlock { Text = "В проекте и загруженных связях нет стен." });
            selectAll.IsEnabled = clear.IsEnabled = choices.Count > 0;
            selectAll.Click += (s, e) => { foreach (var choice in choices) choice.Box.IsChecked = true; };
            clear.Click += (s, e) => { foreach (var choice in choices) choice.Box.IsChecked = false; };
            search.TextChanged += (s, e) =>
            {
                string query = search.Text.Trim();
                foreach (var choice in choices)
                    choice.Box.Visibility = choice.Label.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0
                        ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            };
            apply.Click += (s, e) =>
            {
                SelectedWallTypes = selected.Count == choices.Count ? null : selected;
                DialogResult = true;
            };
            Loaded += (s, e) => search.Focus();
            UpdateStatus();
        }
    }
}
