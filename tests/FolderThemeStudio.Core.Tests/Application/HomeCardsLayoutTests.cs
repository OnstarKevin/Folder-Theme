using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FolderThemeStudio.App;
using FolderThemeStudio.Core.Tests.TestSupport;
using Xunit;

namespace FolderThemeStudio.Core.Tests.Application;

public sealed class HomeCardsLayoutTests
{
    [Fact]
    public void MainHomeShowsThreeCompleteCardsPerRowWithoutShowingAWindow()
    {
        WpfTestHost.Invoke(() =>
        {
            var window = new MainWindow(new MainViewModelFixture().CreateViewModel());
            try
            {
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1280, 860)); root.Arrange(new Rect(0, 0, 1280, 860)); root.UpdateLayout();
                var cards = (UniformGrid)window.FindName("HomeFeaturesGrid");
                Assert.Equal(3, cards.Columns);
                Assert.Equal(9, cards.Children.Count);
                Assert.Null(window.FindName("SidebarColumn"));
                var bounds = cards.Children.Cast<FrameworkElement>().Select(c => c.TransformToAncestor(root).TransformBounds(new Rect(c.RenderSize))).ToArray();
                Assert.Equal(bounds[0].Top, bounds[1].Top, 1);
                Assert.Equal(bounds[1].Top, bounds[2].Top, 1);
                Assert.True(bounds[3].Top > bounds[0].Bottom);
                Assert.All(bounds, b => Assert.True(b.Left >= 0 && b.Right <= 1280 && b.Width >= 250));
                var bitmap = new RenderTargetBitmap(1280, 860, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                var output = Path.Combine(repo, "artifacts", "Preview8-UI-Polish", "home-cards-preview.png");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                using var stream = File.Create(output); encoder.Save(stream);
            }
            finally { window.Close(); }
        });
    }
}
