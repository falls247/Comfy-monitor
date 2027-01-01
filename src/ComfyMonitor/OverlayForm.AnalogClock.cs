using System.Drawing;
using System.Drawing.Drawing2D;

namespace ComfyMonitor;

internal sealed partial class OverlayForm
{
    private void DrawAnalogClockRow(Graphics g, Row row, RectangleF area, byte alpha)
    {
        if (area.Width < 20 || area.Height < 20)
        {
            return;
        }

        float minDateWidth = 36f * (float)_scale;
        var (dial, dateArea) = AnalogClock.Layout(area, Gap, minDateWidth);
        var state = g.Save();
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // 半透明背景の上に重ねたとき、最小透過度でも極端に濃くならないよう α を抑える
        byte dialAlpha = (byte)Math.Clamp((int)Math.Round(alpha * 0.65), 32, 255);
        byte rimAlpha = (byte)Math.Clamp((int)Math.Round(alpha * 0.95), 64, 255);

        switch (_theme)
        {
            case OverlayTheme.SciFi:
                DrawSciFiAnalogDial(g, dial, row.ClockTime, dialAlpha, rimAlpha);
                break;
            case OverlayTheme.Cyberpunk:
                DrawCyberAnalogDial(g, dial, row.ClockTime, dialAlpha, rimAlpha);
                break;
            default:
                DrawClassicAnalogDial(g, dial, row.ClockTime, dialAlpha, rimAlpha);
                break;
        }

        if (!dateArea.IsEmpty)
        {
            DrawAnalogDatePanel(g, dateArea, row.ClockTime);
        }

        g.Restore(state);
    }

