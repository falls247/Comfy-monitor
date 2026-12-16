using System.Drawing.Drawing2D;

namespace ComfyMonitor;

/// <summary>プレビュー用の縮小画像の生成と、枠内に収めるサイズ計算。</summary>
internal static class Thumbnail
{
    /// <summary>縦横比を保ったまま box に収まる最大サイズ（拡大はしない場合 allowUpscale=false）。</summary>
    public static Size Fit(Size source, Size box, bool allowUpscale = true)
    {
        if (source.Width <= 0 || source.Height <= 0 || box.Width <= 0 || box.Height <= 0)
        {
            return Size.Empty;
        }

        double r = Math.Min((double)box.Width / source.Width, (double)box.Height / source.Height);
        if (!allowUpscale)
        {
            r = Math.Min(r, 1.0);
        }

        return new Size(Math.Max(1, (int)Math.Round(source.Width * r)), Math.Max(1, (int)Math.Round(source.Height * r)));
    }

    public static Bitmap Create(byte[] bytes, int maxSide)
    {
        using var ms = new MemoryStream(bytes);
        using var src = Image.FromStream(ms);
        var size = Fit(src.Size, new Size(maxSide, maxSide), allowUpscale: false);
        var bmp = new Bitmap(size.Width, size.Height);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, new Rectangle(Point.Empty, size));
        return bmp;
    }
}
