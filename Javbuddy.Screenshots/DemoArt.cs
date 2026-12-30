using System.Numerics;
using SkiaSharp;

namespace Javbuddy.Screenshots;

/// <summary>Draws every picture of the demo library: abstract covers, portraits without a face, and the room of the VR video.</summary>
internal static class DemoArt
{
    /// <summary>A colour of its own for each movie, close to its studio's.</summary>
    public static float HueOf(DemoMovie movie) => (movie.Studio.Hue + int.Parse(movie.Code[(movie.Code.IndexOf('-') + 1)..]) * 37 % 60 - 30 + 360) % 360;

    public static byte[] Poster(DemoMovie movie) => Draw(600, 900, canvas => DrawFront(canvas, movie, new SKRect(0, 0, 600, 900)));

    /// <summary>A DVD cover opened flat: the back, the spine, and the front on the right.</summary>
    public static byte[] Fanart(DemoMovie movie) => Draw(1600, 1076, canvas =>
    {
        const float front = 1600 - 757, spine = 40;
        Fill(canvas, new SKRect(0, 0, front - spine, 1076), HueOf(movie), 0.5f);
        using var spinePaint = new SKPaint { Color = SKColor.FromHsl(HueOf(movie), 45, 18) };
        canvas.DrawRect(front - spine, 0, spine, 1076, spinePaint);
        for (var i = 0; i < 4; i++)
        {
            Panel(canvas, new SKRect(60 + i % 2 * 350, 330 + i / 2 * 300, 380 + i % 2 * 350, 590 + i / 2 * 300), (HueOf(movie) + 40 + 25 * i) % 360, movie.Studio);
        }
        Text(canvas, movie.Title, (front - spine) / 2, 170, 54);
        Text(canvas, string.Join(" · ", movie.Cast.Select(a => a.Name)), (front - spine) / 2, 235, 28);
        DrawFront(canvas, movie, new SKRect(front, 0, 1600, 1076));
    });

    public static byte[] Still(DemoMovie movie, int number) => Draw(1280, 720, canvas =>
    {
        Fill(canvas, new SKRect(0, 0, 1280, 720), (HueOf(movie) + 43 * number) % 360);
        Motif(canvas, movie.Studio, new SKPoint(640, 300), 190);
        Text(canvas, $"{movie.Code} · still {number}", 640, 620, 60);
    });

    public static byte[] Portrait(float hue) => Draw(800, 800, canvas => Person(canvas, new SKRect(0, 0, 800, 800), hue, null));

    public static byte[] Photo(string name, float hue, int width, int height) =>
        Draw(width, height, canvas => Person(canvas, new SKRect(0, 0, width, height), hue, name));

    private static void DrawFront(SKCanvas canvas, DemoMovie movie, SKRect area)
    {
        canvas.Save();
        canvas.ClipRect(area);
        Fill(canvas, area, HueOf(movie));
        Motif(canvas, movie.Studio, new SKPoint(area.MidX, area.Top + area.Height * 0.38f), area.Width * 0.33f);
        Text(canvas, movie.Code, area.MidX, area.Top + area.Height * 0.76f, area.Width * 0.125f);
        Text(canvas, movie.Title, area.MidX, area.Top + area.Height * 0.83f, area.Width * 0.062f);
        Text(canvas, movie.Studio.Name, area.MidX, area.Top + area.Height * 0.94f, area.Width * 0.042f, 170);
        canvas.Restore();
    }

    private static void Panel(SKCanvas canvas, SKRect area, float hue, DemoStudio studio)
    {
        canvas.Save();
        canvas.ClipRect(area);
        Fill(canvas, area, hue, 0.85f);
        Motif(canvas, studio, new SKPoint(area.MidX, area.MidY), area.Height * 0.3f);
        canvas.Restore();
    }

