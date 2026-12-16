using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CorsairLink.Controller;

// ---------------------------------------------------------------- model (lcd-layouts/*.json)

/// <summary>A screen design: a background and layers drawn in order on the 480x480 round panel.</summary>
public sealed class LcdLayout
{
    public string Name { get; set; } = "Diseño";
    public LcdBackground Background { get; set; } = new();
    public List<LcdLayer> Layers { get; set; } = new();
}

public sealed class LcdBackground
{
    /// <summary>solid | linear | radial | image | animation</summary>
    public string Type { get; set; } = "solid";
    public List<string> Colors { get; set; } = new() { "#07080d" };
    public float Angle { get; set; } = 90;
    /// <summary>Picture file (type image) or, for type animation, a GIF, a video (mp4, webm, mov...) or a folder of images.</summary>
    public string? Image { get; set; }
    /// <summary>Animation: frames per second sent to the screen (videos and folders are converted at this rate).</summary>
    public int Fps { get; set; } = 15;
    /// <summary>Animation: longest part of the source that is used, in seconds.</summary>
    public int MaxSeconds { get; set; } = 30;
    /// <summary>0..1 black veil over the image/gradient.</summary>
    public float Dim { get; set; }
    public List<LcdHalo> Halos { get; set; } = new();
}

public sealed class LcdHalo
{
    public float X { get; set; } = 240;
    public float Y { get; set; } = 240;
    public float Radius { get; set; } = 200;
    public string Color { get; set; } = "#8b5cff";
    /// <summary>0..1</summary>
    public float Intensity { get; set; } = 0.35f;
}

/// <summary>Fill of a shape or text.</summary>
public sealed class LcdPaint
{
    /// <summary>solid | gradient (along the shape) | value (one color picked by the sensor value)</summary>
    public string Mode { get; set; } = "solid";
    public List<string> Colors { get; set; } = new() { "#ffffff" };
    /// <summary>Linear gradient angle for text/cards.</summary>
    public float Angle { get; set; }
}

public sealed class LcdLayer
{
    /// <summary>arc | value | text | card</summary>
    public string Type { get; set; } = "text";
    public string Name { get; set; } = "";
    public bool Visible { get; set; } = true;
    /// <summary>always | normal (hidden in beast mode) | beast (only in beast mode)</summary>
    public string Show { get; set; } = "always";
    /// <summary>Center, in panel pixels.</summary>
    public float X { get; set; } = 240;
    public float Y { get; set; } = 240;
    public float Rotation { get; set; }
    public float Opacity { get; set; } = 1;

    // data
    /// <summary>liquid | cpu | gpu | a sensor id from the app.</summary>
    public string? Sensor { get; set; }
    public double Min { get; set; }
    public double Max { get; set; } = 100;

    // look
    public LcdPaint Paint { get; set; } = new();
    /// <summary>Color used instead of the paint while beast mode is on (null: no change).</summary>
    public string? BeastColor { get; set; } = "#ff5468";
    public float Glow { get; set; }
    public float GlowIntensity { get; set; } = 0.35f;

    // arc
    /// <summary>Radius to the middle of the stroke; 0 = touching the edge of the screen.</summary>
    public float Radius { get; set; } = 200;
    public float Thickness { get; set; } = 24;
    public float Start { get; set; } = 135;
    public float Sweep { get; set; } = 270;
    public bool RoundCaps { get; set; } = true;
    public string TrackColor { get; set; } = "#ffffff";
    public float TrackOpacity { get; set; } = 0.11f;
    public int Ticks { get; set; }
    public float TickLength { get; set; } = 10;
    public int Segments { get; set; }

    // text / value
    /// <summary>Text with tokens: {liquid} {cpu} {gpu} {value} {alert} {time} {date} {sensor:id}.</summary>
    public string Text { get; set; } = "";
    public string Font { get; set; } = "Geist";
    public float Size { get; set; } = 40;
    public int Weight { get; set; } = 400;
    public bool Italic { get; set; }
    public float LetterSpacing { get; set; }
    public int Decimals { get; set; }
    public string Unit { get; set; } = "";
    public string Prefix { get; set; } = "";
    public bool Uppercase { get; set; }
    /// <summary>left | center | right (X is that edge / the center).</summary>
    public string Align { get; set; } = "center";
    public float Outline { get; set; }
    public string OutlineColor { get; set; } = "#000000";

