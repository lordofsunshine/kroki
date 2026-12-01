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
    private int _workshopPreviewVersion;

    private void OnAskMode(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        Used("ask");
        _askMode = true;
        SetModeVisuals();
        BuildTracker();
        Input.Focus();
    }

    private void OnAgentMode(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        Used("agent");
        if (_workshop == null)
        {
            OnAttachWorkshop(sender, e);
            if (_workshop == null)
                return;
        }
        _askMode = false;
        SetModeVisuals();
        BuildTracker();
        Input.Focus();
    }

    private void SetModeVisuals()
    {
        var lime = (Brush)FindResource("LimeGradient");
        AskBtn.Background = _askMode ? lime : Brushes.Transparent;
        AgentBtn.Background = _askMode ? Brushes.Transparent : lime;
        var muted = new SolidColorBrush(Color.FromRgb(0x5C, 0x57, 0x52));
        AskGlyph.Stroke = _askMode ? Ink : muted;
        AgentGlyph.Stroke = _askMode ? muted : Ink;
        RailAskTile.Background = _askMode ? lime : new SolidColorBrush(Color.FromRgb(0x2C, 0x29, 0x2D));
        RailAskIcon.Stroke = _askMode ? Ink : new SolidColorBrush(Color.FromRgb(0xC9, 0xC4, 0xBD));
    }

    private void OnAttachWorkshop(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        Used("workshop");
        var dialog = new OpenFolderDialog
        {
            Title = L.T("Выберите папку проекта", "Choose the workshop folder")
        };
        if (dialog.ShowDialog(this) != true || !Directory.Exists(dialog.FolderName))
            return;

        try
        {
            string path = Sandbox.Root(dialog.FolderName);
            if (!IsAllowedWorkspace(path))
            {
                MessageBox.Show(this,
                    L.T("Выберите папку проекта, а не корень диска или системную папку.",
                        "Choose a project folder, not a drive root or a system folder."),
                    "KROKI", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SetWorkshop(path, true);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            MessageBox.Show(this, L.T("Не удалось проверить папку.", "The folder could not be validated."),
                "KROKI", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ClearWorkshopSelection()
    {
        _workshop = null;
        _settings.LastWorkshop = "";
        _askMode = true;
        UpdateWorkshopCard();
        SetModeVisuals();
        App.SaveSettings();
    }

    private void SetWorkshop(string path, bool switchMode)
    {
        if (_busy)
            throw new InvalidOperationException("The workspace cannot be changed while the agent is running.");
        path = Sandbox.Root(path);
        if (!IsAllowedWorkspace(path))
            throw new SandboxException("workspace is a protected system location");
        _workshop = path;
        _settings.LastWorkshop = path;
        if (switchMode)
            _askMode = false;
        UpdateWorkshopCard();
        SetModeVisuals();
        UpdateTexts();
        if (!_busy && _answer == null)
            BuildTracker();
        App.SaveSettings();
    }

    private async void UpdateWorkshopCard()
    {
        int version = ++_workshopPreviewVersion;
        string? workspace = _workshop;
        FolderPreview.Children.Clear();
        if (string.IsNullOrWhiteSpace(workspace))
        {
            WorkshopName.Text = "—";
            for (int i = 0; i < 4; i++)
                FolderPreview.Children.Add(PlaceholderTile(i));
            return;
        }

        WorkshopName.Text = new DirectoryInfo(workspace).Name;
        for (int i = 0; i < 4; i++)
            FolderPreview.Children.Add(PlaceholderTile(i));
        try
        {
            var entries = await Task.Run(() =>
            {
                var comparer = Comparer<(bool IsDirectory, string Name, string Path)>.Create((left, right) =>
                {
                    int directoryOrder = right.IsDirectory.CompareTo(left.IsDirectory);
                    if (directoryOrder != 0)
                        return directoryOrder;
                    int nameOrder = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
                    return nameOrder != 0 ? nameOrder : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
                });
                var selected = new SortedSet<(bool IsDirectory, string Name, string Path)>(comparer);
                foreach (string path in Directory.EnumerateFileSystemEntries(workspace))
                {
                    if (System.IO.Path.GetFileName(path).Equals(".kroki", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        var info = new FileInfo(path);
                        selected.Add((info.Attributes.HasFlag(FileAttributes.Directory), info.Name, path));
                        if (selected.Count > 4)
                            selected.Remove(selected.Max);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
                return selected.Select(entry => entry.Path).ToList();
            });
            if (version != _workshopPreviewVersion || !string.Equals(workspace, _workshop, StringComparison.OrdinalIgnoreCase))
                return;

            FolderPreview.Children.Clear();
            int index = 0;
            foreach (var entry in entries)
                FolderPreview.Children.Add(FileTile(entry, index++));
            if (entries.Count == 0)
                FolderPreview.Children.Add(PlaceholderTile(0));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            if (version != _workshopPreviewVersion)
                return;
            FolderPreview.Children.Clear();
            FolderPreview.Children.Add(PlaceholderTile(0));
        }
    }

    private Border PlaceholderTile(int index)
    {
        var tile = new Border
        {
            Width = 68,
            Height = 82,
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new LinearGradientBrush(
                Color.FromRgb(0x3A, 0x37, 0x3C), Color.FromRgb(0x2A, 0x28, 0x2B), 90),
            Opacity = 0.7 - index * 0.08
        };
        return tile;
    }

    private Border FileTile(string path, int index)
    {
        bool isDir = Directory.Exists(path);
        var tile = new Border
        {
            Width = 68,
            Height = 82,
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new LinearGradientBrush(
                Color.FromRgb(0xB8, 0xB1, 0xB5), Color.FromRgb(0x8A, 0x84, 0x8B), 90)
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var icon = new Path
        {
            Data = Geometry.Parse(isDir
                ? "M3,8 V6 A2,2 0 0 1 5,4 H9.5 L11.5,6 H19 A2,2 0 0 1 21,8 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 Z"
                : "M6,2 H14 L19,7 V22 H6 Z M14,2 V7 H19"),
            Width = 24,
            Height = 24,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0x4E, 0x4B, 0x52)),
            StrokeThickness = 1.8,
            Fill = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var name = new TextBlock
        {
            Text = System.IO.Path.GetFileName(path),
            FontSize = 8.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x3B, 0x38, 0x3E)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(4, 6, 4, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 60
        };
        stack.Children.Add(icon);
        stack.Children.Add(name);
        tile.Child = stack;
        return tile;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (_busy || !e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] items || items.Length == 0)
            return;

        string path = items[0];
        if (File.Exists(path))
            path = System.IO.Path.GetDirectoryName(path) ?? "";
        if (!Directory.Exists(path))
            return;

        try
        {
            path = Sandbox.Root(path);
            if (!IsAllowedWorkspace(path))
            {
                MessageBox.Show(this,
                    L.T("Выберите папку проекта, а не корень диска или системную папку.",
                        "Choose a project folder, not a drive root or a system folder."),
                    "KROKI", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string message = L.T("Подключить эту папку как рабочий проект?\n\n", "Use this folder as the workspace?\n\n") + path;
            if (MessageBox.Show(this, message, "KROKI", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                SetWorkshop(path, true);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            MessageBox.Show(this, L.T("Не удалось проверить папку.", "The folder could not be validated."),
                "KROKI", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static bool IsAllowedWorkspace(string path)
    {
        string full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        string root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetPathRoot(full) ?? "");
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return false;

        string profile = System.IO.Path.TrimEndingDirectorySeparator(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string? profileContainer = System.IO.Directory.GetParent(profile)?.FullName;
        if (string.Equals(full, profile, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(profileContainer) &&
             string.Equals(full, System.IO.Path.TrimEndingDirectorySeparator(profileContainer), StringComparison.OrdinalIgnoreCase)))
            return false;

        if (!string.IsNullOrWhiteSpace(profileContainer) && System.IO.Directory.Exists(profileContainer))
        {
            foreach (string sibling in System.IO.Directory.EnumerateDirectories(profileContainer))
            {
                if (!string.Equals(System.IO.Path.TrimEndingDirectorySeparator(sibling), profile, StringComparison.OrdinalIgnoreCase) &&
                    IsSameOrChild(full, System.IO.Path.GetFullPath(sibling)))
                    return false;
            }
        }

        var protectedPaths = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        }.Where(value => !string.IsNullOrWhiteSpace(value));

        return !protectedPaths.Any(value => IsSameOrChild(full, System.IO.Path.GetFullPath(value)));
    }

    private static bool IsSameOrChild(string path, string parent)
    {
        string normalizedPath = System.IO.Path.TrimEndingDirectorySeparator(path);
        string normalizedParent = System.IO.Path.TrimEndingDirectorySeparator(parent);
        return string.Equals(normalizedPath, normalizedParent, StringComparison.OrdinalIgnoreCase) ||
               normalizedPath.StartsWith(normalizedParent + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
