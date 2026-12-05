using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace Amk
{
    internal sealed class Mark
    {
        public double Source, Target, Weight;
        public Beat Beat;
        public string Kind;
    }

    internal sealed class Plan
    {
        public double Start, Score;
        public List<Mark> Marks;
        public Mark KeyMark;
        public Beat KeyBeat;
        public double SourceAt(double t)
        {
            for (int i = 1; i < Marks.Count; i++)
                if (t <= Marks[i].Target)
                {
                    var a = Marks[i - 1];
                    var b = Marks[i];
                    return a.Source + (t - a.Target) * (b.Source - a.Source) / (b.Target - a.Target);
                }

            return Marks.Last().Source;
        }
    }

    internal static class Planner
    {
        class Node
        {
            public Mark Mark;
            public double Value = double.NegativeInfinity, Reward;
            public Node Parent;
        }

        static readonly double[] Limits = { .055, .115, .15 };
        static readonly double[] Shifts = { .11, .245, .34 };
        static readonly double[] Costs = { 1.0, .57, .32 };
        static readonly double[] MinPower = { .51, .38, .31 };

        // Energy and bass bins span 10 ms. Exclude partially selected bins at either handle.
        struct MusicRange
        {
            public readonly double Start, End;
            readonly int firstBin, endBin;

            public MusicRange(double start, double end)
            {
                Start = start;
                End = end;
                firstBin = (int)Math.Ceiling(start * 100 - 1e-8);
                endBin = (int)Math.Floor(end * 100 + 1e-8);
            }

            public double Mean(double[] prefix, double from, double to)
            {
                int end = Math.Min(endBin, prefix.Length - 1);
                int a = Math.Min(end, Math.Max(firstBin, (int)(from / .01)));
                int b = Math.Max(a, Math.Min(end, (int)(to / .01)));
                return (prefix[b] - prefix[a]) / Math.Max(1, b - a);
            }
        }

        static void SpeedBounds(double baseSpeed, int mode, out double lo, out double hi)
        {
            lo = Math.Min(baseSpeed, Math.Max(.85, 1 - Limits[mode]));
            hi = Math.Max(baseSpeed, Math.Min(1.15, 1 + Limits[mode]));
        }

        static Plan At(Vision v, Music m, double start, int mode, MusicRange range,
            double? key = null, double target = 0, Beat keyBeat = null)
        {
            double duration = v.Info.Duration, baseSpeed = duration / 10, lo, hi;
            SpeedBounds(baseSpeed, mode, out lo, out hi);
            var prev = new List<Node>
            {
                new Node
                {
                    Mark = new Mark
                    {
                        Kind = "início"
                    },
                    Value = 0
                }
            };
            var cues = v.Cues.Where(c => c.Weight >= (mode == 0 ? .65 : mode == 1 ? .48 : .34)).ToList();
            Cue keyCue = null;
            if (key.HasValue && key.Value > 0)
            {
                // Keep the chosen source time even when the detector found a neighboring cut.
                var same = cues.FirstOrDefault(c => Math.Abs(c.Time - key.Value) < 1e-8);
                keyCue = new Cue { Time = key.Value, Kind = same == null ? "momento-chave" : same.Kind, Weight = same == null ? 0 : same.Weight };
                if (same != null)
                    cues.Remove(same);
                cues.Add(keyCue);
                cues.Sort((a, b) => a.Time.CompareTo(b.Time));
            }
            cues.Add(new Cue { Time = v.Info.Duration, Kind = "fim" });
            foreach (var cue in cues)
            {
                double native = cue.Time / baseSpeed;
                double baseline = native;
                if (keyCue != null)
                    baseline = cue.Time <= key.Value ? cue.Time / key.Value * target :
                        target + (cue.Time - key.Value) / (duration - key.Value) * (10 - target);
                var options = new List<Node>
                {
                    new Node
                    {
                        Mark = new Mark
                        {
                            Source = cue.Time,
                            Target = baseline,
                            Weight = cue.Weight,
                            Kind = cue.Kind,
                            Beat = cue == keyCue && cue.Weight > 0 ? keyBeat : null
                        }
                    }
                };
                if (cue.Weight > 0 && cue != keyCue)
                    for (int i = m.First(Math.Max(start, start + native - Shifts[mode])); i < m.Beats.Count; i++)
                    {
                        var beat = m.Beats[i];
                        double dest = beat.Time - start;
                        if (dest > native + Shifts[mode] || dest >= 10)
                            break;
                        if (beat == keyBeat || beat.Power < MinPower[mode])
                            continue;
                        double frameTime = Math.Round(dest * v.Rate) / v.Rate;
                        if (frameTime <= 0 || frameTime >= 10)
                            continue;
                        options.Add(new Node { Mark = new Mark { Source = cue.Time, Target = frameTime, Weight = cue.Weight, Kind = cue.Kind, Beat = beat }, Reward = cue.Weight * (.25 + .95 * beat.Power) - Costs[mode] * Math.Abs(frameTime - native) });
                    }

                foreach (var o in options)
                    foreach (var p in prev)
                    {
                        double outSpan = o.Mark.Target - p.Mark.Target;
                        if (outSpan <= 0)
                            continue;
                        double speed = (o.Mark.Source - p.Mark.Source) / outSpan;
                        if (speed < lo - .000001 || speed > hi + .000001)
                            continue;
                        double penalty = Costs[mode] * outSpan * Math.Pow(Math.Log(speed / baseSpeed), 2) * 9;
                        double score = p.Value + o.Reward - penalty;
                        if (score > o.Value)
                        {
                            o.Parent = p;
                            o.Value = score;
                        }
                    }

                prev = options.Where(o => !double.IsNegativeInfinity(o.Value)).ToList();
            }

            var last = prev.First();
            double scoreTotal = last.Value;
            var marks = new List<Mark>();
            while (last != null)
            {
                marks.Add(last.Mark);
                last = last.Parent;
            }

            marks.Reverse();
            double bass = range.Mean(m.BassPrefix, start, start + 10), energy = range.Mean(m.EnergyPrefix, start, start + 10);
            double build = range.Mean(m.EnergyPrefix, start + 6, start + 10) - range.Mean(m.EnergyPrefix, start, start + 3);
            double drop = 0, power = 0;
            int count = 0, sections = 0;
            var bins = new bool[5];
            for (int i = m.First(start); i < m.Beats.Count && m.Beats[i].Time < start + 10; i++)
            {
                var beat = m.Beats[i];
                double t = beat.Time;
                power += beat.Power;
                count++;
                if (beat.Power > .45)
                    bins[Math.Min(4, (int)((t - start) / 2))] = true;
                if (beat.Power > .45 && t - range.Start >= .01 && range.End - t >= .01)
                {
                    double bassRise = range.Mean(m.BassPrefix, t, t + .23) - range.Mean(m.BassPrefix, t - .35, t);
                    double energyRise = range.Mean(m.EnergyPrefix, t, t + .23) - range.Mean(m.EnergyPrefix, t - .35, t);
                    drop = Math.Max(drop, m.BassInfluence * bassRise + (1 - m.BassInfluence) * energyRise);
                }
            }

            sections = bins.Count(x => x);
            return new Plan
            {
                Marks = marks,
                Start = start,
                KeyMark = key.HasValue ? marks.First(mark => mark.Source == key.Value) : null,
                KeyBeat = keyBeat,
                Score = scoreTotal + .34 * (m.BassInfluence * bass + (1 - m.BassInfluence) * energy) + .22 * energy + .16 * build + .26 * drop + .035 * sections + .22 * power / Math.Max(1, count)
            };
        }

        public static Plan Choose(Vision v, Music m, int mode, double min, double max, CancellationToken ct)
        {
            return Choose(v, m, mode, min, max, ct, null);
        }

        public static Plan Choose(Vision v, Music m, int mode, double min, double max, CancellationToken ct, double? keyTime)
        {
            ct.ThrowIfCancellationRequested();
            if (keyTime.HasValue && !(keyTime >= 0 && keyTime <= v.Info.Duration))
                throw new ArgumentOutOfRangeException("keyTime", "O momento-chave deve estar dentro do trecho de vídeo.");
            double end = Math.Max(0, m.Duration - 10);
            min = Math.Max(0, Math.Min(min, end));
            max = Math.Max(min, Math.Min(max, end));
            if (keyTime.HasValue)
            {
                var anchored = AlignKey(v, m, mode, min, max, keyTime.Value, ct);
                if (anchored != null)
                    return anchored;
            }
            var plan = Automatic(v, m, mode, min, max, ct);
            if (keyTime.HasValue)
            {
                var key = keyTime.Value;
                var at = plan.Marks.FindIndex(mark => mark.Source >= key);
                var next = plan.Marks[at];
                if (next.Source == key)
                    plan.KeyMark = next;
                else
                {
                    var before = plan.Marks[at - 1];
                    double fraction = (key - before.Source) / (next.Source - before.Source);
                    plan.KeyMark = new Mark { Source = key, Target = before.Target + fraction * (next.Target - before.Target), Kind = "momento-chave" };
                }
            }
            return plan;
        }

        static Plan AlignKey(Vision v, Music m, int mode, double min, double max, double key, CancellationToken ct)
        {
            double duration = v.Info.Duration, native = key * 10 / duration, lo, hi;
            // The terminal boundary is exclusive in both the exported audio and the video.
            if (key == duration)
                return null;
            SpeedBounds(duration / 10, mode, out lo, out hi);
            double earliest = Math.Max(native - Shifts[mode], Math.Max(key / hi, 10 - (duration - key) / lo));
            double latest = Math.Min(native + Shifts[mode], Math.Min(key / lo, 10 - (duration - key) / hi));
            int first = Math.Max(key == 0 ? 0 : 1, (int)Math.Ceiling(earliest * v.Rate - 1e-8));
            int last = Math.Min((int)Math.Round(10 * v.Rate) - 1, (int)Math.Floor(latest * v.Rate + 1e-8));
            if (first > last)
                return null;
            Plan best = null;
            double bestRank = double.NegativeInfinity;
            int nativeFrame = (int)Math.Round(native * v.Rate);
            var range = new MusicRange(min, max + 10);
            // Search measured attacks directly, including matches between the automatic scan steps.
            for (int i = m.First(Math.Max(min, min + (first - .5) / v.Rate)); i < m.Beats.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                Beat beat = m.Beats[i];
                if (beat.Time > max + (last + .5) / v.Rate + 1e-9)
                    break;
                if (beat.Power < MinPower[mode])
                    continue;
                int from = Math.Max(first, (int)Math.Ceiling((beat.Time - max) * v.Rate - .5 - 1e-8));
                int to = Math.Min(last, (int)Math.Floor((beat.Time - min) * v.Rate + .5 + 1e-8));
                if (from > to)
                    continue;
                double target = Math.Max(from, Math.Min(to, nativeFrame)) / v.Rate;
                double start = Math.Max(min, Math.Min(max, beat.Time - target));
                if (beat.Time < start || beat.Time >= start + 10)
                    continue;
                double frameError = Math.Abs(target - (beat.Time - start)) * v.Rate;
                var plan = At(v, m, start, mode, range, key, target, beat);
                // A structural return of energy may matter more than a lone, slightly louder transient.
                double rise = m.BassInfluence * ContextRise(range, m.BassPrefix, beat.Time) +
                    (1 - m.BassInfluence) * ContextRise(range, m.EnergyPrefix, beat.Time);
                double editorial = plan.Score / (1 + Math.Abs(plan.Score));
                double rank = .70 * beat.Power + .45 * rise + .08 * editorial -
                    .10 * Math.Abs(target - native) - .06 * frameError;
                if (rank > bestRank)
                {
                    best = plan;
                    bestRank = rank;
                }
            }
            return best;
        }

        static double ContextRise(MusicRange range, double[] prefix, double t)
        {
            if (t - range.Start < .10 || range.End - t < .10)
                return 0;
            double before = range.Mean(prefix, t - .70, t - .04);
            double attack = range.Mean(prefix, t, t + .17);
            double sustain = range.Mean(prefix, t + .06, t + .50);
            return Math.Max(0, Math.Min(1, .45 * attack + .55 * sustain - before));
        }

        static Plan Automatic(Vision v, Music m, int mode, double min, double max, CancellationToken ct)
        {
            var range = new MusicRange(min, max + 10);
            var best = At(v, m, min, mode, range);
            if (max - min < .00001)
                return best;
            Action<double> check = t =>
            {
                var p = At(v, m, t, mode, range);
                if (p.Score > best.Score)
                    best = p;
            };
            // First scan all windows, then refine the best candidates at the audio hop resolution.
            var leaders = new List<Plan>
            {
                best
            };
            for (double t = min + .125; t < max; t += .125)
            {
                ct.ThrowIfCancellationRequested();
                var p = At(v, m, t, mode, range);
                if (p.Score > best.Score)
                    best = p;
                if (leaders.Count < 12 || p.Score > leaders.Last().Score)
                {
                    leaders.Add(p);
                    leaders = leaders.OrderByDescending(x => x.Score).Take(12).ToList();
                }
            }

            check(max);
            leaders.Add(best);
            foreach (var lead in leaders)
                for (double t = Math.Max(min, lead.Start - .125); t <= Math.Min(max, lead.Start + .125) + 1e-9; t += .01)
                    check(Math.Min(max, t));
            return best;
        }
    }
}
