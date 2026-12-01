using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using Kroki.Agent;
using Kroki.Ai;
using Kroki.Core;
using Kroki.Render;
using Kroki.Storage;
using Kroki.Ui;
using Path = System.Windows.Shapes.Path;

namespace Kroki;

public partial class MainWindow
{
    private void UpdateParams()
    {
        var preset = ProviderPreset.Get(_settings.Provider);
        StateMeta.Children.Clear();
        StateMeta.Children.Add(StateGlyph("spark"));
        StateMeta.Children.Add(StateGlyph("cpu"));
        StateMeta.ToolTip = preset.Name + " · " + _settings.Model;
        AutomationProperties.SetName(StateMeta, preset.Name + " · " + _settings.Model);
        UpdateFuel();
    }

    private static Path StateGlyph(string glyph)
    {
        return new Path
        {
            Data = System.Windows.Media.Geometry.Parse(Glyphs.PathData(glyph)),
            Width = 15,
            Height = 15,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0xB9, 0xB3, 0xAA)),
            StrokeThickness = 1.6,
            Fill = Brushes.Transparent,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
    }
}
