using System;

namespace Amk
{
    // Independent attack evidence for bass, low mids, upper mids and treble.
    // Local normalization lets a quiet instrument contribute even in a loud mix.
    internal sealed class BandOnsets
    {
        readonly double[] mean = new double[4], deviation = new double[4];
        readonly double[] rise = new double[4], level = new double[4];

        public double Evidence { get; private set; }

        public double Measure(double[] current, double[] previous)
        {
            Array.Clear(rise, 0, 4);
            Array.Clear(level, 0, 4);
            for (int k = 1; k < current.Length - 1; k++)
            {
                int band = k <= 7 ? 0 : k <= 28 ? 1 : k <= 90 ? 2 : 3;
                // A small motion in pitch within one bin should not create a new beat.
                double old = Math.Max(previous[k], Math.Max(previous[k - 1], previous[k + 1]));
                rise[band] += Math.Max(0, current[k] - old);
                level[band] += current[k];
            }
            double total = level[0] + level[1] + level[2] + level[3];
            double best = 0, second = 0;
            Evidence = 0;
            for (int band = 0; band < 4; band++)
            {
                double novelty = rise[band];
                double above = Math.Max(0, novelty - mean[band]);
                double relative = novelty / Math.Max(.05, level[band]);
                double surprise = above / (.04 + mean[band] + 2 * deviation[band]);
                if (level[band] > Math.Max(.12, .018 * total))
                {
                    Evidence = Math.Max(Evidence, relative);
                    double value = Math.Min(1, relative / .40) * Math.Min(1, surprise / 3);
                    if (value > best) { second = best; best = value; }
                    else second = Math.Max(second, value);
                }
                deviation[band] += .025 * (Math.Abs(novelty - mean[band]) - deviation[band]);
                mean[band] += .025 * (novelty - mean[band]);
            }
            return .78 * best + .22 * second;
        }
    }
}
