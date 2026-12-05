using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Amk
{
    internal sealed class Beat
    {
        public double Time, Power;
    }

    internal sealed class Music
    {
        const int N = 1024, Rate = 24000, Hop = 240;
        const double Step = 0.01;
        public string File;
        public double Duration, Bpm, BassInfluence;
        public double[] Wave, Bass, EnergyPrefix, BassPrefix;
        public readonly List<Beat> Beats = new List<Beat>();
        private static void Spectrum(double[] re, double[] im, int[] perm, double[] cos, double[] sin)
        {
            for (int i = 0; i < N; i++)
            {
                int j = perm[i];
                if (j > i)
                {
                    double t = re[i];
                    re[i] = re[j];
                    re[j] = t;
                }
            }

            for (int len = 2; len <= N; len *= 2)
                for (int i = 0; i < N; i += len)
                    for (int j = 0; j < len / 2; j++)
                    {
                        int a = i + j, b = a + len / 2, k = j * N / len;
                        double r = re[b] * cos[k] - im[b] * sin[k], q = re[b] * sin[k] + im[b] * cos[k];
                        re[b] = re[a] - r;
                        im[b] = im[a] - q;
                        re[a] += r;
                        im[a] += q;
                    }
        }

        static double Percentile(IList<double> v, double q)
        {
            var a = v.ToArray();
            Array.Sort(a);
            return a.Length == 0 ? 0 : a[(int)((a.Length - 1) * q)];
        }

        static double[] Prefix(double[] v)
        {
            var p = new double[v.Length + 1];
            for (int i = 0; i < v.Length; i++)
                p[i + 1] = p[i] + v[i];
            return p;
        }

        internal void BuildPrefixes()
        {
            EnergyPrefix = Prefix(Wave);
            BassPrefix = Prefix(Bass);
        }

        public double Mean(double[] prefix, double lo, double hi)
        {
            int a = Math.Max(0, Math.Min(prefix.Length - 1, (int)(lo / Step))), b = Math.Max(a, Math.Min(prefix.Length - 1, (int)(hi / Step)));
            return (prefix[b] - prefix[a]) / Math.Max(1, b - a);
        }

        public int First(double t)
        {
            int a = 0, b = Beats.Count;
            while (a < b)
            {
                int m = (a + b) / 2;
                if (Beats[m].Time < t)
                    a = m + 1;
                else
                    b = m;
            }

            return a;
        }

        public static Music Analyze(string file, CancellationToken ct, Action<double> progress = null)
        {
            var probe = Media.Inspect(file, ct);
            if (probe.Aud == null)
                throw new InvalidDataException("Escolha um arquivo que contenha música.");
            var m = new Music
            {
                File = file
            };
            var env = new List<double>();
            var bass = new List<double>();
            var flux = new List<double>();
            var accents = new List<double>();
            var changes = new List<double>();
            var detector = new BandOnsets();
            double bassEnergy = 0, totalEnergy = 0;
            var window = new double[N];
            var re = new double[N];
            var im = new double[N];
            var prior = new double[N / 2];
            var current = new double[N / 2];
            var cos = new double[N / 2];
            var sin = new double[N / 2];
            var perm = new int[N];
            for (int i = 0; i < N; i++)
            {
                window[i] = .5 - .5 * Math.Cos(2 * Math.PI * i / (N - 1));
                int j = i;
                for (int bits = N; bits > 1; bits >>= 1, j >>= 1)
                    perm[i] = (perm[i] << 1) | (j & 1);
                if (i < N / 2)
                {
                    cos[i] = Math.Cos(-2 * Math.PI * i / N);
                    sin[i] = Math.Sin(-2 * Math.PI * i / N);
                }
            }

            long samples = 0;
            Media.FF(new[] { "-i", file, "-map", "0:a:0", "-ac", "1", "-ar", Media.F(Rate), "-f", "s16le", "pipe:1" }, ct, stream =>
            {
                var data = new byte[Hop * 2];
                var ring = new double[N];
                int pos = 0;
                while (true)
                {
                    int n = Media.ReadBlock(stream, data, 0, data.Length);
                    if (n == 0)
                        break;
                    double sum = 0;
                    for (int k = 0; k < n / 2; k++)
                    {
                        double v = (short)(data[2 * k] | data[2 * k + 1] << 8) / 32768.0;
                        sum += v * v;
                        ring[pos] = v;
                        pos = (pos + 1) % N;
                    }

                    samples += n / 2;
                    for (int k = 0; k < N; k++)
                    {
                        re[k] = ring[(pos + k) % N] * window[k];
                        im[k] = 0;
                    }

                    Spectrum(re, im, perm, cos, sin);
                    double novelty = 0, low = 0;
                    for (int k = 1; k < N / 2; k++)
                    {
                        double mag = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) * (512.0 / N), v = Math.Log(1 + mag);
                        if (k <= 7)
                            low += mag * mag;
                        novelty += Math.Max(0, v - prior[k]) * (k <= 7 ? 3.2 : (k < 90 ? 1 : .5));
                        current[k] = v;
                        totalEnergy += mag * mag;
                    }

                    bassEnergy += low;
                    accents.Add(detector.Measure(current, prior));
                    changes.Add(detector.Evidence);
                    var swap = prior;
                    prior = current;
                    current = swap;
                    env.Add(Math.Sqrt(sum / Math.Max(1, n / 2)));
                    bass.Add(Math.Sqrt(low));
                    flux.Add(novelty);
                    if (env.Count % 1000 == 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (progress != null)
                            progress(Math.Min(.98, samples / (Rate * Math.Max(10, probe.Audio))));
                    }
                }
            });
            m.Duration = (double)samples / Rate;
            if (m.Duration < 10)
                throw new InvalidDataException("A música precisa ter ao menos 10 segundos completos.");
            double eb = Math.Max(.00001, Percentile(env, .95)), bb = Math.Max(.00001, Percentile(bass, .95)), fb = Math.Max(.00001, Percentile(flux, .94));
            m.Wave = env.Select(x => Math.Min(1.4, x / eb)).ToArray();
            m.Bass = bass.Select(x => Math.Min(1.5, x / bb)).ToArray();
            m.BuildPrefixes();
            m.BassInfluence = Math.Min(1, bassEnergy / Math.Max(.00001, totalEnergy) / .35);
            var fp = Prefix(flux.ToArray());
            var candidates = new List<Beat>();
            for (int i = 3; i < flux.Count - 3; i++)
            {
                if (changes[i] < .035 || env[i] < .0001)
                    continue;
                if (accents[i] >= .34 && accents[i] >= accents[i - 1] && accents[i] > accents[i + 1] &&
                    accents[i] >= accents[i - 2] && accents[i] >= accents[i + 2])
                {
                    // Strong non-bass attacks get independent votes, especially in bass-light recordings.
                    double power = (.38 + .55 * accents[i]) * (1 - .48 * m.BassInfluence);
                    candidates.Add(new Beat { Time = Math.Max(0, (i + 1) * Step - .022), Power = power });
                }
                if (flux[i] < flux[i - 1] || flux[i] <= flux[i + 1] || flux[i] < flux[i - 2] || flux[i] < flux[i + 2])
                    continue;
                int a = Math.Max(0, i - 32), b = Math.Min(flux.Count, i + 27);
                double local = (fp[b] - fp[a]) / (b - a);
                double prominence = (flux[i] - local) / fb;
                if (prominence < .17 || flux[i] < 1.30 * local)
                    continue;
                double rise = Math.Max(0, m.Bass[i + 2] - m.Bass[Math.Max(0, i - 5)]);
                double strength = Math.Min(1, .42 * Math.Min(1.5, prominence) + .32 * Math.Min(1, rise) + .20 * Math.Min(1, m.Bass[i + 2]) + .10 * Math.Min(1, m.Wave[i]));
                if (strength < .19)
                    continue;
                candidates.Add(new Beat { Time = Math.Max(0, (i + 1) * Step - .022), Power = strength });
            }

            // Non-maximum suppression keeps a kick and its adjacent transient together.
            foreach (var beat in candidates)
            {
                var last = m.Beats.LastOrDefault();
                if (last != null && beat.Time - last.Time < .135)
                {
                    if (beat.Power > last.Power)
                        m.Beats[m.Beats.Count - 1] = beat;
                }
                else
                    m.Beats.Add(beat);
            }

            var rhythm = new double[151];
            for (int i = 0; i < m.Beats.Count; i++)
                for (int j = i + 1; j < m.Beats.Count && m.Beats[j].Time - m.Beats[i].Time < 1.55; j++)
                {
                    double bpm = 60 / (m.Beats[j].Time - m.Beats[i].Time);
                    while (bpm < 65)
                        bpm *= 2;
                    while (bpm > 180)
                        bpm /= 2;
                    int bin = (int)Math.Round(bpm) - 40;
                    if (bin > 1 && bin < rhythm.Length - 1)
                    {
                        double w = m.Beats[i].Power * m.Beats[j].Power;
                        rhythm[bin] += w;
                        rhythm[bin - 1] += .5 * w;
                        rhythm[bin + 1] += .5 * w;
                    }
                }

            m.Bpm = m.Beats.Count > 2 ? 40 + Array.IndexOf(rhythm, rhythm.Max()) : 0;
            return m;
        }
    }
}
