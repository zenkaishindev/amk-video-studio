using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Amk
{
    // The approved G VFX is decoded once from its embedded PNG/alpha sequence.
    // Frozen bitmaps are shared by the background loader and the UI.
    // This cache owns no presentation clock and performs no per-frame disk I/O.
    internal sealed class HaloFireAnimation
    {
        const int MaximumDimension = 256;
        const int MaximumFrameCount = 120;
        const int MaximumPackageBytes = 16 * 1024 * 1024;
        const int MaximumPngBytes = 1024 * 1024;
        const long MaximumDecodedBytes = 25L * 1024 * 1024;
        static readonly Lazy<HaloFireAnimation> shared = new Lazy<HaloFireAnimation>(delegate { return new HaloFireAnimation(); });
        static readonly Lazy<Task<HaloFireAnimation>> loading = new Lazy<Task<HaloFireAnimation>>(delegate {
            return Task.Run(delegate { return Shared; });
        });
        readonly int[] frameEnds;

        internal static HaloFireAnimation Shared { get { return shared.Value; } }
        internal static Task<HaloFireAnimation> LoadSharedAsync() { return loading.Value; }

        internal ReadOnlyCollection<BitmapSource> Frames { get; private set; }
        internal ReadOnlyCollection<int> Delays { get; private set; }
        internal int FrameCount { get { return Frames.Count; } }
        internal int TotalMilliseconds { get; private set; }
        internal int Width { get; private set; }
        internal int Height { get; private set; }
        internal double CenterX { get; private set; }
        internal double CenterY { get; private set; }
        internal double BaseRadius { get; private set; }
        internal string ResourceSha256 { get; private set; }
        internal string SourceSha256 { get; private set; }
        internal long DecodedPixelBytes { get { return (long)Width * Height * 4 * FrameCount; } }

        public sealed class FireManifest
        {
            public FireManifest() { center_x=double.NaN;center_y=double.NaN;radius=double.NaN; }
            public int schema { get; set; }
            public int width { get; set; }
            public int height { get; set; }
            public double center_x { get; set; }
            public double center_y { get; set; }
            public double radius { get; set; }
            public string source_sha256 { get; set; }
            public List<FireFrame> frames { get; set; }
        }

        public sealed class FireFrame
        {
            public string file { get; set; }
            public int delay_ms { get; set; }
        }

        static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        static bool Sha256(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
                if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f') && !(c >= 'A' && c <= 'F')) return false;
            return true;
        }

        static byte[] ReadBounded(ZipArchiveEntry entry, int limit)
        {
            if (entry.Length < 1 || entry.Length > limit)
                throw new InvalidDataException("O recurso de fogo contém uma entrada fora do limite.");
            using (var stream = entry.Open())
            using (var bytes = new MemoryStream((int)entry.Length))
            {
                var buffer = new byte[8192]; int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (bytes.Length + count > limit)
                        throw new InvalidDataException("O recurso de fogo excedeu o limite de leitura.");
                    bytes.Write(buffer, 0, count);
                }
                if (bytes.Length != entry.Length)
                    throw new InvalidDataException("O recurso de fogo possui uma entrada incompleta.");
                return bytes.ToArray();
            }
        }

        static int BigEndianInt(byte[] bytes, int offset)
        {
            uint value = ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) |
                         ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];
            if (value > int.MaxValue) throw new InvalidDataException("Dimensão PNG inválida no recurso de fogo.");
            return (int)value;
        }

        static void ValidatePng(byte[] bytes, int width, int height)
        {
            // Bound dimensions before the native WIC decoder can allocate them.
            byte[] signature = {137,80,78,71,13,10,26,10};
            if (bytes.Length < 33) throw new InvalidDataException("Quadro PNG incompleto no recurso de fogo.");
            for (int i = 0; i < signature.Length; i++)
                if (bytes[i] != signature[i]) throw new InvalidDataException("Quadro de fogo não é um PNG válido.");
            if (BigEndianInt(bytes, 8) != 13 || bytes[12] != 73 || bytes[13] != 72 || bytes[14] != 68 || bytes[15] != 82 ||
                BigEndianInt(bytes, 16) != width || BigEndianInt(bytes, 20) != height)
                throw new InvalidDataException("Dimensões do PNG divergem do manifesto de fogo.");
        }

        HaloFireAnimation()
        {
            var images = new List<BitmapSource>();
            var delays = new List<int>();
            using (Stream stream = typeof(HaloFireAnimation).Assembly.GetManifestResourceStream("StorageFire.frames"))
            {
                if (stream == null || !stream.CanSeek)
                    throw new InvalidDataException("Recurso aprovado StorageFire.frames não encontrado.");
                if (stream.Length < 1 || stream.Length > MaximumPackageBytes)
                    throw new InvalidDataException("O pacote de fogo excede o limite de memória previsto.");
                using (var sha = SHA256.Create())
                    ResourceSha256 = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                stream.Position = 0;
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
                {
                    if (archive.Entries.Count > MaximumFrameCount + 2)
                        throw new InvalidDataException("O recurso de fogo contém entradas em excesso.");
                    var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (entry.FullName == "frames/" && entry.Length == 0) continue;
                        if (entries.ContainsKey(entry.FullName))
                            throw new InvalidDataException("O recurso de fogo contém entradas duplicadas.");
                        entries.Add(entry.FullName, entry);
                    }
                    ZipArchiveEntry metadata;
                    if (!entries.TryGetValue("manifest.json", out metadata))
                        throw new InvalidDataException("Manifesto da animação de fogo não encontrado.");
                    var serializer = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 16 };
                    var manifest = serializer.Deserialize<FireManifest>(Encoding.UTF8.GetString(ReadBounded(metadata, 65536)).TrimStart('\ufeff'));
                    if (manifest == null || manifest.schema != 1 || manifest.width < 1 || manifest.height < 1 ||
                        manifest.width > MaximumDimension || manifest.height > MaximumDimension ||
                        manifest.frames == null || manifest.frames.Count < 2 || manifest.frames.Count > MaximumFrameCount)
                        throw new InvalidDataException("Manifesto de fogo inválido ou incompatível.");
                    if ((long)manifest.width * manifest.height * 4 * manifest.frames.Count > MaximumDecodedBytes)
                        throw new InvalidDataException("A animação de fogo excede o orçamento de pixels decodificados.");
                    if (!Finite(manifest.center_x) || !Finite(manifest.center_y) || !Finite(manifest.radius) ||
                        manifest.center_x < 0 || manifest.center_x >= manifest.width ||
                        manifest.center_y < 0 || manifest.center_y >= manifest.height ||
                        manifest.radius <= 0 || manifest.radius > Math.Min(manifest.width, manifest.height) * .5 ||
                        !Sha256(manifest.source_sha256))
                        throw new InvalidDataException("Geometria ou proveniência inválida na animação de fogo.");
                    Width = manifest.width; Height = manifest.height;
                    CenterX = manifest.center_x; CenterY = manifest.center_y; BaseRadius = manifest.radius;
                    SourceSha256 = manifest.source_sha256.ToLowerInvariant();
                    var used = new HashSet<string>(StringComparer.Ordinal);
                    used.Add("manifest.json");
                    int stride = checked(Width * 4);
                    var pixels = new byte[checked(stride * Height)];
                    foreach (FireFrame description in manifest.frames)
                    {
                        if (description == null || description.file == null ||
                            !description.file.StartsWith("frames/", StringComparison.Ordinal) ||
                            description.file.Substring(7).IndexOf('/') >= 0 ||
                            description.file.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                            description.file.IndexOf('\\') >= 0 || description.file.IndexOf(':') >= 0 ||
                            !description.file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                            description.delay_ms < 16 || description.delay_ms > 1000 || !used.Add(description.file))
                            throw new InvalidDataException("Quadro ou duração inválida no manifesto de fogo.");
                        ZipArchiveEntry entry;
                        if (!entries.TryGetValue(description.file, out entry))
                            throw new InvalidDataException("O pacote não contém todos os quadros da animação de fogo.");
                        byte[] png = ReadBounded(entry, MaximumPngBytes);
                        ValidatePng(png, Width, Height);
                        using (var encoded = new MemoryStream(png, false))
                        {
                            var decoder = new PngBitmapDecoder(encoded, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                            if (decoder.Frames.Count != 1 || decoder.Frames[0].PixelWidth != Width || decoder.Frames[0].PixelHeight != Height)
                                throw new InvalidDataException("Quadro PNG incompatível no recurso de fogo.");
                            var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Pbgra32, null, 0);
                            converted.CopyPixels(pixels, stride, 0);
                            var cached = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
                            cached.Freeze();
                            images.Add(cached);
                        }
                        delays.Add(description.delay_ms);
                        TotalMilliseconds = checked(TotalMilliseconds + description.delay_ms);
                    }
                    if (entries.Count != used.Count || TotalMilliseconds < 1000 || TotalMilliseconds > 12000)
                        throw new InvalidDataException("Entradas extras ou duração incompatível na animação de fogo.");
                }
            }
            Frames = images.AsReadOnly(); Delays = delays.AsReadOnly();
            frameEnds = new int[delays.Count];
            int elapsed = 0;
            for (int i = 0; i < delays.Count; i++) { elapsed += delays[i]; frameEnds[i] = elapsed; }
        }

        internal int FrameIndex(double normalizedPhase)
        {
            if (!Finite(normalizedPhase)) return 0;
            double milliseconds = (normalizedPhase - Math.Floor(normalizedPhase)) * TotalMilliseconds;
            int low = 0, high = frameEnds.Length - 1;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (milliseconds < frameEnds[middle]) high = middle; else low = middle + 1;
            }
            return low;
        }

        internal void Draw(DrawingContext context, Rect bounds, double normalizedPhase)
        {
            if (context == null) throw new ArgumentNullException("context");
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return;
            double scale = Math.Min(bounds.Width / Width, bounds.Height / Height);
            double width = Width * scale, height = Height * scale;
            var destination = new Rect(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height);
            context.DrawImage(Frames[FrameIndex(normalizedPhase)], destination);
        }
    }
}
