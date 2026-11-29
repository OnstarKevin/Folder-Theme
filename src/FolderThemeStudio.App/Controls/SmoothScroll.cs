using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using TextBox = System.Windows.Controls.TextBox;

namespace FolderThemeStudio.App.Controls;

/// <summary>
/// Routes wheel input to the nearest viewport that can move in that direction.
/// TextBox templates contain ScrollViewers too; their presence alone must never
/// block the surrounding page. Pixel viewports use short, accumulated easing;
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
        if (target.CanContentScroll) return;
        var distance = WheelDistance(e.Delta, lines, target.ViewportHeight);
        State(target).MoveBy(distance);
        e.Handled = true;
    }

    public static double WheelDistance(int delta, int lines, double viewportHeight) =>
        -(double)delta / 120 * (lines < 0 ? Math.Max(1, viewportHeight * .9) : Math.Max(0, lines) * 32);

    public static ScrollViewer? ResolveTarget(DependencyObject? source, ScrollViewer boundary, int delta)
    {
        for (var element = source; element is not null; element = Parent(element))
        {
            if (element is ScrollViewer viewer && !SingleLineEditor(viewer))
            {
                var offset = viewer.GetValue(StateProperty) is OffsetState { IsAnimating: true } state
                    ? state.Target : viewer.VerticalOffset;
                if (viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
                    (delta < 0 ? offset < viewer.ScrollableHeight - .5 : offset > .5)) return viewer;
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

    private sealed class OffsetState(ScrollViewer viewer) : Animatable
    {
        private static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(
            "Offset", typeof(double), typeof(OffsetState), new PropertyMetadata(0d,
                (value, args) => ((OffsetState)value).Scroll((double)args.NewValue)));
        private int generation, direction;
        public bool IsAnimating { get; private set; }
        public double Target { get; private set; }
        protected override Freezable CreateInstanceCore() => new OffsetState(viewer);
        private void Scroll(double value) => viewer.ScrollToVerticalOffset(value);
        public void Stop()
        {
            generation++;
            Target = viewer.VerticalOffset;
            SetCurrentValue(OffsetProperty, Target);
            BeginAnimation(OffsetProperty, null);
            IsAnimating = false;
            direction = 0;
        }
        public void MoveBy(double distance)
        {
            var actual = viewer.VerticalOffset;
            var nextDirection = Math.Sign(distance);
            var basis = IsAnimating && nextDirection == direction ? Target : actual;
            var next = Math.Clamp(basis + distance, 0, viewer.ScrollableHeight);
            if (!SystemParameters.ClientAreaAnimation)
            {
                Stop();
                viewer.ScrollToVerticalOffset(next);
                return;
            }
            var request = ++generation;
            direction = nextDirection;
            Target = next;
            IsAnimating = true;
            // Apply a small leading step immediately, then ease the remainder.
            // Rapid notches accumulate without restarting from the prior target.
            var start = actual + (next - actual) * .2;
            Scroll(start);
            SetCurrentValue(OffsetProperty, start);
            var animation = new DoubleAnimation(start, next, TimeSpan.FromMilliseconds(105))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            animation.Completed += (_, _) =>
            {
                if (request != generation) return;
                SetCurrentValue(OffsetProperty, next);
                BeginAnimation(OffsetProperty, null);
                IsAnimating = false;
            };
            BeginAnimation(OffsetProperty, animation, HandoffBehavior.SnapshotAndReplace);
        }
    }
}
