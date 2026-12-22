namespace Wyszyciuszek.Core.Imaging;

/// <summary>Filtry wygładzające, które zachowują krawędzie (jednolite plamy koloru zamiast „szumu” zdjęcia).</summary>
public static class Filters
{
    /// <summary>
    /// Filtr bilateralny w L*a*b*: uśrednia piksele z okolicy, ale tylko te o podobnym kolorze — faktury
    /// i szum znikają, a granice między plamami zostają ostre.
    /// </summary>
    /// <param name="radius">Promień okna w pikselach (0 = bez zmian).</param>
    /// <param name="sigmaColor">Jak bardzo różne kolory jeszcze się mieszają (ΔE, typowo 6–25).</param>
    public static LabImage Bilateral(LabImage src, int radius, float sigmaColor, CancellationToken ct = default)
    {
        if (radius <= 0) return src;
        int w = src.Width, h = src.Height;
        var dst = new LabImage(w, h);
        float sigmaSpace = Math.Max(1f, radius / 1.5f);
        int size = 2 * radius + 1;
        var spatial = new float[size * size];
        for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                float d2 = dx * dx + dy * dy;
                spatial[(dy + radius) * size + dx + radius] = d2 > radius * radius + radius ? 0 : MathF.Exp(-d2 / (2 * sigmaSpace * sigmaSpace));
            }
        float colorFactor = -1f / (2 * sigmaColor * sigmaColor);

        var options = new ParallelOptions { CancellationToken = ct };
        Parallel.For(0, h, options, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float l0 = src.L[i], a0 = src.A[i], b0 = src.B[i];
                float sw = 0, sl = 0, sa = 0, sb = 0;
                int yMin = Math.Max(0, y - radius), yMax = Math.Min(h - 1, y + radius);
                int xMin = Math.Max(0, x - radius), xMax = Math.Min(w - 1, x + radius);
                for (int yy = yMin; yy <= yMax; yy++)
                {
                    int krow = (yy - y + radius) * size + radius - x;
                    int row = yy * w;
                    for (int xx = xMin; xx <= xMax; xx++)
                    {
                        float ws = spatial[krow + xx];
                        if (ws == 0) continue;
                        int j = row + xx;
                        float dl = src.L[j] - l0, da = src.A[j] - a0, db = src.B[j] - b0;
                        float wt = ws * MathF.Exp((dl * dl + da * da + db * db) * colorFactor);
                        sw += wt;
                        sl += wt * src.L[j];
                        sa += wt * src.A[j];
                        sb += wt * src.B[j];
                    }
                }
                dst.L[i] = sl / sw;
                dst.A[i] = sa / sw;
                dst.B[i] = sb / sw;
            }
        });
        return dst;
    }

    /// <summary>
    /// Mocne odszumianie w dużej skali z zachowaniem krawędzi (à trous: małe okno 5×5 z coraz większymi odstępami).
    /// Po nim gradient jest naprawdę gładki, więc granica między odcieniami nie faluje razem z szumem zdjęcia.
    /// </summary>
    /// <param name="levels">Liczba przejść; zasięg to ok. 2^(levels+2) pikseli.</param>
    public static LabImage EdgeAvoidingBlur(LabImage src, int levels, float sigmaColor, CancellationToken ct = default)
    {
        int w = src.Width, h = src.Height;
        float[] kernel = [1 / 16f, 4 / 16f, 6 / 16f, 4 / 16f, 1 / 16f];
        var options = new ParallelOptions { CancellationToken = ct };
        for (int level = 0; level < levels; level++)
        {
            int step = 2 << level;
            var from = src;
            var dst = new LabImage(w, h);
            // waga koloru Tukeya: jak Gauss, ale liczona bez exp i równa zeru po drugiej stronie wyraźnej krawędzi
            float reach = 1f / (6 * sigmaColor * sigmaColor);
            Parallel.For(0, h, options, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    float l0 = from.L[i], a0 = from.A[i], b0 = from.B[i];
                    float sw = 0, sl = 0, sa = 0, sb = 0;
                    for (int ky = -2; ky <= 2; ky++)
                    {
                        int yy = y + ky * step;
                        if (yy < 0 || yy >= h) continue;
                        for (int kx = -2; kx <= 2; kx++)
                        {
                            int xx = x + kx * step;
                            if (xx < 0 || xx >= w) continue;
                            int j = yy * w + xx;
                            float dl = from.L[j] - l0, da = from.A[j] - a0, db = from.B[j] - b0;
                            float near = 1 - (dl * dl + da * da + db * db) * reach;
                            if (near <= 0) continue;
                            float wt = kernel[ky + 2] * kernel[kx + 2] * near * near;
                            sw += wt;
                            sl += wt * from.L[j];
                            sa += wt * from.A[j];
                            sb += wt * from.B[j];
                        }
                    }
                    dst.L[i] = sl / sw;
                    dst.A[i] = sa / sw;
                    dst.B[i] = sb / sw;
                }
            });
            src = dst;
        }
        return src;
    }
}
