using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace Kairos.Ui;

/// <summary>The phone's address as a picture to scan.</summary>
static class PhoneQr
{
    public static ImageSource Make(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8);
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.StreamSource = new MemoryStream(png);
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.EndInit();
        picture.Freeze();
        return picture;
    }
}
