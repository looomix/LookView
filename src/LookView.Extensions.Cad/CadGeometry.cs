using SkiaSharp;

namespace LookView.Extensions.Cad;

/// <summary>2D affine transform (row-vector convention: x' = M11*x + M12*y + DX; y' = M21*x + M22*y + DY).</summary>
internal struct Affine
{
    public double M11, M12, M21, M22, DX, DY;

    public static Affine Identity => new() { M11 = 1, M22 = 1 };

    public static Affine Translation(double x, double y) => new() { M11 = 1, M22 = 1, DX = x, DY = y };

    public static Affine Scaling(double sx, double sy) => new() { M11 = sx, M22 = sy };

    public static Affine Rotation(double radians)
    {
        double c = Math.Cos(radians), s = Math.Sin(radians);
        return new Affine { M11 = c, M12 = -s, M21 = s, M22 = c };
    }

    public (double X, double Y) Apply(double x, double y) => (M11 * x + M12 * y + DX, M21 * x + M22 * y + DY);

    /// <summary>Composition: (a * b)(p) == a(b(p)).</summary>
    public static Affine operator *(Affine a, Affine b) => new()
    {
        M11 = a.M11 * b.M11 + a.M12 * b.M21,
        M12 = a.M11 * b.M12 + a.M12 * b.M22,
        M21 = a.M21 * b.M11 + a.M22 * b.M21,
        M22 = a.M21 * b.M12 + a.M22 * b.M22,
        DX = a.M11 * b.DX + a.M12 * b.DY + a.DX,
        DY = a.M21 * b.DX + a.M22 * b.DY + a.DY,
    };

    public double LinearScale => Math.Sqrt(Math.Abs(M11 * M22 - M12 * M21));

    public double RotationRadians => Math.Atan2(M21, M11);
}

internal sealed class PathPrimitive
{
    public List<(double X, double Y)> Points { get; } = new();
    public bool Closed { get; set; }
    public bool Fill { get; set; }
    public SKColor Color { get; set; }
    public float Width { get; set; } = 1f;
    /// <summary>Dash pattern in world units (after entity/block scale): positive = dash, near-zero = dot, negative = gap. Null = solid.</summary>
    public double[]? DashWorld { get; set; }
}

internal sealed class TextPrimitive
{
    public string Text { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Height { get; set; }
    public double RotationRadians { get; set; }
    public SKColor Color { get; set; }
    /// <summary>-1 left, 0 center, 1 right</summary>
    public int HorizontalAlign { get; set; }
    /// <summary>0 baseline, 1 bottom, 2 middle, 3 top</summary>
    public int VerticalAlign { get; set; }
    public double LineSpacing { get; set; } = 1.35;
}

internal sealed class PrimitiveBucket
{
    public List<PathPrimitive> Paths { get; } = new();
    public List<TextPrimitive> Texts { get; } = new();
    public int Count => Paths.Count + Texts.Count;
}