    // card
    public float Width { get; set; } = 140;
    public float Height { get; set; } = 60;
    public float Corner { get; set; } = 16;
    public float Border { get; set; } = 1;
    public string BorderColor { get; set; } = "#ffffff";
    public float BorderOpacity { get; set; } = 0.12f;
}

/// <summary>What the layers can show.</summary>
public sealed record LcdValues(double? Liquid, double? Cpu, double? Gpu, string? Alert, IReadOnlyDictionary<string, double?>? Sensors = null)
{
    public bool Beast => Alert is not null;

    public double? Get(string? sensor) => sensor?.ToLowerInvariant() switch
    {
        null or "" => null,
        "liquid" => Liquid,
        "cpu" => Cpu,
        "gpu" => Gpu,
        _ => Sensors is not null && Sensors.TryGetValue(sensor!, out var v) ? v : null,
    };
}

// ---------------------------------------------------------------- storage

public static class LcdLayouts
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static string Directory => Path.Combine(CorsairLink.LightingConfig.ConfigDirectory, "lcd-layouts");

    public static string FileFor(string name) => Path.Combine(Directory, Slug(name) + ".json");

    /// <summary>Writes the starting templates the first time (never overwrites the user's files).</summary>
    public static void EnsureTemplates()
    {
        System.IO.Directory.CreateDirectory(Directory);
        foreach (var layout in LcdTemplates.All())
        {
            var file = FileFor(layout.Name);
            if (!File.Exists(file))
            {
                File.WriteAllText(file, JsonSerializer.Serialize(layout, Json));
            }
        }
    }

    public static List<LcdLayout> List()
    {
        var list = new List<LcdLayout>();
        if (!System.IO.Directory.Exists(Directory))
        {
            return list;
        }

        foreach (var file in System.IO.Directory.GetFiles(Directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (Parse(File.ReadAllText(file)) is { } layout)
            {
                list.Add(layout);
            }
        }

        return list;
    }

    public static LcdLayout? Load(string? name) =>
        name is not null && File.Exists(FileFor(name)) ? Parse(File.ReadAllText(FileFor(name))) : null;

    public static LcdLayout? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<LcdLayout>(json, Json);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(LcdLayout layout)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(FileFor(layout.Name), JsonSerializer.Serialize(layout, Json));
    }

    public static void Delete(string name)
    {
        if (File.Exists(FileFor(name)))
        {
            File.Delete(FileFor(name));
        }
    }

    private static string Slug(string name)
    {
        var s = Regex.Replace(name.Trim().ToLowerInvariant(), @"[^\p{L}\p{N}]+", "-").Trim('-');
        return s.Length == 0 ? "diseno" : s;
    }
}

// ---------------------------------------------------------------- renderer

public static class LcdLayoutRenderer
{
    public const int Size = LcdScreen.Size;
    private const float C = Size / 2f;
    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
    private static readonly Dictionary<string, Image?> Images = new(StringComparer.OrdinalIgnoreCase);

    public static byte[] RenderJpeg(LcdLayout layout, LcdValues values, int quality = 88)
    {
        using var bmp = Render(layout, values);
        return EncodeJpeg(bmp, quality);
    }

    public static byte[] EncodeJpeg(Image image, int quality = 88)
    {
        using var ms = new MemoryStream();
        using var p = new EncoderParameters(1);
        p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
        image.Save(ms, Jpeg, p);
        return ms.ToArray();
    }

    public static Bitmap Render(LcdLayout layout, LcdValues values)
    {
        var bmp = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        Quality(g);
        Background(g, layout.Background);
        DrawOverlay(g, layout, values);
        return bmp;
    }

    /// <summary>
    /// Everything drawn over the background (veil, halos and layers) on a transparent bitmap. With an animated
    /// background it is drawn once per change of the values and laid over every frame (<see cref="ComposeJpeg"/>).
    /// </summary>
    public static Bitmap RenderOverlay(LcdLayout layout, LcdValues values)
    {
        var bmp = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        Quality(g);
        DrawOverlay(g, layout, values);
        return bmp;
    }

