using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UnZipTool.Core.Services;

namespace UnZipTool.App.Views;

internal sealed class ArchivePreviewWindow : Window
{
    public ArchivePreviewWindow(string name, ArchivePreview preview)
    {
        Title = "文件盒子 · 预览 · " + name; Width = 820; Height = 600; MinWidth = 480; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (!preview.IsImage)
        {
            using var stream = new MemoryStream(preview.Data);
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            Content = new TextBox { Text = reader.ReadToEnd(), IsReadOnly = true, TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"), FontSize = 14, Padding = new Thickness(16) };
        }
        else
        {
            using var stream = new MemoryStream(preview.Data);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > 40_000_000) throw new IOException("图片像素过大，请先解压后打开。");
            stream.Position = 0;
            var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream; bitmap.DecodePixelWidth = Math.Min(frame.PixelWidth, 2000); bitmap.EndInit(); bitmap.Freeze();
            Content = new ScrollViewer { Content = new Image { Source = bitmap, Stretch = Stretch.Uniform, Margin = new Thickness(16) },
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
    }
}
