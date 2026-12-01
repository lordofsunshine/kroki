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
    private async Task<string> ShowChoiceAsync(AskRequest request, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = ct.Register(() => Dispatcher.BeginInvoke(new Action(() => ResolveChoiceFor(tcs, ""))));
        if (ct.IsCancellationRequested)
            return "";

        await Dispatcher.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested)
                tcs.TrySetResult("");
            else
                BeginChoice(request, tcs);
        });

        try
        {
            return await tcs.Task.WaitAsync(ConfirmationWait, ct);
        }
        catch (TimeoutException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                ResolveChoiceFor(tcs, "");
                _cancelNotice = L.T("нет ответа", "no answer");
                _cts?.Cancel();
            });
            return "";
        }
        catch (OperationCanceledException)
        {
            return "";
        }
    }

    private void BeginChoice(AskRequest request, TaskCompletionSource<string> tcs)
    {
        _choiceTcs = tcs;
        Motion.Dim(OverlayDim);
        Motion.Show(ChoiceOverlay);
        ChoiceQuestion.Text = request.Question;
        ChoiceHost.Children.Clear();

        foreach (var option in request.Options)
        {
            var surface = new Border
            {
                CornerRadius = new CornerRadius(18),
                Background = PaperCard,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xD9, 0xCD)),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(0)
            };
            var card = new Button
            {
                Width = 214,
                Height = 158,
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = true,
                Content = surface
            };
            AutomationProperties.SetName(card, option.Label);
            AutomationProperties.SetHelpText(card, L.T("Выбрать вариант", "Select option"));
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var tile = new Border
            {
                Width = 52,
                Height = 52,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromRgb(0xE9, 0xE2, 0xD9)),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            tile.Child = new Path
            {
                Data = Geometry.Parse(ChoiceGlyph(option.Glyph)),
                Width = 26,
                Height = 26,
                Stretch = Stretch.Uniform,
                Stroke = Ink,
                StrokeThickness = 1.9,
                Fill = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            stack.Children.Add(tile);
            stack.Children.Add(new TextBlock
            {
                Text = option.Label,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ink,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 10, 12, 0),
                MaxWidth = 190
            });
            surface.Child = stack;
            var value = option.Value;
            card.Click += (_, _) => ResolveChoice(value);
            card.MouseEnter += (_, _) => surface.Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF8, 0xDB));
            card.MouseLeave += (_, _) => surface.Background = PaperCard;
            ChoiceHost.Children.Add(card);
            Motion.In(card, 12, 240);
        }
    }

    private static string ChoiceGlyph(string glyph)
    {
        return glyph switch
        {
            "check" => "M4,12.5 L9.5,18 L20,6.5",
            "cross" => "M6,6 L18,18 M18,6 L6,18",
            "folder" => "M3,8 V6 A2,2 0 0 1 5,4 H9.5 L11.5,6 H19 A2,2 0 0 1 21,8 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 Z",
            "file" => "M6,2 H14 L19,7 V22 H6 Z M14,2 V7 H19",
            "gear" => "M12,7 A5,5 0 1 0 12,17 A5,5 0 1 0 12,7 Z M12,1.5 V4 M12,20 V22.5 M1.5,12 H4 M20,12 H22.5",
            "globe" => "M12,2 A10,10 0 1 0 12,22 A10,10 0 1 0 12,2 Z M2,12 H22 M12,2 C8,6 8,18 12,22 M12,2 C16,6 16,18 12,22",
            "bolt" => "M13,2 L5,13.5 H11 L10,22 L19,10 H12.5 Z",
            _ => "M12,2 L14,9 L21,12 L14,15 L12,22 L10,15 L3,12 L10,9 Z"
        };
    }

    private void ResolveChoice(string value)
    {
        var tcs = _choiceTcs;
        if (tcs != null)
            ResolveChoiceFor(tcs, value);
    }

    private void ResolveChoiceFor(TaskCompletionSource<string> tcs, string value)
    {
        if (ReferenceEquals(_choiceTcs, tcs))
        {
            ChoiceOverlay.Visibility = Visibility.Collapsed;
            OverlayDim.Visibility = Visibility.Collapsed;
            _choiceTcs = null;
        }
        tcs.TrySetResult(value);
    }
}
