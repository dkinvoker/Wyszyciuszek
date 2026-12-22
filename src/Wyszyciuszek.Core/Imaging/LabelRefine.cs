namespace Wyszyciuszek.Core.Imaging;

/// <summary>
/// Dopracowanie mapy kolorów z oglądaniem się na obraz: proste granice w gradientach, a ostre krawędzie na swoim miejscu.
/// (Filtry z <see cref="LabelOps"/> widzą samą mapę, więc nie odróżniają szumu w gradiencie od prawdziwego kształtu).
/// </summary>
public static class LabelRefine
{
    /// <summary>
    /// Wygładza granice zależnie od obrazu. Każdy piksel wybiera kolor, który dobrze do niego pasuje i ma dużo
    /// pikseli w otoczeniu. W gradiencie dwa odcienie pasują prawie tak samo, więc decyduje otoczenie i granica się
    /// prostuje; na wyraźnej krawędzi decyduje obraz i granica (także róg) zostaje na miejscu.
    /// </summary>
    /// <param name="radius">Promień otoczenia w pikselach.</param>
    /// <param name="strength">Waga otoczenia w jednostkach ΔE² (0 = bez zmian).</param>
    public static byte[] SmoothBoundaries(LabImage img, byte[] labels, IReadOnlyList<Lab> palette, int radius, float strength, int passes,
        CancellationToken ct = default)
    {
        int w = img.Width, h = img.Height;
        if (labels.Length != w * h) throw new ArgumentException("Mapa kolorów nie pasuje do rozmiaru.", nameof(labels));
        var src = (byte[])labels.Clone();
        if (radius <= 0 || strength <= 0 || passes <= 0 || palette.Count < 2) return src;

        // okno okrągłe: połowa szerokości każdego wiersza
        var half = new int[2 * radius + 1];
        for (int dy = -radius; dy <= radius; dy++) half[dy + radius] = (int)MathF.Sqrt(radius * radius + radius - dy * dy);

        var dst = new byte[w * h];
        var runEnd = new int[w * h]; // koniec ciągu pikseli jednego koloru w wierszu — zliczanie całymi ciągami
        var options = new ParallelOptions { CancellationToken = ct };
        for (int pass = 0; pass < passes; pass++)
        {
            var s = src;
            var d = dst;
            int changed = 0;
            Parallel.For(0, h, options, y =>
            {
                int row = y * w;
                runEnd[row + w - 1] = row + w - 1;
                for (int q = row + w - 2; q >= row; q--) runEnd[q] = s[q] == s[q + 1] ? runEnd[q + 1] : q;
            });
            Parallel.For(0, h, options, () => 0, (y, _, local) =>
            {
                Span<int> count = stackalloc int[256];
                count.Clear();
                Span<byte> present = stackalloc byte[256];
                int y0 = Math.Max(0, y - radius), y1 = Math.Min(h - 1, y + radius);
                for (int x = 0; x < w; x++)
                {
                    // piksele spoza obrazka nie głosują — granica dochodzi do ramki prosto, bez zawijania
                    int kinds = 0, total = 0;
                    for (int yy = y0; yy <= y1; yy++)
                    {
                        int hw = half[yy - y + radius];
                        int from = yy * w + Math.Max(0, x - hw), to = yy * w + Math.Min(w - 1, x + hw);
                        total += to - from + 1;
                        for (int q = from; q <= to;)
                        {
                            byte l = s[q];
                            int end = Math.Min(to, runEnd[q]);
                            if (count[l] == 0) present[kinds++] = l;
                            count[l] += end - q + 1;
                            q = end + 1;
                        }
                    }
                    int p = y * w + x;
                    byte own = s[p], best = own;
                    if (kinds > 1)
                    {
                        var c = img[p];
                        float bestE = float.MaxValue, k = strength / total;
                        for (int i = 0; i < kinds; i++)
                        {
                            byte l = present[i];
                            if (l >= palette.Count) continue;
                            float e = palette[l].DistanceSquared(c) - k * count[l];
                            if (e < bestE || (e == bestE && l == own)) { bestE = e; best = l; }
                        }
                    }
                    for (int i = 0; i < kinds; i++) count[present[i]] = 0;
                    d[p] = best;
                    if (best != own) local++;
                }
                return local;
            }, local => Interlocked.Add(ref changed, local));
            (src, dst) = (dst, src);
            if (changed == 0) break;
        }
        return src;
    }

