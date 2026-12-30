using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FutariNoHome;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--screenshots", var folder]) { Screenshots(folder); return; }

        _single = new Mutex(true, @"Local\FutariNoHome", out var first);
        if (!first)
        {
            MessageBox.Show("「ふたりのホーム」は、すでに起動しています。画面右下の通知領域を確認してください。", "ふたりのホーム");
            Shutdown();
            return;
        }
        var window = new MainWindow(new SettingsStore());
        MainWindow = window;
        if (!e.Args.Contains("--tray")) window.Show();
        window.Start();
    }

    /// <summary>ビルドの確認用。画面を画像にして終わる。通信も設定の変更もしない。</summary>
    private void Screenshots(string folder)
    {
        Directory.CreateDirectory(folder);
        var store = new SettingsStore(Path.Combine(folder, "settings-unused.json"));
        Save(new MainWindow(store), Path.Combine(folder, "main.png"));
        Save(new SettingsWindow(store, null), Path.Combine(folder, "settings.png"));
        Shutdown();

        static void Save(Window w, string path)
        {
            w.Show();
            w.UpdateLayout();
            var root = (FrameworkElement)w.Content;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
                dc.DrawRectangle(Brushes.White, null, area);
                dc.DrawRectangle(new VisualBrush(root), null, area);
            }
            var bitmap = new RenderTargetBitmap((int)root.ActualWidth * 2, (int)root.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var s = File.Create(path);
            png.Save(s);
        }
    }
}
