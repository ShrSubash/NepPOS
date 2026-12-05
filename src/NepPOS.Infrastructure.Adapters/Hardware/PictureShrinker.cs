using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Versioning;

namespace NepPOS.Infrastructure.Adapters.Hardware;

/// <summary>
/// Makes a product photo small enough to send to the website: at most <c>maxSide</c> pixels on its longest side, as a
/// JPEG under <c>maxBytes</c> (lowering the quality until it fits). Transparent parts become white.
/// </summary>
[SupportedOSPlatform("windows")]
public static class PictureShrinker
{
    public static byte[] ToJpeg(string path, int maxSide = 1200, int maxBytes = 900_000)
    {
        using var source = Image.FromFile(path);
        var scale = Math.Min(1.0, (double)maxSide / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));

        using var picture = new Bitmap(width, height);
        using (var g = Graphics.FromImage(picture))
        {
            g.Clear(Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, 0, 0, width, height);
        }

        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        byte[] bytes = Array.Empty<byte>();
        foreach (var quality in new long[] { 85, 75, 65, 55, 45 })
        {
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);
            using var stream = new MemoryStream();
            picture.Save(stream, jpeg, parameters);
            bytes = stream.ToArray();
            if (bytes.Length <= maxBytes)
                break;
        }
        return bytes;
    }
}
