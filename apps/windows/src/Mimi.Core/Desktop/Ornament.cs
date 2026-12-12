namespace Mimi.Core.Desktop;

/// <summary>
/// The app's two decorations, drawn from code so they take any theme's colour and stay sharp at any screen scale:
/// the soft glow behind the pages and the orb that stands for the assistant. Pictures are BGRA with premultiplied
/// alpha (what a WinUI <c>WriteableBitmap</c> takes), row by row from the top.
/// </summary>
public static class Ornament
{
    /// <summary>Where each glow sits (as shares of the width and height) and how far it reaches (of the longer side).</summary>
    private static readonly (double X, double Y, double Reach)[] Glows = [(0.05, 0.02, 0.62), (1.05, 0.30, 0.55), (0.20, 1.04, 0.58)];

    /// <summary>
    /// Three soft pools of colour on a clear background, the later ones lying over the earlier. It has no edges,
    /// so it may be drawn small and stretched.
    /// </summary>
    public static byte[] Aurora(int width, int height, uint first, uint second, uint third)
    {
        if (width <= 0 || height <= 0) return [];
        var pixels = new byte[checked(width * height * 4)];
        uint[] colors = [first, second, third];
        var longer = (double)Math.Max(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                double b = 0, g = 0, r = 0, a = 0;
                for (var i = 0; i < Glows.Length; i++)
                {
                    var (gx, gy, reach) = Glows[i];
                    var (dx, dy) = ((x + 0.5 - (gx * width)) / (reach * longer), (y + 0.5 - (gy * height)) / (reach * longer));
                    var near = Math.Max(0, 1 - ((dx * dx) + (dy * dy)));
                    if (near <= 0) continue;
                    var alpha = (colors[i] >> 24) / 255.0 * near * near;
                    b = ((colors[i] & 0xFF) * alpha) + (b * (1 - alpha));
                    g = (((colors[i] >> 8) & 0xFF) * alpha) + (g * (1 - alpha));
                    r = (((colors[i] >> 16) & 0xFF) * alpha) + (r * (1 - alpha));
                    a = alpha + (a * (1 - alpha));
                }
                var at = ((y * width) + x) * 4;
                pixels[at] = (byte)Math.Round(b);
                pixels[at + 1] = (byte)Math.Round(g);
                pixels[at + 2] = (byte)Math.Round(r);
                pixels[at + 3] = (byte)Math.Round(a * 255);
            }
        }
        return pixels;
    }

    /// <summary>
    /// A glassy ball of blue, violet and pink with a light on its upper left and a halo around it.
    /// <paramref name="side"/> is in pixels; the ball takes the middle 76% of it, the halo the rest.
    /// </summary>
    public static byte[] Orb(int side)
    {
        if (side <= 0) return [];
        var pixels = new byte[checked(side * side * 4)];
        const double Ball = 0.76;
        var half = side / 2.0;
        var edge = 1.5 / (half * Ball);
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                // (u, v) is -1..1 across the ball.
                var u = (x + 0.5 - half) / (half * Ball);
                var v = (y + 0.5 - half) / (half * Ball);
                var far = Math.Sqrt((u * u) + (v * v));
                var inside = Math.Clamp((1 - far) / edge, 0, 1);
                var halo = far <= 1 - edge ? 0 : Math.Pow(Math.Clamp(1 - ((far - 1) / ((1 / Ball) - 1)), 0, 1), 2) * 0.35;
                var alpha = inside + (halo * (1 - inside));
                if (alpha <= 0) continue;

                var color = (R: 96.0, G: 132.0, B: 255.0);
                color = Mix(color, (R: 82, G: 214, B: 255), Spot(u, v, -0.15, 0.75, 0.85));
                color = Mix(color, (R: 190, G: 140, B: 255), Spot(u, v, 0.70, -0.20, 0.90));
                color = Mix(color, (R: 255, G: 150, B: 196), Spot(u, v, -0.60, -0.05, 0.75));
                color = Mix(color, (R: 255, G: 190, B: 150), Spot(u, v, 0.35, 0.55, 0.50) * 0.7);
                // A pale rim, as light through glass, then the bright spot.
                color = Mix(color, (R: 235, G: 242, B: 255), Math.Pow(Math.Clamp(far, 0, 1), 6) * 0.75);
                color = Mix(color, (R: 255, G: 255, B: 255), Spot(u, v, -0.36, -0.48, 0.48) * 0.72);

                var at = ((y * side) + x) * 4;
                pixels[at] = (byte)Math.Round(color.B * alpha);
                pixels[at + 1] = (byte)Math.Round(color.G * alpha);
                pixels[at + 2] = (byte)Math.Round(color.R * alpha);
                pixels[at + 3] = (byte)Math.Round(alpha * 255);
            }
        }
        return pixels;
    }

    /// <summary>1 at the spot's middle, fading to 0 at its radius.</summary>
    private static double Spot(double u, double v, double cu, double cv, double radius)
    {
        var near = Math.Max(0, 1 - ((((u - cu) * (u - cu)) + ((v - cv) * (v - cv))) / (radius * radius)));
        return near * near * (3 - (2 * near));
    }

    private static (double R, double G, double B) Mix((double R, double G, double B) under, (double R, double G, double B) over, double share) =>
        (under.R + ((over.R - under.R) * share), under.G + ((over.G - under.G) * share), under.B + ((over.B - under.B) * share));
}
