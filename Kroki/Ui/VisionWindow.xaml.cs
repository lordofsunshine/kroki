using System.Windows;
using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kroki.Core;
using Kroki.Render;
using Kroki.Storage;
using Kroki.Vision;
using Microsoft.Win32;

namespace Kroki.Ui;

public partial class VisionWindow : Window
{
    private const long MaxFileBytes = 100L * 1024 * 1024;
    private const long MaxPixels = 60_000_000;
    private const long MaxClipboardPixels = 24_000_000;
    private const int PreviewMaxDimension = 3072;
    private readonly Action<VisualAttachment> _attachRequested;
    private BitmapSource? _image;
    private string _fileName = "image";
    private CancellationTokenSource? _operationCts;
    private IReadOnlyList<DisplayInfo> _monitors = Array.Empty<DisplayInfo>();
    private DisplayInfo? _selectedMonitor;
    private bool _busy;
    private bool _ocrSucceeded;
    private bool _closing;

    public VisionWindow(Action<VisualAttachment> attachRequested)
    {
        _attachRequested = attachRequested ?? throw new ArgumentNullException(nameof(attachRequested));
        InitializeComponent();
        HeaderGlyph.Data = Geometry.Parse(Glyphs.PathData("scan"));
        EmptyGlyph.Data = Geometry.Parse(Glyphs.PathData("image"));
        CaptureGlyph.Data = Geometry.Parse(Glyphs.PathData("camera"));
        OpenGlyph.Data = Geometry.Parse(Glyphs.PathData("folder-open"));
        PasteGlyph.Data = Geometry.Parse(Glyphs.PathData("clipboard"));
        OcrGlyph.Data = Geometry.Parse(Glyphs.PathData("scan"));
        CopyGlyph.Data = Geometry.Parse(Glyphs.PathData("copy"));
        SaveGlyph.Data = Geometry.Parse(Glyphs.PathData("download"));
        AttachGlyph.Data = Geometry.Parse(Glyphs.PathData("plus"));
        CloseGlyph.Data = Geometry.Parse(Glyphs.PathData("x"));
        CancelGlyph.Data = Geometry.Parse(Glyphs.PathData("x"));
        MonitorGlyph.Data = Geometry.Parse(Glyphs.PathData("monitor"));
        ApplyLanguage();
        LoadMonitors();
        ApplyMinimalUi();
        SetStatus(L.T("Ожидает изображение", "Waiting for an image"), false);
        Closed += (_, _) =>
        {
            _operationCts?.Cancel();
            _operationCts?.Dispose();
            Owner?.Show();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyMinimalUi();
        Activate();
    }

    private void ApplyLanguage()
    {
        Title = L.T("KROKI · визуальный контекст", "KROKI · visual context");
        TitleText.Text = L.T("ВИЗУАЛЬНЫЙ КОНТЕКСТ", "VISUAL CONTEXT");
        SubtitleText.Text = L.T("ЭКРАН · ИЗОБРАЖЕНИЕ · ЗАПРОС", "SCREEN · IMAGE · REQUEST");
        EmptyTitle.Text = L.T("Добавь изображение", "Add an image");
        EmptyHint.Text = L.T("Сними экран, открой файл или вставь изображение из буфера обмена",
            "Capture the screen, open a file or paste an image from the clipboard");
        OcrTitle.Text = L.T("РАСПОЗНАННЫЙ ТЕКСТ", "EXTRACTED TEXT");
        OcrHint.Text = L.T("Результат OCR можно скопировать или оставить в контексте задачи",
            "Copy the OCR result or keep it alongside the image context");
        AttachText.Text = L.T("Прикрепить", "Attach");
        CaptureButton.ToolTip = L.T("Снять выбранный экран", "Capture selected display");
        OpenButton.ToolTip = L.T("Открыть изображение", "Open image");
        PasteButton.ToolTip = L.T("Вставить изображение из буфера", "Paste image from clipboard");
        OcrButton.ToolTip = L.T("Распознать текст на изображении", "Extract text from image");
        SaveButton.ToolTip = L.T("Сохранить изображение", "Save image");
        CopyOcrButton.ToolTip = L.T("Копировать распознанный текст", "Copy extracted text");
        AttachButton.ToolTip = L.T("Прикрепить к следующему запросу: изображение и распознанный текст будут переданы выбранной модели", "Attach to the next request: the image and extracted text will be sent to the selected model");
        MonitorButton.ToolTip = L.T("Выбрать монитор для захвата", "Choose a display to capture");
        ApplyMinimalUi();
    }

    private void ApplyMinimalUi()
    {
        bool minimal = App.Settings.MinimalUi;
        SubtitleText.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        OcrTitle.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        OcrHint.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        AttachText.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        HeaderTextHost.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        AttachButton.Width = minimal ? 50 : 156;
        AttachButton.Padding = minimal ? new Thickness(0) : new Thickness(18, 0, 18, 0);
        MonitorButton.ToolTip = _selectedMonitor?.Label ?? L.T("Выбрать монитор", "Choose display");
        AutomationProperties.SetName(MonitorButton, L.T("Выбрать монитор для захвата", "Choose display to capture"));
        AutomationProperties.SetName(AttachButton, L.T("Добавить изображение к запросу", "Attach image to request"));
    }

    private void LoadMonitors()
    {
        try
        {
            _monitors = ScreenGrab.GetMonitors();
            _selectedMonitor = _monitors.FirstOrDefault();
            CaptureButton.IsEnabled = _selectedMonitor != null;
            UpdateMonitorButton();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            _monitors = Array.Empty<DisplayInfo>();
            _selectedMonitor = null;
            CaptureButton.IsEnabled = false;
            UpdateMonitorButton();
            SetStatus(L.T("Не удалось получить список экранов", "Could not enumerate displays"), true);
        }
    }

    private void SetStatus(string message, bool error)
    {
        StatusText.Text = message;
        StatusText.ToolTip = message;
        StatusDot.Background = error ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8F, 0x78))
            : _busy ? new SolidColorBrush(Color.FromRgb(0xC9, 0xF5, 0x3B))
            : new SolidColorBrush(Color.FromRgb(0x77, 0x72, 0x7B));
    }

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        CaptureButton.IsEnabled = !busy && _selectedMonitor != null;
        OpenButton.IsEnabled = !busy;
        PasteButton.IsEnabled = !busy;
        OcrButton.IsEnabled = !busy && _image != null;
        SaveButton.IsEnabled = !busy && _image != null;
        AttachButton.IsEnabled = !busy && _image != null;
        MonitorButton.IsEnabled = !busy && _monitors.Count > 0;
        BusyProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(status, false);
        Cursor = busy ? Cursors.Wait : Cursors.Arrow;
    }

    private CancellationTokenSource BeginOperation(string status)
    {
        _operationCts?.Cancel();
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        SetBusy(true, status);
        return _operationCts;
    }

    private void EndOperation(string status, bool error = false)
    {
        SetBusy(false, status);
        SetStatus(status, error);
        _operationCts?.Dispose();
        _operationCts = null;
    }

    private void SetImage(BitmapSource image, string fileName)
    {
        if (image.PixelWidth <= 0 || image.PixelHeight <= 0 || (long)image.PixelWidth * image.PixelHeight > MaxPixels)
            throw new InvalidDataException(L.T("Недопустимый размер изображения", "Invalid image dimensions"));

        _image = ResizeForPreview(image, PreviewMaxDimension);
        _fileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(_fileName))
            _fileName = "image";
        Preview.Source = _image;
        EmptyState.Visibility = Visibility.Collapsed;
        ImageInfo.Visibility = Visibility.Visible;
        ImageInfoText.Text = _image.PixelWidth + " × " + _image.PixelHeight + "  ·  " + _fileName;
        OcrResult.Clear();
        _ocrSucceeded = false;
        OcrButton.IsEnabled = !_busy;
        SaveButton.IsEnabled = !_busy;
        AttachButton.IsEnabled = !_busy;
        SetStatus(L.T("Изображение готово к анализу", "Image ready for analysis"), false);
    }

    private static BitmapSource ResizeForPreview(BitmapSource image, int maxDimension)
    {
        double scale = Math.Min(1.0, maxDimension / (double)Math.Max(image.PixelWidth, image.PixelHeight));
        if (scale >= 1 && image.IsFrozen)
            return image;
        BitmapSource transformed = scale < 1
            ? new TransformedBitmap(image, new ScaleTransform(scale, scale))
            : image;
        var converted = new FormatConvertedBitmap(transformed, PixelFormats.Bgra32, null, 0);
        converted.Freeze();
        return converted;
    }

    private async void OnCapture(object sender, RoutedEventArgs e)
    {
        if (_busy || _selectedMonitor is not DisplayInfo monitor)
            return;

        var cts = BeginOperation(L.T("Захватываю экран…", "Capturing screen…"));
        bool ownHidden = false;
        bool ownerHidden = false;
        try
        {
            Hide();
            ownHidden = true;
            Owner?.Hide();
            ownerHidden = Owner != null;
            await Task.Delay(280, cts.Token);
            var image = await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                var captured = ScreenGrab.Capture(monitor);
                cts.Token.ThrowIfCancellationRequested();
                return captured;
            }, cts.Token);
            SetImage(image, "screen-" + monitor.DeviceName + ".png");
            EndOperation(L.T("Экран захвачен", "Screen captured"));
        }
        catch (OperationCanceledException)
        {
            EndOperation(L.T("Захват отменён", "Capture cancelled"));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            EndOperation(L.T("Не удалось захватить экран", "Screen capture failed") + ": " + ex.Message, true);
        }
        finally
        {
            if (ownHidden && !_closing)
                Show();
            if (ownerHidden && !_closing)
                Owner?.Show();
            if (!_closing)
                Activate();
        }
    }

    private async void OnOpen(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var dialog = new OpenFileDialog
        {
            Title = L.T("Открыть изображение", "Open image"),
            Filter = L.T("Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Все файлы|*.*",
                "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*"),
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var cts = BeginOperation(L.T("Загружаю изображение…", "Loading image…"));
        try
        {
            var loaded = await Task.Run(() => LoadImage(dialog.FileName), cts.Token);
            SetImage(loaded, Path.GetFileName(dialog.FileName));
            EndOperation(L.T("Изображение открыто", "Image opened"));
        }
        catch (OperationCanceledException)
        {
            EndOperation(L.T("Загрузка отменена", "Loading cancelled"));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            EndOperation(L.T("Не удалось открыть изображение", "Could not open image") + ": " + ex.Message, true);
        }
    }

    private static BitmapSource LoadImage(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length <= 0 || info.Length > MaxFileBytes)
            throw new InvalidDataException(L.T("Файл пустой или слишком большой", "File is empty or too large"));

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0)
            throw new InvalidDataException(L.T("Изображение не содержит кадров", "The image has no frames"));
        int width = decoder.Frames[0].PixelWidth;
        int height = decoder.Frames[0].PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
            throw new InvalidDataException(L.T("Недопустимые размеры изображения", "Invalid image dimensions"));

        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        if (width >= height)
            bitmap.DecodePixelWidth = Math.Min(width, PreviewMaxDimension);
        else
            bitmap.DecodePixelHeight = Math.Min(height, PreviewMaxDimension);
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private async void OnPaste(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var cts = BeginOperation(L.T("Получаю изображение из буфера…", "Reading clipboard image…"));
        try
        {
            var image = await ReadClipboardImageAsync(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            SetImage(image, "clipboard.png");
            EndOperation(L.T("Изображение вставлено", "Image pasted"));
        }
        catch (OperationCanceledException)
        {
            EndOperation(L.T("Вставка отменена", "Paste cancelled"));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            EndOperation(L.T("Не удалось вставить изображение", "Could not paste image") + ": " + ex.Message, true);
        }
    }

    internal static Task<BitmapSource> ReadClipboardImageAsync(CancellationToken ct)
    {
        var completion = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                if (!Clipboard.ContainsImage())
                    throw new InvalidDataException(L.T("В буфере нет изображения", "Clipboard does not contain an image"));
                if (!TryGetClipboardImageSize(out int width, out int height))
                    throw new InvalidDataException(L.T(
                        "Не удалось проверить размеры изображения в буфере. Сохраните его в файл и откройте через KROKI.",
                        "The clipboard image dimensions could not be verified. Save it to a file and open it in KROKI."));
                if (width <= 0 || height <= 0 || (long)width * height > MaxClipboardPixels)
                    throw new InvalidDataException(L.T("Изображение из буфера слишком большое (максимум 24 Мп)", "Clipboard image is too large (24 MP maximum)"));

                var image = Clipboard.GetImage();
                if (image == null)
                    throw new InvalidDataException(L.T("Не удалось прочитать изображение из буфера", "Could not read clipboard image"));
                if (image.CanFreeze)
                    image.Freeze();
                ct.ThrowIfCancellationRequested();
                completion.TrySetResult(image);
            }
            catch (OperationCanceledException)
            {
                completion.TrySetCanceled(ct);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "KROKI clipboard decoder"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static bool TryGetClipboardImageSize(out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            byte[] headerBytes;
            object? dibData = Clipboard.GetData(DataFormats.Dib);
            if (dibData is byte[] bytes)
            {
                if (bytes.Length < 40)
                    return false;
                headerBytes = bytes.AsSpan(0, 40).ToArray();
            }
            else if (dibData is System.IO.Stream dib)
            {
                if (dib.CanSeek)
                    dib.Position = 0;
                Span<byte> buffer = stackalloc byte[40];
                int total = 0;
                while (total < buffer.Length)
                {
                    int read = dib.Read(buffer[total..]);
                    if (read == 0)
                        return false;
                    total += read;
                }
                headerBytes = buffer.ToArray();
            }
            else
            {
                return false;
            }

            var header = headerBytes.AsSpan();
            int headerSize = BitConverter.ToInt32(header[..4]);
            int rawWidth = BitConverter.ToInt32(header.Slice(4, 4));
            int rawHeight = BitConverter.ToInt32(header.Slice(8, 4));
            if (headerSize < 40 || rawWidth == 0 || rawHeight == 0)
                return false;
            long absHeight = Math.Abs((long)rawHeight);
            if (rawWidth < 0 || absHeight > int.MaxValue)
                return false;
            width = rawWidth;
            height = (int)absHeight;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async void OnOcr(object sender, RoutedEventArgs e)
    {
        if (_busy || _image == null)
            return;

        var cts = BeginOperation(L.T("Распознаю текст…", "Extracting text…"));
        try
        {
            var source = _image;
            var result = await Task.Run(() => Ocr.ReadAsync(source, cts.Token), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            OcrResult.Text = result.Ok ? result.Text : result.Error;
            _ocrSucceeded = result.Ok && !string.IsNullOrWhiteSpace(result.Text);
            EndOperation(result.Ok
                ? L.T("Текст распознан", "Text extracted")
                : L.T("OCR недоступен", "OCR unavailable"), !result.Ok);
        }
        catch (OperationCanceledException)
        {
            EndOperation(L.T("Распознавание отменено", "Extraction cancelled"));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            EndOperation(L.T("Ошибка OCR", "OCR error") + ": " + ex.Message, true);
        }
    }

    private void OnCopyOcr(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(OcrResult.Text))
            return;
        try
        {
            Clipboard.SetText(OcrResult.Text);
            SetStatus(L.T("Текст скопирован", "Text copied"), false);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            SetStatus(L.T("Не удалось скопировать текст", "Could not copy text"), true);
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_image == null || _busy)
            return;
        var dialog = new SaveFileDialog
        {
            Title = L.T("Сохранить изображение", "Save image"),
            Filter = "PNG|*.png",
            FileName = Path.GetFileNameWithoutExtension(_fileName) + ".png",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var source = _image;
        var cts = BeginOperation(L.T("Сохраняю изображение…", "Saving image…"));
        try
        {
            await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                using var memory = new MemoryStream();
                encoder.Save(memory);
                cts.Token.ThrowIfCancellationRequested();
                AtomicFile.WriteAllBytes(dialog.FileName, memory.ToArray());
            }, cts.Token);
            EndOperation(L.T("Изображение сохранено", "Image saved"));
        }
        catch (OperationCanceledException)
        {
            EndOperation(L.T("Сохранение отменено", "Save cancelled"));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            EndOperation(L.T("Не удалось сохранить изображение", "Could not save image") + ": " + ex.Message, true);
        }
    }

    private async void OnAttach(object sender, RoutedEventArgs e)
    {
        if (_image == null || _busy)
            return;

        var source = _image;
        string fileName = _fileName;
        string? extractedText = _ocrSucceeded ? OcrResult.Text : null;
        var cts = BeginOperation(L.T("Подготавливаю вложение…", "Preparing attachment…"));
        try
        {
            var attachment = await Task.Run(
                () => VisualAttachmentFactory.Create(source, fileName, extractedText), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            _attachRequested(attachment);
            EndOperation(L.T("Изображение прикреплено к запросу", "Image attached to request"));
            Close();
        }
        catch (OperationCanceledException)
        {
            EndOperation(L.T("Подготовка отменена", "Preparation cancelled"));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            EndOperation(L.T("Не удалось прикрепить изображение", "Could not attach image") + ": " + ex.Message, true);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _operationCts?.Cancel();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnChooseMonitor(object sender, RoutedEventArgs e)
    {
        if (_busy || _monitors.Count == 0)
            return;

        var menu = new ContextMenu
        {
            PlacementTarget = MonitorButton,
            Placement = PlacementMode.Bottom
        };
        foreach (var monitor in _monitors)
        {
            var item = new MenuItem
            {
                Header = monitor.Label,
                IsCheckable = true,
                IsChecked = Equals(_selectedMonitor, monitor)
            };
            item.Click += (_, _) =>
            {
                _selectedMonitor = monitor;
                UpdateMonitorButton();
                CaptureButton.IsEnabled = !_busy;
            };
            menu.Items.Add(item);
        }
        MonitorButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void UpdateMonitorButton()
    {
        var label = _selectedMonitor?.Label ?? L.T("Нет доступных экранов", "No displays available");
        MonitorButton.ToolTip = label;
        AutomationProperties.SetName(MonitorButton, L.T("Монитор для захвата: ", "Capture display: ") + label);
        MonitorButton.IsEnabled = !_busy && _selectedMonitor != null;
        CaptureButton.IsEnabled = !_busy && _selectedMonitor != null;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            OnPaste(this, new RoutedEventArgs());
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_busy)
                _operationCts?.Cancel();
            else
                Close();
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        _operationCts?.Cancel();
    }
}