    /// <summary>True when something has to be drawn over an animated background frame.</summary>
    public static bool HasOverlay(LcdLayout layout) =>
        layout.Background.Dim > 0 || layout.Background.Halos.Count > 0 || layout.Layers.Any(l => l.Visible && l.Opacity > 0);

    /// <summary>A frame JPEG (480x480) with the overlay on top, as a new JPEG.</summary>
    public static byte[] ComposeJpeg(byte[] frameJpeg, Bitmap? overlay, int quality = 85)
    {
        using var frame = Image.FromStream(new MemoryStream(frameJpeg));
        using var bmp = new Bitmap(Size, Size, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.DrawImage(frame, 0, 0, Size, Size);
            if (overlay is not null)
            {
                g.DrawImage(overlay, 0, 0, Size, Size);
            }
        }

        return EncodeJpeg(bmp, quality);
    }

    private static void Quality(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
    }

    private static void DrawOverlay(Graphics g, LcdLayout layout, LcdValues values)
    {
        Veil(g, layout.Background);
        foreach (var layer in layout.Layers)
        {
            if (!layer.Visible || (layer.Show == "beast" && !values.Beast) || (layer.Show == "normal" && values.Beast) || layer.Opacity <= 0)
            {
                continue;
            }

            try
            {
                DrawLayer(g, layer, values);
            }
            catch
            {
                // a broken layer never stops the others
            }
        }
    }

    private static void DrawLayer(Graphics g, LcdLayer layer, LcdValues values)
    {
        // opacity: draw into a layer bitmap only when needed
        if (layer.Opacity < 0.999f)
        {
            using var tmp = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
            using (var tg = Graphics.FromImage(tmp))
            {
                tg.SmoothingMode = g.SmoothingMode;
                tg.PixelOffsetMode = g.PixelOffsetMode;
                tg.TextRenderingHint = g.TextRenderingHint;
                DrawLayerCore(tg, layer, values);
            }

            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix { Matrix33 = Math.Clamp(layer.Opacity, 0, 1) });
            g.DrawImage(tmp, new Rectangle(0, 0, Size, Size), 0, 0, Size, Size, GraphicsUnit.Pixel, attrs);
            return;
        }

