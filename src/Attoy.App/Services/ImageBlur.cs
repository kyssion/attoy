namespace Attoy.App.Services;

/// <summary>Fast separable box blur (O(width*height)) used for terminal background images (BGRA premultiplied).</summary>
public static class ImageBlur
{
    public static void BoxBlurBgra(byte[] pixels, int width, int height, int stride, int radius)
    {
        if (radius <= 0 || width <= 0 || height <= 0 || pixels.Length < stride * height) return;
        radius = Math.Min(radius, Math.Max(1, Math.Min(width, height) / 2));
        var temp = new byte[pixels.Length];
        BoxBlurHorizontal(pixels, temp, width, height, stride, radius);
        BoxBlurVertical(temp, pixels, width, height, stride, radius);
    }

    private static void BoxBlurHorizontal(byte[] src, byte[] dst, int width, int height, int stride, int radius)
    {
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            int b = 0, g = 0, r = 0, a = 0;
            var window = radius * 2 + 1;
            for (var x = -radius; x <= radius; x++)
            {
                var cx = Math.Clamp(x, 0, width - 1);
                var i = row + cx * 4;
                b += src[i]; g += src[i + 1]; r += src[i + 2]; a += src[i + 3];
            }
            for (var x = 0; x < width; x++)
            {
                var o = row + x * 4;
                dst[o] = (byte)(b / window); dst[o + 1] = (byte)(g / window);
                dst[o + 2] = (byte)(r / window); dst[o + 3] = (byte)(a / window);
                var addX = Math.Clamp(x + radius + 1, 0, width - 1);
                var remX = Math.Clamp(x - radius, 0, width - 1);
                var add = row + addX * 4; var rem = row + remX * 4;
                b += src[add] - src[rem]; g += src[add + 1] - src[rem + 1];
                r += src[add + 2] - src[rem + 2]; a += src[add + 3] - src[rem + 3];
            }
        }
    }

    private static void BoxBlurVertical(byte[] src, byte[] dst, int width, int height, int stride, int radius)
    {
        var window = radius * 2 + 1;
        for (var x = 0; x < width; x++)
        {
            int b = 0, g = 0, r = 0, a = 0;
            for (var y = -radius; y <= radius; y++)
            {
                var cy = Math.Clamp(y, 0, height - 1);
                var i = cy * stride + x * 4;
                b += src[i]; g += src[i + 1]; r += src[i + 2]; a += src[i + 3];
            }
            for (var y = 0; y < height; y++)
            {
                var o = y * stride + x * 4;
                dst[o] = (byte)(b / window); dst[o + 1] = (byte)(g / window);
                dst[o + 2] = (byte)(r / window); dst[o + 3] = (byte)(a / window);
                var addY = Math.Clamp(y + radius + 1, 0, height - 1);
                var remY = Math.Clamp(y - radius, 0, height - 1);
                var add = addY * stride + x * 4; var rem = remY * stride + x * 4;
                b += src[add] - src[rem]; g += src[add + 1] - src[rem + 1];
                r += src[add + 2] - src[rem + 2]; a += src[add + 3] - src[rem + 3];
            }
        }
    }
}
