using System;
using System.Collections.Generic;

namespace Amk
{
    internal sealed class OutputFraming
    {
        public string Aspect = "original";
        public int Resolution = 0, Fps = 0;
        public bool Fill = false;
        public double Zoom = 1, PanX = 0, PanY = 0;

        public OutputFraming Clone() { return (OutputFraming)MemberwiseClone(); }
        public bool SameAs(OutputFraming other)
        {
            return other != null && Aspect == other.Aspect && Resolution == other.Resolution && Fps == other.Fps &&
                Fill == other.Fill && Zoom == other.Zoom && PanX == other.PanX && PanY == other.PanY;
        }

        double Ratio(Probe info)
        {
            if (info == null || info.W <= 0 || info.H <= 0) throw new ArgumentException("O vídeo não tem dimensões válidas.");
            if ((Resolution != 0 && Resolution != 720 && Resolution != 1080) || (Fps != 0 && Fps != 24 && Fps != 30 && Fps != 60))
                throw new ArgumentException("Confira a resolução e a taxa de quadros da saída.");
            if (!(Zoom >= 1 && Zoom <= 3 && PanX >= -1 && PanX <= 1 && PanY >= -1 && PanY <= 1))
                throw new ArgumentException("Confira o zoom e a posição do vídeo.");
            switch (Aspect)
            {
                case "original": return info.W * SourceSar(info) / info.H;
                case "16:9": return 16.0 / 9;
                case "9:16": return 9.0 / 16;
                case "4:5": return 4.0 / 5;
                case "1:1": return 1;
                case "21:9": return 21.0 / 9;
                default: throw new ArgumentException("Escolha uma proporção de tela disponível.");
            }
        }

        static double SourceSar(Probe info) { return info.Sar > 0 ? info.Sar : 1; }
        static int Even(double pixels) { return 2 * (int)Math.Round(pixels / 2, MidpointRounding.AwayFromZero); }

        public double PixelAspect(Probe info) { return Resolution == 0 && Aspect == "original" ? SourceSar(info) : 1; }
        public double DisplayAspect(Probe info)
        {
            int w, h;
            Size(info, out w, out h);
            return w * PixelAspect(info) / h;
        }

        public void Size(Probe info, out int width, out int height)
        {
            double aspect = Ratio(info);
            if (Aspect == "original" && Resolution == 0) { width = info.W; height = info.H; return; }
            double shortSide = Resolution != 0 ? Resolution : Math.Min(info.W * SourceSar(info), info.H);
            width = Math.Max(2, Even(shortSide * Math.Max(1, aspect)));
            height = Math.Max(2, Even(shortSide * Math.Max(1, 1 / aspect)));
        }

        // Raster coordinates of the entire displayed source, including the part outside the output canvas.
        // Pan moves the picture, so +1 pushes its right/bottom edge as far as the available range allows.
        public void Placement(Probe info, out int width, out int height, out int imageWidth, out int imageHeight, out int left, out int top)
        {
            Size(info, out width, out height);
            double sw = info.W * SourceSar(info) / PixelAspect(info), sh = info.H;
            double scale = (Fill ? Math.Max(width / sw, height / sh) : Math.Min(width / sw, height / sh)) * Zoom;
            imageWidth = Math.Max(2, Even(sw * scale));
            imageHeight = Math.Max(2, Even(sh * scale));
            int dx = width - imageWidth, dy = height - imageHeight;
            left = Even((dx + Math.Abs(dx) * PanX) * .5);
            top = Even((dy + Math.Abs(dy) * PanY) * .5);
        }

        internal string Filter(Probe info)
        {
            int w, h, iw, ih, left, top;
            Placement(info, out w, out h, out iw, out ih, out left, out top);
            bool square = PixelAspect(info) == 1;
            if (w == info.W && h == info.H && w == iw && h == ih && Math.Abs(SourceSar(info) - PixelAspect(info)) < 1e-9)
                return "";
            int x = Math.Max(0, left), y = Math.Max(0, top);
            int visibleW = Math.Min(w, left + iw) - x, visibleH = Math.Min(h, top + ih) - y;
            // Crop before scaling: even at 3x zoom a tall source never needs a gigantic intermediate image.
            int sx = Math.Min(info.W - 2, Math.Max(0, Even((x - left) * (double)info.W / iw)));
            int sy = Math.Min(info.H - 2, Math.Max(0, Even((y - top) * (double)info.H / ih)));
            int ex = Math.Max(sx + 2, Math.Min(info.W, Even((x + visibleW - left) * (double)info.W / iw)));
            int ey = Math.Max(sy + 2, Math.Min(info.H, Even((y + visibleH - top) * (double)info.H / ih)));
            var filters = new List<string>();
            if (sx != 0 || sy != 0 || ex != info.W || ey != info.H)
                filters.Add("crop=" + (ex - sx) + ":" + (ey - sy) + ":" + sx + ":" + sy);
            if (visibleW != ex - sx || visibleH != ey - sy)
                filters.Add("scale=" + visibleW + ":" + visibleH + ":flags=lanczos");
            if (visibleW != w || visibleH != h)
                filters.Add("pad=" + w + ":" + h + ":" + x + ":" + y + ":color=black");
            filters.Add(square ? "setsar=1" : "setsar=" + Media.F(PixelAspect(info)) + ":max=65535");
            return "," + string.Join(",", filters);
        }
    }
}
