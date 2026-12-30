using System.Globalization;
using Microsoft.AspNetCore.Html;

namespace IELTS_Project.ViewModels
{
    /// <summary>
    /// Logodaki "o" gibi dolan puan halkası: puan yükseldikçe halka dolar, rengi yeşilden sarıya ve kırmızıya döner.
    /// Boyutlar: "" (küçük), "is-md", "is-lg" (brand.css).
    /// </summary>
    public static class BandRing
    {
        // 96x96 alanda, altı açık halka: ince çerçeveli kanal, puan kadar içi renkle dolar
        private const double Center = 48, Radius = 41.3, HalfWidth = 5.35;
        private const double Start = 123, Sweep = 294; // derece; başlangıç sol alt
        private static readonly string Frame = FramePath();

        private static readonly (double At, int R, int G, int B)[] Stops =
        {
            (4, 0x5f, 0x96, 0x52),
            (5, 0xa3, 0xa5, 0x3c),
            (6, 0xe0, 0xa5, 0x2b),
            (7, 0xdc, 0x5f, 0x34),
            (8, 0xd3, 0x42, 0x2d),
            (9, 0xcf, 0x24, 0x20)
        };

        /// <summary>0-9 arası puanın rengi (#rrggbb).</summary>
        public static string Color(double band)
        {
            if (band <= Stops[0].At) return Hex(Stops[0].R, Stops[0].G, Stops[0].B);
            for (var i = 1; i < Stops.Length; i++)
            {
                var (a, b) = (Stops[i - 1], Stops[i]);
                if (band > b.At) continue;
                var k = (band - a.At) / (b.At - a.At);
                int Mix(int x, int y) => (int)Math.Round(x + (y - x) * k);
                return Hex(Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B));
            }
            var last = Stops[^1];
            return Hex(last.R, last.G, last.B);
        }

        public static IHtmlContent Of(double? band, string size = "")
        {
            var us = CultureInfo.InvariantCulture;
            var fill = band is double v && v > 0
                ? $"<path class=\"band-ring-fill\" d=\"M{Point(Radius, 0)}{ArcTo(Radius, 0, Math.Min(v, 9) / 9)}\" stroke=\"{Color(v)}\" />"
                : "";
            return new HtmlString(
                $"<span class=\"band-ring {size}\"><svg viewBox=\"0 0 96 96\" aria-hidden=\"true\">{fill}<path class=\"band-ring-frame\" d=\"{Frame}\" /></svg>" +
                $"<b>{(band is double b ? b.ToString("0.0", us) : "–")}</b></span>");
        }

        // Halkanın üzerinde bir nokta: at = 0 başlangıç, 1 bitiş
        private static string Point(double r, double at)
        {
            var a = (Start + Sweep * at) * Math.PI / 180;
            return FormattableString.Invariant($"{Center + r * Math.Cos(a):0.##} {Center + r * Math.Sin(a):0.##}");
        }

        private static string ArcTo(double r, double from, double to) =>
            FormattableString.Invariant($"A{r:0.##} {r:0.##} 0 {(Sweep * Math.Abs(to - from) > 180 ? 1 : 0)} {(to > from ? 1 : 0)} {Point(r, to)}");

        // Kanalın dış ve iç kenarı, uçları yuvarlak
        private static string FramePath()
        {
            double outer = Radius + HalfWidth, inner = Radius - HalfWidth;
            var cap = FormattableString.Invariant($"A{HalfWidth} {HalfWidth} 0 0 1 ");
            return $"M{Point(outer, 0)}{ArcTo(outer, 0, 1)}{cap}{Point(inner, 1)}{ArcTo(inner, 1, 0)}{cap}{Point(outer, 0)}Z";
        }

        private static string Hex(int r, int g, int b) => $"#{r:x2}{g:x2}{b:x2}";
    }
}
