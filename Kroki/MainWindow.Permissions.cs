using System.IO;
using System.Diagnostics;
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
    private static readonly TimeSpan ConfirmationWait = TimeSpan.FromMinutes(3);

    private void Announce(string title, string detail, bool attention)
    {
        Tone.Play(attention ? SoundKind.Attention : SoundKind.Finished);
        Notify.Show(title, detail);
    }

    private async Task<bool> ShowPermissionAsync(PermissionRequest request, CancellationToken ct)
    {
        if (_settings.AutoAccept)
            return !ct.IsCancellationRequested;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = ct.Register(() => Dispatcher.BeginInvoke(new Action(() => ResolvePermissionFor(tcs, false))));
        if (ct.IsCancellationRequested)
            return false;

        await Dispatcher.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested)
                tcs.TrySetResult(false);
            else
                BeginPermission(request, tcs);
        });

        try
        {
            return await tcs.Task.WaitAsync(ConfirmationWait, ct);
        }
        catch (TimeoutException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                ResolvePermissionFor(tcs, false);
                _cancelNotice = L.T("нет подтверждения", "no confirmation");
            });
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void BeginPermission(PermissionRequest request, TaskCompletionSource<bool> tcs)
    {
        _permissionTcs = tcs;
        _holdsRequired = request.Destructive ? 2 : 1;
        _holdsDone = 0;
        _holdProgress = 0;
        _holding = false;
        _holdMouseActive = false;
        _holdStartedAt = 0;
        _holdDuration = request.Destructive ? 1.8 : 1.2;

        Motion.Dim(OverlayDim);
        Motion.Show(PermissionOverlay);
        bool shell = request.Kind is ActionKind.ShellRun or ActionKind.TestRun;
        bool web = request.Kind is ActionKind.WebFetch or ActionKind.WebSearch;
        PermissionTitle.Text = request.Title;
        PermissionDetail.Text = request.Detail;
        string kind = request.Destructive ? "bolt" : shell ? "terminal" : web ? "globe" : "code";
        PermKind.Data = Geometry.Parse(Glyphs.PathData(kind));
        PermKindText.Text = request.Destructive
            ? L.T("опасное действие", "destructive action")
            : shell ? L.T("команда", "command")
            : web ? L.T("сеть", "network")
            : L.T("файл", "file");
        PermissionTitle.Foreground = request.Destructive ? new SolidColorBrush(Color.FromRgb(0xC4, 0x38, 0x1C)) : Ink;
        PermCancel.Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x65, 0x5D));

        if (PermArc.Stroke is SolidColorBrush brush)
            PermArc.Stroke = request.Destructive
                ? Coral
                : Lime;
        PermGlyph.Data = Geometry.Parse(request.Destructive
            ? "M13,2 L5,13.5 H11 L10,22 L19,10 H12.5 Z"
            : "M4,12.5 L9.5,18 L20,6.5");
        PermHint.Text = request.Destructive
            ? L.T("удерживайте кольцо дважды", "hold the ring twice")
            : L.T("удерживайте кольцо", "hold the ring");
        UpdateRing(0);
        Announce(L.T("Нужно подтверждение", "Confirmation needed"), request.Title + " · " + request.Detail, true);
    }

    private void OnHoldDown(object sender, MouseButtonEventArgs e)
    {
        if (PermissionOverlay.Visibility != Visibility.Visible)
            return;
        e.Handled = true;
        _holdMouseActive = true;
        BeginHold();
    }

    private void OnHoldUp(object sender, MouseButtonEventArgs e)
    {
        if (!_holdMouseActive)
            return;
        _holdMouseActive = false;
        EndHold();
    }

    private void OnHoldLeave(object sender, MouseEventArgs e)
    {
        if (!_holdMouseActive)
            return;
        _holdMouseActive = false;
        CancelHold();
    }

    private void OnHoldKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Space or Key.Enter) || PermissionOverlay.Visibility != Visibility.Visible || _holding)
            return;
        e.Handled = true;
        _holdMouseActive = false;
        BeginHold();
    }

    private void OnHoldKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Space or Key.Enter) || !_holding || _holdMouseActive)
            return;
        e.Handled = true;
        EndHold();
    }

    private void BeginHold()
    {
        if (_holding)
            return;
        _holding = true;
        _holdStartedAt = Stopwatch.GetTimestamp();
        _holdTimer?.Start();
    }

    private void EndHold()
    {
        _holding = false;
        _holdTimer?.Stop();
        if (_holdProgress < 1)
            CancelHold();
    }

    private void CancelHold()
    {
        _holding = false;
        _holdTimer?.Stop();
        _holdStartedAt = 0;
        _holdProgress = 0;
        UpdateRing(0);
    }

    private void OnHoldTick()
    {
        if (!_holding || _holdStartedAt == 0)
            return;
        _holdProgress = Math.Clamp(Stopwatch.GetElapsedTime(_holdStartedAt).TotalSeconds / _holdDuration, 0, 1);
        if (_holdProgress >= 1)
        {
            _holdProgress = 1;
            UpdateRing(1);
            _holding = false;
            _holdMouseActive = false;
            _holdStartedAt = 0;
            _holdTimer?.Stop();
            _holdsDone++;
            if (_holdsDone >= _holdsRequired)
            {
                ResolvePermission(true);
            }
            else
            {
                _holdProgress = 0;
                UpdateRing(0);
                PermHint.Text = L.T("ещё раз", "again");
            }
            return;
        }
        UpdateRing(_holdProgress);
    }

    private void UpdateRing(double progress)
    {
        if (progress <= 0.002)
        {
            PermArc.Data = null;
            return;
        }
        double angle = Math.Min(359.6, progress * 360);
        var center = new Point(75, 75);
        double radius = 66;
        double rad = (angle - 90) * Math.PI / 180;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
        var figure = new PathFigure { StartPoint = start };
        figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, angle > 180, SweepDirection.Clockwise, true));
        PermArc.Data = new PathGeometry(new[] { figure });
    }

    private void ResolvePermission(bool allow)
    {
        var tcs = _permissionTcs;
        if (tcs != null)
            ResolvePermissionFor(tcs, allow);
    }

    private void ResolvePermissionFor(TaskCompletionSource<bool> tcs, bool allow)
    {
        if (ReferenceEquals(_permissionTcs, tcs))
        {
            _holding = false;
            _holdMouseActive = false;
            _holdStartedAt = 0;
            _holdTimer?.Stop();
            PermissionOverlay.Visibility = Visibility.Collapsed;
            OverlayDim.Visibility = Visibility.Collapsed;
            _permissionTcs = null;
        }

        tcs.TrySetResult(allow);
    }

    private void OnPermCancel(object sender, RoutedEventArgs e) => ResolvePermission(false);
}
