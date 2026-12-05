using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Threading;

namespace Amk
{
    internal static class MusicAnalysisCache
    {
        // Bump when the audio features or their time grid change. No video-specific plan is stored.
        const int Version = 2;
        const int DigestSize = 32;
        static readonly byte[] Signature = Encoding.ASCII.GetBytes("AMKMUSIC");

        internal static string PathFor(string id)
        {
            return Path.Combine(Library.Data, "Analises", id + ".amk");
        }

        internal static Music Open(string input, string id, CancellationToken ct, Action<double> progress, out bool reused)
        {
            string file = PathFor(id);
            Music result = Read(file, input, id, ct);
            reused = result != null;
            if (reused)
                return result;
            result = Music.Analyze(input, ct, progress);
            ct.ThrowIfCancellationRequested();
            Save(file, id, result);
            return result;
        }

        static Music Read(string file, string input, string id, CancellationToken ct)
        {
            if (!File.Exists(file))
                return null;
            try
            {
                using (var stream = File.OpenRead(file))
                using (var reader = new BinaryReader(stream))
                using (var hash = SHA256.Create())
                {
                    byte[] digest = reader.ReadBytes(DigestSize);
                    if (!digest.SequenceEqual(hash.ComputeHash(stream)))
                        return null;
                    ct.ThrowIfCancellationRequested();
                    stream.Position = DigestSize;
                    if (!Signature.SequenceEqual(reader.ReadBytes(Signature.Length)) || reader.ReadInt32() != Version ||
                        Encoding.ASCII.GetString(reader.ReadBytes(64)) != id)
                        return null;
                    var music = new Music { File = input, Duration = reader.ReadDouble(), Bpm = reader.ReadDouble(), BassInfluence = reader.ReadDouble() };
                    int points = reader.ReadInt32();
                    int beats = reader.ReadInt32();
                    if (!(music.Duration >= 10) || points < 1000 || beats < 0 ||
                        Math.Abs(music.Duration * 100 - points) > 1 ||
                        stream.Length - stream.Position != 16L * (points + (long)beats))
                        return null;
                    music.Wave = new double[points];
                    music.Bass = new double[points];
                    for (int i = 0; i < points; i++)
                    {
                        music.Wave[i] = reader.ReadDouble();
                        music.Bass[i] = reader.ReadDouble();
                    }
                    for (int i = 0; i < beats; i++)
                        music.Beats.Add(new Beat { Time = reader.ReadDouble(), Power = reader.ReadDouble() });
                    music.BuildPrefixes();
                    return music;
                }
            }
            catch (EndOfStreamException)
            {
                return null;
            }
        }

        static void Save(string file, string id, Music music)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var writer = new BinaryWriter(stream))
                using (var hash = SHA256.Create())
                {
                    writer.Write(new byte[DigestSize]);
                    writer.Write(Signature);
                    writer.Write(Version);
                    writer.Write(Encoding.ASCII.GetBytes(id));
                    writer.Write(music.Duration);
                    writer.Write(music.Bpm);
                    writer.Write(music.BassInfluence);
                    writer.Write(music.Wave.Length);
                    writer.Write(music.Beats.Count);
                    for (int i = 0; i < music.Wave.Length; i++)
                    {
                        writer.Write(music.Wave[i]);
                        writer.Write(music.Bass[i]);
                    }
                    foreach (var beat in music.Beats)
                    {
                        writer.Write(beat.Time);
                        writer.Write(beat.Power);
                    }
                    writer.Flush();
                    stream.Position = DigestSize;
                    byte[] digest = hash.ComputeHash(stream);
                    stream.Position = 0;
                    writer.Write(digest);
                    writer.Flush();
                    stream.Flush(true);
                }
                if (File.Exists(file))
                    File.Replace(tmp, file, null);
                else
                    File.Move(tmp, file);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }
    }
}
