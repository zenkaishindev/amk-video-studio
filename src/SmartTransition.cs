using System;
using System.Collections.Generic;
using System.IO;

namespace Amk
{
    internal enum SmartTransitionKind { Dissolve, FadeBlack, Slide, Zoom }

    internal static class SmartTransitions
    {
        internal const long MinimumTicks = TimeSpan.TicksPerSecond / 5;
        internal const long MaximumTicks = 2 * TimeSpan.TicksPerSecond;

        static readonly Dictionary<SmartTransitionKind, string> Keys = new Dictionary<SmartTransitionKind, string> {
            { SmartTransitionKind.Dissolve, "fade" },
            { SmartTransitionKind.FadeBlack, "fadeblack" },
            { SmartTransitionKind.Slide, "slide" },
            { SmartTransitionKind.Zoom, "zoomin" }
        };

        internal static string Key(SmartTransitionKind kind)
        {
            string key;
            if (!Keys.TryGetValue(kind, out key)) throw new InvalidDataException("Escolha um tipo de transição válido.");
            return key;
        }

        internal static SmartTransitionKind Read(string key)
        {
            foreach (var item in Keys)
                if (item.Value == key) return item.Key;
            throw new InvalidDataException("O projeto contém um tipo de transição desconhecido.");
        }

        internal static bool IsKnown(string key) { return Keys.ContainsValue(key); }

        internal static string RenderFilter(SmartTransitionKind kind)
        {
            return kind == SmartTransitionKind.Slide ? "slideleft" : Key(kind);
        }

        internal static bool ValidDuration(long ticks)
        {
            return ticks == 0 || (ticks >= MinimumTicks && ticks <= MaximumTicks);
        }

        internal static void ValidateDuration(long ticks)
        {
            if (!ValidDuration(ticks)) throw new InvalidDataException("Use uma duração de 0,2 a 2,0 s para a transição.");
        }
    }
}