    /// <summary>
    /// Usuwa cienkie paski i kolce, które powstają na rozmytych krawędziach (kolor pośredni między dwiema plamami trafia
    /// do trzeciej nici) — także te przyrośnięte do dużej plamy. Każdy piksel przechodzi do sąsiada, do którego
    /// bardziej pasuje, więc krawędź wypada tam, gdzie na obrazku. Cienkie kreski, które naprawdę są na obrazku
    /// (kontur rysunku, wąs) i łączą się z większą plamą, zostają. Zwraca liczbę zmienionych pikseli.
    /// </summary>
    /// <param name="minRadius">Najmniejsza połowa grubości, która jeszcze zostaje (piksele).</param>
    public static int RemoveSlivers(LabImage img, byte[] labels, IReadOnlyList<Lab> palette, float minRadius, int maxPasses = 3, CancellationToken ct = default)
    {
        int w = img.Width, h = img.Height, changed = 0;
        if (minRadius <= 1) return 0;
        for (int pass = 0; pass < maxPasses; pass++)
        {
            ct.ThrowIfCancellationRequested();
            var comp = LabelOps.FindComponents(labels, w, h);
            if (comp.Count <= 1) break;
            var thin = FindThinParts(comp, minRadius);
            int n = Dissolve(img, labels, comp, thin, palette, (int)MathF.Ceiling(minRadius) + 1);
            changed += n;
            if (n == 0) break;
        }
        return changed;
    }

    /// <summary>Zaznacza piksele cienkich części: poza zasięgiem „rdzenia” plamy, o ile nie są tylko jej rogiem.</summary>
    private static bool[] FindThinParts(Components comp, float minRadius)
    {
        int w = comp.Width, h = comp.Height, n = w * h;
        var dist = LabelOps.DistanceToBoundary(comp.Map, w, h, frameIsBoundary: false);
        // droga wewnątrz plamy od jej rdzenia (miejsc dość grubych)
        var reach = new float[n];
        var queue = new Queue<int>();
        for (int p = 0; p < n; p++)
        {
            if (dist[p] >= minRadius) continue;
            reach[p] = float.MaxValue;
        }
        for (int p = 0; p < n; p++)
        {
            if (reach[p] != 0) continue;
            int x = p % w, y = p / w;
            if ((x > 0 && reach[p - 1] != 0) || (x < w - 1 && reach[p + 1] != 0) || (y > 0 && reach[p - w] != 0) || (y < h - 1 && reach[p + w] != 0))
                queue.Enqueue(p);
        }
        while (queue.TryDequeue(out int p))
        {
            int x = p % w, y = p / w;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int xx = x + dx, yy = y + dy;
                    if ((dx | dy) == 0 || xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                    int q = yy * w + xx;
                    if (comp.Map[q] != comp.Map[p]) continue;
                    float r = reach[p] + (dx != 0 && dy != 0 ? 1.41421356f : 1);
                    if (r >= reach[q] - 1e-4f) continue;
                    reach[q] = r;
                    queue.Enqueue(q);
                }
        }

        var thin = new bool[n];
        for (int p = 0; p < n; p++) thin[p] = reach[p] > minRadius;
        // róg plamy też wystaje poza rdzeń, ale krótko — zostaje
        float keep = minRadius * 3;
        var seen = new bool[n];
        var part = new List<int>();
        for (int start = 0; start < n; start++)
        {
            if (!thin[start] || seen[start]) continue;
            CollectPart(comp, thin, seen, start, part);
            float far = 0;
            foreach (int p in part) far = Math.Max(far, reach[p]);
            if (far <= keep) foreach (int p in part) thin[p] = false;
        }
        return thin;
    }

