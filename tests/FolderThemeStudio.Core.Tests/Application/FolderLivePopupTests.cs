using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FolderThemeStudio.App;
using FolderThemeStudio.App.Services;
using FolderThemeStudio.Core.Tests.TestSupport;
using Xunit;

namespace FolderThemeStudio.Core.Tests.Application;

public sealed class FolderLivePopupTests
{
    [Theory]
    [InlineData("zh-CN", "本层 2 个文件 · 1 个文件夹 · 12 KB", "部分统计", "暂无可见内容")]
    [InlineData("en-US", "This level · 2 files · 1 folder · 12 KB", "Partial", "No visible items")]
    public void CompactSummary_Offscreen(string language, string expected, string partial, string empty)
    {
        WpfTestHost.Invoke(() =>
        {
            var locale = new FolderThemeStudio.App.Localization.LocalizationService(language);
            var window = new FolderCategoryPopupWindow();
            try
            {
                var summary = (TextBlock)window.FindName("FolderInfoText");
                var recent = (ItemsControl)window.FindName("RecentFilesList");
                var targets = (StackPanel)window.FindName("DropTargetsPanel");
                var info = new FolderInfoSummary(2, 1, 12288, false);
                var data = new FolderLiveContent([new("demo.txt", "demo.txt", DateTime.UtcNow)],
                    [new("child", "child")], info);
                window.ApplyContent(data, "root");
                Assert.Equal(FontWeights.Bold, summary.FontWeight);
                Assert.Equal(expected, summary.Text);
                Assert.Empty(targets.Children);
                Assert.Single(recent.Items);
                if (language == "zh-CN" && Environment.GetEnvironmentVariable("FTS_CAPTURE_SUMMARY") == "1")
                {
                    ((TextBlock)window.FindName("CategoryTitle")).Text = "设计稿";
                    ((TextBlock)window.FindName("CategoryNote")).Text = "周五前确认最终配色";
                    window.ApplyContent(new([
                        new("界面设计.fig", "a", DateTime.Today.AddHours(10).AddMinutes(42).ToUniversalTime()),
                        new("配色方案.pdf", "b", DateTime.Today.AddHours(9).AddMinutes(15).ToUniversalTime()),
                        new("设计规范.docx", "c", DateTime.Today.AddDays(-1).ToUniversalTime())],
                        [], new(12, 2, 25165824, false)), "root");
                    var root = (FrameworkElement)window.Content;
                    root.Measure(new Size(window.Width, double.PositiveInfinity));
                    root.Arrange(new Rect(0, 0, window.Width, root.DesiredSize.Height));
                    root.UpdateLayout();
                    var bitmap = new RenderTargetBitmap((int)window.Width * 2, (int)Math.Ceiling(root.DesiredSize.Height * 2),
                        192, 192, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts"));
                    Directory.CreateDirectory(dir);
                    using var stream = File.Create(Path.Combine(dir, "FolderSummary-1.0.1.png"));
                    encoder.Save(stream);
                }
                window.ApplyContent(data with { Info = info with { ContentsPartial = true } }, "root");
                Assert.Contains(partial, summary.Text);
                window.SetDropInteractionEnabled(true);
                window.ApplyContent(data, "root");
                Assert.Single(targets.Children);
                window.Hide();
                Assert.Null(recent.ItemsSource);
                Assert.Empty(targets.Children);
                window.ApplyContent(new([], [], new(0, 0, 0, false)), "root");
                Assert.Equal(empty, summary.Text);
                Assert.Equal(Visibility.Collapsed, ((StackPanel)window.FindName("RecentSection")).Visibility);
            }
            finally { window.Close(); locale.ApplyLanguage("zh-CN"); }
        });
    }

    [Fact]
    public void Popup_IsClickThroughUntilFileDragNeedsDropTargets()
    {
        WpfTestHost.Invoke(() =>
        {
            new FolderThemeStudio.App.Localization.LocalizationService("zh-CN");
            var window = new FolderCategoryPopupWindow { Opacity = 0 };
            try
            {
                window.Show(new FolderCategoryEntry(@"C:\Work\Project", "Project", "Note", "#2868D7"), new Rect(10, 10, 60, 40));
                var handle = new WindowInteropHelper(window).Handle;
                Assert.True((GetWindowLongPtr(handle, -20).ToInt64() & 0x20) != 0);

                window.SetDropInteractionEnabled(true);
                Assert.True((GetWindowLongPtr(handle, -20).ToInt64() & 0x20) == 0);
                window.SetDropInteractionEnabled(false);
                Assert.True((GetWindowLongPtr(handle, -20).ToInt64() & 0x20) != 0);
            }
            finally { window.Hide(); window.Close(); }
        });
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [Fact]
    public void Popup_ExposesRecentFileAndDropTargetsForAnOrdinaryFolder()
    {
        using var temp = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "recent.txt"), "hello");
        Directory.CreateDirectory(Path.Combine(temp.Path, "Child"));
        WpfTestHost.Invoke(() =>
        {
            // WPF Application 由测试共用，明确设置本测试断言的语言，避免依赖测试顺序。
            new FolderThemeStudio.App.Localization.LocalizationService("zh-CN");
            var window = new FolderCategoryPopupWindow { Opacity = 0 };
            try
            {
                window.Show(new FolderCategoryEntry(temp.Path, "Folder", "", "#2868D7"), new Rect(10, 10, 60, 40));
                Assert.IsType<ItemsControl>(window!.FindName("RecentFilesList"));
                Assert.IsType<StackPanel>(window.FindName("DropTargetsPanel"));
                Assert.IsType<TextBlock>(window.FindName("FolderInfoText"));
                Assert.True(window.AllowDrop);

                var frame = new DispatcherFrame();
                var deadline = DateTime.UtcNow.AddSeconds(3);
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                timer.Tick += (_, _) =>
                {
                    if (RecentFilesLoaded() || DateTime.UtcNow >= deadline) frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);
                timer.Stop();
                Assert.True(RecentFilesLoaded(), "Live folder content was not loaded.");
                var info = ((TextBlock)window.FindName("FolderInfoText")).Text;
                Assert.DoesNotContain("创建", info);
                Assert.Contains("本层", info);
                Assert.Contains("5 B", info);
                Assert.Contains("1 个文件", info);
                Assert.Contains("1 个文件夹", info);
                if (Environment.GetEnvironmentVariable("FTS_CAPTURE_UI") == "1")
                {
                    window.UpdateLayout();
                    var root = (FrameworkElement)window.Content;
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    var output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "ui-beta13"));
                    Directory.CreateDirectory(output);
                    using var stream = File.Create(Path.Combine(output, "folder-info-note.png"));
                    encoder.Save(stream);
                }

                bool RecentFilesLoaded() =>
                    ((ItemsControl)window.FindName("RecentFilesList")).Items.Count == 1 &&
                    ((StackPanel)window.FindName("DropTargetsPanel")).Children.Count == 0;
            }
            finally { window.Hide(); window.Close(); }
        });
    }
}