        DrawLayerCore(g, layer, values);
    }

    private static void DrawLayerCore(Graphics g, LcdLayer layer, LcdValues values)
    {
        var state = g.Save();
        if (layer.Rotation != 0)
        {
            g.TranslateTransform(layer.X, layer.Y);
            g.RotateTransform(layer.Rotation);
            g.TranslateTransform(-layer.X, -layer.Y);
        }

        switch (layer.Type)
        {
            case "arc": Arc(g, layer, values); break;
            case "card": Card(g, layer, values); break;
            case "value": Text(g, layer, values, ValueText(layer, values)); break;
            default: Text(g, layer, values, Expand(layer.Text, layer, values)); break;
        }

        g.Restore(state);
    }

    // ------------------------------------------------ background

    private static void Background(Graphics g, LcdBackground bg)
    {
        var rect = new Rectangle(0, 0, Size, Size);
        var colors = bg.Colors.Select(ParseColor).DefaultIfEmpty(Color.Black).ToList();
        switch (bg.Type)
        {
            case "linear" when colors.Count > 1:
                using (var brush = new LinearGradientBrush(rect, colors[0], colors[^1], bg.Angle))
                {
                    brush.InterpolationColors = Blend(colors);
                    g.FillRectangle(brush, rect);
                }

                break;
            case "radial" when colors.Count > 1:
                g.Clear(colors[^1]);
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(-Size * 0.21f, -Size * 0.21f, Size * 1.42f, Size * 1.42f);
                    using var brush = new PathGradientBrush(path) { CenterPoint = new PointF(C, C) };
                    var reversed = Enumerable.Reverse(colors).ToList(); // PathGradient blends from the edge inwards
                    brush.InterpolationColors = Blend(reversed);
                    g.FillPath(brush, path);
                }

                break;
            case "image" when bg.Image is not null && LoadImage(bg.Image) is { } img:
                g.Clear(Color.Black);
                var scale = Math.Max(Size / (float)img.Width, Size / (float)img.Height);
                var w = img.Width * scale;
                var h = img.Height * scale;
                g.DrawImage(img, (Size - w) / 2, (Size - h) / 2, w, h);
                break;
            case "animation":
                g.Clear(Color.Black); // frames are laid in by the service; until they are ready the screen is black
                break;
            default:
                g.Clear(colors[0]);
                break;
        }

    }

    /// <summary>Black veil and halos, drawn over the background.</summary>
    private static void Veil(Graphics g, LcdBackground bg)
    {
        if (bg.Dim > 0)
        {
            using var veil = new SolidBrush(Color.FromArgb((int)(Math.Clamp(bg.Dim, 0, 1) * 255), Color.Black));
            g.FillRectangle(veil, new Rectangle(0, 0, Size, Size));
        }

        foreach (var halo in bg.Halos)
        {
            Halo(g, halo.X, halo.Y, halo.Radius, ParseColor(halo.Color), halo.Intensity);
        }
    }

    private static void Halo(Graphics g, float x, float y, float radius, Color color, float intensity)
    {
        if (radius <= 1 || intensity <= 0)
        {
            return;
        }

        using var path = new GraphicsPath();
        path.AddEllipse(x - radius, y - radius, radius * 2, radius * 2);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb((int)(Math.Clamp(intensity, 0, 1) * 255), color),
            SurroundColors = [Color.FromArgb(0, color)],
        };
        g.FillPath(brush, path);
    }

    // ------------------------------------------------ arc

    private static void Arc(Graphics g, LcdLayer l, LcdValues values)
    {
        var r = l.Radius <= 0 ? C - l.Thickness / 2 - 1 : l.Radius;
        var rect = new RectangleF(l.X - r, l.Y - r, r * 2, r * 2);
        var cap = l.RoundCaps ? LineCap.Round : LineCap.Flat;
        var t = Fraction(l, values);
        var beast = values.Beast && l.BeastColor is not null ? ParseColor(l.BeastColor) : (Color?)null;

        if (l.TrackOpacity > 0)
        {
            using var track = new Pen(WithAlpha(ParseColor(l.TrackColor), l.TrackOpacity), l.Thickness) { StartCap = cap, EndCap = cap };
            if (l.Segments > 1)
            {
                Segmented(g, track, rect, l, 1);
            }
            else
            {
                g.DrawArc(track, rect, l.Start, l.Sweep);
            }
        }

        if (l.Ticks > 1)
        {
            using var tick = new Pen(WithAlpha(ParseColor(l.TrackColor), Math.Max(0.25f, l.TrackOpacity * 2)), 2);
            for (var i = 0; i < l.Ticks; i++)
            {
                var a = (l.Start + l.Sweep * i / (l.Ticks - 1)) * Math.PI / 180;
                var r0 = r - l.Thickness / 2 - 4;
                var r1 = r0 - l.TickLength;
                g.DrawLine(tick, l.X + (float)(Math.Cos(a) * r0), l.Y + (float)(Math.Sin(a) * r0), l.X + (float)(Math.Cos(a) * r1), l.Y + (float)(Math.Sin(a) * r1));
            }
        }

        if (t is null)
        {
            return;
        }

        var sweep = (float)(l.Sweep * t.Value);
        if (Math.Abs(sweep) < 0.5f)
        {
            sweep = Math.Sign(l.Sweep) * 0.5f;
        }

        if (l.Glow > 0)
        {
            var glowColor = beast ?? PaintAt(l.Paint, t.Value * 0.7, t.Value);
            for (var i = 3; i >= 1; i--)
            {
                using var glow = new Pen(WithAlpha(glowColor, l.GlowIntensity / 3f), l.Thickness + l.Glow * i / 1.5f) { StartCap = cap, EndCap = cap };
                g.DrawArc(glow, rect, l.Start, sweep);
            }
        }

        if (l.Segments > 1)
        {
            var lit = (int)Math.Round(l.Segments * t.Value);
            for (var i = 0; i < lit; i++)
            {
                var color = beast ?? PaintAt(l.Paint, (i + 0.5) / l.Segments, t.Value);
                using var pen = new Pen(color, l.Thickness) { StartCap = cap, EndCap = cap };
                Segment(g, pen, rect, l, i);
            }

            return;
        }

        if (beast is null && l.Paint.Mode == "gradient" && l.Paint.Colors.Count > 1)
        {
            const int steps = 120;
            var step = l.Sweep / steps;
            for (var i = 0; i < steps; i++)
            {
                var a0 = i * step;
                if (Math.Abs(a0) >= Math.Abs(sweep))
                {
                    break;
                }

                var seg = Math.Sign(step) * Math.Min(Math.Abs(step) + 0.8f, Math.Abs(sweep - a0));
                using var pen = new Pen(PaintAt(l.Paint, i / (double)steps, t.Value), l.Thickness)
                {
                    StartCap = i == 0 ? cap : LineCap.Flat,
                    EndCap = Math.Abs(a0 + step) >= Math.Abs(sweep) ? cap : LineCap.Flat,
                };
                g.DrawArc(pen, rect, l.Start + a0, seg);
            }

            return;
        }

        using (var pen = new Pen(beast ?? PaintAt(l.Paint, t.Value, t.Value), l.Thickness) { StartCap = cap, EndCap = cap })
        {
            g.DrawArc(pen, rect, l.Start, sweep);
        }
    }

    private static void Segmented(Graphics g, Pen pen, RectangleF rect, LcdLayer l, double fraction)
    {
        for (var i = 0; i < (int)(l.Segments * fraction); i++)
        {
            Segment(g, pen, rect, l, i);
        }
    }

    private static void Segment(Graphics g, Pen pen, RectangleF rect, LcdLayer l, int i)
    {
        var each = l.Sweep / l.Segments;
        var gap = Math.Min(Math.Abs(each) * 0.35f, 4f) * Math.Sign(each);
        g.DrawArc(pen, rect, l.Start + each * i + gap / 2, each - gap);
    }

    // ------------------------------------------------ card

    private static void Card(Graphics g, LcdLayer l, LcdValues values)
    {
        var rect = new RectangleF(l.X - l.Width / 2, l.Y - l.Height / 2, l.Width, l.Height);
        using var path = Rounded(rect, l.Corner);
        if (l.Glow > 0)
        {
            var glowColor = values.Beast && l.BeastColor is not null ? ParseColor(l.BeastColor) : PaintAt(l.Paint, 0.5, Fraction(l, values) ?? 0);
            for (var i = 3; i >= 1; i--)
            {
                using var pen = new Pen(WithAlpha(glowColor, l.GlowIntensity / 4f), l.Glow * i / 1.5f) { LineJoin = LineJoin.Round };
                g.DrawPath(pen, path);
            }
        }

        using (var brush = Brush(l, values, rect))
        {
            g.FillPath(brush, path);
        }

        if (l.Border > 0 && l.BorderOpacity > 0)
        {
            using var pen = new Pen(WithAlpha(ParseColor(l.BorderColor), l.BorderOpacity), l.Border);
            g.DrawPath(pen, path);
        }
    }

    // ------------------------------------------------ text

    private static string ValueText(LcdLayer l, LcdValues values)
    {
        var v = values.Get(l.Sensor);
        var number = v is { } x ? x.ToString("F" + Math.Clamp(l.Decimals, 0, 3), CultureInfo.GetCultureInfo("es-ES")) : "--";
        return l.Prefix + number + l.Unit;
    }

    private static readonly Regex Token = new(@"\{(\w+)(?::([^}]+))?\}", RegexOptions.Compiled);

    private static string Expand(string text, LcdLayer l, LcdValues values) => Token.Replace(text, m =>
    {
        var es = CultureInfo.GetCultureInfo("es-ES");
        string Num(double? v) => v is { } x ? x.ToString("F" + Math.Clamp(l.Decimals, 0, 3), es) : "--";
        return m.Groups[1].Value.ToLowerInvariant() switch
        {
            "liquid" => Num(values.Liquid),
            "cpu" => Num(values.Cpu),
            "gpu" => Num(values.Gpu),
            "value" => Num(values.Get(l.Sensor)),
            "sensor" => Num(values.Get(m.Groups[2].Value)),
            "alert" => values.Alert ?? "",
            "time" => DateTime.Now.ToString("HH:mm", es),
            "date" => DateTime.Now.ToString("ddd d MMM", es),
            _ => m.Value,
        };
    });

    private static void Text(Graphics g, LcdLayer l, LcdValues values, string text)
    {
        if (l.Uppercase)
        {
            text = text.ToUpper(CultureInfo.GetCultureInfo("es-ES"));
        }

        if (text.Length == 0 || l.Size <= 0)
        {
            return;
        }

        var (family, style) = LcdFonts.Resolve(l.Font, l.Weight, l.Italic);
        using var path = new GraphicsPath();
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

        // lay out character by character when there is letter spacing, else as one run
        float x = 0;
        if (Math.Abs(l.LetterSpacing) < 0.01f)
        {
            path.AddString(text, family, (int)style, l.Size, new PointF(0, 0), format);
        }
        else
        {
            using var font = new Font(family, l.Size, style, GraphicsUnit.Pixel);
            foreach (var ch in StringInfoElements(text))
            {
                path.AddString(ch, family, (int)style, l.Size, new PointF(x, 0), format);
                x += g.MeasureString(ch, font, PointF.Empty, format).Width + l.LetterSpacing;
            }
        }

        var bounds = path.GetBounds();
        if (bounds.Width <= 0)
        {
            return;
        }

        // place: X by alignment of the ink, Y = vertical center of the ink
        var dx = l.Align switch
        {
            "left" => l.X - bounds.Left,
            "right" => l.X - bounds.Right,
            _ => l.X - (bounds.Left + bounds.Width / 2),
        };
        var dy = l.Y - (bounds.Top + bounds.Height / 2);
        using (var m = new Matrix())
        {
            m.Translate(dx, dy);
            path.Transform(m);
        }

        var placed = path.GetBounds();
        if (l.Glow > 0)
        {
            var glowColor = values.Beast && l.BeastColor is not null ? ParseColor(l.BeastColor) : PaintAt(l.Paint, 0.5, Fraction(l, values) ?? 0);
            for (var i = 3; i >= 1; i--)
            {
                using var pen = new Pen(WithAlpha(glowColor, l.GlowIntensity / 4f), l.Glow * i / 1.5f) { LineJoin = LineJoin.Round };
                g.DrawPath(pen, path);
            }
        }

        if (l.Outline > 0)
        {
            using var pen = new Pen(ParseColor(l.OutlineColor), l.Outline * 2) { LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }

        using var brush = Brush(l, values, placed);
        g.FillPath(brush, path);
    }

    private static IEnumerable<string> StringInfoElements(string text)
    {
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            yield return e.GetTextElement();
        }
    }

    // ------------------------------------------------ paint helpers

    private static Brush Brush(LcdLayer l, LcdValues values, RectangleF rect)
    {
        if (values.Beast && l.BeastColor is not null && l.Type != "card")
        {
            return new SolidBrush(ParseColor(l.BeastColor));
        }

        var colors = l.Paint.Colors.Select(ParseColor).DefaultIfEmpty(Color.White).ToList();
        if (l.Paint.Mode == "gradient" && colors.Count > 1 && rect.Width > 0 && rect.Height > 0)
        {
            var inflated = RectangleF.Inflate(rect, 1, 1);
            var brush = new LinearGradientBrush(inflated, colors[0], colors[^1], l.Paint.Angle);
            brush.InterpolationColors = Blend(colors);
            return brush;
        }

        var t = Fraction(l, values) ?? 0;
        return new SolidBrush(l.Paint.Mode == "value" ? PaintAt(l.Paint, t, t) : colors[0]);
    }

    /// <summary>Color of the paint at a position (gradient) or for the value (value mode).</summary>
    private static Color PaintAt(LcdPaint paint, double position, double value)
    {
        var colors = paint.Colors.Select(ParseColor).DefaultIfEmpty(Color.White).ToList();
        if (colors.Count == 1 || paint.Mode == "solid")
        {
            return colors[0];
        }

        var t = Math.Clamp(paint.Mode == "value" ? value : position, 0, 1) * (colors.Count - 1);
        var i = Math.Min((int)t, colors.Count - 2);
        return Mix(colors[i], colors[i + 1], t - i);
    }

    private static double? Fraction(LcdLayer l, LcdValues values)
    {
        var v = values.Get(l.Sensor);
        if (v is null)
        {
            return null;
        }

        var span = l.Max - l.Min;
        return span == 0 ? 0 : Math.Clamp((v.Value - l.Min) / span, 0, 1);
    }

    private static ColorBlend Blend(IReadOnlyList<Color> colors) => new(colors.Count)
    {
        Colors = colors.ToArray(),
        Positions = colors.Select((_, i) => colors.Count == 1 ? 0f : i / (float)(colors.Count - 1)).ToArray(),
    };

    private static Color Mix(Color a, Color b, double k) =>
        Color.FromArgb((int)(a.A + (b.A - a.A) * k), (int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));

    private static Color WithAlpha(Color c, float alpha) => Color.FromArgb((int)(Math.Clamp(alpha, 0, 1) * c.A), c);

    public static Color ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return Color.White;
        }

        var s = hex.Trim().TrimStart('#');
        try
        {
            return s.Length switch
            {
                6 => Color.FromArgb(Convert.ToInt32(s[..2], 16), Convert.ToInt32(s[2..4], 16), Convert.ToInt32(s[4..6], 16)),
                8 => Color.FromArgb(Convert.ToInt32(s[6..8], 16), Convert.ToInt32(s[..2], 16), Convert.ToInt32(s[2..4], 16), Convert.ToInt32(s[4..6], 16)),
                3 => Color.FromArgb(Convert.ToInt32(new string(s[0], 2), 16), Convert.ToInt32(new string(s[1], 2), 16), Convert.ToInt32(new string(s[2], 2), 16)),
                _ => Color.White,
            };
        }
        catch
        {
            return Color.White;
        }
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            p.AddRectangle(r);
            return p;
        }

        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static Image? LoadImage(string path)
    {
        lock (Images)
        {
            if (!Images.TryGetValue(path, out var img))
            {
                try
                {
                    img = File.Exists(path) ? Image.FromStream(new MemoryStream(File.ReadAllBytes(path))) : null;
                }
                catch
                {
                    img = null;
                }

                Images[path] = img;
            }

            return img;
        }
    }
}

