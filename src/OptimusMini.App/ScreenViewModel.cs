using Microsoft.Win32;
using OptimusMini.Protocol;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OptimusMini.App;

public sealed class ScreenViewModel : ObservableObject
{
    private BitmapSource _preview = null!;
    private int _pressCount;
    private byte[] _rgb;
    public int Number { get; }
    public string Title => $"Клавиша {Number}";
    public BitmapSource Preview { get => _preview; private set => Set(ref _preview, value); }
    public int PressCount { get => _pressCount; set => Set(ref _pressCount, value); }
    public RelayCommand LoadImageCommand { get; }
    public RelayCommand PatternCommand { get; }
    public RelayCommand PressCommand { get; }

    public ScreenViewModel(int number, Action<int> press, Func<bool> canPress, Action<Exception> reportError)
    {
        Number = number;
        _rgb = TestImages.Orientation(number);
        UpdatePreview();
        PatternCommand = new RelayCommand(() => SetFrame(TestImages.Orientation(Number)));
        PressCommand = new RelayCommand(() => press(Number), canPress);
        LoadImageCommand = new RelayCommand(() =>
        {
            try
            {
                var dialog = new OpenFileDialog { Filter = "Изображения|*.png;*.bmp;*.jpg;*.jpeg", CheckFileExists = true };
                if (dialog.ShowDialog() == true) SetFrame(LoadRgb(dialog.FileName));
            }
            catch (Exception ex) { reportError(ex); }
        });
    }

    public byte[] Snapshot() => (byte[])_rgb.Clone();

    public void SetFrame(byte[] rgb)
    {
        if (rgb.Length != ProtocolCodec.RgbFrameLength) throw new ArgumentException("Invalid saved frame size.");
        _rgb = (byte[])rgb.Clone();
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var bitmap = BitmapSource.Create(96, 96, 96, 96, PixelFormats.Rgb24, null, _rgb, 96 * 3);
        bitmap.Freeze();
        Preview = bitmap;
    }

    private static byte[] LoadRgb(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 384;
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.EndInit();
        image.Freeze();
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 96, 96));
            var scale = Math.Min(96d / image.PixelWidth, 96d / image.PixelHeight);
            var width = image.PixelWidth * scale;
            var height = image.PixelHeight * scale;
            drawing.DrawImage(image, new Rect((96 - width) / 2, (96 - height) / 2, width, height));
        }
        var rendered = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        var converted = new FormatConvertedBitmap(rendered, PixelFormats.Rgb24, null, 0);
        var rgb = new byte[ProtocolCodec.RgbFrameLength];
        converted.CopyPixels(rgb, 288, 0);
        return rgb;
    }
}
