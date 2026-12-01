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
using Kroki.Vision;
using Kroki.Ui;
using Path = System.Windows.Shapes.Path;

namespace Kroki;

public partial class MainWindow
{
    private VisualAttachment? _pendingVisualAttachment;
    private string _cancelNotice = "";

    private void AttachVisual(VisualAttachment attachment)
    {
        _pendingVisualAttachment = attachment;
        AttachmentThumb.Source = attachment.Preview;
        AttachmentBadge.Visibility = Visibility.Visible;
        AttachmentBadge.ToolTip = attachment.FileName + " · " + attachment.Width + " × " + attachment.Height;
        Input.Focus();
    }

    private void OnRemoveAttachment(object sender, RoutedEventArgs e)
    {
        _pendingVisualAttachment = null;
        AttachmentThumb.Source = null;
        AttachmentBadge.Visibility = Visibility.Collapsed;
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            _ = SendAsync();
        }
    }

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control || !Clipboard.ContainsImage())
            return;
        e.Handled = true;
        _ = PasteClipboardImageAsync();
    }

    private async Task PasteClipboardImageAsync()
    {
        try
        {
            var image = await VisionWindow.ReadClipboardImageAsync(CancellationToken.None);
            AttachVisual(VisualAttachmentFactory.Create(image, "clipboard.png"));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            AddStatusPanel(ActionKind.Error, L.T("вставка", "paste"),
                L.T("не удалось вставить изображение из буфера", "could not paste the clipboard image"),
                ActionStatus.Failed, ex.Message);
        }
    }

    private async void OnSend(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            StopRun();
            return;
        }
        await SendAsync();
    }

    private async Task SendAsync()
    {
        if (_busy)
            return;
        if (!_clientConfigured)
        {
            AddStatusPanel(ActionKind.Error, L.T("провайдер", "provider"),
                L.T("сначала проверьте настройки подключения", "check the connection settings first"),
                ActionStatus.Failed);
            return;
        }
        var prompt = Input.Text.Trim();
        var attachment = _pendingVisualAttachment;
        if (prompt.Length == 0 && attachment == null)
            return;
        if (prompt.Length == 0)
            prompt = L.T("Проанализируй прикреплённое изображение", "Analyze the attached image");

        Used("send");
        Input.Clear();
        _pendingVisualAttachment = null;
        AttachmentThumb.Source = null;
        AttachmentBadge.Visibility = Visibility.Collapsed;
        SetBusy(true);
        EnsureChat(prompt);
        BeginTurn(prompt);
        _cts = new CancellationTokenSource();
        _cancelNotice = "";
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(240));
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, deadline.Token);

        try
        {
            await AnimateSendAsync();
            var runner = new AgentRunner(_client, _settings)
            {
                Emit = ev => Dispatcher.BeginInvoke(new Action(() => OnAgentEvent(ev))),
                Permission = ShowPermissionAsync,
                Ask = ShowChoiceAsync,
                Memory = _conversation
            };
            var plan = await Task.Run(
                () => runner.RunAsync(prompt, _askMode ? null : _workshop, run.Token, attachment),
                run.Token);
            ShowAnswer(plan);
            ApplyRequestIcons(plan);
            AddStatusPanel(ActionKind.Finish, L.T("готово", "done"),
                L.T("результат в стопке", "result in the stack"), ActionStatus.Done);
            Announce(L.T("Задача завершена", "Task complete"),
                string.IsNullOrWhiteSpace(plan.Title) ? L.T("результат готов", "the result is ready") : plan.Title, false);
            if (!await SaveTurnAsync(new ChatTurn
            {
                Date = DateTime.UtcNow,
                Prompt = prompt,
                HasImage = attachment != null,
                Plan = plan
            }))
            {
                AddStatusPanel(ActionKind.Error,
                    L.T("чат", "chat"),
                    L.T("не удалось сохранить чат", "could not save the chat"),
                    ActionStatus.Failed);
            }
            App.SaveSettings();
        }
        catch (OperationCanceledException)
        {
            bool expired = deadline.IsCancellationRequested && !_cts.IsCancellationRequested;
            string label = expired
                ? L.T("время вышло", "timed out")
                : _cancelNotice.Length > 0 ? _cancelNotice : L.T("остановлено", "stopped");
            AddStatusPanel(ActionKind.Error, label,
                expired ? L.T("модель или команда не ответили вовремя", "the model or command did not answer in time") : "",
                ActionStatus.Denied);
            if (expired || _cancelNotice.Length > 0)
                Announce(L.T("Задача прервана", "Task interrupted"), label, false);
        }
        catch (BudgetExceededException)
        {
            AddStatusPanel(ActionKind.Error, L.T("бюджет", "budget"),
                L.T("лимит исчерпан", "limit reached"), ActionStatus.Failed);
            Announce(L.T("Задача прервана", "Task interrupted"), L.T("лимит исчерпан", "limit reached"), false);
        }
        catch (AiException ex) when (attachment != null && (ex.Status is 400 or 415 or 422))
        {
            App.Log(ex);
            var message = L.T(
                "Выбранная модель или endpoint не принимает изображения. Выберите модель с поддержкой изображений или отправьте запрос без вложения.",
                "The selected model or endpoint does not accept images. Choose an image-capable model or send the request without the attachment.");
            AddStatusPanel(ActionKind.Error, L.T("изображение не принято", "image not accepted"), message,
                ActionStatus.Failed, ex.ProviderMessage);
            Announce(L.T("Задача завершена с ошибкой", "Task failed"), message, false);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            AddStatusPanel(ActionKind.Error, L.HumanError(ex), "", ActionStatus.Failed);
            Announce(L.T("Задача завершена с ошибкой", "Task failed"), L.HumanError(ex), false);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
            UpdateParams();
        }
    }

    private void StopRun()
    {
        _cts?.Cancel();
        FlashCoral();
    }

    private async Task AnimateSendAsync()
    {
        try
        {
            var plane = new Path
            {
                Data = Geometry.Parse("M3,2 L21,10 L3,18 L6.5,10 Z M6.5,10 H21"),
                Width = 26,
                Height = 26,
                Stretch = Stretch.Uniform,
                Stroke = Ink,
                StrokeThickness = 2,
                Fill = Brushes.Transparent
            };
            var start = InputBar.TranslatePoint(new Point(InputBar.ActualWidth - 40, 34), FlightCanvas);
            var end = new Point(FlightCanvas.ActualWidth * 0.5, 96);
            Canvas.SetLeft(plane, start.X);
            Canvas.SetTop(plane, start.Y);
            FlightCanvas.Children.Add(plane);

            var transform = new TranslateTransform();
            plane.RenderTransform = transform;
            var duration = TimeSpan.FromMilliseconds(320);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            transform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, end.X - start.X, duration) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, end.Y - start.Y, duration) { EasingFunction = ease });
            plane.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, duration));

            InputBar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.7, TimeSpan.FromMilliseconds(150))
            {
                AutoReverse = true
            });
            await Task.Delay(340);
            FlightCanvas.Children.Remove(plane);
            InputBar.BeginAnimation(OpacityProperty, null);
            InputBar.Opacity = 1;
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    private void FlashCoral()
    {
        var animation = new DoubleAnimation(0.34, 0, TimeSpan.FromMilliseconds(600))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        Flash.BeginAnimation(OpacityProperty, animation);
    }
}
