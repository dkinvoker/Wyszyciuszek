using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Wyszyciuszek.Core.Pattern;

namespace Wyszyciuszek.Canvas;

/// <summary>Napis dowolną czcionką z Windows → maska pikseli, z której <see cref="Lettering"/> robi linie albo obszary.</summary>
internal static class TextRaster
{
    private const float FontSize = 140, MaxWidth = 6000;

    /// <summary>Czcionki odręczne — najlepsze do przeszycia jedną linią, więc na początku listy (jeśli są w systemie).</summary>
    private static readonly string[] Handwriting = ["Segoe Script", "Segoe Print", "Ink Free", "Gabriola", "Comic Sans MS", "Lucida Handwriting", "Brush Script MT"];

    public static List<string> FontNames()
    {
        var all = CanvasTextFormat.GetSystemFontFamilies().Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var first = Handwriting.Where(f => all.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        return [.. first, .. all.Except(first, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Rysuje napis; null, gdy nie ma w nim nic widocznego.</summary>
    public static TextMask? Render(string text, string font)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var device = CanvasDevice.GetSharedDevice();
        float size = FontSize;
        using (var probe = Layout(device, text, font, size))
            if (probe.DrawBounds.Width > MaxWidth) size *= (float)(MaxWidth / probe.DrawBounds.Width);
        using var layout = Layout(device, text, font, size);
        using var capital = Layout(device, "H", font, size);
        var b = layout.DrawBounds;
        if (b.Width < 1 || b.Height < 1) return null;

        int w = (int)Math.Ceiling(b.Width) + 4, h = (int)Math.Ceiling(b.Height) + 4;
        using var rt = new CanvasRenderTarget(device, w, h, 96);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.Transparent);
            ds.TextAntialiasing = CanvasTextAntialiasing.Grayscale;
            ds.DrawTextLayout(layout, (float)(2 - b.X), (float)(2 - b.Y), Colors.White);
        }
        var bgra = rt.GetPixelBytes();
        var ink = new bool[w * h];
        for (int i = 0; i < ink.Length; i++) ink[i] = bgra[i * 4 + 3] > 127;
        float cap = (float)capital.DrawBounds.Height;
        return new TextMask(w, h, ink, cap > 1 ? cap : size * 0.7f);
    }

    private static CanvasTextLayout Layout(ICanvasResourceCreator device, string text, string font, float size)
    {
        using var format = new CanvasTextFormat { FontFamily = font, FontSize = size, WordWrapping = CanvasWordWrapping.NoWrap };
        return new CanvasTextLayout(device, text, format, 0, 0);
    }
}
