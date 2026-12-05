using System;
using System.Threading;

namespace Amk
{
    internal static class VideoInterval
    {
        // A triagem de uma seleção longa guarda apenas dois quadros pequenos e dez segundos de diferenças.
        internal static double FindStart(string file, double start, double end, CancellationToken ct)
        {
            const int rate = 2, samples = 10 * rate;
            byte[] current = new byte[48 * 32], previous = new byte[current.Length];
            var changes = new double[samples - 1];
            double best = 0, bestStart = start;
            int index = 0;
            Media.FF(new[] { "-ss", Media.F(start), "-threads", "2", "-i", file, "-map", "0:V:0", "-an",
                "-t", Media.F(end - start), "-vf", "fps=2,scale=48:32:flags=area,format=gray",
                "-f", "rawvideo", "pipe:1" }, ct, stream =>
            {
                while (Media.ReadBlock(stream, current, 0, current.Length) == current.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    if (index > 0)
                    {
                        double delta = Vision.Distance(previous, current);
                        changes[(index - 1) % changes.Length] = Math.Min(.18, Math.Max(0, delta - .035));
                    }
                    if (index >= samples - 1)
                    {
                        // Valorize mudanças distribuídas pelo trecho; um único flash tem peso limitado.
                        double score = 0;
                        for (int group = 0; group < 5; group++)
                        {
                            double peak = 0;
                            for (int k = group * 4; k < Math.Min((group + 1) * 4, changes.Length); k++)
                                peak = Math.Max(peak, changes[(index + k) % changes.Length]);
                            score += peak;
                        }
                        if (score > best + 1e-6)
                        {
                            best = score;
                            bestStart = Math.Min(end - 10, start + (double)(index - samples + 1) / rate);
                        }
                    }
                    byte[] swap = current;
                    current = previous;
                    previous = swap;
                    index++;
                }
            });
            return bestStart;
        }
    }
}
