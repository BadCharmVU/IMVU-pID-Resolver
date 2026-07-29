using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace IMVUpIDResolver.Services;

public sealed class UiLayoutState
{
    public double Width { get; set; } = 1040;
    public double Height { get; set; } = 820;
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public string WindowState { get; set; } = "Normal";
}

public static class UiLayoutStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public static string LayoutPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IMVUpIDResolver",
            "ui_layout.json");

    public static UiLayoutState Load()
    {
        try
        {
            var path = LayoutPath;
            if (!File.Exists(path))
                return new UiLayoutState();

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<UiLayoutState>(json) ?? new UiLayoutState();
        }
        catch
        {
            return new UiLayoutState();
        }
    }

    public static void Save(UiLayoutState state)
    {
        try
        {
            var dir = Path.GetDirectoryName(LayoutPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(LayoutPath, JsonSerializer.Serialize(state, JsonOpts));
        }
        catch
        {
            // ignore layout save failures
        }
    }

    public static void ApplyToWindow(Window window, RowDefinition resultsRow, UiLayoutState state)
    {
        if (state.Width >= window.MinWidth)
            window.Width = state.Width;
        if (state.Height >= window.MinHeight)
            window.Height = state.Height;

        if (!double.IsNaN(state.Left) && !double.IsNaN(state.Top) &&
            state.Left > -10000 && state.Top > -10000)
        {
            window.Left = state.Left;
            window.Top = state.Top;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (Enum.TryParse<WindowState>(state.WindowState, out var ws) && ws != WindowState.Minimized)
            window.WindowState = ws;

        // Results always star-size with the window — never lock to a fixed pixel max-height.
        resultsRow.Height = new GridLength(1, GridUnitType.Star);
        // header 32 + 3×30 rows + borders
        if (resultsRow.MinHeight < 124)
            resultsRow.MinHeight = 124;
    }

    public static UiLayoutState Capture(Window window, RowDefinition resultsRow)
    {
        var bounds = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;

        return new UiLayoutState
        {
            Width = bounds.Width,
            Height = bounds.Height,
            Left = bounds.Left,
            Top = bounds.Top,
            WindowState = window.WindowState == WindowState.Minimized
                ? "Normal"
                : window.WindowState.ToString()
        };
    }
}
