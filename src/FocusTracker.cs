using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Amk
{
    internal sealed class FocusTrackPoint
    {
        public double Time, X, Y, Confidence;
        public bool CutBefore;
    }

    internal sealed class FocusTrackResult
    {
        public readonly List<FocusTrackPoint> Points = new List<FocusTrackPoint>();
        public readonly List<FocusTrackGap> Gaps = new List<FocusTrackGap>();
        public string Message = "";
        public bool NeedsPick;
        public int Breaks;
    }

    internal sealed class FocusTrackGap
    {
        public double Start, End;
    }

    // Coordinates refer to the displayed source before cropping, with (0,0) at its top left.
    internal static class FocusTracker
    {
        sealed class Request
        {
            public string Color;
            public double? X, Y;
            public bool Automatic, NeedsPick;
        }

        static string Plain(string value)
        {
            string s = (value ?? "").Trim().ToLowerInvariant();
            if (s.Length > 320) s = s.Substring(0, char.IsHighSurrogate(s[319]) ? 319 : 320);
            var result = new StringBuilder();
            foreach (char c in s.Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) result.Append(c);
            return result.ToString();
        }

        static Request Parse(string instruction, double? x, double? y)
        {
            if (x.HasValue && y.HasValue) return new Request { X = x.Value, Y = y.Value };
            var result = new Request();
            string s = Plain(instruction);
            if (s.Length == 0) { result.Automatic = true; return result; }
            bool left = Regex.IsMatch(s, @"\besquerd[ao]s?\b"), right = Regex.IsMatch(s, @"\bdireit[ao]s?\b");
            bool top = Regex.IsMatch(s, @"\b(cima|superior|topo)\b"), bottom = Regex.IsMatch(s, @"\b(baixo|inferior|embaixo|base)\b");
            bool center = Regex.IsMatch(s, @"\b(centro|central|meio)\b");
            if (left != right) result.X = left ? .22 : .78;
            if (top != bottom) result.Y = top ? .22 : .78;
            if (center && !result.X.HasValue) result.X = .5;
            if (center && !result.Y.HasValue) result.Y = .5;
            var colors = Regex.Matches(s, @"\b(vermelh[ao]|azul|verde|amarel[ao]|laranja|rox[ao]|rosa|pret[ao]|branc[ao]|cinza|prata)s?\b");
            if (colors.Count == 1) result.Color = colors[0].Groups[1].Value;
            result.NeedsPick = (left && right) || (top && bottom) || colors.Count > 1 ||
                Regex.IsMatch(s, @"\b(nao|menos|exceto|evite|sem)\b") ||
                (!result.X.HasValue && !result.Y.HasValue && result.Color == null);
            return result;
        }

        static bool IsColor(string color, int r, int g, int b)
        {
            int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            switch (color)
            {
                case "preto": case "preta": return max < 66;
                case "branco": case "branca": return min > 168 && max - min < 56;
                case "cinza": case "prata": return min > 65 && max < 204 && max - min < 24;
                case "vermelho": case "vermelha": return r > 75 && r > 1.42*g && r > 1.32*b;
                case "azul": return b > 65 && b > r*1.25 && b > g*1.12;
                case "verde": return g > 58 && g > r*1.17 && g > b*1.13;
                case "amarelo": case "amarela": return r > 90 && g > r*.68 && g < r*1.24 && b < g*.66;
                case "laranja": return r > 100 && g >= r*.29 && g < r*.69 && b < g*.66;
                case "roxo": case "roxa": return b > 65 && r > g*1.20 && b > g*1.4 && r < b*1.18;
                case "rosa": return r > 90 && r > g*1.22 && b > g*1.12 && r >= b*1.05;
                default: return false;
            }
        }

        sealed class Frame
        {
            public readonly int W, H;
            public readonly byte[] Pixels;
            public Frame(int w, int h) { W = w; H = h; Pixels = new byte[w*h*3]; }
            public int Offset(int x, int y) { return 3*(Math.Max(0, Math.Min(H-1,y))*W + Math.Max(0, Math.Min(W-1,x))); }
        }

        // The same source PTS convention and rounded-up fps filter as the editing monitor.
        sealed class Reader
        {
            public string File;
            public Probe Info;
            public int W, H;
            public CancellationToken Token;
            public void Read(double rate, long first, long last, Action<long,Frame> consume)
            {
                if (first > last) return;
                var args = new List<string> { "-threads", "2", "-copyts" };
                if (first > 0)
                    args.AddRange(new[] { "-noaccurate_seek", "-seek_timestamp", "1", "-ss", Media.F(Info.VStart + first/rate) });
                string filter = "setpts=PTS-(" + Media.F(Info.VStart) + ")/TB,fps=" + Media.F(rate) +
                    ":round=up,trim=start_pts=" + first.ToString(CultureInfo.InvariantCulture) + ":end_pts=" +
                    (last+1).ToString(CultureInfo.InvariantCulture) + ",scale=" + W + ":" + H + ":flags=area,format=rgb24";
                args.AddRange(new[] { "-i", File, "-map","0:V:0","-an","-sn","-dn","-vf", filter,
                    "-threads","1","-fps_mode","passthrough","-f","rawvideo","pipe:1" });
                Media.FF(args, Token, stream => {
                    for (long index = first; index <= last; index++)
                    {
                        Token.ThrowIfCancellationRequested();
                        var frame = new Frame(W,H);
                        int bytes = Media.ReadBlock(stream, frame.Pixels, 0, frame.Pixels.Length);
                        if (bytes == 0) break;
                        if (bytes != frame.Pixels.Length) throw new InvalidDataException("O quadro de rastreamento está incompleto.");
                        consume(index,frame);
                    }
                });
            }

            public Cut ConfirmCut(double firstTime, double secondTime)
            {
                double from = Math.Min(firstTime, secondTime), to = Math.Max(firstTime, secondTime);
                if (to <= from) return null;
                // At 10 Hz this reads only the suspected 100 ms, on the paused monitor's
                // millisecond clock. Very low frame rates still use at most 250 small images.
                double rate = Math.Min(1000, Math.Floor(250 / (to - from)));
                long startIndex = (long)Math.Floor(from * rate + 1e-7);
                long endIndex = (long)Math.Floor(to * rate + 1e-7);
                double strongest = 0, runnerUp = 0;
                Frame previous = null;
                Cut best = null;
                Read(rate, startIndex, endIndex, (index, frame) => {
                    if (previous != null)
                    {
                        double magnitude;
                        bool abrupt = SceneChanged(previous, frame, out magnitude);
                        if (magnitude > strongest)
                        {
                            runnerUp = strongest;
                            strongest = magnitude;
                            best = abrupt ? new Cut { Time = index / rate, After = frame } : null;
                        }
                        else if (magnitude > runnerUp) runnerUp = magnitude;
                    }
                    previous = frame;
                });
                // A dissolve or flash distributes the change over multiple frames.
                return strongest > 1.6 * runnerUp ? best : null;
            }
        }

        sealed class Cut
        {
            public double Time;
            public Frame After;
        }

        static double RegionWeight(Request guide, double x, double y)
        {
            double dx = x-guide.X.GetValueOrDefault(.5), dy = y-guide.Y.GetValueOrDefault(.5);
            return Math.Exp(-(guide.X.HasValue ? 13 : 1.6)*dx*dx - (guide.Y.HasValue ? 13 : 1.6)*dy*dy);
        }

        static bool InRegion(Request guide, double x, double y)
        {
            return (!guide.X.HasValue || Math.Abs(guide.X.Value-x) <= .33) &&
                   (!guide.Y.HasValue || Math.Abs(guide.Y.Value-y) <= .33);
        }

        // Use coherent patches of the requested color. A large backdrop is a poor target.
        static bool Colored(Frame f, Request guide, out int px, out int py)
        {
            int count = f.W*f.H; var mask = new bool[count]; var queue = new int[count];
            for (int i=0; i<count; i++) mask[i] = IsColor(guide.Color, f.Pixels[3*i], f.Pixels[3*i+1], f.Pixels[3*i+2]);
            px = py = 0; double best = 0;
            for (int i=0; i<count; i++)
            {
                if (!mask[i]) continue;
                int head=0, tail=1, sx=0, sy=0; queue[0] = i; mask[i] = false;
                while (head < tail)
                {
                    int p = queue[head++], x=p%f.W, y=p/f.W; sx+=x; sy+=y;
                    if (x>0) Visit(mask,queue,ref tail,p-1);
                    if (x<f.W-1) Visit(mask,queue,ref tail,p+1);
                    if (y>0) Visit(mask,queue,ref tail,p-f.W);
                    if (y<f.H-1) Visit(mask,queue,ref tail,p+f.W);
                }
                if (tail < Math.Max(7,count/2600) || tail > .60*count) continue;
                double cx=(double)sx/tail, cy=(double)sy/tail, nx=cx/(f.W-1), ny=cy/(f.H-1);
                if (!InRegion(guide,nx,ny)) continue;
                double score=Math.Sqrt(Math.Min(tail,count*.12))*RegionWeight(guide,nx,ny);
                if (score <= best) continue;
                best=score;
                double closest=double.MaxValue;
                for (int j=0;j<tail;j++)
                {
                    int x=queue[j]%f.W,y=queue[j]/f.W;
                    double d=(x-cx)*(x-cx)+(y-cy)*(y-cy);
                    if (d<closest) { closest=d; px=x; py=y; }
                }
            }
            return best>0;
        }

        static void Visit(bool[] mask, int[] queue, ref int tail, int next)
        {
            if (mask[next]) { mask[next]=false; queue[tail++]=next; }
        }

        static double Contrast(Frame f, int a, int b)
        {
            return (Math.Abs(f.Pixels[a]-f.Pixels[b])+Math.Abs(f.Pixels[a+1]-f.Pixels[b+1])+Math.Abs(f.Pixels[a+2]-f.Pixels[b+2]))/3.0;
        }

        static bool Salient(Frame f, Request guide, out int px, out int py)
        {
            px=f.W/2; py=f.H/2; double best=0;
            int r=Math.Max(3,Math.Min(f.W,f.H)/7), step=Math.Max(2,r/3);
            for (int y=step; y<f.H-step; y+=step)
            for (int x=step; x<f.W-step; x+=step)
            {
                double nx=(double)x/(f.W-1), ny=(double)y/(f.H-1);
                if (!InRegion(guide,nx,ny)) continue;
                double surround=0, texture=0;
                for (int j=-1; j<=1; j++)
                for (int i=-1; i<=1; i++)
                {
                    int at = f.Offset(x+i*r/3,y+j*r/3);
                    surround+=Contrast(f,at,f.Offset(x+i*r,y+j*r));
                    texture+=Contrast(f,at,f.Offset(x+i*r/3+2,y+j*r/3+1));
                }
                double score=(surround+.5*texture)/9*RegionWeight(guide,nx,ny);
                if (score > best) { best=score; px=x; py=y; }
            }
            return best>3;
        }

        static bool SceneChanged(Frame a, Frame b, out double magnitude)
        {
            var bins=new int[48]; double delta=0,centerDelta=0; int n=0,centerCount=0;
            for (int y=1; y<a.H; y+=4)
            for (int x=1; x<a.W; x+=4)
            {
                int at=a.Offset(x,y); n++;
                double d=ContrastPair(a,b,at); delta+=d;
                if(x*4>=a.W && x*4<=3*a.W && y*4>=a.H && y*4<=3*a.H) {centerDelta+=d;centerCount++;}
                for (int c=0;c<3;c++) { bins[16*c+(a.Pixels[at+c]>>4)]++; bins[16*c+(b.Pixels[at+c]>>4)]--; }
            }
            double histogram=bins.Sum(i=>Math.Abs(i))/(6.0*n), change=delta/(255*n);
            double center=centerDelta/(255*Math.Max(1,centerCount));
            magnitude = change + .45 * histogram + .25 * center;
            // Dark dashboards and black product stands can have similar global means.
            // Combine pixel replacement with the change in the distribution of colors.
            return change>.31 || change>.17 && histogram>.12 || change>.11 && histogram>.21 ||
                change>.11 && center>.20 && histogram>.13;
        }

        static double ContrastPair(Frame a, Frame b, int p)
        {
            return (Math.Abs(a.Pixels[p]-b.Pixels[p])+Math.Abs(a.Pixels[p+1]-b.Pixels[p+1])+Math.Abs(a.Pixels[p+2]-b.Pixels[p+2]))/3.0;
        }

        sealed class Patch
        {
            const int Half=4;
            const int Samples=81;
            readonly byte[] pixels=new byte[3*Samples];
            readonly int[] gray=new int[Samples];
            readonly int sum;
            readonly double energy;
            public double Deviation { get { return Math.Sqrt(energy/Samples); } }

            public Patch(Frame f,int x,int y,int radius)
            {
                int squared=0,k=0;
                for (int j=-Half;j<=Half;j++)
                for (int i=-Half;i<=Half;i++,k++)
                {
                    int at=f.Offset(x+i*radius/Half,y+j*radius/Half);
                    Buffer.BlockCopy(f.Pixels,at,pixels,3*k,3);
                    int v=(pixels[3*k]+2*pixels[3*k+1]+pixels[3*k+2])>>2;
                    gray[k]=v; sum+=v; squared+=v*v;
                }
                energy=Math.Max(0,squared-(double)sum*sum/Samples);
            }

            public double Error(Frame f,int x,int y,int radius)
            {
                int total=0,squared=0,product=0,diff=0,k=0;
                for (int j=-Half;j<=Half;j++)
                for (int i=-Half;i<=Half;i++,k++)
                {
                    int at=f.Offset(x+i*radius/Half,y+j*radius/Half);
                    int r=f.Pixels[at],g=f.Pixels[at+1],b=f.Pixels[at+2],v=(r+2*g+b)>>2;
                    total+=v; squared+=v*v; product+=v*gray[k];
                    diff+=Math.Abs(r-pixels[3*k])+Math.Abs(g-pixels[3*k+1])+Math.Abs(b-pixels[3*k+2]);
                }
                double mae=(double)diff/(Samples*3);
                double variance=Math.Max(0,squared-(double)total*total/Samples);
                if (energy < 25*Samples) return mae/74;
                double correlation=(product-(double)total*sum/Samples)/Math.Sqrt(Math.Max(1,energy*variance));
                return .50*mae/76+.50*(1-Math.Max(-1,Math.Min(1,correlation)));
            }
        }

        sealed class Match
        {
            public int X,Y,Radius;
            public double Cost=double.MaxValue,Appearance;
        }

        sealed class Target
        {
            readonly Patch original;
            Patch current;
            int x,y,radius;
            readonly int initialRadius;
            double vx,vy;
            public Target(Frame f,int cx,int cy)
            {
                x=cx; y=cy; int size=Math.Min(f.W,f.H);
                radius=Math.Max(5,size/7);
                var seed=new Patch(f,x,y,radius);
                while (seed.Deviation<10 && radius<size/3)
                {
                    radius=Math.Min(size/3,radius+3); seed=new Patch(f,x,y,radius);
                }
                initialRadius=radius; original=current=seed;
            }

            public double Detail { get { return original.Deviation; } }
            public bool Step(Frame f, out double confidence)
            {
                int px=(int)Math.Round(x+vx), py=(int)Math.Round(y+vy);
                int rx=Math.Max(5,f.W/7), ry=Math.Max(5,f.H/7);
                var best=new Match();
                // Repeated grooves on the same part can give several coarse minima.
                // Inspect the neighborhood of the predicted motion at single-pixel precision.
                for (int cy=Math.Max(0,py-3);cy<=Math.Min(f.H-1,py+3);cy++)
                for (int cx=Math.Max(0,px-3);cx<=Math.Min(f.W-1,px+3);cx++)
                    Try(f,cx,cy,radius,px,py,best);
                for (int cy=Math.Max(0,py-ry); cy<=Math.Min(f.H-1,py+ry); cy+=3)
                for (int cx=Math.Max(0,px-rx); cx<=Math.Min(f.W-1,px+rx); cx+=3)
                    Try(f,cx,cy,radius,px,py,best);
                int bx=best.X,by=best.Y;
                for (int cy=Math.Max(0,by-3);cy<=Math.Min(f.H-1,by+3);cy++)
                for (int cx=Math.Max(0,bx-3);cx<=Math.Min(f.W-1,bx+3);cx++)
                for (int r=Math.Max(Math.Max(3,initialRadius/2),radius-1);r<=Math.Min(initialRadius*2,radius+1);r++)
                    Try(f,cx,cy,r,px,py,best);
                confidence=Math.Max(0,1-best.Appearance);
                if (best.Cost==double.MaxValue || best.Appearance>.46) return false;
                vx=.45*vx+.55*(best.X-x); vy=.45*vy+.55*(best.Y-y);
                x=best.X; y=best.Y; radius=best.Radius;
                if (best.Appearance<.31) current=new Patch(f,x,y,radius);
                return true;
            }
            void Try(Frame f,int cx,int cy,int r,int px,int py,Match best)
            {
                double a=original.Error(f,cx,cy,r);
                double appearance=ReferenceEquals(current,original) ? a : .55*a+.45*current.Error(f,cx,cy,r);
                double dx=(double)(cx-px)/f.W,dy=(double)(cy-py)/f.H;
                double cost=appearance+.47*Math.Sqrt(dx*dx+dy*dy)+.008*Math.Abs(r-radius);
                if (cost<best.Cost) {best.Cost=cost; best.Appearance=appearance; best.X=cx; best.Y=cy; best.Radius=r;}
            }
            public FocusTrackPoint Point(Frame frame,double time,double confidence)
            {
                return new FocusTrackPoint { Time=time,X=(double)x/(frame.W-1),Y=(double)y/(frame.H-1),Confidence=confidence };
            }
        }

        // Keep the last accepted frame as well as a fixed reference patch, so a similar
        // neighbor cannot gradually replace the object as the camera pans.
        sealed class Direction
        {
            public Target Target;
            public Frame Previous;
            public double PreviousTime;
            public bool Stopped;
            public int Breaks;
            public double? CutTime;

            static bool Acquire(Frame frame, Request request, out Target target)
            {
                int x, y;
                target = null;
                if (!Salient(frame, request, out x, out y)) return false;
                var found = new Target(frame, x, y);
                if (found.Detail < 5) return false;
                target = found;
                return true;
            }

            public void Step(Frame frame,double time,Request request,List<FocusTrackPoint> points,Reader reader)
            {
                if (Stopped) return;
                double magnitude;
                bool candidate = Previous != null && SceneChanged(Previous, frame, out magnitude);
                var cut = candidate ? reader.ConfirmCut(PreviousTime, time) : null;
                bool afterGap = Target == null && points.Count > 0;
                CutTime = cut == null ? (double?)null : cut.Time;
                Previous=frame;
                PreviousTime=time;
                double confidence=0;
                if (Target!=null && (cut != null || !Target.Step(frame,out confidence)))
                {
                    Breaks++; Target=null;
                    if (!request.Automatic) {Stopped=true; return;}
                }
                bool startOfShot = cut != null;
                if (cut != null && cut.Time < time - .000001 && request.Automatic && Acquire(cut.After, request, out Target))
                {
                    var first = Target.Point(cut.After, cut.Time, 1);
                    first.CutBefore = points.Count > 0;
                    points.Add(first);
                    startOfShot = false;
                    afterGap = false;
                    if (!Target.Step(frame, out confidence)) Target = null;
                }
                if (Target == null)
                {
                    if (!Acquire(frame, request, out Target)) return;
                    confidence=1;
                }
                var point=Target.Point(frame,time,confidence);
                point.CutBefore=(startOfShot || afterGap) && points.Count>0;
                points.Add(point);
            }
        }

        public static FocusTrackResult Analyze(string file,Probe media,double start,double end,double seedTime,
            string instruction,double? pickedX,double? pickedY,CancellationToken token,Action<double> progress)
        {
            token.ThrowIfCancellationRequested();
            if (media==null || media.W<=0 || media.H<=0 || !(media.Fps>=1) || !(start>=0 && end>start && end<=media.Duration+.001))
                throw new ArgumentException("Selecione um trecho válido de vídeo para acompanhar o foco.");
            if (double.IsNaN(seedTime) || double.IsInfinity(seedTime) || pickedX.HasValue!=pickedY.HasValue ||
                (pickedX.HasValue && !(pickedX>=0 && pickedX<=1 && pickedY>=0 && pickedY<=1)))
                throw new ArgumentException("O alvo precisa estar dentro da imagem.");
            var request=Parse(instruction,pickedX,pickedY);
            var result=new FocusTrackResult();
            if (request.NeedsPick)
            {
                result.NeedsPick=true; result.Message="Clique no objeto no monitor para indicar o que seguir. Também pode descrever uma cor ou uma posição."; return result;
            }
            double aspect=(double)media.W/media.H*(media.Sar>0 ? media.Sar : 1);
            var reader=new Reader {File=file,Info=media,Token=token,
                W=Math.Max(12,(int)Math.Round(Math.Min(1,aspect)*144)),
                H=Math.Max(12,(int)Math.Round(Math.Min(1,1/aspect)*144))};
            double rate=Math.Min(10,media.Fps);
            long first=(long)Math.Ceiling(start*rate-.0000001), last=(long)Math.Ceiling(end*rate-.0000001)-1;
            long steps=Math.Max(1,last-first+1),done=0;
            int pct=-1;
            Action tick=()=> {
                int next=(int)Math.Min(99,++done*100/steps);
                if (next>pct) {pct=next; if(progress!=null) progress(next/100.0);}
            };
            if(progress!=null) progress(0);
            var forward=new Direction();
            var backward=new Direction();
            if (request.Automatic)
            {
                double? gapStart=null;
                reader.Read(rate,first,last,(i,f)=> {
                    double time=i/rate;
                    forward.Step(f,time,request,result.Points,reader);
                    if (forward.Target==null && !gapStart.HasValue)
                        gapStart=result.Points.Count==0 ? start : forward.CutTime.GetValueOrDefault(time);
                    else if (forward.Target!=null && gapStart.HasValue)
                    {
                        result.Gaps.Add(new FocusTrackGap {Start=gapStart.Value,End=forward.CutTime.GetValueOrDefault(time)});
                        gapStart=null;
                    }
                    tick();
                });
                if (gapStart.HasValue) result.Gaps.Add(new FocusTrackGap {Start=gapStart.Value,End=end});
            }
            else
            {
                seedTime=Math.Max(start,Math.Min(seedTime,Math.Max(start,end-1/media.Fps)));
                // A VFR cut can fall between two nominal frame times. Use the same
                // millisecond PTS grid used to display the paused source in the editor.
                const double anchorRate = 1000;
                long anchor = (long)Math.Floor(seedTime * anchorRate + 1e-7);
                Frame seed=null;
                reader.Read(anchorRate,anchor,anchor,(i,f)=>seed=f);
                if (seed==null) throw new InvalidDataException("Não foi possível ler o quadro indicado no monitor.");
                int x,y;
                if (pickedX.HasValue) { x=(int)Math.Round(pickedX.Value*(reader.W-1)); y=(int)Math.Round(pickedY.Value*(reader.H-1)); }
                else if (!(request.Color!=null ? Colored(seed,request,out x,out y) : Salient(seed,request,out x,out y)))
                {
                    result.NeedsPick=true; result.Message="Não encontrei um alvo com essa indicação no quadro atual. Escolha outro instante ou clique na peça."; return result;
                }
                forward.Target=new Target(seed,x,y);
                if (forward.Target.Detail<5)
                {
                    result.NeedsPick=true; result.Message="Essa região tem pouco detalhe para seguir. Clique em uma borda ou marca visível no objeto."; return result;
                }
                forward.Previous=backward.Previous=seed; forward.PreviousTime=backward.PreviousTime=seedTime;
                backward.Target=new Target(seed,x,y);
                result.Points.Add(forward.Target.Point(seed,seedTime,1));
                long middle=(long)Math.Floor(seedTime*rate+.0000001);
                var earlier=new List<FocusTrackPoint>();
                long before=(long)Math.Ceiling(seedTime*rate-.0000001)-1;
                // Decode at most 32 small frames for reverse traversal. Forward tracking streams frames.
                while (before>=first && !backward.Stopped)
                {
                    long begin=Math.Max(first,before-31);
                    var frames=new List<Frame>(32);
                    reader.Read(rate,begin,before,(i,f)=>frames.Add(f));
                    for (int j=frames.Count-1;j>=0 && !backward.Stopped;j--)
                    {token.ThrowIfCancellationRequested(); backward.Step(frames[j],(begin+j)/rate,request,earlier,reader); tick();}
                    before=begin-1;
                }
                earlier.Reverse(); result.Points.InsertRange(0,earlier);
                for (long begin=Math.Max(first,middle+1);begin<=last && !forward.Stopped;begin+=32)
                    reader.Read(rate,begin,Math.Min(last,begin+31),(i,f)=>{forward.Step(f,i/rate,request,result.Points,reader); tick();});
            }
            result.Breaks=forward.Breaks+backward.Breaks;
            if (result.Points.Count==0)
            {
                result.NeedsPick=true; result.Message="O trecho não mostrou uma região com detalhe suficiente. Clique em um alvo no monitor."; return result;
            }
            if (!backward.Stopped && result.Points[0].Time>start+.00001 && !result.Gaps.Any(g=>g.Start==start))
                result.Points.Insert(0,CopyAt(result.Points[0],start));
            if (!forward.Stopped && result.Points[result.Points.Count-1].Time<end-.00001 && !result.Gaps.Any(g=>g.End==end))
                result.Points.Add(CopyAt(result.Points[result.Points.Count-1],end));
            Simplify(result.Points,request.Automatic ? -1 : seedTime);
            string selection;
            if (pickedX.HasValue) selection="Alvo escolhido no monitor.";
            else if (request.Color==null) selection="Alvo escolhido pelo detalhe visual na região indicada.";
            else if (request.X.HasValue || request.Y.HasValue) selection="Alvo escolhido pela cor e pela região indicadas.";
            else selection="Alvo escolhido pela cor indicada.";
            result.Message=request.Automatic ? "Foco sugerido pelas regiões de maior destaque visual." : selection+" "+
                (result.Breaks>0 ? "O rastreamento parou em um corte ou perda do alvo. Confira os limites e ajuste os keyframes." :
                "O foco acompanhou esse alvo no trecho.");
            if(progress!=null) progress(1);
            return result;
        }

        static FocusTrackPoint CopyAt(FocusTrackPoint source,double time)
        {
            return new FocusTrackPoint {Time=time,X=source.X,Y=source.Y,Confidence=source.Confidence};
        }

        // Bound keyframe count by actual path curvature. Never interpolate across a shot
        // boundary, or discard the exact frame the operator picked.
        static void Simplify(List<FocusTrackPoint> points,double seed)
        {
            if(points.Count<3) return;
            var keep=new bool[points.Count]; keep[0]=keep[keep.Length-1]=true;
            for(int i=1;i<points.Count;i++)
            {
                if(points[i].CutBefore) keep[i-1]=keep[i]=true;
                if(Math.Abs(points[i].Time-seed)<.000001) keep[i]=true;
            }
            int start=0;
            var spans=new Stack<Tuple<int,int>>();
            for (int i=1;i<keep.Length;i++)
                if (keep[i]) {spans.Push(Tuple.Create(start,i));start=i;}
            while(spans.Count>0)
            {
                var span=spans.Pop(); var a=points[span.Item1]; var b=points[span.Item2];
                int selected=-1; double worst=.009*.009;
                for (int i=span.Item1+1;i<span.Item2;i++)
                {
                    var p=points[i]; double t=(p.Time-a.Time)/(b.Time-a.Time);
                    double dx=p.X-a.X-(b.X-a.X)*t,dy=p.Y-a.Y-(b.Y-a.Y)*t;
                    double distance=dx*dx+dy*dy;
                    if(distance>worst){worst=distance;selected=i;}
                }
                if(selected<0)continue;
                keep[selected]=true;
                spans.Push(Tuple.Create(span.Item1,selected)); spans.Push(Tuple.Create(selected,span.Item2));
            }
            int write=0;
            for(int i=0;i<points.Count;i++) if(keep[i]) points[write++]=points[i];
            points.RemoveRange(write,points.Count-write);
        }
    }
}
