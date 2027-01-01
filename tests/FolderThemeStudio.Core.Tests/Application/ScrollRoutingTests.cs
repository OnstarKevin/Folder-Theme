using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FolderThemeStudio.App;
using FolderThemeStudio.App.Controls;
using FolderThemeStudio.Core.Tests.TestSupport;
using Xunit;

namespace FolderThemeStudio.Core.Tests.Application;

/// <summary>In-memory layout only: no Window.Show, input injection or product startup.</summary>
public sealed class ScrollRoutingTests
{
    [Theory]
    [InlineData(-120, 3, 240, 48)]
    [InlineData(-15, 3, 240, 6)]
    [InlineData(-1, 3, 240, .4)]
    [InlineData(-1200, 3, 240, 48)]
    [InlineData(-120, 100, 240, 64)]
    [InlineData(-120, 3, 90, 30)]
    [InlineData(-120, 0, 240, 0)]
    [InlineData(120, -1, 240, -216)]
    public void WheelDistancePreservesPrecisionAndWindowsPreferences(int delta, int lines, double viewport, double expected)
        => Assert.Equal(expected, SmoothScroll.WheelDistance(delta, lines, viewport));

    [Fact]
    public void BurstsHaveBoundedTravelAndReversalsDropAllMomentum()
    {
        double target = 200;
        for (int i = 0; i < 100; i++)
            target = MainWindowWheelPolicy.NextOffset(200, target, 48, 48, 5000);
        Assert.Equal(272, target);
        Assert.Equal(194, MainWindowWheelPolicy.NextOffset(200, target, -6, 48, 5000));
        Assert.Equal(0, MainWindowWheelPolicy.NextOffset(2, 0, -48, 48, 5000));
        Assert.Equal(5000, MainWindowWheelPolicy.NextOffset(4999, 4999, 48, 48, 5000));
        Assert.Equal(216, MainWindowWheelPolicy.NextOffset(0, 216, 216, 216, 5000, pageMode: true));
    }

    [Fact]
    public void NestedViewportKeepsItsScrollUntilAnEdgeThenHandsOffToPage()
    {
        WpfTestHost.Invoke(() =>
        {
            var inner = new ScrollViewer { Height = 120, Content = new Border { Height = 600 } };
            var content = new StackPanel();
            content.Children.Add(inner); content.Children.Add(new Border { Height = 1200 });
            var outer = new ScrollViewer { Content = content };
            outer.Measure(new Size(420, 240)); outer.Arrange(new Rect(0, 0, 420, 240)); outer.UpdateLayout();
            Assert.True(inner.ScrollableHeight > 0);
            Assert.Same(inner, SmoothScroll.ResolveTarget(inner, outer, -120));
            inner.ScrollToVerticalOffset(inner.ScrollableHeight); outer.UpdateLayout();
            Assert.Equal(inner.ScrollableHeight, inner.VerticalOffset);
            Assert.Same(outer, SmoothScroll.ResolveTarget(inner, outer, -120));
            outer.ScrollToVerticalOffset(100); inner.ScrollToTop(); outer.UpdateLayout();
            Assert.Same(outer, SmoothScroll.ResolveTarget(inner, outer, 120));
            outer.ScrollToTop(); outer.UpdateLayout();
            Assert.Null(SmoothScroll.ResolveTarget(inner, outer, 120));
        });
    }

    [Fact]
    public void MultiLineEditorKeepsWheelUntilItActuallyReachesBottom()
    {
        WpfTestHost.Invoke(() =>
        {
            var editor = new TextBox { Height = 80, AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = string.Join(Environment.NewLine, Enumerable.Repeat("line", 50)) };
            var content = new StackPanel();
            content.Children.Add(editor);
            content.Children.Add(new Border { Height = 1200 });
            var page = new ScrollViewer { Content = content };
            page.Measure(new Size(420, 240));
            page.Arrange(new Rect(0, 0, 420, 240));
            page.UpdateLayout();
            var inner = FindScrollViewer(editor)!;
            Assert.True(inner.ScrollableHeight > 0);
            Assert.Same(inner, SmoothScroll.ResolveTarget(inner, page, -120));
            inner.ScrollToBottom();
            page.UpdateLayout();
            Assert.Same(page, SmoothScroll.ResolveTarget(inner, page, -120));
            Assert.Same(inner, SmoothScroll.ResolveTarget(inner, page, 120));
        });
    }

    [Fact]
    public void WheelOverSingleLineEditorIsHandledByScrollablePage()
    {
        WpfTestHost.Invoke(() =>
        {
            var window = new MainWindow(new MainViewModelFixture().CreateViewModel());
            try
            {
                var page = (ScrollViewer)window.FindName("MainScrollViewer");
                var editor = new TextBox { Text = "插件标题", Height = 40 };
                var content = new StackPanel();
                content.Children.Add(editor);
                content.Children.Add(new Border { Height = 1600 });
                page.Content = content;
                page.Measure(new Size(420, 240));
                page.Arrange(new Rect(0, 0, 420, 240));
                page.UpdateLayout();
                editor.ApplyTemplate();
                var inner = FindScrollViewer(editor);
                Assert.NotNull(inner);
                Assert.True(page.ScrollableHeight > 0);
                Assert.False(editor.AcceptsReturn);
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                inner!.RaiseEvent(wheel);
                Assert.True(wheel.Handled, "A non-scrolling TextBox content host must not swallow page scrolling.");
            }
            finally { window.Close(); }
        });
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }
}
