using System.Diagnostics;
using System.Windows;
using Kroki.Core;
using Kroki.Storage;

namespace Kroki;

public partial class MainWindow
{
    private UpdateInfo? _update;

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var update = await Updater.CheckAsync(CancellationToken.None);
            if (update == null)
                return;
            if (string.Equals(update.Tag, _settings.UpdateDismissed, StringComparison.OrdinalIgnoreCase))
                return;

            _update = update;
            UpdateTitle.Text = L.T("Доступно обновление", "Update available");
            UpdateText.Text = L.T(
                $"Вышла версия {update.Tag}. У вас {Updater.CurrentText}.",
                $"Version {update.Tag} is out. You have {Updater.CurrentText}.");
            UpdateGetText.Text = L.T("Скачать", "Download");
            UpdateBanner.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    private void OnUpdateGet(object sender, RoutedEventArgs e) =>
        OpenLink(_update?.Url ?? Updater.LatestReleaseUrl);

    private void OnUpdateDismiss(object sender, RoutedEventArgs e)
    {
        UpdateBanner.Visibility = Visibility.Collapsed;
        if (_update == null)
            return;
        _settings.UpdateDismissed = _update.Tag;
        SettingsStore.Save(_settings);
    }

    private static void OpenLink(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }
}
