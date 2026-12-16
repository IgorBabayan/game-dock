using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;

namespace GameDock.Presentation.Services;

/// <summary>
/// Title bars per platform:
/// <list type="bullet">
/// <item>Windows: the content extends into the title bar and draws its own Minimize / Maximize / Close buttons.</item>
/// <item>Linux: the window manager keeps its own title bar (client-side decorations differ per desktop).</item>
/// </list>
/// </summary>
internal static class WindowChrome
{
    /// <summary>Whether the windows draw their own caption buttons.</summary>
    public static bool HasCustomCaptionButtons { get; } = OperatingSystem.IsWindows();

    /// <summary>Windows: extends the content into the title bar. Linux: does nothing.</summary>
    public static void Apply(Window window, double titleBarHeight)
    {
        if (!OperatingSystem.IsWindows())
            return;

        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
        window.ExtendClientAreaTitleBarHeightHint = titleBarHeight;
    }

    /// <summary>
    /// Makes <paramref name="titleBar"/> behave like a native caption: drag to move, double-click to maximize / restore.
    /// Buttons inside it handle their own clicks, so they never start a drag.
    /// </summary>
    public static void EnableDrag(Window window, Control titleBar)
    {
        titleBar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(titleBar).Properties.IsLeftButtonPressed)
                return;

            if (e.ClickCount == 2)
            {
                if (window.CanResize)
                    ToggleMaximize(window);
            }
            else
            {
                window.BeginMoveDrag(e);
            }

            e.Handled = true;
        };
    }

    public static void ToggleMaximize(Window window) =>
        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
}