    private static void CollectPart(Components comp, bool[] mask, bool[] seen, int start, List<int> part)
    {
        int w = comp.Width, h = comp.Height, region = comp.Map[start];
        part.Clear();
        part.Add(start);
        seen[start] = true;
        for (int i = 0; i < part.Count; i++)
        {
            int p = part[i], x = p % w, y = p / w;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int xx = x + dx, yy = y + dy;
                    if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                    int q = yy * w + xx;
                    if (!mask[q] || seen[q] || comp.Map[q] != region) continue;
                    seen[q] = true;
                    part.Add(q);
                }
        }
    }

    private static int Dissolve(LabImage img, byte[] labels, Components comp, bool[] thin, IReadOnlyList<Lab> palette, int maxDepth)
    {
        int w = comp.Width, h = comp.Height, n = w * h;
        // plamy cienkie w całości i tak nie nadają się do wyszycia — znikają bez względu na kolor
        var hasCore = new bool[comp.Count];
        for (int p = 0; p < n; p++) if (!thin[p]) hasCore[comp.Map[p]] = true;

        var pending = new List<int>();
        var isPending = new bool[n];
        var seen = new bool[n];
        var part = new List<int>();
        for (int start = 0; start < n; start++)
        {
            if (!thin[start] || seen[start]) continue;
            CollectPart(comp, thin, seen, start, part);
            if (hasCore[comp.Map[start]] && !AlongFrame(part, w, h) && !IsBlend(img, labels, comp, part, palette)) continue;
            foreach (int p in part) isPending[p] = true;
            pending.AddRange(part);
        }

        int total = pending.Count;
        var assign = new List<(int P, byte C)>();
        Span<int> around = stackalloc int[4];
        // pasek znika od boków w kilku krokach; dalej nie sięgamy, bo w szumie (gdzie wszystko jest cienkie)
        // kolor jednej plamy rozlałby się na pół obrazka
        for (int depth = 0; depth < maxDepth && pending.Count > 0; depth++)
        {
            assign.Clear();
            foreach (int p in pending)
            {
                int k = Neighbors(p, w, h, around);
                byte own = comp.Label[comp.Map[p]];
                int best = -1;
                float bestD = float.MaxValue;
                for (int i = 0; i < k; i++)
                {
                    int q = around[i];
                    if (isPending[q] || labels[q] == own || labels[q] >= palette.Count) continue;
                    float d = palette[labels[q]].DistanceSquared(img[p]);
                    if (d < bestD) { bestD = d; best = labels[q]; }
                }
                if (best >= 0) assign.Add((p, (byte)best));
            }
            if (assign.Count == 0) break;
            foreach (var (p, c) in assign)
            {
                labels[p] = c;
                isPending[p] = false;
            }
            pending.RemoveAll(p => !isPending[p]);
        }
        return total - pending.Count;
    }

    private static int Neighbors(int p, int w, int h, Span<int> result)
    {
        int x = p % w, y = p / w, k = 0;
        if (x > 0) result[k++] = p - 1;
        if (x < w - 1) result[k++] = p + 1;
        if (y > 0) result[k++] = p - w;
        if (y < h - 1) result[k++] = p + w;
        return k;
    }

    /// <summary>Pasek przyklejony do krawędzi obrazka (ramka po przycięciu albo skanowaniu) — nigdy nie jest detalem.</summary>
    private static bool AlongFrame(List<int> part, int w, int h)
    {
        int near = 0;
        foreach (int p in part)
        {
            int x = p % w, y = p / w;
            if (x < 2 || y < 2 || x >= w - 2 || y >= h - 2) near++;
        }
        return near * 2 > part.Count;
    }

    /// <summary>
    /// Czy kolor cienkiej części to tylko mieszanka kolorów po jej bokach (rozmyta krawędź), a nie osobna kreska?
    /// </summary>
    private static bool IsBlend(LabImage img, byte[] labels, Components comp, List<int> part, IReadOnlyList<Lab> palette)
    {
        const float Tolerance = 12; // ΔE
        Span<int> votes = stackalloc int[256];
        votes.Clear();
        Span<int> around = stackalloc int[4];
        double l = 0, a = 0, b = 0;
        int region = comp.Map[part[0]];
        foreach (int p in part)
        {
            l += img.L[p];
            a += img.A[p];
            b += img.B[p];
            int k = Neighbors(p, comp.Width, comp.Height, around);
            for (int i = 0; i < k; i++) if (comp.Map[around[i]] != region) votes[labels[around[i]]]++;
        }
        int first = -1, second = -1;
        for (int c = 0; c < palette.Count && c < 256; c++)
        {
            if (votes[c] == 0) continue;
            if (first < 0 || votes[c] > votes[first]) { second = first; first = c; }
            else if (second < 0 || votes[c] > votes[second]) second = c;
        }
        if (first < 0) return false;
        var mean = new Lab((float)(l / part.Count), (float)(a / part.Count), (float)(b / part.Count));
        var from = palette[first];
        var to = second < 0 ? from : palette[second];
        float dl = to.L - from.L, da = to.A - from.A, db = to.B - from.B;
        float len2 = dl * dl + da * da + db * db;
        float t = len2 < 1e-6f ? 0 : Math.Clamp(((mean.L - from.L) * dl + (mean.A - from.A) * da + (mean.B - from.B) * db) / len2, 0, 1);
        return mean.DistanceSquared(new Lab(from.L + t * dl, from.A + t * da, from.B + t * db)) <= Tolerance * Tolerance;
    }
}
