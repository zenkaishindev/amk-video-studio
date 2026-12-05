using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Amk
{
    public sealed class CaptionCue
    {
        public double Start, End;
        public string Text = "", Font = "Segoe UI";
        public double X = .5, Y = .83, Size = 5;
        public bool Automatic, ReviewedSpeech;

        public CaptionCue Clone() { return (CaptionCue)MemberwiseClone(); }
    }

    internal static class Captions
    {
        public const double MinSize = 2, MaxSize = 12;
        public static readonly string[] Fonts = { "Segoe UI", "Bahnschrift", "Georgia", "Trebuchet MS", "Consolas", "Impact" };

        public static List<CaptionCue> Clone(IEnumerable<CaptionCue> cues)
        {
            return cues == null ? new List<CaptionCue>() : cues.Where(c => c != null).Select(c => c.Clone()).ToList();
        }

        // Shape at one reference height so that resizing the monitor never changes line breaks.
        const double ReferenceHeight = 1000;
        sealed class Glyphs
        {
            public string Text, Font;
            public double Width, Size, Stroke;
            public Geometry Shape;
        }

        static readonly ConditionalWeakTable<CaptionCue,Glyphs> glyphs = new ConditionalWeakTable<CaptionCue,Glyphs>();
        static double Limit(double n, double min, double max) { return Math.Max(min, Math.Min(max,n)); }
        static bool Finite(double n) { return !double.IsInfinity(n) && !double.IsNaN(n); }

        static Geometry Shape(CaptionCue cue, double width, out double stroke)
        {
            Glyphs item = glyphs.GetOrCreateValue(cue);
            lock (item)
            {
                if (item.Shape == null || item.Text != cue.Text || item.Font != cue.Font || item.Width != width || item.Size != cue.Size)
                {
                    double em = ReferenceHeight * Limit(Finite(cue.Size) ? cue.Size : 5,MinSize,MaxSize) / 100;
                    string family = Fonts.Contains(cue.Font) ? cue.Font : Fonts[0];
                    var type = new Typeface(new FontFamily(family), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
                    var text = new FormattedText(cue.Text, CultureInfo.GetCultureInfo("pt-BR"), FlowDirection.LeftToRight, type, em, Brushes.White, 1.0);
                    text.MaxTextWidth = Math.Max(1, width * .92);
                    text.TextAlignment = TextAlignment.Center;
                    var shape = text.BuildGeometry(new Point());
                    shape.Freeze();
                    item.Shape = shape;
                    item.Text = cue.Text; item.Font = cue.Font; item.Size = cue.Size; item.Width = width;
                    item.Stroke = em * .095;
                }
                stroke = item.Stroke;
                return item.Shape;
            }
        }

        // The returned rectangle is the hit target of the rendered glyphs and their outline.
        static Rect Paint(DrawingContext dc, CaptionCue cue, double width, double height)
        {
            if (cue == null || string.IsNullOrWhiteSpace(cue.Text) || !(width > 0 && height > 0)) return Rect.Empty;
            double stroke;
            var shape = Shape(cue, width * ReferenceHeight / height, out stroke);
            Rect box = shape.Bounds;
            if (box.IsEmpty) return Rect.Empty;
            box.Inflate(stroke/2,stroke/2);
            double scale = Math.Min(height / ReferenceHeight, Math.Min(width * .98 / box.Width, height * .98 / box.Height));
            double w = box.Width*scale, h = box.Height*scale;
            double x = Limit((Finite(cue.X) ? cue.X : .5)*width - w/2, 0, width-w);
            double y = Limit((Finite(cue.Y) ? cue.Y : .83)*height - h/2, 0, height-h);
            if (dc != null)
            {
                var pen = new Pen(Brushes.Black, stroke) { LineJoin=PenLineJoin.Round };
                dc.PushTransform(new MatrixTransform(scale,0,0,scale,x-box.X*scale,y-box.Y*scale));
                dc.DrawGeometry(null,pen,shape);
                dc.DrawGeometry(Brushes.White,null,shape);
                dc.Pop();
            }
            return new Rect(x,y,w,h);
        }

        public static Rect Bounds(CaptionCue cue, double width, double height) { return Paint(null,cue,width,height); }
        public static void Draw(DrawingContext dc, IEnumerable<CaptionCue> cues, double sourceTime, double canvasWidth, double canvasHeight)
        {
            if (cues == null) return;
            foreach (var cue in cues)
                if (cue != null && cue.Start <= sourceTime + 1e-8 && sourceTime + 1e-8 < cue.End)
                    Paint(dc,cue,canvasWidth,canvasHeight);
        }

        public sealed class Document
        {
            public int Version;
            public List<CaptionCue> Cues;
        }

        sealed class FileIdentity
        {
            public long Length, Modified;
            public string Hash;
        }
        static readonly Dictionary<string,FileIdentity> ids = new Dictionary<string,FileIdentity>(StringComparer.OrdinalIgnoreCase);
        static readonly object writes = new object();
        static string Folder { get { return Path.Combine(Library.Data, "Legendas"); } }

        static string SourceHash(string video, bool reopening = false)
        {
            var file = new FileInfo(video);
            long length = file.Length, modified = file.LastWriteTimeUtc.Ticks;
            FileIdentity known;
            lock (ids)
                if (!reopening && ids.TryGetValue(file.FullName,out known) && length == known.Length && modified == known.Modified) return known.Hash;
            string digest;
            using (var stream = file.OpenRead())
            using (var sha = SHA256.Create())
            {
                digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                file.Refresh();
                if (file.Length != length || file.LastWriteTimeUtc.Ticks != modified) throw new IOException("O vídeo mudou durante a leitura das legendas.");
            }
            lock (ids) ids[file.FullName] = new FileIdentity { Length=length, Modified=modified, Hash=digest };
            return digest;
        }

        const int MaxJsonChars = 32*1024*1024;
        static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength=MaxJsonChars }; }

        public static List<CaptionCue> Load(string video)
        {
            if (!Directory.Exists(Folder)) return new List<CaptionCue>();
            string path = Path.Combine(Folder,SourceHash(video,true)+".json");
            if (!File.Exists(path)) return new List<CaptionCue>();
            if (new FileInfo(path).Length > 4L*MaxJsonChars) throw new InvalidDataException("O arquivo de legendas é grande demais para ser aberto.");
            Document doc;
            try { doc = Serializer().Deserialize<Document>(File.ReadAllText(path)); }
            catch (ArgumentException ex) { throw new InvalidDataException("Não foi possível ler as legendas salvas deste vídeo.",ex); }
            if (doc == null || doc.Version != 1 || doc.Cues == null || doc.Cues.Any(c => c == null || string.IsNullOrWhiteSpace(c.Text) ||
                !Finite(c.Start) || !Finite(c.End) || c.Start < 0 || !(c.End > c.Start)))
                throw new InvalidDataException("As legendas salvas deste vídeo precisam de revisão.");
            foreach (var cue in doc.Cues)
            {
                cue.Font = Fonts.Contains(cue.Font) ? cue.Font : Fonts[0];
                cue.Size = Limit(Finite(cue.Size) ? cue.Size : 5,MinSize,MaxSize);
                cue.X = Limit(Finite(cue.X) ? cue.X : .5,0,1);
                cue.Y = Limit(Finite(cue.Y) ? cue.Y : .83,0,1);
            }
            return doc.Cues;
        }

        public static void Save(string video, IEnumerable<CaptionCue> cues)
        {
            string folder = Folder;
            string path = Path.Combine(folder,SourceHash(video)+".json");
            var doc = new Document { Version=1, Cues=Clone(cues) };
            string json = Serializer().Serialize(doc);
            lock (writes)
            {
                Directory.CreateDirectory(folder);
                string temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    File.WriteAllText(temp,json,new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(temp,path,null);
                    else File.Move(temp,path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
    }

    // A short edit usually needs just a few transparent pictures. Store only changes in
    // the visible set, with their exact output-frame durations; FFmpeg holds each picture.
    internal sealed class CaptionLayer : IDisposable
    {
        readonly string folder;
        string Manifest { get { return Path.Combine(folder,"captions.ffconcat"); } }
        CaptionLayer() { folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"amk-legendas-"+Guid.NewGuid().ToString("N"))).FullName; }

        internal static CaptionLayer Create(IEnumerable<CaptionCue> cues, Vision source, Plan plan, OutputFraming framing, double rate, CancellationToken ct)
        {
            var visible = (cues ?? Enumerable.Empty<CaptionCue>()).Where(c => c != null && !string.IsNullOrWhiteSpace(c.Text) &&
                c.Start < source.SourceStart + source.Info.Duration && c.End > source.SourceStart).ToList();
            if (visible.Count == 0) return null;
            ct.ThrowIfCancellationRequested();
            var layer = new CaptionLayer();
            try
            {
                Exception failure = null;
                // Production encodes run on the MTA thread pool; WPF's offscreen renderer requires STA.
                var worker = new Thread(delegate()
                {
                    try { layer.Write(visible,source,plan,framing,rate,ct); }
                    catch (Exception ex) { failure = ex; }
                });
                worker.IsBackground = true;
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start(); worker.Join();
                if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
                return layer;
            }
            catch { layer.Dispose(); throw; }
        }

        void Write(List<CaptionCue> cues, Vision source, Plan plan, OutputFraming framing, double rate, CancellationToken ct)
        {
            int width,height;
            framing.Size(source.Info,out width,out height);
            double sar = framing.PixelAspect(source.Info);
            int frames = (int)Math.Round(rate*10);
            var manifest = new StringBuilder("ffconcat version 1.0\n");
            var names = new Dictionary<string,string>();
            var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            string previous = null;
            int first = 0;
            for (int i=0;i<=frames;i++)
            {
                ct.ThrowIfCancellationRequested();
                double t = source.SourceStart + plan.SourceAt(i/rate);
                string key = i == frames ? null : string.Join(",",Enumerable.Range(0,cues.Count).Where(j => cues[j].Start <= t + 1e-8 && t + 1e-8 < cues[j].End));
                if (previous == key) continue;
                if (previous != null)
                {
                    manifest.Append("file ").Append(names[previous]).Append("\noption framerate ").Append(Media.F(rate));
                    manifest.Append("\nduration ").Append(Media.F((i-first)/rate)).Append('\n');
                }
                if (key != null && !names.ContainsKey(key))
                {
                    string name = "frame"+names.Count+".png";
                    var visual = new DrawingVisual();
                    using (var dc = visual.RenderOpen())
                    {
                        dc.PushTransform(new ScaleTransform(1/sar,1));
                        Captions.Draw(dc,cues,t,width*sar,height);
                        dc.Pop();
                    }
                    bitmap.Clear();
                    bitmap.Render(visual);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using (var file = File.Create(Path.Combine(folder,name))) encoder.Save(file);
                    names[key] = name;
                }
                previous = key; first = i;
            }
            File.WriteAllText(Manifest,manifest.ToString(),new UTF8Encoding(false));
        }

        internal void AddInput(List<string> args)
        {
            // safe=0 permits the per-file framerate directive. All manifest entries are generated names.
            args.AddRange(new[] { "-f","concat","-safe","0","-i",Manifest });
        }

        public void Dispose()
        {
            foreach (string file in Directory.EnumerateFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }
    }
}
