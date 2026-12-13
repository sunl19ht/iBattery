using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BatteryCard;

internal static class DeviceArtwork
{
    private static readonly BitmapSource Atlas = LoadAtlas();
    private static readonly ImageSource Phone = Crop(113, 30, 265, 479);
    private static readonly ImageSource Mac = Crop(482, 105, 576, 375);
    private static readonly ImageSource Watch = Crop(1134, 45, 303, 470);
    private static readonly ImageSource Tablet = Crop(78, 541, 345, 460);
    private static readonly ImageSource LeftBud = Crop(553, 646, 201, 275);
    private static readonly ImageSource RightBud = Crop(763, 646, 200, 275);
    private static readonly ImageSource Case = Crop(1059, 606, 414, 355);

    public static ImageSource For(BatteryReading reading) => reading.Kind switch
    {
        "phone" => Phone,
        "mac" => Mac,
        "watch" => Watch,
        "tablet" => Tablet,
        "buds" when reading.Id == "right" => RightBud,
        "buds" => LeftBud,
        _ => Case
    };

    private static BitmapSource LoadAtlas()
    {
        var source = new BitmapImage();
        source.BeginInit();
        source.UriSource = new Uri("pack://application:,,,/Assets/device-thumbnails.png");
        source.CacheOption = BitmapCacheOption.OnLoad;
        source.EndInit();
        source.Freeze();
        return source;
    }

    private static ImageSource Crop(int x, int y, int width, int height)
    {
        var result = new CroppedBitmap(Atlas, new Int32Rect(x, y, width, height));
        result.Freeze();
        return result;
    }
}
