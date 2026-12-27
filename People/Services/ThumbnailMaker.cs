using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using People.Core.Engine;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace People.Services;

/// <summary>
/// The small JPEG of a link's picture (plan-09 D2), with Windows' own decoders, in memory: nothing is
/// written to a file. A transparent picture goes on white, as the phone shows it. A picture that
/// isn't one, or is larger than <see cref="MaxPixels"/>, gives none (SEC-FILE-08).
/// </summary>
internal sealed class ThumbnailMaker : IThumbnailMaker
{
    private const double Quality = 0.8;
    private const long MaxPixels = 40_000_000;

    public async Task<byte[]?> MakeAsync(byte[] picture, int side, CancellationToken ct)
    {
        try
        {
            using var input = new InMemoryRandomAccessStream();
            await input.WriteAsync(picture.AsBuffer()).AsTask(ct).ConfigureAwait(false);
            input.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(input).AsTask(ct).ConfigureAwait(false);
            var (width, height) = (decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
            if (width == 0 || height == 0 || (long)width * height > MaxPixels) return null;
            var scale = Math.Min(1.0, (double)side / Math.Max(width, height));
            var (outWidth, outHeight) = ((uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)));
            var transform = new BitmapTransform { ScaledWidth = outWidth, ScaledHeight = outHeight, InterpolationMode = BitmapInterpolationMode.Fant };
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(ct).ConfigureAwait(false);
            var pixels = data.DetachPixelData();
            OnWhite(pixels);

            using var output = new InMemoryRandomAccessStream();
            var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(Quality, Windows.Foundation.PropertyType.Single) };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options).AsTask(ct).ConfigureAwait(false);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, outWidth, outHeight, 96, 96, pixels);
            await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
            var bytes = new byte[output.Size];
            output.Seek(0);
            await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None).AsTask(ct).ConfigureAwait(false);
            return bytes;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Straight BGRA on a white background.</summary>
    internal static void OnWhite(byte[] pixels)
    {
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];
            if (alpha == 255) continue;
            for (var c = 0; c < 3; c++) pixels[i + c] = (byte)((pixels[i + c] * alpha + 255 * (255 - alpha) + 127) / 255);
            pixels[i + 3] = 255;
        }
    }
}