    private static void DrawClassicAnalogDial(Graphics g, RectangleF dial, DateTime t, byte dialAlpha, byte rimAlpha)
    {
        float size = dial.Width;
        float s = size / 116f;
        float cx = dial.Left + size / 2f;
        float cy = dial.Top + size / 2f;
        float half = size / 2f;

        var outer = RectangleF.Inflate(dial, -1f * s, -1f * s);
        var inner = RectangleF.Inflate(dial, -4f * s, -4f * s);
        using (var outerPath = RoundedRectPath(outer, 6f * s))
        using (var innerPath = RoundedRectPath(inner, 4f * s))
        using (var fill = new SolidBrush(Color.FromArgb(dialAlpha, 34, 34, 40)))
        using (var rim = new Pen(Color.FromArgb(rimAlpha, 82, 82, 94), Math.Max(1f, 1.2f * s)))
        using (var subRim = new Pen(Color.FromArgb(dialAlpha, 54, 54, 64), Math.Max(0.75f, 0.7f * s)))
        {
            g.FillPath(fill, outerPath);
            g.DrawPath(rim, outerPath);
            g.DrawPath(subRim, innerPath);
        }

        float tickOuter = half - 8f * s;
        for (int i = 0; i < 60; i++)
        {
            bool isHour = i % 5 == 0;
            bool isCardinal = i % 15 == 0;
            float len = isCardinal ? 9.5f * s : isHour ? 6.2f * s : 2.4f * s;
            var pOut = AnalogClock.SquareRimPoint(i * 6, tickOuter);
            var pIn = AnalogClock.SquareRimPoint(i * 6, tickOuter - len);
            Color col = isCardinal ? Color.FromArgb(228, 228, 231)
                : isHour ? Color.FromArgb(158, 160, 170)
                : Color.FromArgb(140, 92, 94, 105);
            float w = isCardinal ? Math.Max(1.5f, 2.1f * s)
                : isHour ? Math.Max(1f, 1.3f * s)
                : Math.Max(0.7f, 0.7f * s);
            using var pen = new Pen(col, w) { StartCap = LineCap.Square, EndCap = LineCap.Square };
            g.DrawLine(pen, cx + pIn.X, cy + pIn.Y, cx + pOut.X, cy + pOut.Y);
        }

        var (hourDeg, minDeg, secDeg) = AnalogClock.HandAngles(t);
        var hp = AnalogClock.HandPoint(hourDeg, half * 0.48f);
        var mp = AnalogClock.HandPoint(minDeg, half * 0.70f);
        var sp = AnalogClock.HandPoint(secDeg, half * 0.76f);
        var st = AnalogClock.HandPoint(secDeg + 180, half * 0.16f);

        using (var hourPen = new Pen(Normal, Math.Max(2f, 3.2f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var minPen = new Pen(Color.FromArgb(244, 244, 245), Math.Max(1.4f, 2.1f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var secPen = new Pen(Color.LightSkyBlue, Math.Max(1f, 1.15f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(hourPen, cx, cy, cx + hp.X, cy + hp.Y);
            g.DrawLine(minPen, cx, cy, cx + mp.X, cy + mp.Y);
            g.DrawLine(secPen, cx + st.X, cy + st.Y, cx + sp.X, cy + sp.Y);
        }

        DrawCircle(g, cx, cy, 3.3f * s, Normal);
        DrawCircle(g, cx, cy, 1.3f * s, Background);
    }

    private static void DrawSciFiAnalogDial(Graphics g, RectangleF dial, DateTime t, byte dialAlpha, byte rimAlpha)
    {
        float size = dial.Width;
        float s = size / 116f;
        float cx = dial.Left + size / 2f;
        float cy = dial.Top + size / 2f;
        float half = size / 2f;

        Color cyan = Color.FromArgb(110, 230, 255);
        Color turq = Color.Turquoise;
        float c = size * 0.11f;
        var outer = RectangleF.Inflate(dial, -1f * s, -1f * s);
        var inner = RectangleF.Inflate(dial, -5f * s, -5f * s);
        var outerPts = AnalogClock.OctagonPoints(outer, c);
        var innerPts = AnalogClock.OctagonPoints(inner, Math.Max(3f * s, c - 2f * s));

        using (var fill = new SolidBrush(Color.FromArgb(dialAlpha, 6, 27, 46)))
        using (var rim = new Pen(Color.FromArgb(rimAlpha, turq), Math.Max(1f, 1.2f * s)))
        using (var subRim = new Pen(Color.FromArgb(Math.Max(24, dialAlpha / 2), turq), Math.Max(0.75f, 0.7f * s)))
        {
            g.FillPolygon(fill, outerPts);
            g.DrawPolygon(rim, outerPts);
            g.DrawPolygon(subRim, innerPts);
        }

        // 四隅のブラケット
        float brk = size * 0.12f;
        float l = outer.Left, tp = outer.Top, r = outer.Right, b = outer.Bottom;
        using (var bracket = new Pen(Color.FromArgb(rimAlpha, cyan), Math.Max(1.2f, 1.6f * s)) { LineJoin = LineJoin.Miter })
        {
            g.DrawLines(bracket, [new PointF(l, tp + c + brk), new(l, tp + c), new(l + c, tp), new(l + c + brk, tp)]);
            g.DrawLines(bracket, [new PointF(r - c - brk, tp), new(r - c, tp), new(r, tp + c), new(r, tp + c + brk)]);
            g.DrawLines(bracket, [new PointF(r, b - c - brk), new(r, b - c), new(r - c, b), new(r - c - brk, b)]);
            g.DrawLines(bracket, [new PointF(l + c + brk, b), new(l + c, b), new(l, b - c), new(l, b - c - brk)]);
        }

        // 薄い十字・レティクル線
        using (var grid = new Pen(Color.FromArgb(48, turq), Math.Max(0.7f, 0.7f * s)) { DashStyle = DashStyle.Dash })
        {
            float pad = 14f * s;
            g.DrawLine(grid, dial.Left + pad, cy, dial.Right - pad, cy);
            g.DrawLine(grid, cx, dial.Top + pad, cx, dial.Bottom - pad);
            float rad = half * 0.44f;
            g.DrawEllipse(grid, cx - rad, cy - rad, rad * 2f, rad * 2f);
        }

        float tickOuter = half - 10f * s;
        for (int i = 0; i < 60; i++)
        {
            if (i == 0)
            {
                using var chevron = new SolidBrush(cyan);
                g.FillPolygon(chevron, [new PointF(cx, dial.Top + 17.5f * s), new(cx - 4f * s, dial.Top + 9.5f * s), new(cx + 4f * s, dial.Top + 9.5f * s)]);
                continue;
            }

            bool isHour = i % 5 == 0;
            bool isCardinal = i % 15 == 0;
            if (!isHour)
            {
                if (i % 5 is 1 or 4)
                {
                    continue;
                }

                var pt = AnalogClock.SquareRimPoint(i * 6, tickOuter);
                DrawCircle(g, cx + pt.X, cy + pt.Y, 0.7f * s, Color.FromArgb(115, turq));
                continue;
            }

            float len = isCardinal ? 8.5f * s : 5.5f * s;
            var pOut = AnalogClock.SquareRimPoint(i * 6, tickOuter);
            var pIn = AnalogClock.SquareRimPoint(i * 6, tickOuter - len);
            Color col = isCardinal ? cyan : Color.FromArgb(190, turq);
            using var pen = new Pen(col, isCardinal ? Math.Max(1.4f, 2f * s) : Math.Max(0.9f, 1.1f * s));
            g.DrawLine(pen, cx + pIn.X, cy + pIn.Y, cx + pOut.X, cy + pOut.Y);
        }

        var (hourDeg, minDeg, secDeg) = AnalogClock.HandAngles(t);
        DrawTaperedHand(g, cx, cy, hourDeg, half * 0.47f, 2.6f * s, Color.FromArgb(242, cyan));
        DrawTaperedHand(g, cx, cy, minDeg, half * 0.69f, 1.9f * s, Color.FromArgb(216, 251, 255));

        var sp = AnalogClock.HandPoint(secDeg, half * 0.75f);
        var st = AnalogClock.HandPoint(secDeg + 180, half * 0.19f);
        using (var secPen = new Pen(turq, Math.Max(1f, 1.15f * s)))
        {
            g.DrawLine(secPen, cx + st.X, cy + st.Y, cx + sp.X, cy + sp.Y);
        }

        DrawCircle(g, cx, cy, 4.2f * s, Color.FromArgb(3, 17, 30));
        using (var ring = new Pen(cyan, Math.Max(1f, 1.5f * s)))
        {
            float r0 = 4.2f * s;
            g.DrawEllipse(ring, cx - r0, cy - r0, r0 * 2f, r0 * 2f);
        }
        DrawCircle(g, cx, cy, 1.3f * s, turq);
    }

    private static void DrawCyberAnalogDial(Graphics g, RectangleF dial, DateTime t, byte dialAlpha, byte rimAlpha)
    {
        float size = dial.Width;
        float s = size / 116f;
        float cx = dial.Left + size / 2f;
        float cy = dial.Top + size / 2f;
        float half = size / 2f;

        Color pink = Color.FromArgb(255, 70, 200);
        Color neonPink = Color.FromArgb(255, 12, 192);
        Color cyan = Color.Cyan;
        Color gold = Color.Gold;

        float cut = size * 0.12f;
        var outer = RectangleF.Inflate(dial, -1f * s, -1f * s);
        var dialPts = AnalogClock.CyberDialPoints(outer, cut, 2.5f * s);

        using (var fill = new SolidBrush(Color.FromArgb(dialAlpha, 27, 9, 36)))
        using (var rim = new Pen(Color.FromArgb(rimAlpha, 131, 72, 135), Math.Max(1f, 1.2f * s)))
        {
            g.FillPolygon(fill, dialPts);

            // 内部の薄い走査線と十字
            var innerState = g.Save();
            using var clip = new GraphicsPath();
            clip.AddPolygon(dialPts);
            g.SetClip(clip, CombineMode.Intersect);
            using (var scan = new Pen(Color.FromArgb(16, pink), 1f))
            {
                float step = Math.Max(3f, 4f * s);
                for (float y = outer.Top + step; y < outer.Bottom; y += step)
                {
                    g.DrawLine(scan, outer.Left, y, outer.Right, y);
                }
            }
            float pad = 12f * s;
            using (var crossH = new Pen(Color.FromArgb(36, pink), Math.Max(0.6f, 0.6f * s)))
            using (var crossV = new Pen(Color.FromArgb(36, cyan), Math.Max(0.6f, 0.6f * s)))
            {
                g.DrawLine(crossH, dial.Left + pad, cy, dial.Right - pad, cy);
                g.DrawLine(crossV, cx, dial.Top + pad, cx, dial.Bottom - pad);
            }
            g.Restore(innerState);

            g.DrawPolygon(rim, dialPts);
        }

        // 左上マゼンタ・右下シアンのネオン辺
        float l = outer.Left, tp = outer.Top, r = outer.Right, b = outer.Bottom;
        PointF[] tl = [new(l, tp + size * 0.56f), new(l, tp + cut), new(l + cut, tp), new(l + size * 0.58f, tp)];
        PointF[] br = [new(r, b - size * 0.56f), new(r, b - cut), new(r - cut, b), new(r - size * 0.58f, b)];
        DrawNeonPolyline(g, tl, neonPink, 1.6f * s);
        DrawNeonPolyline(g, br, cyan, 1.6f * s);

        float tickOuter = half - 10f * s;
        for (int i = 0; i < 60; i += 5)
        {
            if (i == 0)
            {
                // 12 時マーカー：外枠（DrawCyberCorner）の黄色斜線と同じ傾き（-0.60 / 0.68）
                var bars = AnalogClock.CyberTwelveMarkers(cx, dial.Top + 9.5f * s, 7.5f * s, 5.0f * s, 4.0f * s);
                using var goldBrush = new SolidBrush(gold);
                foreach (var poly in bars)
                {
                    g.FillPolygon(goldBrush, poly);
                }
                continue;
            }

            bool isCardinal = i % 15 == 0;
            float len = isCardinal ? 9f * s : 5.5f * s;
            var pOut = AnalogClock.SquareRimPoint(i * 6, tickOuter);
            var pIn = AnalogClock.SquareRimPoint(i * 6, tickOuter - len);
            Color col = isCardinal ? (i is 15 or 30 ? cyan : pink) : Color.FromArgb(184, 100, 176);
            using var pen = new Pen(col, isCardinal ? Math.Max(1.5f, 2.2f * s) : Math.Max(1f, 1.3f * s));
            g.DrawLine(pen, cx + pIn.X, cy + pIn.Y, cx + pOut.X, cy + pOut.Y);
        }

        var (hourDeg, minDeg, secDeg) = AnalogClock.HandAngles(t);
        var hp = AnalogClock.HandPoint(hourDeg, half * 0.47f);
        var mp = AnalogClock.HandPoint(minDeg, half * 0.70f);
        var sp = AnalogClock.HandPoint(secDeg, half * 0.76f);
        var st = AnalogClock.HandPoint(secDeg + 180, half * 0.17f);

        using (var hourGlow = new Pen(Color.FromArgb(72, neonPink), Math.Max(3.5f, 6.4f * s)) { StartCap = LineCap.Square, EndCap = LineCap.Square })
        using (var hourPen = new Pen(pink, Math.Max(2f, 3.1f * s)) { StartCap = LineCap.Square, EndCap = LineCap.Square })
        using (var minGlow = new Pen(Color.FromArgb(64, cyan), Math.Max(2.8f, 4.8f * s)) { StartCap = LineCap.Square, EndCap = LineCap.Square })
        using (var minPen = new Pen(cyan, Math.Max(1.4f, 2.1f * s)) { StartCap = LineCap.Square, EndCap = LineCap.Square })
        using (var secPen = new Pen(gold, Math.Max(1f, 1.2f * s)))
        {
            g.DrawLine(hourGlow, cx, cy, cx + hp.X, cy + hp.Y);
            g.DrawLine(hourPen, cx, cy, cx + hp.X, cy + hp.Y);
            g.DrawLine(minGlow, cx, cy, cx + mp.X, cy + mp.Y);
            g.DrawLine(minPen, cx, cy, cx + mp.X, cy + mp.Y);
            g.DrawLine(secPen, cx + st.X, cy + st.Y, cx + sp.X, cy + sp.Y);
        }

        float d = 4.2f * s;
        PointF[] pin = [new(cx, cy - d), new(cx + d, cy), new(cx, cy + d), new(cx - d, cy)];
        using (var pinFill = new SolidBrush(ThemeBackground(OverlayTheme.Cyberpunk)))
        using (var pinRim = new Pen(gold, Math.Max(1f, 1.4f * s)))
        {
            g.FillPolygon(pinFill, pin);
            g.DrawPolygon(pinRim, pin);
        }
    }

    private void DrawAnalogDatePanel(Graphics g, RectangleF area, DateTime t)
    {
        var (year, monthDay) = AnalogClock.DateParts(_theme, t);
        bool styled = _theme != OverlayTheme.Classic;
        bool cyber = _theme == OverlayTheme.Cyberpunk;
        FontStyle style = styled ? FontStyle.Bold : FontStyle.Regular;

        float s = area.Height / 116f;
        float divX = area.Left - Gap;
        if (cyber)
        {
            // 区切り線は縦に保ち、文字盤と日付領域の干渉を防ぐ（斜線は 12 時マーカーのみに適用）
            using var divPen = new Pen(Color.FromArgb(90, 255, 12, 192), Math.Max(1f, 1.2f * s));
            g.DrawLine(divPen, divX, area.Top + 12f * s, divX, area.Bottom - 12f * s);
        }
        else
        {
            Color divColor = styled ? Color.FromArgb(72, Color.Turquoise) : Color.FromArgb(140, 69, 69, 79);
            using var divPen = new Pen(divColor, Math.Max(1f, 1f * s));
            g.DrawLine(divPen, divX, area.Top + 12f * s, divX, area.Bottom - 12f * s);
        }

        Color yearColor = _theme switch
        {
            OverlayTheme.SciFi => Color.Turquoise,
            OverlayTheme.Cyberpunk => Color.FromArgb(255, 70, 200),
            _ => Color.FromArgb(158, 160, 168),
        };
        Color mdColor = ClockDateColor(_theme) ?? ClockColor(_theme);
        Color ruleColor = _theme switch
        {
            OverlayTheme.SciFi => Color.FromArgb(140, Color.Turquoise),
            OverlayTheme.Cyberpunk => Color.FromArgb(140, 255, 70, 200),
            _ => Color.FromArgb(110, 110, 113, 124),
        };

        float maxTextW = Math.Max(10f, area.Width - Gap * 2f);
        using var yearFont = FitConsolasFont(g, year, maxTextW, (float)(BaseFontSize * _scale * 1.05), style);
        using var mdFont = FitConsolasFont(g, monthDay, maxTextW, (float)(BaseFontSize * _scale * 1.45), style);
        using var yearBrush = new SolidBrush(yearColor);
        using var mdBrush = new SolidBrush(mdColor);
        using var rulePen = new Pen(ruleColor, Math.Max(1f, 1f * s));
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };

        float cy = area.Top + area.Height / 2f;
        float rulePad = Math.Min(8f * s, area.Width * 0.12f);
        float ruleY = cy - 2f * s;

        var yearBounds = GlyphBounds(g, year, yearFont);
        float yearBottom = ruleY - 7f * s;
        float yearTop = yearBottom - yearBounds.Bottom;
        g.DrawString(year, yearFont, yearBrush, new RectangleF(area.Left, yearTop, area.Width, yearFont.GetHeight(g) + 2f), sf);

        g.DrawLine(rulePen, area.Left + rulePad, ruleY, area.Right - rulePad, ruleY);

        var mdBounds = GlyphBounds(g, monthDay, mdFont);
        float mdCenterY = ruleY + 8f * s + mdBounds.Height / 2f;
        float mdTop = mdCenterY - mdBounds.Height / 2f - mdBounds.Top;
        g.DrawString(monthDay, mdFont, mdBrush, new RectangleF(area.Left, mdTop, area.Width, mdFont.GetHeight(g) + 2f), sf);
    }

    private static Font FitConsolasFont(Graphics g, string text, float maxWidth, float targetPt, FontStyle style)
    {
        float pt = Math.Max(6f, targetPt);
        var font = new Font("Consolas", pt, style);
        float width = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;
        if (width > maxWidth && width > 1f)
        {
            font.Dispose();
            pt = Math.Max(6f, pt * (maxWidth / width) * 0.96f);
            font = new Font("Consolas", pt, style);
        }
        return font;
    }

    private static void DrawTaperedHand(Graphics g, float cx, float cy, double angleDeg, float length, float halfBase, Color color)
    {
        var tip = AnalogClock.HandPoint(angleDeg, length);
        var side = AnalogClock.HandPoint(angleDeg + 90.0, halfBase);
        using var brush = new SolidBrush(color);
        g.FillPolygon(brush,
        [
            new PointF(cx - side.X, cy - side.Y),
            new PointF(cx + tip.X, cy + tip.Y),
            new PointF(cx + side.X, cy + side.Y),
        ]);
    }

    private static void DrawNeonPolyline(Graphics g, PointF[] points, Color color, float coreWidth)
    {
        using var glow = new Pen(Color.FromArgb(72, color), Math.Max(2.5f, coreWidth * 2.8f)) { LineJoin = LineJoin.Miter };
        using var core = new Pen(Color.FromArgb(242, color), Math.Max(1.1f, coreWidth)) { LineJoin = LineJoin.Miter };
        g.DrawLines(glow, points);
        g.DrawLines(core, points);
    }

    private static void DrawCircle(Graphics g, float cx, float cy, float radius, Color color)
    {
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, cx - radius, cy - radius, radius * 2f, radius * 2f);
    }

    private static GraphicsPath RoundedRectPath(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
