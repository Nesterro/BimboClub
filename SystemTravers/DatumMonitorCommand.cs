using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.UI;
using ComboBox = System.Windows.Controls.ComboBox;
using DB = Autodesk.Revit.DB;
using TextBox = System.Windows.Controls.TextBox;

namespace BimboClub
{
    [Transaction(TransactionMode.Manual)]
    public sealed class DatumMonitorCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, DB.ElementSet elements)
        {
            var app = commandData.Application;
            var uiDocument = app.ActiveUIDocument;
            var document = uiDocument?.Document;
            if (document == null || document.IsFamilyDocument || document.IsReadOnly)
            {
                TaskDialog.Show("Мониторинг осей и уровней", "Откройте проект Revit с правом редактирования.");
                return Result.Cancelled;
            }

            try
            {
                using (var collector = new DB.FilteredElementCollector(document))
                {
                    var links = collector.OfClass(typeof(DB.RevitLinkInstance)).Cast<DB.RevitLinkInstance>()
                        .Where(link => link.GetLinkDocument() != null).OrderBy(link => link.Name).ToList();
                    if (links.Count == 0)
                    {
                        TaskDialog.Show("Мониторинг осей и уровней", "В проекте нет загруженных связей Revit.");
                        return Result.Cancelled;
                    }

                    var selection = uiDocument.Selection.GetElementIds();
                    var window = new DatumMonitorWindow(document, links, links.FirstOrDefault(link => selection.Contains(link.Id)));
                    new WindowInteropHelper(window).Owner = app.MainWindowHandle;
                    window.ShowDialog();
                }
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                Logger.LogError("Ошибка мониторинга осей и уровней", error);
                message = error.Message;
                return Result.Failed;
            }
        }
    }

    internal sealed class DatumMonitorWindow : Window
    {
        internal DatumMonitorWindow(DB.Document document, List<DB.RevitLinkInstance> links, DB.RevitLinkInstance preferred)
        {
            Title = "Мониторинг осей и уровней";
            Width = 600;
            Height = 465;
            MinWidth = 540;
            MinHeight = 365;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = new SolidColorBrush(Color.FromRgb(25, 25, 30));
            Foreground = Brushes.White;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            UiThemeHelper.ApplyDarkTheme(this);

            var root = new DockPanel { Margin = new Thickness(18) };
            Content = root;
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            header.Children.Add(new TextBlock { Text = "Источник осей и уровней" });
            var linkBox = new ComboBox { Margin = new Thickness(0, 5, 0, 10), ItemsSource = links, DisplayMemberPath = "Name" };
            linkBox.SelectedItem = preferred ?? links[0];
            header.Children.Add(linkBox);

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var monitor = new Button { Content = "Копировать и закрепить", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var close = new Button { Content = "Закрыть", IsCancel = true };
            actions.Children.Add(monitor);
            actions.Children.Add(close);
            header.Children.Add(actions);

            List<DB.ViewFamilyType> planTypes;
            using (var collector = new DB.FilteredElementCollector(document))
                planTypes = collector.OfClass(typeof(DB.ViewFamilyType)).Cast<DB.ViewFamilyType>()
                    .Where(type => type.ViewFamily == DB.ViewFamily.FloorPlan).OrderBy(type => type.Name).ToList();
            var planControls = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
            DockPanel.SetDock(planControls, Dock.Bottom);
            root.Children.Add(planControls);
            var planLabel = new TextBlock();
            var planType = new ComboBox { ItemsSource = planTypes, DisplayMemberPath = "Name", Margin = new Thickness(0, 5, 0, 8) };
            var activeType = document.ActiveView?.GetTypeId();
            planType.SelectedItem = planTypes.FirstOrDefault(type => type.Id == activeType) ?? planTypes.FirstOrDefault();
            var createPlans = new Button { Content = "Создать виды по новым уровням?", HorizontalAlignment = HorizontalAlignment.Left };
            planControls.Children.Add(planLabel);
            planControls.Children.Add(planType);
            planControls.Children.Add(createPlans);

            const string instructions = "Выберите связь и нажмите «Копировать и закрепить». При следующем запуске BimboClub проверит изменения в источнике и местных копиях.";
            var report = new TextBox
            {
                Text = instructions,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(Color.FromRgb(36, 36, 43)),
                Foreground = Brushes.White,
                Padding = new Thickness(10)
            };
            root.Children.Add(report);

            void UpdatePlanControls(DB.RevitLinkInstance link)
            {
                int count = DatumMonitorService.GetLevelsWithoutPlans(document, link).Count;
                planControls.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
                planLabel.Text = planTypes.Count > 0 ? $"Новых уровней без планов — {count}. Выберите тип плана этажа."
                    : $"Новых уровней без планов — {count}. В проекте нет типа плана этажа.";
                planType.IsEnabled = createPlans.IsEnabled = planTypes.Count > 0;
            }

            linkBox.SelectionChanged += (sender, args) =>
            {
                report.Text = instructions;
                planControls.Visibility = Visibility.Collapsed;
            };
            monitor.Click += (sender, args) =>
            {
                var link = (DB.RevitLinkInstance)linkBox.SelectedItem;
                try
                {
                    var result = DatumMonitorService.Monitor(document, link);
                    report.Text = $"Скопировано осей — {result.CopiedGrids}, уровней — {result.CopiedLevels}.\n"
                        + $"Взято под мониторинг из проекта — {result.Matched}. Закреплено в этом запуске — {result.Pinned}.\n"
                        + $"Проверено пар в этой связи — {result.Tracked}.\n\n"
                        + (result.Issues.Count == 0 ? "Замечаний нет." : string.Join(Environment.NewLine, result.Issues));
                    UpdatePlanControls(link);
                }
                catch (Exception error)
                {
                    planControls.Visibility = Visibility.Collapsed;
                    report.Text = error.Message;
                    Logger.LogError("Ошибка копирования и закрепления осей и уровней", error);
                }
            };
            createPlans.Click += (sender, args) =>
            {
                var link = (DB.RevitLinkInstance)linkBox.SelectedItem;
                try
                {
                    int count = DatumMonitorService.CreatePlans(document, link, (DB.ViewFamilyType)planType.SelectedItem);
                    report.AppendText($"\n\nСоздано планов этажа — {count}.");
                    report.ScrollToEnd();
                    UpdatePlanControls(link);
                }
                catch (Exception error)
                {
                    report.AppendText($"\n\nНе удалось создать планы. {error.Message}");
                    report.ScrollToEnd();
                    Logger.LogError("Ошибка создания планов по новым уровням", error);
                }
            };
        }
    }
}