/// <summary>Geist in all its weights (bundled), or any font installed in Windows.</summary>
public static class LcdFonts
{
    private static readonly PrivateFontCollection Bundled = Load();
    private static readonly string[] WeightNames = ["Thin", "ExtraLight", "Light", "Regular", "Medium", "SemiBold", "Bold", "ExtraBold", "Black"];

    private static PrivateFontCollection Load()
    {
        var pfc = new PrivateFontCollection();
        foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts"), Path.Combine(AppContext.BaseDirectory, "Fonts") })
        {
            if (System.IO.Directory.Exists(dir))
            {
                foreach (var f in System.IO.Directory.GetFiles(dir, "*.ttf"))
                {
                    pfc.AddFontFile(f);
                }
            }
        }

        return pfc;
    }

    /// <summary>Font names for the editor: bundled Geist first, then the installed families.</summary>
    public static IReadOnlyList<string> Names()
    {
        using var installed = new InstalledFontCollection();
        return new[] { "Geist" }.Concat(installed.Families.Select(f => f.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static (FontFamily Family, FontStyle Style) Resolve(string name, int weight, bool italic)
    {
        var w = Math.Clamp((int)Math.Round(weight / 100.0), 1, 9);
        var style = italic ? FontStyle.Italic : FontStyle.Regular;
        if (name.Equals("Geist", StringComparison.OrdinalIgnoreCase))
        {
            // each bundled weight is its own GDI family: "Geist Black", "Geist Light", ... ("Geist" = Regular)
            for (var d = 0; d < 9; d++)
            {
                foreach (var candidate in new[] { w + d, w - d })
                {
                    if (candidate is < 1 or > 9)
                    {
                        continue;
                    }

                    var familyName = candidate == 4 ? "Geist" : "Geist " + WeightNames[candidate - 1];
                    var family = Bundled.Families.FirstOrDefault(f => f.Name.Equals(familyName, StringComparison.OrdinalIgnoreCase));
                    if (family is not null && family.IsStyleAvailable(style))
                    {
                        return (family, style);
                    }

                    if (family is not null && family.IsStyleAvailable(FontStyle.Regular))
                    {
                        return (family, FontStyle.Regular);
                    }
                }
            }
        }

        FontFamily installed;
        try
        {
            installed = new FontFamily(name);
        }
        catch
        {
            installed = new FontFamily("Segoe UI");
        }

        if (weight >= 600)
        {
            style |= FontStyle.Bold;
        }

        if (!installed.IsStyleAvailable(style))
        {
            style = installed.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;
        }

        return (installed, style);
    }
}
