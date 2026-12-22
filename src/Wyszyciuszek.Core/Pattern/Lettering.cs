using System.Numerics;
using Wyszyciuszek.Core.Imaging;
using Wyszyciuszek.Core.Vector;

namespace Wyszyciuszek.Core.Pattern;

/// <summary>Napis narysowany w dużej rozdzielczości: które piksele są literami i jak wysoka jest duża litera.</summary>
public sealed record TextMask(int Width, int Height, bool[] Ink, float CapHeight);

/// <summary>Jak wyszyć napis.</summary>
public enum LetteringStyle
{
    /// <summary>Samą linią przez środek liter — jak pismo odręczne nicią.</summary>
    Lines,
    /// <summary>Litery jako obszary do wypełnienia.</summary>
    Areas,
}

/// <summary>
/// Napis gotowy do położenia na wzorze: imię, data, dedykacja. Współrzędne w pikselach maski, liczone od jej środka —
/// rozmiar i miejsce ustala dopiero wstawienie na wzór.
/// </summary>
public sealed class Lettering
{
    private readonly TextMask _mask;

    private Lettering(TextMask mask, LetteringStyle style, List<List<Vector2>> strokes, PathData shape)
    {
        _mask = mask;
        Style = style;
        Strokes = strokes;
        Shape = shape;
    }

    public LetteringStyle Style { get; }
    /// <summary>Linie przeszycia od lewej do prawej (puste dla napisu z obszarów).</summary>
    public IReadOnlyList<List<Vector2>> Strokes { get; }
    /// <summary>Kształt do podglądu: linie albo kontury liter.</summary>
    public PathData Shape { get; }
    public Vector2 Size => new(_mask.Width, _mask.Height);

    /// <summary>Przygotowuje napis; null, gdy maska jest pusta (np. same spacje).</summary>
    public static Lettering? Create(TextMask mask, LetteringStyle style)
    {
        if (mask.Width < 1 || mask.Height < 1 || mask.CapHeight <= 0 || !mask.Ink.Contains(true)) return null;
        var center = new Vector2(mask.Width, mask.Height) / 2;
        var labels = new byte[mask.Ink.Length];
        for (int i = 0; i < labels.Length; i++) labels[i] = mask.Ink[i] ? (byte)1 : (byte)0;
        var strokes = new List<List<Vector2>>();
        var shape = new PathData();

        if (style == LetteringStyle.Lines)
        {
            var comp = LabelOps.FindComponents(labels, mask.Width, mask.Height);
            foreach (int r in Enumerable.Range(0, comp.Count).Where(r => comp.Label[r] == 1))
                foreach (var line in Centerline.Lines(comp, r, branchWidths: 1))
                    if (line.Count >= 2) strokes.Add(line.Select(p => p - center).ToList());
            strokes = [.. strokes.OrderBy(s => s.Min(p => p.X))];
            foreach (var s in strokes) shape.Append(new DetailLine { Points = s }.ToPath());
        }
        else
        {
            var path = PatternAnalysis.Compute(labels, mask.Width, mask.Height, 2, 3).ColorPaths[1];
            foreach (var c in path.Commands)
                switch (c.Op)
                {
                    case PathOp.Move: shape.MoveTo(c.P1 - center); break;
                    case PathOp.Line: shape.LineTo(c.P1 - center); break;
                    case PathOp.Cubic: shape.CubicTo(c.P1 - center, c.P2 - center, c.P3 - center); break;
                    case PathOp.Close: shape.Close(); break;
                }
        }
        return new Lettering(mask, style, strokes, shape);
    }

    /// <summary>Ile pikseli wzoru przypada na piksel maski, gdy duża litera ma mieć <paramref name="capHeightMm"/> mm.</summary>
    public float ScaleFor(double capHeightMm, double mmPerPixel) =>
        mmPerPixel <= 0 ? 1 : (float)(capHeightMm / mmPerPixel / _mask.CapHeight);

    /// <summary>Czy cały napis mieści się na wzorze.</summary>
    public bool Fits(Vector2 at, float scale, int width, int height)
    {
        var half = Size * scale / 2;
        return at.X - half.X >= 0 && at.Y - half.Y >= 0 && at.X + half.X <= width && at.Y + half.Y <= height;
    }

    /// <summary>Linie napisu położone środkiem w <paramref name="at"/>.</summary>
    public IEnumerable<List<Vector2>> LinesAt(Vector2 at, float scale) => Strokes.Select(s => s.Select(p => at + p * scale).ToList());

    /// <summary>Zamalowuje litery na mapie kolorów. Zwraca liczbę zmienionych pikseli.</summary>
    public int Paint(byte[] labels, int w, int h, Vector2 at, float scale, byte color)
    {
        const int Samples = 4; // próbek na bok piksela
        var origin = at - Size * scale / 2;
        var end = at + Size * scale / 2;
        int changed = 0;
        for (int y = Math.Max(0, (int)origin.Y); y < Math.Min(h, end.Y); y++)
            for (int x = Math.Max(0, (int)origin.X); x < Math.Min(w, end.X); x++)
            {
                int ink = 0;
                for (int sy = 0; sy < Samples; sy++)
                    for (int sx = 0; sx < Samples; sx++)
                    {
                        int mx = (int)MathF.Floor((x + (sx + 0.5f) / Samples - origin.X) / scale);
                        int my = (int)MathF.Floor((y + (sy + 0.5f) / Samples - origin.Y) / scale);
                        if (mx >= 0 && my >= 0 && mx < _mask.Width && my < _mask.Height && _mask.Ink[my * _mask.Width + mx]) ink++;
                    }
                int p = y * w + x;
                if (ink * 2 < Samples * Samples || labels[p] == color) continue;
                labels[p] = color;
                changed++;
            }
        return changed;
    }
}
