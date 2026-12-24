using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace Optimisation_Tool.WindowsHealth
{
    /// <summary>Les six tuiles du bilan : domaine, résultat, ce qui est contrôlé.</summary>
    internal static class HealthTiles
    {
        public static void Fill(Panel target, IEnumerable<AreaSummary> areas, FrameworkElement owner)
        {
            target.Children.Clear();
            foreach (AreaSummary area in areas) target.Children.Add(Tile(area, owner));
        }

        private static Border Tile(AreaSummary area, FrameworkElement owner)
        {
            var header = new DockPanel();
            var state = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var mark = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            mark.SetResourceReference(Border.BackgroundProperty, area.State switch
            {
                AreaState.Ok => "ThOk",
                AreaState.Fix => "ThWarn",
                AreaState.Urgent => "ThCrit",
                AreaState.Look or AreaState.Running => "ThAccentIcon",
                _ => "ThTextDim",
            });
            state.Children.Add(mark);
            TextBlock label = HealthRows.Text(owner, "HealthText", HealthAreas.Label(area.State));
            label.SetResourceReference(TextBlock.ForegroundProperty, "ThTextBody");
            label.TextWrapping = TextWrapping.NoWrap;
            state.Children.Add(label);
            DockPanel.SetDock(state, Dock.Right);
            header.Children.Add(state);
            TextBlock title = HealthRows.Text(owner, "HealthTitle", HealthAreas.Title(area.Area));
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            header.Children.Add(title);

            var body = new StackPanel();
            body.Children.Add(header);
            TextBlock figure = HealthRows.Text(owner, "HealthFigure", area.Figure);
            figure.ToolTip = area.Figure;
            body.Children.Add(figure);
            body.Children.Add(HealthRows.Text(owner, "HealthText", HealthAreas.Scope(area.Area)));

            var tile = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(5), Child = body };
            tile.SetResourceReference(Border.BackgroundProperty, "ThSecBtn");
            tile.SetResourceReference(Border.BorderBrushProperty, "ThBorder");
            System.Windows.Automation.AutomationProperties.SetName(tile,
                $"{HealthAreas.Title(area.Area)}, {HealthAreas.Label(area.State)}, {area.Figure}");
            return tile;
        }
    }
}
