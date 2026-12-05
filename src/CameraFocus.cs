using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Amk
{
    internal enum FocusCurve { Linear, Hold, Auto, Continuous, Bezier }

    internal sealed class FocusKey
    {
        public double Time, X = .5, Y = .5, Distance = .35, Radius = .35, Strength = .85, Feather = .35;
        public FocusCurve In = FocusCurve.Linear, Out = FocusCurve.Linear;
        public bool PositionOnly;
        public FocusCurve? PositionIn, PositionOut;
        public double InHandle = 1.0 / 3, OutHandle = 1.0 / 3, InSlope = 1, OutSlope = 1;
        public FocusCurve CurveFor(int property, bool incoming)
        {
            if (property == 3 || property == 4)
            {
                var position = incoming ? PositionIn : PositionOut;
                if (position.HasValue) return position.Value;
            }
            return incoming ? In : Out;
        }
        // Derivatives in normalized property units per source second, set by dragging a graph handle.
        // An unset channel uses the interpolation preset and numeric influence controls.
        double?[] incomingTangents, outgoingTangents;
        public void SetTangent(int property, bool incoming, double derivative)
        {
            if (property < 0 || property >= 6 || double.IsNaN(derivative) || double.IsInfinity(derivative)) return;
            bool linked = CurveFor(property,true) == FocusCurve.Continuous && CurveFor(property,false) == FocusCurve.Continuous;
            if (incoming || linked)
            {
                if (incomingTangents == null) incomingTangents = new double?[6];
                incomingTangents[property] = derivative;
            }
            if (!incoming || linked)
            {
                if (outgoingTangents == null) outgoingTangents = new double?[6];
                outgoingTangents[property] = derivative;
            }
        }
        public void ClearTangent(int property, bool incoming)
        {
            if (property < 0 || property >= 6) return;
            bool linked = CurveFor(property,true) == FocusCurve.Continuous && CurveFor(property,false) == FocusCurve.Continuous;
            if ((incoming || linked) && incomingTangents != null) incomingTangents[property] = null;
            if ((!incoming || linked) && outgoingTangents != null) outgoingTangents[property] = null;
        }
        internal double? GetTangent(int property, bool incoming)
        {
            var tangent = incoming ? incomingTangents : outgoingTangents;
            return tangent == null || property < 0 || property >= tangent.Length ? null : tangent[property];
        }
        public FocusKey Clone()
        {
            var copy = (FocusKey)MemberwiseClone();
            if (incomingTangents != null) copy.incomingTangents = (double?[])incomingTangents.Clone();
            if (outgoingTangents != null) copy.outgoingTangents = (double?[])outgoingTangents.Clone();
            return copy;
        }
    }

    internal sealed class FocusGap
    {
        public double Start, End;
    }

    internal sealed class CameraFocus
    {
        public bool Enabled;
        public FocusKey Base = new FocusKey();
        public List<FocusKey> Keys = new List<FocusKey>();
        public List<FocusGap> Gaps = new List<FocusGap>();

        public CameraFocus Clone()
        {
            return new CameraFocus {
                Enabled = Enabled, Base = Base.Clone(), Keys = Keys.Select(k => k.Clone()).ToList(),
                Gaps = Gaps.Select(g => new FocusGap {Start=g.Start, End=g.End}).ToList()
            };
        }

        public void SetKey(FocusKey key, double tolerance = .00001)
        {
            if (key == null || double.IsNaN(key.Time) || double.IsInfinity(key.Time) || key.Time < 0)
                throw new ArgumentException("O instante do keyframe é inválido.");
            RemoveKey(key.Time, tolerance);
            int i = Keys.FindIndex(k => k.Time > key.Time);
            Keys.Insert(i < 0 ? Keys.Count : i, key.Clone());
        }

        public bool RemoveKey(double seconds, double tolerance = .00001)
        {
            int i = Keys.FindIndex(k => Math.Abs(k.Time - seconds) <= tolerance);
            if (i < 0) return false;
            Keys.RemoveAt(i);
            return true;
        }

        static double Clip(double value, double min, double max)
        {
            return double.IsNaN(value) ? min : Math.Max(min, Math.Min(max, value));
        }

        static double Cubic(double start, double first, double second, double end, double t)
        {
            double u = 1 - t;
            return u*u*(u*start + 3*t*first) + t*t*(3*u*second + t*end);
        }

        static double Handle(FocusCurve mode, double value)
        {
            return mode == FocusCurve.Bezier || mode == FocusCurve.Continuous ? Clip(value, .001, .999) : 1.0 / 3;
        }

        static double Parameter(double time, double outHandle, double inHandle)
        {
            if (Math.Abs(outHandle - 1.0/3) < .000001 && Math.Abs(inHandle - 1.0/3) < .000001) return time;
            double lo = 0, hi = 1;
            for (int i = 0; i < 22; i++)
            {
                double mid = (lo + hi) * .5;
                if (Cubic(0, outHandle, 1 - inHandle, 1, mid) < time) lo = mid;
                else hi = mid;
            }
            return (lo + hi) * .5;
        }

        // A shared derivative at the knot keeps both sides of a continuous tangent aligned.
        // Opposite slopes meet at zero so an automatic curve stays inside a local extremum.
        internal int Neighbor(int index, int direction, int property)
        {
            if (direction != -1 && direction != 1) throw new ArgumentOutOfRangeException("direction");
            bool lens = property >= 0 && property != 3 && property != 4;
            for (int i = index + direction; i >= 0 && i < Keys.Count; i += direction)
                if (!lens || !Keys[i].PositionOnly) return i;
            return -1;
        }

        internal double Tangent(int index, Func<FocusKey,double> read, int property = -1)
        {
            int leftIndex = Neighbor(index,-1,property), rightIndex = Neighbor(index,1,property);
            if (leftIndex < 0 || rightIndex < 0) return 0;
            var a = Keys[leftIndex]; var b = Keys[index]; var c = Keys[rightIndex];
            double left = (read(b) - read(a)) / (b.Time - a.Time);
            double right = (read(c) - read(b)) / (c.Time - b.Time);
            return left * right > 0 ? 2 * left * right / (left + right) : 0;
        }

        internal double Slope(int index, bool incoming, double deltaPerSecond, Func<FocusKey,double> read, int property = -1)
        {
            var key = Keys[index];
            var mode = key.CurveFor(property,incoming);
            if (mode == FocusCurve.Linear) return deltaPerSecond;
            if (mode == FocusCurve.Auto) return Tangent(index, read, property);
            if (mode == FocusCurve.Hold) return 0;
            double? manual = key.GetTangent(property,incoming);
            if (manual.HasValue) return manual.Value;
            if (mode == FocusCurve.Continuous) return Clip(incoming ? key.InSlope : key.OutSlope,-6,6) * Tangent(index,read,property);
            return Clip(incoming ? key.InSlope : key.OutSlope,-6,6) * deltaPerSecond;
        }

        double Value(int i, int j, double seconds, int property, Func<FocusKey,double> read)
        {
            if (i < 0) return read(j < 0 ? Base : Keys[j]);
            var a = Keys[i];
            var outgoing = a.CurveFor(property,false);
            if (j < 0 || seconds <= a.Time || outgoing == FocusCurve.Hold) return read(a);
            var b = Keys[j];
            double v0 = read(a), v1 = read(b), dt = b.Time - a.Time;
            double time = (seconds-a.Time)/dt;
            var incoming = b.CurveFor(property,true);
            if (outgoing == FocusCurve.Linear && incoming == FocusCurve.Linear) return Clip(v0 + time*(v1-v0),0,1);
            double h0 = Handle(outgoing,a.OutHandle), h1 = Handle(incoming,b.InHandle), t = Parameter(time,h0,h1);
            double slope = (v1-v0) / dt;
            return Clip(Cubic(v0, v0 + dt*h0*Slope(i,false,slope,read,property),
                v1 - dt*h1*Slope(j,true,slope,read,property), v1, t),0,1);
        }

        public FocusKey At(double seconds, bool applyGaps = true)
        {
            int lo = 0, hi = Keys.Count;
            while (lo < hi)
            {
                int mid = lo + (hi-lo)/2;
                if (Keys[mid].Time <= seconds) lo = mid+1;
                else hi = mid;
            }
            int left = lo-1, right = lo < Keys.Count ? lo : -1;
            int lensLeft = Neighbor(lo,-1,0), lensRight = Neighbor(lo-1,1,0);
            int reference = lensLeft < 0 ? lensRight : lensLeft;
            var value = (reference < 0 ? Base : Keys[reference]).Clone();
            value.Time = seconds;
            value.PositionOnly = false;
            value.X = Value(left,right,seconds,3,k => k.X);
            value.Y = Value(left,right,seconds,4,k => k.Y);
            value.Distance = Value(lensLeft,lensRight,seconds,0,k => k.Distance);
            value.Radius = Value(lensLeft,lensRight,seconds,5,k => k.Radius);
            value.Strength = Value(lensLeft,lensRight,seconds,1,k => k.Strength);
            value.Feather = Value(lensLeft,lensRight,seconds,2,k => k.Feather);
            if (applyGaps && Gaps.Any(g => g.Start <= seconds && seconds < g.End)) value.Strength = 0;
            return value;
        }

        internal bool Visible
        {
            get
            {
                if (!Enabled) return false;
                bool hasLensKey = false;
                foreach (var key in Keys)
                {
                    if (key.PositionOnly) continue;
                    hasLensKey = true;
                    if (key.Strength > 0 || key.GetTangent(1,false).GetValueOrDefault() != 0 ||
                        key.GetTangent(1,true).GetValueOrDefault() != 0) return true;
                }
                return !hasLensKey && Base.Strength > 0;
            }
        }
    }

    // A compact Y4M mask carries one sampled camera position per frame. Its length is
    // bounded by the export or preview chunk, regardless of the duration of the source.
    internal sealed class FocusMask : IDisposable
    {
        const int Size = 96;
        readonly string file;
        readonly Probe info;
        FocusMask(Probe info)
        {
            this.info = info;
            file = Path.Combine(Path.GetTempPath(), "amk-focus-" + Guid.NewGuid().ToString("N") + ".y4m");
        }

        internal static FocusMask Create(CameraFocus focus, Probe info, double fps, int count, Func<int,double> sourceTime, CancellationToken ct)
        {
            if (focus == null || !focus.Visible) return null;
            var mask = new FocusMask(info);
            try
            {
                double aspect = info.W * (info.Sar > 0 ? info.Sar : 1) / info.H;
                byte[] pixels = new byte[Size*Size*3/2], tag = Encoding.ASCII.GetBytes("FRAME\n");
                byte[] header = Encoding.ASCII.GetBytes("YUV4MPEG2 W" + Size + " H" + Size + " F" +
                    (int)Math.Round(fps * 10000) + ":10000 Ip A1:1 C420jpeg XCOLORRANGE=FULL\n");
                using (var raw = new FileStream(mask.file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                {
                    raw.Write(header,0,header.Length);
                    FocusKey previous = null;
                    for (int i=0; i<count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var key = focus.At(sourceTime(i));
                        if (previous == null || previous.X != key.X || previous.Y != key.Y || previous.Distance != key.Distance ||
                            previous.Radius != key.Radius || previous.Strength != key.Strength || previous.Feather != key.Feather)
                            Raster(pixels,aspect,key);
                        raw.Write(tag,0,tag.Length);
                        raw.Write(pixels,0,pixels.Length);
                        previous = key;
                    }
                }
                return mask;
            }
            catch { mask.Dispose(); throw; }
        }

        static void Raster(byte[] pixels, double aspect, FocusKey key)
        {
            // Two virtual depth planes permit a rack focus from the selected subject to the background.
            // Absolute scene depth is unavailable from a single decoded RGB image.
            const double subject = .35, background = .92;
            double sharpRadius = .045 + .52*key.Radius, transition = .012 + .40*key.Feather;
            double frontBlur = Math.Min(1,Math.Abs(key.Distance-subject)/(background-subject));
            double backBlur = Math.Min(1,Math.Abs(key.Distance-background)/(background-subject));
            double ax = Math.Max(1,aspect), ay = Math.Max(1,1/aspect);
            for (int y=0; y<Size; y++)
            {
                double dy = ((y+.5)/Size - key.Y) * ay;
                for (int x=0; x<Size; x++)
                {
                    double dx = ((x+.5)/Size - key.X) * ax;
                    double d = (Math.Sqrt(dx*dx + dy*dy)-sharpRadius)/transition;
                    double u = Math.Max(0,Math.Min(1,d));
                    double blur = frontBlur + (backBlur-frontBlur)*u*u*(3-2*u);
                    pixels[y*Size+x] = (byte)Math.Round(255*key.Strength*blur);
                }
            }
            int chroma = Size*Size;
            for (int y=0; y<Size; y+=2)
                for (int x=0; x<Size; x+=2)
                {
                    int i = y*Size+x, j = (y/2)*(Size/2)+x/2;
                    byte opacity = (byte)((pixels[i]+pixels[i+1]+pixels[i+Size]+pixels[i+Size+1]+2)/4);
                    pixels[chroma+j] = pixels[chroma+chroma/4+j] = opacity;
                }
        }

        internal void AddInput(List<string> args) { args.AddRange(new[] { "-i",file }); }

        internal string Graph(string original, int maskInput, string before, string after)
        {
            double sar = info.Sar > 0 ? info.Sar : 1;
            double sigma = Math.Max(.65,Math.Min(45,Math.Min(info.W*sar,info.H)*.023));
            return original + before + ",format=yuv420p,split=2[sharp][blurinput];[blurinput]gblur=sigma=" +
                Media.F(sigma/sar) + ":sigmaV=" + Media.F(sigma) + ":steps=2[soft];[" + maskInput +
                ":v]scale=" + info.W + ":" + info.H + ":flags=bilinear:in_range=full:out_range=full,setsar=" +
                Media.F(sar) + "[mask];[sharp][soft][mask]maskedmerge" + after + "[focused]";
        }

        public void Dispose() { if (File.Exists(file)) File.Delete(file); }
    }
}
