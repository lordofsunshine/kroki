using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Kroki.Agent;
using Kroki.Core;
using Kroki.Render;
using Kroki.Ui;
using Path = System.Windows.Shapes.Path;

namespace Kroki;

public partial class MainWindow
{
    private void ShowAnswer(VisualPlan plan)
    {
        _answer = plan;
        BuildAnswer(plan, AnswerHost, true);
        ScrollFeed();
    }

    private void BuildAnswer(VisualPlan plan, Panel host, bool animate)
    {
        var header = BuildAnswerHeader(plan);
        host.Children.Add(header);
        if (animate)
            Motion.In(header, 8, 240);

        var scenes = plan.Scenes ?? new List<VisualScene>();
        if (scenes.Count == 0)
            return;

        double available = AnswerContentWidth();
        int columns = scenes.Count == 1 ? 1 : available >= 900 && scenes.Count >= 3 ? 3 : available >= 560 ? 2 : 1;
        int rows = (scenes.Count + columns - 1) / columns;
        double gap = 12;
        double cardWidth = (available - gap * (columns - 1)) / columns;
        double cardHeight = columns == 1
            ? scenes.Count == 1 ? Math.Clamp(cardWidth * 0.82, 300, 440) : 300
            : 250;

        var grid = new Grid();
        for (int column = 0; column < columns; column++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int row = 0; row < rows; row++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < scenes.Count; i++)
        {
            var card = BuildSceneCard(scenes[i], cardHeight);
            Grid.SetColumn(card, i % columns);
            Grid.SetRow(card, i / columns);
            grid.Children.Add(card);
        }
        host.Children.Add(grid);
    }

    private double AnswerContentWidth()
    {
        double width = AnswerHost.ActualWidth;
        if (width < 160)
        {
            double paper = PaperStage.ActualWidth > 160
                ? PaperStage.ActualWidth - FeedHost.Margin.Left - FeedHost.Margin.Right
                : Math.Max(280, ActualWidth - (ActualWidth < 1060 ? 100 : 440));
            width = paper;
        }
        return Math.Max(240, width - 4);
    }

    private Border BuildAnswerHeader(VisualPlan plan)
    {
        var header = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF8, 0xDC)),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(14, 9, 14, 9),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var check = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Background = Lime
        };
        check.Child = new Path
        {
            Data = Geometry.Parse(Glyphs.PathData("check")),
            Stroke = new SolidColorBrush(Color.FromRgb(0x2F, 0x3A, 0x15)),
            StrokeThickness = 2.4,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(9),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        Grid.SetColumn(check, 0);
        row.Children.Add(check);

        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(plan.Title) ? L.T("готово", "done") : plan.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x3B, 0x44, 0x22)),
            Margin = new Thickness(11, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 40
        };
        Grid.SetColumn(title, 1);
        row.Children.Add(title);

        var icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var glyph in ExplainGlyphs(plan))
            icons.Children.Add(ExplainChip(glyph));
        Grid.SetColumn(icons, 2);
        row.Children.Add(icons);

        header.Child = row;
        AutomationProperties.SetName(header, title.Text);
        return header;
    }

    private IEnumerable<string> ExplainGlyphs(VisualPlan plan)
    {
        var used = new List<string>();
        foreach (var icon in plan.Icons ?? new List<string>())
        {
            if (used.Count == 6)
                break;
            if (Glyphs.Has(icon) && !used.Contains(icon, StringComparer.OrdinalIgnoreCase))
                used.Add(icon);
        }
        return used;
    }

    private Border ExplainChip(string glyph)
    {
        var chip = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Color.FromRgb(0xE6, 0xF1, 0xC6)),
            Margin = new Thickness(0, 0, 5, 0)
        };
        chip.Child = new Path
        {
            Data = Geometry.Parse(Glyphs.PathData(glyph)),
            Width = 18,
            Height = 18,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0x3B, 0x44, 0x22)),
            StrokeThickness = 1.9,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        AutomationProperties.SetName(chip, glyph);
        return chip;
    }

    private Border BuildSceneCard(VisualScene scene, double height)
    {
        var card = new Border
        {
            Margin = new Thickness(0, 0, 12, 12),
            Background = PaperCard,
            CornerRadius = new CornerRadius(18),
            BorderBrush = SoftLine,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10)
        };
        card.Child = new SceneView(scene) { Height = height };
        Motion.In(card, 14, 300);
        return card;
    }
}
