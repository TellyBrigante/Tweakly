using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Construit les lignes du bilan. Couleurs : uniquement des rôles du thème.</summary>
    internal static class HealthRows
    {
        public static Button Header(HealthGroup group, bool open, FrameworkElement owner, Action toggle)
        {
            var line = new DockPanel();
            TextBlock chevron = Text(owner, "HealthText", open ? "\uE70D" : "\uE76C");
            chevron.FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets");
            chevron.FontSize = 10;
            chevron.Width = 22;
            chevron.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(chevron);

            TextBlock title = Text(owner, "HealthTitle", $"{group.Title} ({group.Count})");
            title.SetResourceReference(TextBlock.ForegroundProperty, "ThTextTitle");
            title.TextWrapping = TextWrapping.NoWrap;
            line.Children.Add(title);

            TextBlock preview = Text(owner, "HealthText", open ? group.Hint : group.Preview);
            preview.TextWrapping = TextWrapping.NoWrap;
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            preview.VerticalAlignment = VerticalAlignment.Center;
            preview.Margin = new Thickness(12, 1, 0, 0);
            line.Children.Add(preview);

            var button = new Button { Style = (Style)owner.FindResource("HealthGroupHeader"), Content = line, Margin = new Thickness(0, 4, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{group.Title}, {group.Count}, {(open ? "déplié" : "replié")}");
            button.Click += (_, _) => toggle();
            return button;
        }

        public static UIElement Finding(HealthFinding finding, bool selected, FrameworkElement owner, Action<bool> choose, Action open)
        {
            Grid row = Row();
            StackPanel body = Body(owner, finding.Title, finding.Detail);
            AddHowTo(body, finding, owner);
            if (finding.Fix != null)
            {
                var check = new CheckBox
                {
                    Style = (Style)owner.FindResource("HealthCheck"),
                    IsChecked = selected,
                    Content = body,
                };
                System.Windows.Automation.AutomationProperties.SetName(check, $"{finding.Title}. {finding.HowTo}");
                check.Checked += (_, _) => choose(true);
                check.Unchecked += (_, _) => choose(false);
                row.Children.Add(check);
                if (finding.Level == HealthLevel.Critical) body.Children.Insert(0, Text(owner, "HealthTitle", "À vérifier d'abord"));
            }
            else
            {
                body.Margin = new Thickness(32, 0, 0, 0);
                row.Children.Add(body);
                var mark = new Border
                {
                    Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Margin = new Thickness(5, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                };
                mark.SetResourceReference(Border.BackgroundProperty, finding.Level switch
                {
                    HealthLevel.Critical => "ThCrit",
                    HealthLevel.Advice => "ThWarn",
                    _ => "ThTextDim",
                });
                row.Children.Add(mark);
            }

            if (finding.Measure.Length > 0)
            {
                TextBlock measure = Text(owner, "HealthTitle", finding.Measure);
                measure.TextWrapping = TextWrapping.NoWrap;
                if (finding.MeasureHint.Length > 0) measure.ToolTip = finding.MeasureHint;
                measure.VerticalAlignment = VerticalAlignment.Center;
                measure.Margin = new Thickness(14, 0, 0, 0);
                Grid.SetColumn(measure, 1);
                row.Children.Add(measure);
            }
            if (finding.OpenTarget.Length > 0) row.Children.Add(Action(owner, finding.OpenLabel, open));
            return row;
        }

        /// <summary>Ce que fera la correction ou, à défaut, les étapes à suivre.</summary>
        private static void AddHowTo(StackPanel body, HealthFinding finding, FrameworkElement owner)
        {
            if (finding.HowTo.Length == 0) return;
            string[] steps = finding.HowTo.Split('\n');
            string label = finding.Fix != null ? "Correction" : finding.Level == HealthLevel.Info ? "Conseil" : "À faire";
            for (int i = 0; i < steps.Length; i++)
            {
                TextBlock line = Text(owner, "HealthText", "");
                line.Margin = new Thickness(0, i == 0 ? 3 : 1, 0, 0);
                line.SetResourceReference(TextBlock.ForegroundProperty, "ThTextBody");
                var head = new System.Windows.Documents.Run(steps.Length == 1 ? label + " : " : $"{i + 1}. ") { FontWeight = FontWeights.SemiBold };
                head.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "ThAccentIcon");
                line.Inlines.Add(head);
                line.Inlines.Add(new System.Windows.Documents.Run(steps[i]));
                body.Children.Add(line);
            }
        }

        public static UIElement Undo(UndoEntry entry, FrameworkElement owner, Action restore)
        {
            Grid row = Row();
            StackPanel body = Body(owner, entry.Label, $"Désactivé le {entry.When:dd/MM/yyyy à HH:mm}.");
            body.Margin = new Thickness(32, 0, 0, 0);
            row.Children.Add(body);
            row.Children.Add(Action(owner, "Réactiver", restore));
            return row;
        }

        public static void FillResults(
            Panel target, IReadOnlyList<HealthFixResult> results, bool startupChanged, FrameworkElement owner)
        {
            target.Children.Clear();
            TextBlock summary = Text(owner, "HealthTitle", HealthFixer.Summarize(results)
                + (startupChanged ? ". L'effet sur le démarrage se verra au prochain redémarrage." : "."));
            summary.Margin = new Thickness(0, 0, 0, 4);
            target.Children.Add(summary);
            foreach (HealthFixResult result in results)
            {
                TextBlock line = Text(owner, "HealthText", (result.Success ? "✓  " : "✕  ") + result.Message);
                line.SetResourceReference(TextBlock.ForegroundProperty, result.Success ? "ThTextBody" : "ThCrit");
                line.Margin = new Thickness(0, 1, 0, 1);
                target.Children.Add(line);
            }
        }

        private static Grid Row()
        {
            var row = new Grid { Margin = new Thickness(8, 5, 8, 5), MinHeight = 34 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            return row;
        }

        private static StackPanel Body(FrameworkElement owner, string title, string detail)
        {
            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            body.Children.Add(Text(owner, "HealthTitle", title));
            if (detail.Length > 0) body.Children.Add(Text(owner, "HealthText", detail));
            return body;
        }

        private static Button Action(FrameworkElement owner, string label, Action run)
        {
            var button = new Button
            {
                Style = (Style)owner.FindResource("SecondaryBtnStyle"), Content = label, Padding = new Thickness(12, 6, 12, 6),
                FontSize = 11, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            button.Click += (_, _) => run();
            Grid.SetColumn(button, 2);
            return button;
        }

        internal static TextBlock Text(FrameworkElement owner, string style, string text)
            => new() { Style = (Style)owner.FindResource(style), Text = text };
    }
}
