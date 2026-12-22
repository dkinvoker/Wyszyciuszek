using System.Numerics;
using Wyszyciuszek.Core.Project;
using Wyszyciuszek.Core.Vector;

namespace Wyszyciuszek.Tests;

/// <summary>1.4: granice z oglądaniem się na obraz, ostre rogi, napisy.</summary>
public class BoundaryRefinementTests
{
    private static ImageRgb NoisyGradient(int w, int h, int noise)
    {
        var img = ImageRgb.Filled(w, h, Rgb.White);
        var rng = new Random(3);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int v = 60 + 140 * y / h + rng.Next(-noise, noise + 1);
                img[x, y] = new Rgb((byte)v, (byte)v, (byte)Math.Min(255, v + 30));
            }
        return img;
    }

    [Fact]
    public void Boundary_in_a_noisy_gradient_is_nearly_straight()
    {
        const int w = 200, h = 160;
        var r = Simplifier.Run(NoisyGradient(w, h, 10), new SimplifyOptions { Colors = 3, WorkingSize = 200 });
        var steps = 0;
        for (int x = 1; x < w; x++)
            for (int y = 0; y < h; y++)
                if (r.Labels[y * w + x] != r.Labels[y * w + x - 1]) steps++;
        // dwie poziome granice; bez prostowania schodków jest kilkaset
        Assert.InRange(steps, 0, 80);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public void Colors_do_not_leak_across_a_noisy_image(int smoothing)
    {
        // szum w gradiencie daje same cienkie plamki; czerwone koło nie może się po nich rozlać
        var img = NoisyGradient(400, 300, 12);
        for (int y = 0; y < 300; y++)
            for (int x = 0; x < 400; x++)
                if ((x - 200) * (x - 200) + (y - 150) * (y - 150) < 900) img[x, y] = TestData.Red;
        var r = Simplifier.Run(img, new SimplifyOptions { Colors = 11, Smoothing = smoothing });
        var red = TestData.Red.ToLab();
        int area = r.Labels.Count(l => Math.Sqrt(r.Palette[l].Color.ToLab().DistanceSquared(red)) < 25);
        Assert.InRange(area, 900 * Math.PI * 0.8, 900 * Math.PI * 1.3); // sam brzeg przy wygładzeniu 0 bywa poszarpany
    }

    [Fact]
    public void Sharp_edges_stay_where_they_are_in_the_image()
    {
        var img = TestData.Shapes(160, 120);
        var lab = LabImage.From(img);
        Lab[] palette = [TestData.Cream.ToLab(), TestData.Red.ToLab(), TestData.Blue.ToLab(), TestData.Green.ToLab()];
        var labels = Quantizer.Assign(lab, palette);
        Assert.Equal(labels, LabelRefine.SmoothBoundaries(lab, labels, palette, 4, 300, 9));
    }

    [Fact]
    public void Blurred_edge_does_not_leave_a_sliver_attached_to_a_region()
    {
        // białe | szare 2 px (rozmycie) | czarne, a u dołu duża szara plama, do której szary pasek jest przyrośnięty
        const int w = 60, h = 60;
        Rgb white = new(255, 255, 255), gray = new(119, 119, 119), black = new(0, 0, 0);
        var img = ImageRgb.Filled(w, h, white);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                img[x, y] = y >= 40 ? gray : x < 29 ? white : x < 31 ? gray : black;
        var lab = LabImage.From(img);
        Lab[] palette = [white.ToLab(), gray.ToLab(), black.ToLab()];
        var labels = Quantizer.Assign(lab, palette);
        Assert.True(LabelRefine.RemoveSlivers(lab, labels, palette, 2.1f) > 0);
        for (int y = 0; y < 34; y++) Assert.DoesNotContain((byte)1, labels.Skip(y * w).Take(w));
        Assert.All(Enumerable.Range(45, 15), y => Assert.Equal(1, labels[y * w + 30]));
    }

    [Fact]
    public void Real_thin_stroke_attached_to_a_shape_survives()
    {
        // czarny wąs na białym tle wychodzący z czarnej plamy — to nie jest rozmyta krawędź
        const int w = 80, h = 40;
        var img = ImageRgb.Filled(w, h, Rgb.White);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (x < 20 || (y is 20 or 21 && x < 70)) img[x, y] = Rgb.Black;
        var lab = LabImage.From(img);
        Lab[] palette = [Rgb.White.ToLab(), Rgb.Black.ToLab()];
        var labels = Quantizer.Assign(lab, palette);
        LabelRefine.RemoveSlivers(lab, labels, palette, 2.1f);
        Assert.Equal(1, labels[20 * w + 60]);
    }

    [Fact]
    public void Corners_are_found_on_a_square_but_not_on_a_circle()
    {
        static Vector2[] Contour(Func<int, int, bool> inside)
        {
            const int n = 80;
            var labels = new byte[n * n];
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) labels[y * n + x] = inside(x, y) ? (byte)1 : (byte)0;
            var comp = LabelOps.FindComponents(labels, n, n);
            var chain = BoundaryTracer.Trace(comp.Map, n, n, comp.Count).Chains.Single(c => c.Closed);
            return PatternAnalysis.Densify(chain.Vertices, n + 1, closed: true);
        }
        var square = Curves.FindCorners(Contour((x, y) => x is >= 20 and < 60 && y is >= 25 and < 55), closed: true);
        Assert.Equal(4, square!.Count(c => c));
        foreach (int radius in new[] { 6, 8, 10, 15, 30 })
            Assert.Null(Curves.FindCorners(Contour((x, y) => (x - 40) * (x - 40) + (y - 40) * (y - 40) < radius * radius), closed: true));
    }

    [Fact]
    public void Curve_does_not_overshoot_between_short_and_long_segments()
    {
        var segs = Curves.CatmullRom([new(0, 0), new(100, 0), new(101, 1), new(101, 100)], closed: false);
        foreach (var s in segs)
            for (float t = 0; t <= 1; t += 0.05f)
                Assert.InRange(s.At(t).X, -0.5f, 102.5f);
    }
}

