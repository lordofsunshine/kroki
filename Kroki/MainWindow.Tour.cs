using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Kroki.Ui;

namespace Kroki;

public partial class MainWindow
{
    private sealed record TourStep(
        Func<FrameworkElement?> Target,
        string Glyph,
        string RuTitle,
        string EnTitle,
        string RuBody,
        string EnBody,
        bool Language = false);

    private Grid? _tourLayer;
    private Canvas? _tourCanvas;
    private Path? _tourDim;
    private Border? _tourRing;
    private Border? _tourCard;
    private int _tourIndex;
    private bool _tourActive;

    private readonly List<TourStep> _tourSteps = new();

    private void StartTour()
    {
        if (_tourActive || _settings == null)
            return;
        HideAllOverlays(false);
        _tourSteps.Clear();
        BuildTourSteps();
        if (_tourSteps.Count == 0)
            return;

        _tourActive = true;
        _tourIndex = 0;
        ApplyUiLevel();

        _tourLayer = new Grid { Background = Brushes.Transparent };
        Grid.SetRowSpan(_tourLayer, 3);
        _tourCanvas = new Canvas();
        _tourLayer.Children.Add(_tourCanvas);

        _tourDim = new Path { Fill = new SolidColorBrush(Color.FromArgb(178, 0, 0, 0)) };
        _tourCanvas.Children.Add(_tourDim);

        _tourRing = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(20),
            Background = Brushes.Transparent,
            IsHitTestVisible = false
        };
        _tourCanvas.Children.Add(_tourRing);

