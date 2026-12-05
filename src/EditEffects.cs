using System;

namespace Amk
{
    internal static class EditEffects
    {
        public static string VideoLook(int look, PhotoAdjustments grading = null, Probe info = null)
        {
            string filters;
            switch (look)
            {
                case 0: filters = ""; break;
                case 1: filters = ",eq=contrast=1.08"; break;
                case 2: filters = ",lutyuv=u=128:v=128"; break;
                default: throw new ArgumentOutOfRangeException("look", "Escolha um visual disponível.");
            }
            if (grading == null) return filters;
            if (!grading.ValidColor()) throw new ArgumentOutOfRangeException("grading", "Confira os valores dos ajustes de imagem.");
            bool full = info != null && (info.Range == "pc" || info.Range == "jpeg");
            int low = full ? 0 : 16, high = full ? 255 : 235, span = high - low;
            if (grading.Brightness != 0 || grading.ContrastAmount != 0 || grading.Blacks != 0 || grading.Whites != 0)
            {
                string y = "val", middle = Media.F((low + high) / 2.0);
                if (grading.ContrastAmount != 0)
                    y = middle + "+(val-" + middle + ")*" + Media.F(Math.Pow(1.6, grading.ContrastAmount / 100.0));
                if (grading.Brightness != 0)
                    y += "+(" + Media.F(.16 * span * grading.Brightness / 100.0) + ")";
                // Smooth weights overlap only near midtones. At either extreme the opposite control has zero effect.
                double width = span * .60;
                if (grading.Blacks != 0)
                    y += "+(" + Media.F(.15 * span * grading.Blacks / 100.0) + ")*pow(clip((" +
                        Media.F(low + width) + "-val)/" + Media.F(width) + ",0,1),2)";
                if (grading.Whites != 0)
                    y += "+(" + Media.F(.15 * span * grading.Whites / 100.0) + ")*pow(clip((val-" +
                        Media.F(high - width) + ")/" + Media.F(width) + ",0,1),2)";
                filters += ",lutyuv=y='clip(" + y + "," + low + "," + high + ")':u=val:v=val";
            }
            if (look != 2 && grading.Temperature != 0 && grading.Saturation != -100)
            {
                string matrix = ColorMatrix(info);
                string range = full ? "full" : "limited";
                // Opposing midtone curves keep pure black and white fixed. The small green compensation
                // balances the different Rec.709 luma weights of red and blue on a gray reference.
                double warmth = grading.Temperature * .0009;
                filters += ",scale=in_color_matrix=" + matrix + ":in_range=" + range +
                    ",format=gbrp,curves=r='0/0 0.5/" + Media.F(.5 + warmth) + " 1/1':g='0/0 0.5/" +
                    Media.F(.5 - .20 * warmth) + " 1/1':b='0/0 0.5/" + Media.F(.5 - warmth) + " 1/1'" +
                    ",scale=out_color_matrix=" + matrix + ":out_range=" + range + ",format=yuv420p";
            }
            if (look != 2 && grading.Saturation != 0)
            {
                string chroma = "'clip(128+(val-128)*" + Media.F(1 + grading.Saturation / 100.0) +
                    "," + (full ? 0 : 16) + "," + (full ? 255 : 240) + ")'";
                filters += ",lutyuv=y=val:u=" + chroma + ":v=" + chroma;
            }
            if (grading.Sharpness != 0)
                filters += ",unsharp=5:5:" + Media.F(grading.Sharpness * .012) + ":5:5:0,lutyuv=y='clip(val," +
                    low + "," + high + ")':u=val:v=val";
            return filters;
        }

        static string ColorMatrix(Probe info)
        {
            switch (info == null ? null : info.Space)
            {
                case "bt709": return "bt709";
                case "bt470bg": case "smpte170m": return "bt601";
                case "smpte240m": return "smpte240m";
                case "fcc": return "fcc";
                case "bt2020nc": return "bt2020nc";
                default: return info != null && Math.Max(info.W, info.H) < 1280 && Math.Min(info.W, info.H) < 720 ? "bt601" : "bt709";
            }
        }

        public static string AudioFades(int fadeInMs, int fadeOutMs)
        {
            if (fadeInMs < 0 || fadeInMs > 2000)
                throw new ArgumentOutOfRangeException("fadeInMs", "A entrada suave deve durar entre 0 e 2 segundos.");
            if (fadeOutMs < 0 || fadeOutMs > 2000)
                throw new ArgumentOutOfRangeException("fadeOutMs", "A saída suave deve durar entre 0 e 2 segundos.");
            string filters = string.Empty;
            if (fadeInMs > 0)
                filters += ",afade=t=in:st=0:d=" + Media.F(fadeInMs / 1000.0);
            if (fadeOutMs > 0)
                filters += ",afade=t=out:st=" + Media.F((10000 - fadeOutMs) / 1000.0) + ":d=" + Media.F(fadeOutMs / 1000.0);
            return filters;
        }
    }
}
