using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Diagnostics;
using System.Windows.Media.Media3D;
using TextBox = System.Windows.Controls.TextBox;

namespace FolderThemeStudio.App.Controls;

/// <summary>
/// Routes wheel input to the nearest viewport that can move in that direction.
/// TextBox templates contain ScrollViewers too; their presence alone must never
/// block the surrounding page. Pixel viewports use bounded easing;
/// item-based lists keep their native item scrolling. No idle timer is used.
/// </summary>
public static class SmoothScroll
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SmoothScroll), new PropertyMetadata(false, EnabledChanged));
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(OffsetState), typeof(SmoothScroll));
    public static bool GetIsEnabled(DependencyObject value) => (bool)value.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject value, bool enabled) => value.SetValue(IsEnabledProperty, enabled);

    private static void EnabledChanged(DependencyObject value, DependencyPropertyChangedEventArgs e)
    {
        if (value is not ScrollViewer viewer) return;
        if ((bool)e.NewValue)
        {
            viewer.PreviewMouseWheel += Wheel;
            viewer.PreviewMouseDown += PointerDown;
            viewer.PreviewKeyDown += KeyDown;
            viewer.Unloaded += Unloaded;
            viewer.IsVisibleChanged += VisibilityChanged;
            viewer.ScrollChanged += GeometryChanged;
        }
        else
        {
            viewer.PreviewMouseWheel -= Wheel;
            viewer.PreviewMouseDown -= PointerDown;
            viewer.PreviewKeyDown -= KeyDown;
            viewer.Unloaded -= Unloaded;
            viewer.IsVisibleChanged -= VisibilityChanged;
            viewer.ScrollChanged -= GeometryChanged;
            Cancel(viewer);
        }
    }

    private static void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0) return;
        var lines = SystemParameters.WheelScrollLines;
        if (lines == 0) { e.Handled = true; return; }
        var target = ResolveTarget(e.OriginalSource as DependencyObject, (ScrollViewer)sender, e.Delta);
        if (target is null) return;
        // A ListBox may measure offsets in items instead of pixels. Keep WPF's
        // native wheel handler, while still allowing edge hand-off to its page.
        for (var parent = Parent(target); parent is not null; parent = Parent(parent))
            if (parent is ScrollViewer ancestor) Cancel(ancestor);
        if (target.CanContentScroll && target.TemplatedParent is not System.Windows.Controls.Primitives.TextBoxBase) return;
        var distance = WheelDistance(e.Delta, lines, target.ViewportHeight);
        State(target).MoveBy(distance, MainWindowWheelPolicy.Step(lines, target.ViewportHeight), lines < 0);
        e.Handled = true;
    }

    public static double WheelDistance(int delta, int lines, double viewportHeight) =>
        Math.Clamp(-(double)delta / 120, -1, 1) * MainWindowWheelPolicy.Step(lines, viewportHeight);

    public static ScrollViewer? ResolveTarget(DependencyObject? source, ScrollViewer boundary, int delta)
    {
        for (var element = source; element is not null; element = Parent(element))
        {
            if (element is ScrollViewer viewer && !SingleLineEditor(viewer))
            {
                // A queued destination at the edge is not the visible edge.
                // Reverse input also cancels an inner move before its first frame.
                if (viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                {
                    if (delta < 0 ? viewer.VerticalOffset < viewer.ScrollableHeight - .5 : viewer.VerticalOffset > .5)
                        return viewer;
                    if (viewer.GetValue(StateProperty) is OffsetState { IsAnimating: true } moving)
                    {
                        moving.Stop();
                        return viewer;
                    }
                }
            }
            if (ReferenceEquals(element, boundary)) break;
        }
        return null;
    }

    private static bool SingleLineEditor(ScrollViewer viewer) =>
        viewer.TemplatedParent is TextBox { AcceptsReturn: false, TextWrapping: TextWrapping.NoWrap };

    private static DependencyObject? Parent(DependencyObject element) => element switch
    {
        Visual or Visual3D => VisualTreeHelper.GetParent(element),
        FrameworkContentElement content => content.Parent,
        ContentElement content => ContentOperations.GetParent(content),
        _ => LogicalTreeHelper.GetParent(element)
    };

    private static OffsetState State(ScrollViewer viewer)
    {
        if (viewer.GetValue(StateProperty) is OffsetState state) return state;
        state = new OffsetState(viewer);
        viewer.SetValue(StateProperty, state);
        return state;
    }
    public static void Cancel(ScrollViewer viewer)
    {
        if (viewer.GetValue(StateProperty) is OffsetState state) state.Stop();
    }
    private static void PointerDown(object sender, MouseButtonEventArgs e)
    {
        // Dragging a thumb or interacting with an editor takes over immediately.
        for (var node = e.OriginalSource as DependencyObject; node is not null; node = Parent(node))
            if (node is ScrollViewer viewer) Cancel(viewer);
    }
    private static void Unloaded(object sender, RoutedEventArgs e) => Cancel((ScrollViewer)sender);
    private static void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) Cancel((ScrollViewer)sender);
    }
    private static void KeyDown(object sender, System.Windows.Input.KeyEventArgs e) => Cancel((ScrollViewer)sender);
    private static void GeometryChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0))
            Cancel((ScrollViewer)sender);
    }

    // At most one active rendering callback per moving viewport, independent
    // of wheel event frequency. No animation clocks or idle timers.
    private sealed class OffsetState(ScrollViewer viewer)
    {
        private long lastFrame, lastInput;
        private double target, position;
        public bool IsAnimating { get; private set; }

        public void Stop()
        {
            if (!IsAnimating) return;
            CompositionTarget.Rendering -= Render;
            viewer.Unloaded -= OnUnload;
            IsAnimating = false;
        }

        public void MoveBy(double distance, double step, bool pageMode)
        {
            var actual = viewer.VerticalOffset;
            target = MainWindowWheelPolicy.NextOffset(actual, IsAnimating ? target : actual,
                distance, step, viewer.ScrollableHeight, pageMode);
            if (target == actual || !SystemParameters.ClientAreaAnimation || !viewer.IsVisible)
            {
                Stop();
                viewer.ScrollToVerticalOffset(target);
                return;
            }
            lastInput = Stopwatch.GetTimestamp();
            // Retain sub-pixel progress for precision wheels, but reverse from
            // the visible offset even when WPF has a layout update pending.
            if (IsAnimating)
            {
                if ((target - actual) * (position - actual) < 0) position = actual;
                return;
            }
            position = actual;
            IsAnimating = true;
            lastFrame = lastInput;
            // A template-owned editor may have no implicit ScrollViewer style.
            viewer.Unloaded += OnUnload;
            CompositionTarget.Rendering += Render;
        }

        private void OnUnload(object sender, RoutedEventArgs e) => Stop();

        private void Render(object? sender, EventArgs e)
        {
            if (!viewer.IsVisible) { Stop(); return; }
            var now = Stopwatch.GetTimestamp();
            var elapsed = Stopwatch.GetElapsedTime(lastFrame, now).TotalMilliseconds;
            lastFrame = now;
            // Integrate elapsed time so 60 and 144 Hz displays settle similarly.
            position += (target - position) * (1 - Math.Exp(-elapsed / 32));
            if (Math.Abs(target - position) < .4 || Stopwatch.GetElapsedTime(lastInput, now).TotalMilliseconds >= 128)
            {
                position = target;
                Stop();
            }
            viewer.ScrollToVerticalOffset(position);
        }
    }
}
