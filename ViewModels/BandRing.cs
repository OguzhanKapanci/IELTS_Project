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
        private const string Arc = "M25.7 82.4A41 41 0 1 1 70.3 82.4";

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
                ? $"<path d=\"{Arc}\" pathLength=\"9\" stroke=\"{Color(v)}\" stroke-dasharray=\"{Math.Min(v, 9).ToString("0.##", us)} 20\" />"
                : "";
            return new HtmlString(
                $"<span class=\"band-ring {size}\"><svg viewBox=\"0 0 96 96\" aria-hidden=\"true\"><path class=\"band-ring-track\" d=\"{Arc}\" />{fill}</svg>" +
                $"<b>{(band is double b ? b.ToString("0.0", us) : "–")}</b></span>");
        }

        private static string Hex(int r, int g, int b) => $"#{r:x2}{g:x2}{b:x2}";
    }
}