public class LetteringTests
{
    /// <summary>„H” i kropka: 60×50 pikseli, kreski grubości 6.</summary>
    private static TextMask Mask()
    {
        const int w = 60, h = 50;
        var ink = new bool[w * h];
        for (int y = 5; y < 45; y++)
            for (int x = 5; x < 35; x++)
                ink[y * w + x] = x < 11 || x >= 29 || y is >= 22 and < 28;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if ((x - 48) * (x - 48) + (y - 40) * (y - 40) <= 16) ink[y * w + x] = true;
        return new TextMask(w, h, ink, 40);
    }

    private static EditorSession Session() => new(TestData.Document(new byte[200 * 100], 200, 100, Rgb.White));

    [Fact]
    public void Lines_follow_the_letters_and_dots_stay_small()
    {
        var text = Lettering.Create(Mask(), LetteringStyle.Lines)!;
        Assert.InRange(text.Strokes.Count, 3, 5); // dwie laski, poprzeczka i kropka
        Assert.All(text.Strokes.SelectMany(s => s), p => Assert.True(Math.Abs(p.X) <= 31 && Math.Abs(p.Y) <= 26));
        var dot = new DetailLine { Points = text.Strokes[^1] };
        Assert.InRange(dot.Length, 1, 12);
    }

    [Fact]
    public void Empty_text_gives_nothing() =>
        Assert.Null(Lettering.Create(new TextMask(10, 10, new bool[100], 8), LetteringStyle.Lines));

    [Fact]
    public void Text_is_one_object_to_recolor_delete_and_undo()
    {
        var s = Session();
        s.AddColor(Rgb.Black, "Czarny");
        s.AddLine([new(5, 5), new(30, 5)], 0);
        var text = Lettering.Create(Mask(), LetteringStyle.Lines)!;
        Assert.True(s.AddLettering(text, new Vector2(100, 50), 1, 0));
        var d = s.Document;
        Assert.Equal(1 + text.Strokes.Count, d.Lines.Count);
        Assert.Equal(2, d.CountLineObjects());

        Assert.True(s.SetLineColor(2, 1));
        Assert.Equal(0, d.Lines[0].Color);
        Assert.All(d.Lines.Skip(1), l => Assert.Equal(1, l.Color));

        Assert.True(s.DeleteLine(2));
        Assert.Single(d.Lines);
        s.Undo();
        Assert.Equal(1 + text.Strokes.Count, d.Lines.Count);
    }

    [Fact]
    public void Text_has_one_number_on_the_pattern()
    {
        var s = Session();
        var text = Lettering.Create(Mask(), LetteringStyle.Lines)!;
        s.AddLettering(text, new Vector2(100, 50), 1, 0);
        var d = s.Document;
        var svg = Exporters.ToSvg(d, PatternAnalysis.Compute(d.Labels, d.Width, d.Height, d.Palette.Count, 5));
        Assert.Equal(2, svg.Split("<text ").Length - 1); // numer tła i jeden numer napisu
    }

    [Fact]
    public void Areas_are_painted_at_the_requested_size()
    {
        var s = Session();
        s.AddColor(Rgb.Black, "Czarny");
        var text = Lettering.Create(Mask(), LetteringStyle.Areas)!;
        Assert.True(s.AddLettering(text, new Vector2(100, 50), 2, 1));
        int painted = s.Document.Labels.Count(l => l == 1), ink = Mask().Ink.Count(i => i);
        Assert.Equal(ink * 4, painted);
    }

    [Fact]
    public void Text_outside_the_pattern_is_refused()
    {
        var s = Session();
        var text = Lettering.Create(Mask(), LetteringStyle.Lines)!;
        Assert.False(s.AddLettering(text, new Vector2(10, 50), 1, 0));
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void Text_stays_together_after_saving()
    {
        var s = Session();
        s.AddLettering(Lettering.Create(Mask(), LetteringStyle.Lines)!, new Vector2(100, 50), 1, 0);
        using var ms = new MemoryStream();
        ProjectFile.Save(s.Document, ms);
        ms.Position = 0;
        Assert.Equal(1, ProjectFile.Load(ms).CountLineObjects());
    }

    [Fact]
    public void Svg_layers_use_the_same_numbers_as_the_legend()
    {
        var (labels, w, h) = TestData.Map("0011", "0011");
        var d = TestData.Document(labels, w, h);
        d.Palette[0].IsFabric = true;
        var svg = Exporters.ToSvg(d, PatternAnalysis.Compute(labels, w, h, 2, 0));
        Assert.Contains("inkscape:label=\"1 Kolor 2\"", svg);
    }
}
