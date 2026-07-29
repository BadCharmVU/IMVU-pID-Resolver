using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using IMVUpIDResolver.Models;
using IMVUpIDResolver.Services;
using Microsoft.Win32;

namespace IMVUpIDResolver;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<DerivedProduct> _rows = new();
    private CancellationTokenSource? _cts;
    private Storyboard? _pulseStoryboard;
    private ScanMode _mode = ScanMode.FindFirstParent;
    private string _lastCsv = "";
    private string _lastStartPid = "";
    private string? _lastCopiedFromGrid;
    private bool _suppressGridCopy;
    private bool _canOfferExtendedScan;
    private bool _layoutReady;

    public MainWindow()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = _rows;
        SetupPulseAnimation();
        ApplyModeUi();
        InitAutoUpdateUi();
    }

    // Column header (32) + 3 data rows (90) + 1px borders ≈ 124. Keep in sync with XAML MinHeight.
    private const double ResultsMinContentHeight = 32 + 30 * 3 + 2;

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var state = UiLayoutStore.Load();
        UiLayoutStore.ApplyToWindow(this, ResultsRowDef, state);
        ResultsRowDef.MinHeight = ResultsMinContentHeight;
        ResultsBorder.MinHeight = ResultsMinContentHeight;
        _layoutReady = true;
        Title = AppVersion.WindowTitle;
        // After first layout pass, lock window min height so Auto sections cannot be clipped away.
        Dispatcher.BeginInvoke(new Action(EnforceMinWindowHeight), DispatcherPriority.Loaded);
        PidInput.Focus();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_layoutReady) return;
        // Recompute if chrome / DPI / section sizes change.
        if (e.HeightChanged || e.WidthChanged)
            EnforceMinWindowHeight();
    }

    /// <summary>
    /// Window cannot shrink below: all fixed sections fully visible + results min (header+3 rows) + footer.
    /// </summary>
    private void EnforceMinWindowHeight()
    {
        if (!IsLoaded || RootGrid == null) return;

        // Non-client chrome (title bar, borders)
        var chrome = ActualHeight - RootGrid.ActualHeight;
        if (double.IsNaN(chrome) || chrome < 0 || chrome > 120)
            chrome = SystemParameters.WindowCaptionHeight + SystemParameters.ResizeFrameHorizontalBorderHeight * 2 + 8;

        double FixedSectionHeight(FrameworkElement el)
        {
            if (el == null) return 0;
            var h = el.ActualHeight;
            if (h <= 0) h = el.DesiredSize.Height;
            return h + el.Margin.Top + el.Margin.Bottom;
        }

        var fixedParts =
            FixedSectionHeight(HeaderPanel) +
            FixedSectionHeight(ModeSection) +
            FixedSectionHeight(InputSection) +
            FixedSectionHeight(StatusSection) +
            FixedSectionHeight(ListSection) +
            FixedSectionHeight(FooterBorder);

        var rootPad = RootGrid.Margin.Top + RootGrid.Margin.Bottom;
        var resultsMin = Math.Max(ResultsRowDef.MinHeight, ResultsMinContentHeight);
        var needed = chrome + rootPad + fixedParts + resultsMin;

        // Floor so first frames before measure still cannot go tiny
        needed = Math.Max(needed, 760);

        if (Math.Abs(MinHeight - needed) > 0.5)
            MinHeight = needed;

        // If current height is below new min (e.g. restored layout), bump it.
        if (WindowState == WindowState.Normal && Height < MinHeight)
            Height = MinHeight;
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_layoutReady) return;
        UiLayoutStore.Save(UiLayoutStore.Capture(this, ResultsRowDef));
    }

    private void SetupPulseAnimation()
    {
        var anim = new ColorAnimation
        {
            From = Color.FromRgb(0x4A, 0x4A, 0x6A),
            To = Color.FromRgb(0x9A, 0x9A, 0xFF),
            Duration = TimeSpan.FromMilliseconds(700),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        };
        _pulseStoryboard = new Storyboard();
        _pulseStoryboard.Children.Add(anim);
        Storyboard.SetTarget(anim, PulseDot);
        Storyboard.SetTargetProperty(anim, new PropertyPath("(Shape.Fill).(SolidColorBrush.Color)"));
        PulseDot.Fill = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x6A));
    }

    private void ModeParentButton_Click(object sender, RoutedEventArgs e)
    {
        if (CancelButton.IsEnabled) return;
        _mode = ScanMode.FindFirstParent;
        ApplyModeUi();
    }

    private void ModeTreeButton_Click(object sender, RoutedEventArgs e)
    {
        if (CancelButton.IsEnabled) return;
        _mode = ScanMode.ScanDerivationTree;
        ApplyModeUi();
    }

    private void ApplyModeUi()
    {
        var parentSelected = _mode == ScanMode.FindFirstParent;

        ModeParentButton.Background = new SolidColorBrush(
            parentSelected ? Color.FromRgb(0x3D, 0x3D, 0x7A) : Color.FromRgb(0x1E, 0x1E, 0x32));
        ModeParentButton.BorderBrush = new SolidColorBrush(
            parentSelected ? Color.FromRgb(0x6B, 0x6B, 0xFF) : Color.FromRgb(0x3A, 0x3A, 0x58));

        ModeTreeButton.Background = new SolidColorBrush(
            !parentSelected ? Color.FromRgb(0x3D, 0x3D, 0x7A) : Color.FromRgb(0x1E, 0x1E, 0x32));
        ModeTreeButton.BorderBrush = new SolidColorBrush(
            !parentSelected ? Color.FromRgb(0x6B, 0x6B, 0xFF) : Color.FromRgb(0x3A, 0x3A, 0x58));

        ModeBadge.Text = parentSelected ? "  ·  Find First Parent" : "  ·  Scan Tree";
        SubtitleText.Text = parentSelected
            ? "Upward scan — step-by-step parents (includes hidden nodes the tree page skips)"
            : "Downward scan — quick visible catalog first; optional slow extended scan for hidden";

        ScanButton.Content = parentSelected ? "Find First Parent" : "Scan Tree (Quick)";
        // Child Probe applies to quick (API range) and extended (API + packages)
        ProbeWindowCombo.Visibility = parentSelected ? Visibility.Collapsed : Visibility.Visible;
        ProbeWindowLabel.Visibility = parentSelected ? Visibility.Collapsed : Visibility.Visible;

        // Mode-specific Max Depth defaults (always reset on switch)
        // Find First Parent -> Unlimited; Scan Tree -> 1 level
        MaxDepthCombo.SelectedItem = parentSelected ? MaxDepthUnlimitedItem : MaxDepth1Item;

        if (!_canOfferExtendedScan || parentSelected)
            ExtendedScanButton.Visibility = Visibility.Collapsed;

        if (!CancelButton.IsEnabled)
        {
            DetailText.Text = parentSelected
                ? "Enter a pID (including hidden) and find the original / first product."
                : "Scan Tree (Quick) finds visible children via catalog + API (fast). Extended adds hidden (slow).";
        }
    }

    private void PidInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ScanButton.IsEnabled)
        {
            ScanButton_Click(sender, e);
            e.Handled = true;
        }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        var startPid = ReadStartPid();
        if (startPid == null) return;

        _canOfferExtendedScan = false;
        ExtendedScanButton.Visibility = Visibility.Collapsed;

        await RunScanAsync(
            startPid,
            extendedHidden: false,
            seed: null,
            clearRows: true).ConfigureAwait(true);
    }

    private async void ExtendedScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mode != ScanMode.ScanDerivationTree || _rows.Count == 0)
            return;

        var startPid = string.IsNullOrEmpty(_lastStartPid) ? ReadStartPid() : _lastStartPid;
        if (startPid == null) return;

        var warn =
            "EXTENDED SCAN FOR HIDDEN PRODUCTS\n\n" +
            "This searches for children the public catalog does not list (often hidden pIDs).\n" +
            "It only checks pID numbers higher than each parent, but may still take a VERY LONG TIME " +
            "(minutes per branch depending on Child Probe size).\n\n" +
            "Quick scan results are kept; new hidden products will be added if found.\n\n" +
            "Continue with the extended scan?";

        var answer = MessageBox.Show(
            this,
            warn,
            "Extended scan — long running",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
        {
            FooterText.Text = "Extended scan cancelled by user";
            return;
        }

        var seed = _rows.ToList();
        await RunScanAsync(
            startPid,
            extendedHidden: true,
            seed: seed,
            clearRows: false).ConfigureAwait(true);
    }

    private string? ReadStartPid()
    {
        var raw = (PidInput.Text ?? "").Trim();
        var m = Regex.Match(raw, @"(\d{3,})");
        if (!m.Success)
        {
            DetailText.Text = "Enter a numeric product ID (or paste a shop URL).";
            return null;
        }

        var startPid = m.Groups[1].Value;
        PidInput.Text = startPid;
        _lastStartPid = startPid;
        return startPid;
    }

    private async Task RunScanAsync(
        string startPid,
        bool extendedHidden,
        IReadOnlyList<DerivedProduct>? seed,
        bool clearRows)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        if (clearRows)
        {
            _suppressGridCopy = true;
            _rows.Clear();
            _suppressGridCopy = false;
            PidListOutput.Text = "";
            _lastCsv = "";
            _lastCopiedFromGrid = null;
            SetListActionsEnabled(false);
        }

        FooterText.Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xE0));
        FooterText.Text = extendedHidden
            ? "Extended scan running — this can take a very long time…"
            : "Scanning…";

        SetScanningUi(true);

        ScanProgressBar.IsIndeterminate = true;
        PhaseText.Text = "Working";
        CurrentPidText.Text = startPid;
        DetailText.Text = _mode == ScanMode.FindFirstParent
            ? "Finding first parent chain (step-by-step)…"
            : extendedHidden
                ? "Extended scan — searching for hidden children (slow)…"
                : "Quick scan — visible children (catalog + API probe, no packages)…";
        StatsText.Text = "Found 0  ·  Queue 0  ·  Pages 0";
        StartPulse();

        var options = new ScanOptions
        {
            Mode = _mode,
            MinDelayPerStep = TimeSpan.FromSeconds(ReadTagDouble(PaceCombo, 2.5)),
            DelayBetweenPages = TimeSpan.FromMilliseconds(300),
            MaxDepth = ReadTagInt(MaxDepthCombo, 0),
            MaxProducts = ReadTagInt(MaxProductsCombo, 500),
            ChildProbeWindow = ReadTagInt(ProbeWindowCombo, 2000),
            ExtendedHiddenScan = extendedHidden && _mode == ScanMode.ScanDerivationTree,
            SeedProducts = seed
        };

        var progress = new Progress<ScanProgress>(OnProgress);

        try
        {
            using var catalog = new ImvuCatalogClient();
            var scanner = new DerivationTreeScanner(catalog);
            var result = await scanner.ScanAsync(startPid, options, progress, _cts.Token)
                .ConfigureAwait(true);

            _suppressGridCopy = true;
            _rows.Clear();
            foreach (var p in result.Products)
                _rows.Add(p);
            _suppressGridCopy = false;

            ApplyListFromResult(result);

            PhaseText.Text = result.Cancelled ? "Cancelled" : "Done";
            if (result.Mode == ScanMode.FindFirstParent && result.FirstProductPid != null)
            {
                _canOfferExtendedScan = false;
                ExtendedScanButton.Visibility = Visibility.Collapsed;
                CurrentPidText.Text = result.FirstProductPid;
                var hidden = _rows.Count(r => r.State == "Hidden");
                DetailText.Text = result.Cancelled
                    ? $"Stopped — {_rows.Count:N0} PIDs ({hidden} hidden). First so far: {result.FirstProductPid}."
                    : $"First product: {result.FirstProductPid}  ·  chain {_rows.Count:N0} ({hidden} hidden)  ·  {result.Elapsed.TotalSeconds:0.0}s";
                FooterText.Text = result.Cancelled
                    ? "Parent scan cancelled · list is partial"
                    : $"First product pID {result.FirstProductPid} — use Scan Tree (Quick) on it for visible children.";
            }
            else
            {
                CurrentPidText.Text = result.RootPid;
                var descendants = Math.Max(0, _rows.Count - 1);

                if (result.WasQuickVisiblePass && !result.Cancelled)
                {
                    _canOfferExtendedScan = true;
                    ExtendedScanButton.Visibility = Visibility.Visible;
                    DetailText.Text =
                        $"Quick scan done — {descendants:N0} visible descendant(s) under {result.RootPid} · {result.Elapsed.TotalSeconds:0.0}s.\n" +
                        "Click “Extended (Hidden)” only if you still need hidden children (can take a very long time).";
                    FooterText.Text = descendants == 0
                        ? "Quick found no visible children · try larger Child Probe, or Extended (Hidden) for package-level search"
                        : $"Quick scan finished · {descendants:N0} visible · Extended (Hidden) optional";
                }
                else
                {
                    if (!result.Cancelled)
                        _canOfferExtendedScan = false;
                    ExtendedScanButton.Visibility = _canOfferExtendedScan ? Visibility.Visible : Visibility.Collapsed;
                    DetailText.Text = result.Cancelled
                        ? $"Stopped — {_rows.Count:N0} PIDs ({descendants} descendants) in {result.Elapsed.TotalSeconds:0.0}s."
                        : $"Extended scan complete — {descendants:N0} descendant(s) under {result.RootPid} · {result.Elapsed.TotalSeconds:0.0}s.";
                    FooterText.Text = result.Cancelled
                        ? "Extended scan cancelled · list is partial"
                        : $"Extended scan finished · {descendants:N0} product(s) under {result.RootPid}";
                }
            }

            StatsText.Text = $"Found {_rows.Count:N0}  ·  Queue 0  ·  Done";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PhaseText.Text = "Error";
            DetailText.Text = ex.Message;
            FooterText.Text = "Scan failed";
        }
        finally
        {
            StopPulse();
            ScanProgressBar.IsIndeterminate = false;
            ScanProgressBar.Value = 100;
            SetScanningUi(false);
        }
    }

    private void ApplyListFromResult(ScanResult result)
    {
        _lastCsv = result.Csv;
        PidListOutput.Text = _lastCsv;
        SetListActionsEnabled(_rows.Count > 0);
    }

    private void SetListActionsEnabled(bool on)
    {
        CopyPidsButton.IsEnabled = on;
        SaveListButton.IsEnabled = on;
    }

    private void SetScanningUi(bool scanning)
    {
        ScanButton.IsEnabled = !scanning;
        ExtendedScanButton.IsEnabled = !scanning && _canOfferExtendedScan;
        CancelButton.IsEnabled = scanning;
        PidInput.IsEnabled = !scanning;
        PaceCombo.IsEnabled = !scanning;
        MaxDepthCombo.IsEnabled = !scanning;
        MaxProductsCombo.IsEnabled = !scanning;
        ProbeWindowCombo.IsEnabled = !scanning;
        ModeParentButton.IsEnabled = !scanning;
        ModeTreeButton.IsEnabled = !scanning;
    }

    private void OnProgress(ScanProgress p)
    {
        void Apply()
        {
            PhaseText.Text = p.Phase;
            if (!string.IsNullOrEmpty(p.CurrentPid))
                CurrentPidText.Text = p.CurrentPid;
            DetailText.Text = p.Detail;
            StatsText.Text = $"Found {p.FoundCount:N0}  ·  Queue {p.QueueRemaining:N0}  ·  Pages {p.PagesFetched:N0}";

            if (p.Phase == "Starting" && !string.IsNullOrEmpty(p.CurrentPid) &&
                _rows.All(r => r.Pid != p.CurrentPid))
            {
                _rows.Add(new DerivedProduct
                {
                    Pid = p.CurrentPid!,
                    Depth = 0,
                    ParentPid = p.ParentPid,
                    Name = p.ProductName,
                    State = p.State ?? "Unknown",
                    Status = _mode == ScanMode.FindFirstParent ? "Start" : "Root"
                });
                RefreshLiveList();
            }
            else if (p.Phase == "Found" && !string.IsNullOrEmpty(p.CurrentPid))
            {
                var existing = _rows.FirstOrDefault(r => r.Pid == p.CurrentPid);
                if (existing == null)
                {
                    _rows.Add(new DerivedProduct
                    {
                        Pid = p.CurrentPid!,
                        Depth = p.Depth,
                        ParentPid = p.ParentPid,
                        Name = p.ProductName,
                        State = p.State ?? "Unknown",
                        Status = "Found"
                    });
                    ResultsGrid.ScrollIntoView(_rows[^1]);
                    RefreshLiveList();
                }
                else
                {
                    if (!string.IsNullOrEmpty(p.ProductName)) existing.Name = p.ProductName;
                    if (!string.IsNullOrEmpty(p.State)) existing.State = p.State!;
                    existing.Status = "Found";
                }
            }
            else if ((p.Phase is "Scanning" or "Paging" or "Looking up" or "Probing") &&
                     !string.IsNullOrEmpty(p.CurrentPid))
            {
                var row = _rows.FirstOrDefault(r => r.Pid == p.CurrentPid);
                if (row != null)
                {
                    row.Status = p.Phase == "Probing" ? "Probing children…" : p.Phase;
                    if (!string.IsNullOrEmpty(p.ProductName))
                        row.Name = p.ProductName;
                    if (!string.IsNullOrEmpty(p.State))
                        row.State = p.State!;
                }
            }

            if (p.FoundCount + p.QueueRemaining > 0)
            {
                var done = Math.Max(0, p.FoundCount - p.QueueRemaining);
                var total = Math.Max(1, p.FoundCount);
                ScanProgressBar.IsIndeterminate =
                    p.QueueRemaining > 0 || p.Phase is "Scanning" or "Paging" or "Pacing" or "Looking up";
                if (!ScanProgressBar.IsIndeterminate)
                    ScanProgressBar.Value = Math.Min(100, 100.0 * done / total);
            }
        }

        if (Dispatcher.CheckAccess())
            Apply();
        else
            Dispatcher.Invoke(Apply, DispatcherPriority.Background);
    }

    private void RefreshLiveList()
    {
        _lastCsv = string.Join(", ", _rows.Select(r => r.Pid));
        PidListOutput.Text = _lastCsv;
        SetListActionsEnabled(_rows.Count > 0);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        DetailText.Text = "Cancelling after current request…";
        PhaseText.Text = "Cancelling";
    }

    private void CopyPidsButton_Click(object sender, RoutedEventArgs e)
    {
        var text = BuildPidListText();
        if (string.IsNullOrWhiteSpace(text))
        {
            DetailText.Text = "Nothing to copy yet.";
            FooterText.Text = "Nothing to copy";
            return;
        }

        // Update footer first so the UI responds immediately (no lag perception)
        FooterText.Text = $"pID list copied ({_rows.Count:N0})";
        if (TrySetClipboardFast(text))
        {
            DetailText.Text = $"Copied {_rows.Count:N0} pID(s) to clipboard.";
            FooterText.Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xE0, 0xA8));
        }
        else
        {
            DetailText.Text = "Copy failed. Try Save List instead.";
            FooterText.Text = "Clipboard unavailable — use Save List";
            FooterText.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x80, 0x80));
        }
    }

    private void SaveListButton_Click(object sender, RoutedEventArgs e)
    {
        var text = BuildPidListText();
        if (string.IsNullOrWhiteSpace(text))
        {
            DetailText.Text = "Nothing to save yet.";
            return;
        }

        try
        {
            var seed = string.IsNullOrEmpty(_lastStartPid) ? "pid" : _lastStartPid;
            var prefix = _mode == ScanMode.FindFirstParent
                ? $"imvu-parentsOF-{seed}"
                : $"imvu-childrenOF-{seed}";

            var dlg = new SaveFileDialog
            {
                Title = "Save pID list",
                Filter = "Text file (*.txt)|*.txt|All files (*.*)|*.*",
                DefaultExt = ".txt",
                FileName = $"{prefix}.txt",
                AddExtension = true,
                OverwritePrompt = true
            };

            if (dlg.ShowDialog(this) != true)
            {
                DetailText.Text = "Save cancelled.";
                FooterText.Text = "Save cancelled";
                return;
            }

            // Comma + space separated list in the .txt file
            File.WriteAllText(dlg.FileName, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            DetailText.Text = $"Saved {_rows.Count:N0} pID(s) to {dlg.FileName}";
            FooterText.Text = $"List saved · {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            DetailText.Text = $"Save failed: {ex.Message}";
            FooterText.Text = "Save List failed";
        }
    }

    private string BuildPidListText()
    {
        if (!string.IsNullOrEmpty(_lastCsv))
            return _lastCsv;
        if (_rows.Count > 0)
            return string.Join(", ", _rows.Select(r => r.Pid));
        return "";
    }

    private void ResultsGrid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_suppressGridCopy) return;

        // Hit-test the row under the cursor (DataGrid often swallows MouseLeftButtonUp)
        var dep = e.OriginalSource as DependencyObject;
        while (dep != null && dep is not DataGridRow && dep is not DataGrid)
            dep = VisualTreeHelper.GetParent(dep);

        if (dep is DataGridRow row && row.Item is DerivedProduct item)
        {
            ResultsGrid.SelectedItem = item;
            CopySinglePid(item.Pid);
            e.Handled = false;
        }
    }

    /// <summary>
    /// Ensure mouse wheel always scrolls the results grid.
    /// </summary>
    private void ResultsBorder_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Clip DataGrid to rounded corners without OpacityMask (which breaks scrolling).
        if (ResultsBorder.ActualWidth <= 0 || ResultsBorder.ActualHeight <= 0) return;
        ResultsBorder.Clip = new RectangleGeometry(
            new Rect(0, 0, ResultsBorder.ActualWidth, ResultsBorder.ActualHeight),
            10, 10);
    }

    private void ResultsGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DataGrid grid) return;

        var scrollViewer = FindVisualChild<ScrollViewer>(grid);
        if (scrollViewer == null) return;

        if (e.Delta > 0)
            scrollViewer.LineUp();
        else
            scrollViewer.LineDown();
        // Extra lines for snappier feel
        if (e.Delta > 0) { scrollViewer.LineUp(); scrollViewer.LineUp(); }
        else { scrollViewer.LineDown(); scrollViewer.LineDown(); }

        e.Handled = true;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent == null) return null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;
            var nested = FindVisualChild<T>(child);
            if (nested != null)
                return nested;
        }
        return null;
    }

    private void ResultsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressGridCopy) return;
        if (ResultsGrid.SelectedItem is not DerivedProduct row) return;
        // Always copy on selection change (mouse or keyboard)
        CopySinglePid(row.Pid);
    }

    private void CopySinglePid(string pid)
    {
        if (string.IsNullOrWhiteSpace(pid)) return;
        if (pid == _lastCopiedFromGrid &&
            FooterText.Text.StartsWith("pID Copied", StringComparison.Ordinal))
        {
            // Still refresh footer so the user always sees confirmation
            SetFooterCopied(pid, ok: true);
            return;
        }

        _lastCopiedFromGrid = pid;
        var ok = TrySetClipboardFast(pid);
        SetFooterCopied(pid, ok);
    }

    private void SetFooterCopied(string pid, bool ok)
    {
        // Force layout/render so the status bar is never skipped
        var msg = ok ? $"pID Copied: {pid}" : $"pID copy failed: {pid}";
        FooterText.Text = msg;
        FooterText.Foreground = new SolidColorBrush(
            ok ? Color.FromRgb(0x7D, 0xE0, 0xA8) : Color.FromRgb(0xE0, 0x80, 0x80));
        FooterText.InvalidateVisual();
        DetailText.Text = ok ? $"Copied pID {pid} to clipboard." : $"Could not copy pID {pid}.";
    }

    /// <summary>
    /// Fast clipboard write: no sleep retries on the UI thread (those caused the lag).
    /// copy:false avoids the expensive "persist after exit" COM path.
    /// </summary>
    private static bool TrySetClipboardFast(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, copy: false);
            return true;
        }
        catch
        {
            try
            {
                Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), false);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (CancelButton.IsEnabled)
            return;

        _suppressGridCopy = true;
        _rows.Clear();
        _suppressGridCopy = false;
        PidListOutput.Text = "";
        _lastCsv = "";
        _lastCopiedFromGrid = null;
        _canOfferExtendedScan = false;
        ExtendedScanButton.Visibility = Visibility.Collapsed;
        SetListActionsEnabled(false);
        PhaseText.Text = "Idle";
        CurrentPidText.Text = "—";
        StatsText.Text = "Found 0  ·  Queue 0  ·  Pages 0";
        ScanProgressBar.Value = 0;
        ScanProgressBar.IsIndeterminate = false;
        FooterText.Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xE0));
        FooterText.Text =
            "Ready · Scan Tree (Quick) = visible only · Extended (Hidden) is optional and slow";
        ApplyModeUi();
        PidInput.Focus();
    }

    private void StartPulse()
    {
        PulseDot.Fill = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x6A));
        _pulseStoryboard?.Begin();
    }

    private void StopPulse()
    {
        _pulseStoryboard?.Stop();
        PulseDot.Fill = new SolidColorBrush(
            PhaseText.Text is "Done" ? Color.FromRgb(0x5A, 0xC8, 0x8A) :
            PhaseText.Text is "Cancelled" or "Error" ? Color.FromRgb(0xE0, 0x70, 0x70) :
            Color.FromRgb(0x4A, 0x4A, 0x6A));
    }

    private static double ReadTagDouble(ComboBox combo, double fallback)
    {
        if (combo.SelectedItem is ComboBoxItem item &&
            item.Tag != null &&
            double.TryParse(item.Tag.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v))
            return v;
        return fallback;
    }

    private static int ReadTagInt(ComboBox combo, int fallback)
    {
        if (combo.SelectedItem is ComboBoxItem item &&
            item.Tag != null &&
            int.TryParse(item.Tag.ToString(), out var v))
            return v;
        return fallback;
    }
}
