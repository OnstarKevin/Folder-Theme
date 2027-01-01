namespace FolderThemeStudio.App;

public static class MainWindowWheelPolicy
{
    // WPF offsets are logical pixels. Preserve fractional wheel input, including
    // high-resolution wheels. Keep Windows' explicit page mode separate.
    public static double Step(int lines, double viewport) => lines < 0
        ? Math.Max(1, viewport * .9)
        : Math.Min(Math.Clamp(lines, 0, 4) * 16, Math.Max(1, viewport / 3));

    public static double NextOffset(double current, double target, double distance, double step, double extent, bool pageMode = false)
    {
        if (distance == 0) return current;
        // Discard residual motion on reversal. Even a burst of several hundred
        // events cannot queue more than 1.5 ordinary steps or one page.
        var remaining = target - current;
        if (Math.Sign(remaining) != Math.Sign(distance)) remaining = 0;
        var limit = pageMode ? step : step * 1.5;
        return Math.Clamp(current + Math.Clamp(remaining + distance, -limit, limit), 0, extent);
    }
}
