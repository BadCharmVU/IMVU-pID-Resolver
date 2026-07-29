using System.Windows;
using System.Windows.Threading;

namespace IMVUpIDResolver;

public partial class MainWindow
{
    private const bool ShowUpdateButtonWhenUpToDate = true;

    private ButtonGlowAnimator? _updateGlow;
    private UpdateCheckResult? _lastUpdateCheck;
    private bool _updateInProgress;
    private DispatcherTimer? _updatePollTimer;
    private CancellationTokenSource? _updateCts;

    private ButtonGlowAnimator UpdateGlow => _updateGlow ??= new ButtonGlowAnimator(UpdateBtn);

    private void InitAutoUpdateUi()
    {
        Title = AppVersion.WindowTitle;

        if (AppVersion.IsDevBuild)
        {
            SetUpdateButtonState(UpdateUiState.Dev);
            return;
        }

        SetUpdateButtonState(UpdateUiState.UpToDate);
        _ = CheckForUpdatesAsync(manual: false);
        StartUpdatePollTimer();
    }

    private void StartUpdatePollTimer()
    {
        _updatePollTimer?.Stop();
        _updatePollTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(4) };
        _updatePollTimer.Tick += (_, _) => _ = CheckForUpdatesAsync(manual: false);
        _updatePollTimer.Start();
    }

    private enum UpdateUiState
    {
        Checking,
        UpToDate,
        Available,
        Updating,
        Error,
        Dev
    }

    private void SetUpdateButtonState(UpdateUiState state, string? detail = null)
    {
        if (UpdateBtn == null) return;

        void apply()
        {
            bool show = ShowUpdateButtonWhenUpToDate
                || state == UpdateUiState.Available
                || state == UpdateUiState.Updating
                || state == UpdateUiState.Dev;
            UpdateBtn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

            switch (state)
            {
                case UpdateUiState.Checking:
                    UpdateBtn.Content = $"{AppVersion.ShortLabel} - Checking…";
                    UpdateBtn.IsEnabled = false;
                    UpdateGlow.Stop();
                    break;
                case UpdateUiState.UpToDate:
                    UpdateBtn.Content = $"{AppVersion.ShortLabel} - Up To Date";
                    UpdateBtn.IsEnabled = true;
                    UpdateBtn.ToolTip = "Click to check for updates";
                    UpdateGlow.Stop();
                    break;
                case UpdateUiState.Dev:
                    UpdateBtn.Content = $"{AppVersion.ShortLabel} - Dev build";
                    UpdateBtn.IsEnabled = true;
                    UpdateBtn.ToolTip =
                        "Local development build (bin\\Release\\...).\n" +
                        "Click opens the GitHub releases page.\n" +
                        "Auto-install applies to packaged/installed builds.";
                    UpdateGlow.Stop();
                    break;
                case UpdateUiState.Available:
                    string remote = AppVersion.FormatLabel(_lastUpdateCheck?.RemoteVersion);
                    bool ready = _lastUpdateCheck?.CanDownload == true;
                    UpdateBtn.Content = ready
                        ? $"{AppVersion.ShortLabel} → {remote} Update"
                        : $"{AppVersion.ShortLabel} → {remote}";
                    UpdateBtn.IsEnabled = true;
                    UpdateBtn.ToolTip = ready
                        ? (_lastUpdateCheck?.ReleaseNotes ?? "Click to download and apply update")
                        : "Newer release found — click to open releases page";
                    UpdateGlow.SetActive(true);
                    break;
                case UpdateUiState.Updating:
                    UpdateBtn.Content = "Updating…";
                    UpdateBtn.IsEnabled = false;
                    UpdateGlow.SetActive(true);
                    break;
                case UpdateUiState.Error:
                    UpdateBtn.Content = $"{AppVersion.ShortLabel} - Check Failed";
                    UpdateBtn.IsEnabled = true;
                    UpdateBtn.ToolTip = detail;
                    UpdateGlow.Stop();
                    break;
            }
        }

        if (Dispatcher.CheckAccess()) apply();
        else Dispatcher.BeginInvoke(apply);
    }

    private async void UpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_updateInProgress) return;

        if (AppVersion.IsDevBuild)
        {
            UpdateService.OpenReleasesPage();
            FooterText.Text = "Opened releases page (dev build)";
            return;
        }

        if (_lastUpdateCheck?.UpdateAvailable == true && _lastUpdateCheck.CanDownload)
        {
            await ApplyUpdateAsync();
            return;
        }

        if (_lastUpdateCheck?.UpdateAvailable == true)
        {
            UpdateService.OpenReleasesPage();
            return;
        }

        await CheckForUpdatesAsync(manual: true);
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateInProgress) return;
        if (AppVersion.IsDevBuild)
        {
            SetUpdateButtonState(UpdateUiState.Dev);
            return;
        }

        try
        {
            _updateCts?.Cancel();
            _updateCts = new CancellationTokenSource();
            var ct = _updateCts.Token;

            SetUpdateButtonState(UpdateUiState.Checking);
            var result = await UpdateService.CheckForUpdateAsync(ct);
            _lastUpdateCheck = result;

            if (!string.IsNullOrEmpty(result.Error) && result.RemoteVersion == null)
            {
                if (manual)
                {
                    DetailText.Text = "Update check: " + result.Error;
                    FooterText.Text = "Update check failed";
                }
                SetUpdateButtonState(UpdateUiState.Error, result.Error);
                return;
            }

            if (result.UpdateAvailable)
            {
                if (manual)
                    DetailText.Text = $"Update available: {AppVersion.ShortLabel} → {AppVersion.FormatLabel(result.RemoteVersion)}";
                SetUpdateButtonState(UpdateUiState.Available);
            }
            else
            {
                if (manual)
                {
                    DetailText.Text = $"{AppVersion.ShortLabel} is up to date.";
                    FooterText.Text = "Up to date";
                }
                SetUpdateButtonState(UpdateUiState.UpToDate);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SetUpdateButtonState(UpdateUiState.Error, ex.Message);
            if (manual) FooterText.Text = "Update check failed";
        }
    }

    private async Task ApplyUpdateAsync()
    {
        if (_lastUpdateCheck == null ||
            !_lastUpdateCheck.CanDownload ||
            string.IsNullOrEmpty(_lastUpdateCheck.DownloadUrl))
        {
            UpdateService.OpenReleasesPage();
            return;
        }

        _updateInProgress = true;
        SetUpdateButtonState(UpdateUiState.Updating);

        try
        {
            _updateCts?.Cancel();
            _updateCts = new CancellationTokenSource();
            var ct = _updateCts.Token;

            var progress = new Progress<string>(msg =>
            {
                DetailText.Text = msg;
                FooterText.Text = msg;
            });

            var dl = await UpdateService.DownloadUpdateAsync(_lastUpdateCheck.DownloadUrl, progress, ct);
            if (string.IsNullOrEmpty(dl.Path))
            {
                DetailText.Text = dl.Error ?? "Update download failed.";
                SetUpdateButtonState(UpdateUiState.Available);
                return;
            }

            if (!UpdateService.TryScheduleApplyAndRestart(dl.Path, out string? err))
            {
                DetailText.Text = "Update apply: " + (err ?? "unknown error");
                SetUpdateButtonState(UpdateUiState.Available);
                return;
            }

            DetailText.Text = "Update ready — restarting…";
            await Task.Delay(300);
            Application.Current.Shutdown();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            DetailText.Text = "Update failed: " + ex.Message;
            SetUpdateButtonState(UpdateUiState.Available);
        }
        finally
        {
            _updateInProgress = false;
        }
    }
}