    private static void Fill(SKCanvas canvas, SKRect area, float hue, float light = 1)
    {
        using var shader = SKShader.CreateLinearGradient(new(area.Left, area.Top), new(area.Right, area.Bottom),
            [SKColor.FromHsl(hue, 45, 34 * light), SKColor.FromHsl((hue + 28) % 360, 62, 56 * light)], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(area, paint);
    }

    // Each studio's own simple figure.
    private static void Motif(SKCanvas canvas, DemoStudio studio, SKPoint center, float radius)
    {
        using var line = new SKPaint { Color = SKColors.White.WithAlpha(225), IsAntialias = true, IsStroke = true, StrokeWidth = Math.Max(2, radius * 0.03f), StrokeJoin = SKStrokeJoin.Round };
        using var fill = new SKPaint { Color = SKColors.White.WithAlpha(70), IsAntialias = true };
        SKPoint At(double degrees, float distance) => new(center.X + distance * (float)Math.Cos(degrees * Math.PI / 180), center.Y + distance * (float)Math.Sin(degrees * Math.PI / 180));
        void Shape(params SKPoint[] points)
        {
            using var builder = new SKPathBuilder();
            builder.MoveTo(points[0]);
            foreach (var point in points[1..]) builder.LineTo(point);
            builder.Close();
            using var path = builder.Detach();
            canvas.DrawPath(path, fill);
            canvas.DrawPath(path, line);
        }

        switch (studio.Prefix)
        {
            case "VLVO":
                canvas.DrawCircle(center, radius * 0.42f, fill);
                canvas.DrawCircle(center, radius * 0.42f, line);
                foreach (var tilt in new[] { -25, 35 })
                {
                    canvas.Save();
                    canvas.RotateDegrees(tilt, center.X, center.Y);
                    canvas.DrawOval(center, new SKSize(radius, radius * 0.34f), line);
                    canvas.Restore();
                }
                break;
            case "PCRN":
                Shape(At(180, radius), At(280, radius * 0.95f), At(75, radius * 0.35f));
                Shape(At(75, radius * 0.35f), At(280, radius * 0.95f), At(335, radius));
                Shape(At(75, radius * 0.35f), At(335, radius), At(70, radius * 0.95f));
                break;
            case "NRTL":
                canvas.DrawCircle(center, radius, line);
                Shape(At(-90, radius), At(0, radius * 0.18f), At(90, radius), At(180, radius * 0.18f));
                Shape(At(0, radius * 0.6f), At(90, radius * 0.18f), At(180, radius * 0.6f), At(270, radius * 0.18f));
                break;
            case "HRBP":
                canvas.DrawArc(new SKRect(center.X - radius * 0.6f, center.Y - radius * 0.6f, center.X + radius * 0.6f, center.Y + radius * 0.6f), 180, 180, true, fill);
                canvas.DrawArc(new SKRect(center.X - radius * 0.6f, center.Y - radius * 0.6f, center.X + radius * 0.6f, center.Y + radius * 0.6f), 180, 180, false, line);
                for (var i = 0; i < 4; i++)
                {
                    var half = radius * (1 - 0.2f * i);
                    canvas.DrawLine(center.X - half, center.Y + radius * 0.2f * i, center.X + half, center.Y + radius * 0.2f * i, line);
                }
                break;
            default:
                canvas.DrawCircle(center, radius * 0.4f, fill);
                canvas.DrawCircle(center, radius * 0.4f, line);
                for (var i = 0; i < 12; i++) canvas.DrawLine(At(30 * i, radius * 0.58f), At(30 * i, radius * (i % 2 == 0 ? 1 : 0.8f)), line);
                break;
        }
    }

    private static void Person(SKCanvas canvas, SKRect area, float hue, string? name)
    {
        Fill(canvas, area, hue);
        var size = Math.Min(area.Width, area.Height);
        using var body = new SKPaint { Color = SKColors.White.WithAlpha(205), IsAntialias = true };
        canvas.DrawCircle(area.MidX, area.Top + area.Height * 0.4f, size * 0.17f, body);
        canvas.DrawArc(new SKRect(area.MidX - size * 0.33f, area.Top + area.Height * 0.4f + size * 0.22f, area.MidX + size * 0.33f, area.Top + area.Height * 0.4f + size * 0.88f), 180, 180, true, body);
        if (name is not null) Text(canvas, name, area.MidX, area.Top + area.Height * 0.19f, size * 0.075f, 235);
    }

    private static void Text(SKCanvas canvas, string text, float x, float y, float size, byte alpha = 255)
    {
        using var font = new SKFont(SKTypeface.FromFamilyName("sans-serif"), size) { Edging = SKFontEdging.Antialias };
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha(alpha), IsAntialias = true };
        canvas.DrawText(text, x, y, SKTextAlign.Center, font, paint);
    }

