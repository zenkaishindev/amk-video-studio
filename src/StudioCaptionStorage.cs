using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Amk
{
    internal sealed partial class Studio
    {
        readonly Dictionary<Job,Task> captionWrites = new Dictionary<Job,Task>();
        readonly Dictionary<Job,int> captionVersions = new Dictionary<Job,int>();

        internal void CaptionEdited(Job job)
        {
            if (job == null || job != Active || (busy && !generatingCaptions)) return;
            UseSourceForEditing();
            Task previous;
            captionWrites.TryGetValue(job, out previous);
            int revision;
            captionVersions.TryGetValue(job,out revision);
            captionVersions[job] = ++revision;
            var snapshot = Captions.Clone(job.Captions);
            captionWrites[job] = WriteCaptions(job, snapshot, revision, previous);
            if (job.Preview != null) Invalidate(job, keepTiming:true);
            else UpdateMonitorTransport();
        }

        async Task WriteCaptions(Job job, List<CaptionCue> cues, int revision, Task previous)
        {
            await Task.Delay(240);
            if (previous != null) await previous;
            if (captionVersions[job] != revision) return;
            try { await Task.Run(() => Captions.Save(job.File, cues)); }
            catch (Exception ex) { if (!closed) Status("As legendas estão nesta sessão. Falha ao salvar em Dados: " + ex.Message); }
        }

    }
}
