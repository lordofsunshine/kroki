using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PathShape = System.Windows.Shapes.Path;
using Kroki.Ai;
using Kroki.Storage;

namespace Kroki.Ui;

public partial class SetupWindow : Window
{
    private readonly AppSettings _settings;
    private ProviderPreset _preset;
    private readonly List<Button> _tiles = new();
    private bool _busy;
    private bool _changingProvider;
    private string _credentialEndpoint = "";

    public SetupWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _preset = ProviderPreset.Get(_settings.Provider ?? "gemini");

        BuildProviders();
        BuildTexts();
        LoadFields();
        BaseBox.TextChanged += OnBaseUrlChanged;

        LangRuBtn.Opacity = L.Ru ? 1 : 0.45;
        LangEnBtn.Opacity = L.Ru ? 0.45 : 1;

        var area = SystemParameters.WorkArea;
        Width = Math.Min(1040, Math.Max(420, area.Width - 12));
        Height = Math.Min(760, Math.Max(560, area.Height - 40));
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        ApplyResponsiveLayout();

        Loaded += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(KeyBox.Password))
                KeyBox.Focus();
            else
                BaseBox.Focus();
        };
    }

    private void ApplyResponsiveLayout()
    {
        if (LeftPanel == null)
            return;
        bool compact = ActualWidth > 0 && ActualWidth < 900;
        LeftPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        LeftPanel.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 20, 0);
        LeftColumn.Width = compact ? new GridLength(0) : new GridLength(372);
    }

    private void BuildTexts()
    {
        HeadTitle.Text = L.T("Подключение", "Connection");
        ProviderLabel.Text = L.T("провайдер", "provider");
        KeyLabel.Text = L.T("ключ", "key");
        AddressLabel.Text = L.T("адрес", "address");
        ModelLabel.Text = L.T("модель", "model");
        ContinueText.Text = L.T("Продолжить", "Continue");
    }

    private void BuildProviders()
    {
        ProviderHost.Children.Clear();
        _tiles.Clear();
        foreach (var preset in ProviderPreset.All)
        {
            var icon = new PathShape
            {
                Data = Geometry.Parse(GlyphFor(preset.Id)),
                Width = 26,
                Height = 26,
                Stretch = Stretch.Uniform,
                Stroke = new SolidColorBrush(Color.FromRgb(0xD8, 0xD3, 0xCC)),
                StrokeThickness = 1.9,
                Fill = Brushes.Transparent,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var label = new TextBlock
            {
                Text = preset.Name,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xC4, 0xBD)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 7, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(icon);
            stack.Children.Add(label);

            var button = new Button
            {
                Style = (Style)FindResource("TileBtn"),
                Content = stack,
                Tag = preset.Id,
                Focusable = true
            };
            button.Click += (_, _) => SelectProvider(preset);
            _tiles.Add(button);
            ProviderHost.Children.Add(button);
        }
        HighlightProvider();
    }

    private static string GlyphFor(string id)
    {
        return id switch
        {
            "openrouter" => "M12,2 A10,10 0 1 0 12,22 A10,10 0 1 0 12,2 Z M2,12 H22 M12,2 C8,6 8,18 12,22 M12,2 C16,6 16,18 12,22",
            "openai" => "M12,7 A5,5 0 1 0 12,17 A5,5 0 1 0 12,7 Z M12,1.5 V4 M12,20 V22.5 M1.5,12 H4 M20,12 H22.5 M4.5,4.5 L6.2,6.2 M17.8,17.8 L19.5,19.5 M19.5,4.5 L17.8,6.2 M6.2,17.8 L4.5,19.5",
            "groq" => "M13,2 L5,13.5 H11 L10,22 L19,10 H12.5 Z",
            "mistral" => "M12,3 L21,8 L12,13 L3,8 Z M6,11.5 L3,13.5 L12,18.5 L21,13.5 L18,11.5",
            "ollama" => "M3,4 H21 V20 H3 Z M6.5,9 L9.5,12 L6.5,15 M11.5,15 H17",
            "custom" => "M8.5,14 A4.5,4.5 0 1 0 8.5,5 A4.5,4.5 0 1 0 8.5,14 Z M12,10 L21,19 M17.5,15.5 L20,18",
            _ => "M12,2 L14,9 L21,12 L14,15 L12,22 L10,15 L3,12 L10,9 Z"
        };
    }

    private void HighlightProvider()
    {
        foreach (var tile in _tiles)
        {
            tile.ApplyTemplate();
            bool selected = (string)tile.Tag == _preset.Id;
            if (tile.Template?.FindName("Bg", tile) is Border bg)
            {
                bg.Background = selected
                    ? new SolidColorBrush(Color.FromRgb(0x33, 0x3A, 0x22))
                    : new SolidColorBrush(Color.FromRgb(0x25, 0x23, 0x26));
                bg.BorderBrush = selected
                    ? new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B))
                    : Brushes.Transparent;
            }
            if (tile.Content is StackPanel stack && stack.Children.Count > 1 && stack.Children[1] is TextBlock label)
                label.Foreground = selected
                    ? new SolidColorBrush(Color.FromRgb(0xE9, 0xF7, 0xB8))
                    : new SolidColorBrush(Color.FromRgb(0xC9, 0xC4, 0xBD));
        }
    }

    private void SelectProvider(ProviderPreset preset)
    {
        _preset = preset;
        HighlightProvider();
        _changingProvider = true;
        BaseBox.Text = preset.BaseUrl;
        ModelBox.Text = preset.DefaultModel;
        _changingProvider = false;
        _credentialEndpoint = BaseBox.Text;
        KeyBox.Clear();
        var savedKey = SecureStore.LoadKey(preset.Id, _credentialEndpoint);
        if (!string.IsNullOrWhiteSpace(savedKey))
            KeyBox.Password = savedKey;
        KeyLinkText.Text = L.T("Где взять ключ", "Where to get a key");
        SetStatus(StatusState.Idle, L.T("Проверьте подключение",
            "Check the connection"));
        if (preset.NeedsKey)
            KeyBox.Focus();
        else
            BaseBox.Focus();
    }

    private void LoadFields()
    {
        _changingProvider = true;
        BaseBox.Text = string.IsNullOrWhiteSpace(_settings.BaseUrl) ? _preset.BaseUrl : _settings.BaseUrl;
        ModelBox.Text = _settings.Model;
        AutoAcceptToggle.IsChecked = _settings.AutoAccept;
        _changingProvider = false;
        _credentialEndpoint = BaseBox.Text;
        var key = SecureStore.LoadKey(_preset.Id, _credentialEndpoint);
        if (!string.IsNullOrWhiteSpace(key))
            KeyBox.Password = key;
        KeyLink.Visibility = string.IsNullOrWhiteSpace(_preset.KeyUrl) ? Visibility.Collapsed : Visibility.Visible;
    }


    private void OnBaseUrlChanged(object sender, TextChangedEventArgs e)
    {
        if (_changingProvider || string.Equals(_credentialEndpoint, BaseBox.Text, StringComparison.Ordinal))
            return;
        _credentialEndpoint = BaseBox.Text;
        KeyBox.Clear();
        var key = SecureStore.LoadKey(_preset.Id, _credentialEndpoint);
        if (!string.IsNullOrWhiteSpace(key))
            KeyBox.Password = key;
    }

    private void SaveFields()
    {
        _settings.Provider = _preset.Id;
        _settings.BaseUrl = BaseBox.Text.Trim();
        _settings.Model = ModelBox.Text.Trim();
        _settings.Lang = L.Lang;
        _settings.AutoAccept = AutoAcceptToggle.IsChecked == true;
    }

    private OpenAiClient MakeClient()
    {
        var client = new OpenAiClient();
        client.Apply(_preset.Id, BaseBox.Text.Trim(), ModelBox.Text.Trim(), KeyBox.Password.Trim());
        return client;
    }

    private enum StatusState
    {
        Idle,
        Working,
        Ok,
        Fail
    }

    private void SetStatus(StatusState state, string text)
    {
        StatusDot.Visibility = Visibility.Visible;
        StatusCheck.Visibility = Visibility.Collapsed;
        StatusCross.Visibility = Visibility.Collapsed;
        StatusDot.BeginAnimation(OpacityProperty, null);
        StatusDot.Opacity = 0.35;

        switch (state)
        {
            case StatusState.Working:
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B));
                StatusDot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(500))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });
                break;
            case StatusState.Ok:
                StatusDot.Visibility = Visibility.Collapsed;
                StatusCheck.Visibility = Visibility.Visible;
                break;
            case StatusState.Fail:
                StatusDot.Visibility = Visibility.Collapsed;
                StatusCross.Visibility = Visibility.Visible;
                break;
        }

        StatusText.Text = text;
        StatusText.Foreground = state == StatusState.Fail
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB4, 0xA0))
            : new SolidColorBrush(Color.FromRgb(0xB8, 0xB2, 0xAA));
    }

    private async Task<bool> ValidateAsync()
    {
        if (_busy)
            return false;
        if (_preset.NeedsKey && string.IsNullOrWhiteSpace(KeyBox.Password))
        {
            SetStatus(StatusState.Fail, L.T("Вставьте API-ключ", "Paste the API key"));
            KeyBox.Focus();
            return false;
        }
        if (string.IsNullOrWhiteSpace(BaseBox.Text))
        {
            SetStatus(StatusState.Fail, L.T("Укажите Base URL", "Enter the Base URL"));
            BaseBox.Focus();
            return false;
        }
        if (string.IsNullOrWhiteSpace(ModelBox.Text))
        {
            SetStatus(StatusState.Fail, L.T("Выберите модель", "Choose a model"));
            ModelBox.Focus();
            return false;
        }

        _busy = true;
        TestBtn.IsEnabled = false;
        ContinueBtn.IsEnabled = false;
        SetStatus(StatusState.Working, L.T("Проверяю ключ…", "Checking the key…"));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            using var client = MakeClient();
            List<string> models = new();
            bool reachable = true;
            try
            {
                models = await client.GetModelsAsync(cts.Token);
            }
            catch (AiException ex) when (ex.Status == 404)
            {
                reachable = false;
            }

            if (models.Count == 0)
            {
                var probe = await client.ChatNonStreamingAsync(new List<ChatMessage>
                {
                    ChatMessage.User("ping")
                }, null, false, cts.Token);
                if (probe.Content.Length == 0 && probe.ToolCalls.Count == 0)
                    throw new AiException(400, "empty response");
            }

            bool tools = await client.ProbeToolsAsync(cts.Token);

            await Dispatcher.InvokeAsync(() =>
            {
                if (ModelBox.Items.Count == 0 && models.Count > 0)
                    ModelBox.ItemsSource = models;
                if (string.IsNullOrWhiteSpace(ModelBox.Text) && models.Count > 0)
                    ModelBox.Text = models.FirstOrDefault(m => m.Contains("flash")) ?? models[0];
            });

            _settings.ToolsSupported = tools;
            SaveFields();
            _settings.Onboarded = true;
            if (!SettingsStore.Save(_settings))
                throw new IOException(L.T("Не удалось сохранить настройки. Старый файл сохранён без изменений.", "Settings could not be saved. The previous file was left unchanged."));
            if (_preset.NeedsKey)
                SecureStore.SaveKey(_preset.Id, BaseBox.Text.Trim(), KeyBox.Password.Trim());
            L.Lang = _settings.Lang;
            Tone.Enabled = _settings.Sound;

            SetStatus(StatusState.Ok, tools
                ? L.T("Готово · Ready", "Ready · Готово")
                : L.T("Только чат: tools недоступны", "Chat only: tools unavailable"));
            await Task.Delay(reachable ? 350 : 200);
            return true;
        }
        catch (ArgumentException ex)
        {
            App.Log(ex);
            SetStatus(StatusState.Fail, L.T("Небезопасный или неверный Base URL", "Invalid or unsafe Base URL"));
            return false;
        }
        catch (AiException ex)
        {
            SetStatus(StatusState.Fail, L.ErrorReason(ex.Status, ex.ProviderMessage) + " · " + ex.Status);
            return false;
        }
        catch (OperationCanceledException)
        {
            SetStatus(StatusState.Fail, L.T("Провайдер не ответил", "Provider did not respond"));
            return false;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            SetStatus(StatusState.Fail, L.T("Проверка не прошла", "Check failed"));
            return false;
        }
        finally
        {
            _busy = false;
            TestBtn.IsEnabled = true;
            ContinueBtn.IsEnabled = true;
        }
    }

    private async void OnTest(object sender, RoutedEventArgs e)
    {
        await ValidateAsync();
    }

    private async void OnContinue(object sender, RoutedEventArgs e)
    {
        if (await ValidateAsync())
            DialogResult = true;
    }

    private async void OnLoadModels(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        _busy = true;
        TestBtn.IsEnabled = false;
        ContinueBtn.IsEnabled = false;
        SetStatus(StatusState.Working, L.T("Загружаю модели…", "Loading models…"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            using var client = MakeClient();
            var models = await client.GetModelsAsync(cts.Token);
            if (models.Count == 0)
            {
                SetStatus(StatusState.Fail, L.T("Список пуст — введите модель вручную", "No models — type one manually"));
                return;
            }
            ModelBox.ItemsSource = models;
            ModelBox.Text = models.FirstOrDefault(m => m == _settings.Model)
                ?? models.FirstOrDefault(m => m.Contains("flash"))
                ?? models[0];
            SetStatus(StatusState.Idle, L.T("Модели загружены", "Models loaded"));
        }
        catch (ArgumentException ex)
        {
            App.Log(ex);
            SetStatus(StatusState.Fail, L.T("Небезопасный или неверный Base URL", "Invalid or unsafe Base URL"));
        }
        catch (AiException ex)
        {
            SetStatus(StatusState.Fail, L.ErrorReason(ex.Status, ex.ProviderMessage) + " · " + ex.Status);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            SetStatus(StatusState.Fail, L.T("Нет связи — введите вручную", "No connection — type manually"));
        }
        finally
        {
            _busy = false;
            TestBtn.IsEnabled = true;
            ContinueBtn.IsEnabled = true;
        }
    }

    private void OnLangRu(object sender, RoutedEventArgs e) => SetLang("ru");
    private void OnLangEn(object sender, RoutedEventArgs e) => SetLang("en");

    private void SetLang(string lang)
    {
        L.Lang = lang;
        _settings.Lang = lang;
        LangRuBtn.Opacity = lang == "ru" ? 1 : 0.45;
        LangEnBtn.Opacity = lang == "en" ? 1 : 0.45;
        BuildTexts();
        SetStatus(StatusState.Idle, L.T("Проверьте подключение",
            "Check the connection"));
        SettingsStore.Save(_settings);
    }

    private void OnOpenKeyPage(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_preset.KeyUrl))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(_preset.KeyUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;
        if (e.OriginalSource is DependencyObject source && FindAncestor<ButtonBase>(source) != null)
            return;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            return;
        }
        if (e.Key == Key.Enter && Keyboard.FocusedElement is not ComboBox)
        {
            e.Handled = true;
            if (await ValidateAsync())
                DialogResult = true;
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        TintModelBox();
    }

    private void TintModelBox()
    {
        ModelBox.ApplyTemplate();
        if (ModelBox.Template.FindName("PART_EditableTextBox", ModelBox) is TextBox box)
        {
            box.Background = Brushes.Transparent;
            box.Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xEF, 0xEA));
            box.CaretBrush = new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B));
            box.BorderThickness = new Thickness(0);
        }
        ModelBox.Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xEF, 0xEA));
    }
}