        _tourCard = new Border
        {
            Width = 384,
            Background = new SolidColorBrush(Color.FromRgb(0xF9, 0xF3, 0xEB)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDE, 0xD4, 0xC6)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16, 14, 16, 14),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 30,
                ShadowDepth = 8,
                Opacity = 0.38
            }
        };
        _tourCanvas.Children.Add(_tourCard);

        if (Stage.Child is Grid stageGrid)
            stageGrid.Children.Add(_tourLayer);
        _tourLayer.SizeChanged += (_, _) => LayoutTour();

        ShowTourStep();
    }

    private void BuildTourSteps()
    {
        if (_tourSteps.Count > 0)
            return;
        _tourSteps.Add(new TourStep(() => ModePill, "layers",
            "Два режима", "Two modes",
            "«Спросить» отвечает без проекта. «Работа» меняет файлы в выбранной папке. Переключить можно здесь; язык интерфейса — ниже.",
            "Ask answers without a project. Work edits files in the selected folder. Switch here; the interface language is below.",
            true));
        _tourSteps.Add(new TourStep(() => RailHost, "folder",
            "Все инструменты", "All tools",
            "Слева: запрос, папка проекта, история, настройки и визуальный контекст. Каждая кнопка подписана при наведении.",
            "On the left: request, project folder, history, settings and visual context. Every button labels itself on hover."));
        _tourSteps.Add(new TourStep(() => RailVision, "camera",
            "Визуальный контекст", "Visual context",
            "Сними экран, открой изображение или вставь его из буфера. Прикрепи снимок к следующей задаче, чтобы агент мог его изучить. OCR работает локально.",
            "Capture a display, open an image or paste it from the clipboard. Attach it to the next task so the agent can inspect it. OCR runs locally."));
        _tourSteps.Add(new TourStep(() => InputBar, "plane",
            "Одно поле", "One field",
            "Опишите задачу. Ctrl+V вставляет изображение из буфера прямо в поле. Ответ придёт на языке вашего запроса.",
            "Describe the task. Ctrl+V pastes an image from the clipboard into the field. The answer follows the language of your prompt."));
        _tourSteps.Add(new TourStep(() => PaperStage, "image",
            "Запрос и схема", "Request and picture",
            "Вы пишете запрос, приложение отправляет его модели, а ответ возвращается схемой. Наведите курсор на любой объект — рядом появится подпись: что именно хотел показать ИИ. Щелчок закрепляет подпись, F2 показывает все.",
            "You write a request, the app sends it to the model, and the answer comes back as a scheme. Hover any object to read its label: what the AI meant. Click pins the label, F2 reveals all."));
        _tourSteps.Add(new TourStep(() => SendBtn, "arrow",
            "Запуск", "Run",
            "Enter отправляет, эта же кнопка останавливает. Опасные действия подтверждаются удержанием кольца.",
            "Enter sends; the same button stops. Dangerous actions require holding the ring."));
        _tourSteps.Add(new TourStep(() => LastXrayBtn, "search",
            "Детали шага", "Step details",
            "X-Ray показывает, что именно прочитано или изменено. Ctrl+Z откатывает последнюю правку.",
            "X-Ray shows exactly what was read or changed. Ctrl+Z rolls back the last patch."));
        _tourSteps.Add(new TourStep(() => RightPanel, "chart",
            "Статус и лимиты", "Status and limits",
            "Провайдер, модель, расход за день, звук, скорость ленты и язык. Всё меняется без перезапуска.",
            "Provider, model, daily spend, sound, feed speed and language. Everything changes without a restart."));
        _tourSteps.Add(new TourStep(() => LegendBtn, "question",
            "Легенда и подсказки", "Legend and hints",
            "F1 — все иконки одним экраном. Наведение показывает подсказку. После обучения подписи скрываются: остаются иконки и подсказки.",
            "F1 shows every icon at once. Hover reveals a hint. After the tour labels hide: icons and hints remain."));
    }

    private void ShowTourStep()
    {
        if (!_tourActive || _tourCard == null)
            return;
        while (_tourIndex < _tourSteps.Count)
        {
            var target = _tourSteps[_tourIndex].Target();
            if (target != null && target.IsVisible && target.ActualWidth > 1)
                break;
            _tourIndex++;
        }
        if (_tourIndex >= _tourSteps.Count)
        {
            EndTour();
            return;
        }

        var step = _tourSteps[_tourIndex];
        BuildTourCard(step);
        LayoutTour();
    }

    private void BuildTourCard(TourStep step)
    {
        if (_tourCard == null)
            return;
        bool ru = L.Ru;
        var stack = new StackPanel();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B))
        };
        tile.Child = new Path
        {
            Data = Geometry.Parse(Render.Glyphs.PathData(step.Glyph)),
            Width = 21,
            Height = 21,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0x24, 0x22, 0x1F)),
            StrokeThickness = 1.9,
            Fill = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        head.Children.Add(tile);

        var title = new TextBlock
        {
            Text = ru ? step.RuTitle : step.EnTitle,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x22, 0x1F)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(11, 0, 6, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(title, 1);
        head.Children.Add(title);

        var counter = new TextBlock
        {
            Text = (_tourIndex + 1).ToString("00") + " / " + _tourSteps.Count.ToString("00"),
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8C, 0x87, 0x80)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(counter, 2);
        head.Children.Add(counter);
        stack.Children.Add(head);

        stack.Children.Add(new TextBlock
        {
            Text = ru ? step.RuBody : step.EnBody,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x56, 0x4F)),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
            Margin = new Thickness(0, 10, 0, 0)
        });

        if (step.Language)
        {
            var languages = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 11, 0, 0) };
            languages.Children.Add(LanguageChip("Русский", "ru"));
            languages.Children.Add(LanguageChip("English", "en"));
            stack.Children.Add(languages);
        }

        var buttons = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var skip = TourButton(ru ? "Пропустить" : "Skip", false);
        skip.Click += (_, _) => EndTour();
        Grid.SetColumn(skip, 0);
        buttons.Children.Add(skip);

        if (_tourIndex > 0)
        {
            var back = TourButton(ru ? "Назад" : "Back", false);
            back.Click += (_, _) => { _tourIndex--; ShowTourStep(); };
            Grid.SetColumn(back, 2);
            back.Margin = new Thickness(0, 0, 7, 0);
            buttons.Children.Add(back);
        }

        var next = TourButton(_tourIndex == _tourSteps.Count - 1
            ? (ru ? "Готово" : "Done")
            : (ru ? "Дальше" : "Next"), true);
        next.Click += (_, _) =>
        {
            if (_tourIndex >= _tourSteps.Count - 1)
            {
                EndTour();
                return;
            }
            _tourIndex++;
            ShowTourStep();
        };
        Grid.SetColumn(next, 3);
        buttons.Children.Add(next);
        stack.Children.Add(buttons);

        _tourCard.Child = stack;
        _tourCard.Measure(new Size(384, double.PositiveInfinity));
    }

    private Button LanguageChip(string label, string lang)
    {
        bool active = L.Lang == lang;
        var button = new Button
        {
            Content = label,
            Height = 26,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 0, 6, 0),
            FontSize = 11,
            Cursor = Cursors.Hand,
            Foreground = new SolidColorBrush(active
                ? Color.FromRgb(0x24, 0x22, 0x1F)
                : Color.FromRgb(0x7C, 0x77, 0x6F)),
            Background = new SolidColorBrush(active
                ? Color.FromRgb(0xE4, 0xF0, 0xB9)
                : Color.FromRgb(0xEE, 0xE6, 0xDA)),
            BorderThickness = new Thickness(0)
        };
        button.Template = new ControlTemplate(typeof(Button))
        {
            VisualTree = new FrameworkElementFactory(typeof(Border))
        };
        var border = new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = button.Background,
            Child = new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = button.Foreground,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        button.Template = new ControlTemplate(typeof(Button))
        {
            VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
        };
        button.Content = border;
        button.Click += (_, _) =>
        {
            L.Lang = lang;
            _settings.Lang = lang;
            App.SaveSettings();
            _tourSteps.Clear();
            BuildTourSteps();
            _tourIndex = 0;
            UpdateTexts();
            BuildDrawer();
            ShowTourStep();
        };
        return button;
    }

    private Button TourButton(string text, bool primary)
    {
        var button = new Button
        {
            Height = 32,
            MinWidth = 78,
            Padding = new Thickness(14, 0, 14, 0),
            FontSize = 11.5,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Cursor = Cursors.Hand,
            Foreground = new SolidColorBrush(primary
                ? Color.FromRgb(0x24, 0x22, 0x1F)
                : Color.FromRgb(0x6B, 0x65, 0x5D)),
            Content = text
        };
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(primary
                ? Color.FromRgb(0xC9, 0xF5, 0x3B)
                : Color.FromRgb(0xEE, 0xE6, 0xDA)),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = button.Foreground,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        button.Template = new ControlTemplate(typeof(Button))
        {
            VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
        };
        button.Content = border;
        button.Margin = new Thickness(0, 0, 6, 0);
        return button;
    }

    private void LayoutTour()
    {
        if (!_tourActive || _tourLayer == null || _tourCanvas == null || _tourDim == null ||
            _tourRing == null || _tourCard == null)
            return;
        if (_tourIndex < 0 || _tourIndex >= _tourSteps.Count)
            return;
        var target = _tourSteps[_tourIndex].Target();
        if (target == null || !target.IsVisible || target.ActualWidth < 1)
            return;

        _tourLayer.UpdateLayout();
        double width = _tourCanvas.ActualWidth;
        double height = _tourCanvas.ActualHeight;
        if (width < 1 || height < 1)
            return;

        Point origin;
        try
        {
            origin = target.TranslatePoint(new Point(0, 0), _tourCanvas);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return;
        }

        double pad = 7;
        var rect = new Rect(
            Math.Max(4, origin.X - pad),
            Math.Max(4, origin.Y - pad),
            Math.Min(width - 8, target.ActualWidth + pad * 2),
            Math.Min(height - 8, target.ActualHeight + pad * 2));

        var full = new RectangleGeometry(new Rect(0, 0, width, height));
        var hole = new RectangleGeometry(rect, 18, 18);
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(full);
        group.Children.Add(hole);
        _tourDim.Data = group;

        _tourRing.Width = rect.Width;
        _tourRing.Height = rect.Height;
        Canvas.SetLeft(_tourRing, rect.X);
        Canvas.SetTop(_tourRing, rect.Y);

        _tourCard.Measure(new Size(384, double.PositiveInfinity));
        double cardWidth = 384;
        double cardHeight = _tourCard.DesiredSize.Height;

        double x = rect.Right + 18;
        if (x + cardWidth > width - 14)
            x = rect.Left - cardWidth - 18;
        if (x < 14)
        {
            x = Math.Clamp(rect.Left + rect.Width / 2 - cardWidth / 2, 14, Math.Max(14, width - cardWidth - 14));
            double yBelow = rect.Bottom + 16;
            double cardY = yBelow + cardHeight < height - 14 ? yBelow : rect.Top - cardHeight - 16;
            Canvas.SetLeft(_tourCard, x);
            Canvas.SetTop(_tourCard, Math.Clamp(cardY, 14, Math.Max(14, height - cardHeight - 14)));
            return;
        }

        double y = rect.Top + rect.Height / 2 - cardHeight / 2;
        y = Math.Clamp(y, 14, Math.Max(14, height - cardHeight - 14));
        Canvas.SetLeft(_tourCard, x);
        Canvas.SetTop(_tourCard, y);
    }

    private void EndTour()
    {
        if (!_tourActive)
            return;
        _tourActive = false;
        if (_tourLayer != null)
        {
            if (Stage.Child is Grid stageGrid)
                stageGrid.Children.Remove(_tourLayer);
        }
        _tourLayer = null;
        _tourCanvas = null;
        _tourDim = null;
        _tourRing = null;
        _tourCard = null;

        _settings.TourDone = true;
        _settings.MinimalUi = true;
        App.SaveSettings();
        ApplyUiLevel();
        ApplyChromeLabels();
        BuildDrawer();
    }

    private void ApplyChromeLabels()
    {
        AutomationProperties.SetName(DrawerBtn, L.Word("drawer"));
        AutomationProperties.SetHelpText(DrawerBtn, L.T("провайдер, звук, скорость, история", "provider, sound, speed, history"));
        AutomationProperties.SetName(LastXrayBtn, L.Word("xray"));
        AutomationProperties.SetHelpText(LastXrayBtn, L.T("что изменилось на последнем шаге", "what changed in the last step"));
    }

    private void UpdateChromeTextVisibility()
    {
        ApplyChromeLabels();
    }

    private void OnVision(object sender, RoutedEventArgs e)
    {
        Used("vision");
        HideAllOverlays(false);
        var window = new VisionWindow(AttachVisual) { Owner = this };
        window.ShowDialog();
        ApplyChromeLabels();
    }

    public void RefreshLanguage()
    {
        UpdateTexts();
        UpdateParams();
        BuildDrawer();
        BuildTracker();
        ApplyUiLevel();
        ApplyChromeLabels();
    }

    public void OpenVision() => OnVision(this, new RoutedEventArgs());

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                yield return match;
            foreach (var nested in Descendants<T>(child))
                yield return nested;
        }
    }
}