    private static byte[] Draw(int width, int height, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        draw(canvas);
        canvas.Flush();
        return Encode(bitmap, SKEncodedImageFormat.Jpeg);
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format)
    {
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private static readonly (Vector3 Center, float Radius, Vector3 Color)[] Balls =
    [
        (new(-1.1f, -0.65f, 2.1f), 0.55f, new(0.95f, 0.45f, 0.35f)),
        (new(1.2f, -0.45f, 2.3f), 0.65f, new(0.95f, 0.75f, 0.3f)),
        (new(0.15f, -0.95f, 2.2f), 0.42f, new(0.35f, 0.65f, 0.95f)),
        (new(0.5f, 0.45f, 3.2f), 0.28f, new(0.9f, 0.9f, 0.9f)),
        (new(-2.3f, 0.2f, 0.9f), 0.6f, new(0.35f, 0.7f, 0.45f)),
        (new(2.4f, -0.5f, 0.8f), 0.5f, new(0.65f, 0.4f, 0.8f)),
    ];

    /// <summary>A room seen by both eyes over 180 degrees, side by side, as a VR180 camera records it.</summary>
    public static byte[] VrRoom(int eyeSize)
    {
        using var bitmap = new SKBitmap(2 * eyeSize, eyeSize);
        var pixels = new SKColor[2 * eyeSize * eyeSize];
        Parallel.For(0, eyeSize, y =>
        {
            for (var x = 0; x < 2 * eyeSize; x++)
            {
                var longitude = ((x % eyeSize + 0.5f) / eyeSize - 0.5f) * MathF.PI;
                var latitude = (0.5f - (y + 0.5f) / eyeSize) * MathF.PI;
                var direction = new Vector3(MathF.Sin(longitude) * MathF.Cos(latitude), MathF.Sin(latitude), MathF.Cos(longitude) * MathF.Cos(latitude));
                var color = Vector3.Clamp(Trace(new Vector3(x < eyeSize ? -0.032f : 0.032f, 0, 0), direction), Vector3.Zero, Vector3.One) * 255;
                pixels[y * 2 * eyeSize + x] = new SKColor((byte)color.X, (byte)color.Y, (byte)color.Z);
            }
        });
        bitmap.Pixels = pixels;
        return Encode(bitmap, SKEncodedImageFormat.Png);
    }

    private static Vector3 Trace(Vector3 origin, Vector3 direction)
    {
        var light = Vector3.Normalize(new Vector3(-0.4f, 0.8f, -0.5f));
        var nearest = float.MaxValue;
        var color = Vector3.Zero;
        foreach (var (center, radius, ball) in Balls)
        {
            var toCenter = origin - center;
            var b = Vector3.Dot(toCenter, direction);
            var d = b * b - toCenter.LengthSquared() + radius * radius;
            if (d < 0) continue;
            var t = -b - MathF.Sqrt(d);
            if (t <= 0 || t >= nearest) continue;
            nearest = t;
            color = ball * (0.35f + 0.65f * MathF.Max(0, Vector3.Dot(Vector3.Normalize(origin + direction * t - center), light)));
        }
        if (nearest < float.MaxValue) return color;

        // The room's walls, floor and ceiling, with a grid.
        Vector3 low = new(-3, -1.5f, -3), high = new(3, 1.9f, 4.5f);
        var wall = float.MaxValue;
        var axis = 0;
        for (var i = 0; i < 3; i++)
        {
            if (MathF.Abs(direction[i]) < 1e-6f) continue;
            var t = ((direction[i] > 0 ? high[i] : low[i]) - origin[i]) / direction[i];
            if (t < wall) (wall, axis) = (t, i);
        }
        var hit = origin + direction * wall;
        var surface = axis switch
        {
            0 => new Vector3(0.55f, 0.55f, 0.5f),
            1 => direction.Y > 0 ? new(0.18f, 0.22f, 0.34f) : new(0.22f, 0.28f, 0.4f),
            _ => Vector3.Lerp(new(0.2f, 0.35f, 0.75f), new(0.75f, 0.35f, 0.4f), (hit.X + 3) / 6),
        };
        if (axis == 2 && MathF.Abs(new Vector2(hit.X, hit.Y - 0.2f).Length() - 1) < 0.035f) return Vector3.One;
        for (var i = 0; i < 3; i++)
        {
            if (i == axis) continue;
            if (MathF.Abs(hit[i] - MathF.Round(hit[i])) < 0.004f * wall) return surface * 0.6f + new Vector3(0.35f);
        }
        return surface * (1.1f - 0.06f * wall);
    }
}
