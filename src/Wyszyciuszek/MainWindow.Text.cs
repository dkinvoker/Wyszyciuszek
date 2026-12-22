using System.Numerics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wyszyciuszek.Canvas;
using Wyszyciuszek.Core.Pattern;

namespace Wyszyciuszek;

/// <summary>Narzędzie „Napis”: imię, data albo dedykacja jako linie detali lub obszary.</summary>
public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _textTimer;
    private Lettering? _lettering;
    private int _textVersion;

    private void SetupText()
    {
        _textTimer = DispatcherQueue.CreateTimer();
        _textTimer.Interval = TimeSpan.FromMilliseconds(150);
        _textTimer.Tick += (t, _) => { t.Stop(); _ = RebuildLetteringAsync(); };
        View.TextPlaced += PlaceText;
        Closed += (_, _) => _textTimer.Stop();
    }

    /// <summary>Panel napisu przy pierwszym użyciu: lista czcionek i ostatnie ustawienia.</summary>
    private void PrepareTextPanel()
    {
        if (TextFontCombo.Items.Count > 0) return;
        var s = AppInfo.Settings;
        _loadingUi = true;
        try
        {
            foreach (var f in TextRaster.FontNames()) TextFontCombo.Items.Add(new ComboBoxItem { Content = f, Tag = f });
            TextFontCombo.SelectedIndex = TextFontCombo.Items.Count == 0 ? -1
                : Math.Max(0, TextFontCombo.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string)i.Tag == s.TextFont));
            TextHeightBox.Value = s.TextHeightMm;
            TextStyleCombo.SelectedIndex = s.TextStyle == LetteringStyle.Areas ? 1 : 0;
        }
        finally
        {
            _loadingUi = false;
        }
    }

    private void Text_Changed(object sender, TextChangedEventArgs e) => ScheduleLettering();

    private void TextOption_Changed(object sender, SelectionChangedEventArgs e) => ScheduleLettering();

    private void TextHeight_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_textTimer is null) return; // okno dopiero się wczytuje
        if (double.IsNaN(args.NewValue)) sender.Value = AppInfo.Settings.TextHeightMm; // puste pole — ostatnia dobra wartość
        else if (!_loadingUi)
        {
            AppInfo.Settings.TextHeightMm = args.NewValue;
            UpdateTextScale();
        }
    }

    private void ScheduleLettering()
    {
        if (_loadingUi || _textTimer is null) return;
        _textTimer.Stop();
        _textTimer.Start();
    }

    private async Task RebuildLetteringAsync()
    {
        int version = ++_textVersion;
        var settings = AppInfo.Settings;
        if (TextFontCombo.SelectedItem is ComboBoxItem { Tag: string font }) settings.TextFont = font;
        var style = settings.TextStyle = TextStyleCombo.SelectedIndex == 1 ? LetteringStyle.Areas : LetteringStyle.Lines;
        try
        {
            var mask = TextRaster.Render(TextBoxInput.Text.Trim(), settings.TextFont);
            var result = mask is null ? null : await Task.Run(() => Lettering.Create(mask, style));
            if (version != _textVersion) return; // w międzyczasie wpisano coś nowego
            _lettering = result;
        }
        catch (Exception ex)
        {
            if (version != _textVersion) return;
            _lettering = null;
            ShowToast("Nie udało się przygotować napisu", ex.Message, InfoBarSeverity.Error);
        }
        UpdateTextScale();
    }

    private float TextScale => _lettering is not null && Doc is { } d ? _lettering.ScaleFor(AppInfo.Settings.TextHeightMm, d.MmPerPixel) : 1;

    /// <summary>Podgląd pod kursorem i rozmiar napisu w centymetrach.</summary>
    private void UpdateTextScale()
    {
        View.SetLettering(_lettering, TextScale);
        if (_lettering is null || Doc is not { } d)
        {
            TextSizeText.Text = "Wpisz tekst, potem kliknij miejsce na wzorze.";
            return;
        }
        var mm = _lettering.Size * TextScale * (float)d.MmPerPixel;
        TextSizeText.Text = mm.X > d.Print.WidthMm || mm.Y > d.HeightMm
            ? $"Napis ma {mm.X / 10:0.0} × {mm.Y / 10:0.0} cm — nie zmieści się, zmniejsz litery."
            : $"Napis {mm.X / 10:0.0} × {mm.Y / 10:0.0} cm — kliknij miejsce na wzorze.";
    }

    private void PlaceText(Vector2 at)
    {
        if (_session is null || Doc is not { HasPattern: true } d) return;
        if (_lettering is null)
        {
            TextBoxInput.Focus(FocusState.Programmatic);
            return;
        }
        if (!_lettering.Fits(at, TextScale, d.Width, d.Height))
        {
            ShowToast("Napis wychodzi poza wzór", "Kliknij dalej od krawędzi albo zmniejsz litery.", InfoBarSeverity.Warning);
            return;
        }
        if (_session.AddLettering(_lettering, at, TextScale, _paintColor)) _editedSinceSimplify |= _lettering.Style == LetteringStyle.Areas;
    }
}
