using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace Amk
{
    internal sealed partial class Studio
    {
        string lastEditingTool = "Montagem";

        // Read the editor on its dispatcher. The diagnostic store can touch disk and is
        // consulted off-thread only for questions that use the incident history.
        internal Task<AssistantAnswer> GetAssistantAnswerAsync(string question)
        {
            var job = Active;
            double at = FocusSourceTime();
            bool hasVideo = job != null && job.OriginalInfo != null;
            FocusKey key = hasVideo && job.Focus.Enabled ? job.Focus.At(at) : null;
            var context = new AssistantContext
            {
                Tool = lastEditingTool,
                QueueCount = Jobs.Count,
                Busy = busy,
                Media = job == null ? null : job.OriginalInfo,
                Framing = job == null ? null : job.Framing.Clone(),
                Validation = job == null ? null : job.Check,
                HasSelection = job != null,
                Container = OutputContainer,
                ExportFolder = Settings.Folder,
                Mode = Settings.Mode,
                Volume = Settings.Volume,
                KeySeconds = job == null ? null : job.KeyTime,
                FocusEnabled = hasVideo ? (bool?)job.Focus.Enabled : null,
                FocusKeys = hasVideo ? (int?)job.Focus.Keys.Count : null,
                CaptionCount = job == null ? 0 : job.Captions.Count,
                FocusPosition = hasVideo ? (double?)at : null,
                FocusDistance = key == null ? (double?)null : key.Distance,
                FocusStrength = key == null ? (double?)null : key.Strength,
                Metrics = StudioMetrics.Snapshot(),
                PreviewSpeed = previewSpeed
            };
            if (smartEdit != null)
            {
                var project = smartEdit.Project;
                context.SmartClips = project.Clips.Count;
                if (project.Clips.Count > 0)
                {
                    try
                    {
                        var last = project.BuildPlan().Last();
                        context.SmartSeconds = (last.StartFrame + last.Frames) / (double)project.Fps;
                    }
                    catch (InvalidDataException) { }
                }
            }
            return Task.Run(() =>
            {
                if (AssistantEngine.NeedsIssues(question) && !string.IsNullOrEmpty(Diagnostics.Root))
                {
                    try { context.Issues = Diagnostics.Issues(); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
                }
                return AssistantEngine.Answer(question, context);
            }, lifetime.Token);
        }

        void RecordToolSelection(TabItem selected)
        {
            if (selected == null) return;
            string view;
            switch (selected.Name)
            {
                case "BeatTab": view = "beat-sync"; break;
                case "PresetsTab": view = "presets"; break;
                case "AdjustTab": view = "adjustments"; break;
                case "EffectsTab": view = "effects"; break;
                case "CaptionsTab": view = "captions"; break;
                case "AssistantTab": view = "assistant"; break;
                default: view = "montage"; break;
            }
            if (view != "assistant") lastEditingTool = selected.Header as string ?? "Montagem";
            Diagnostics.Event("interface", "switch",
                new System.Collections.Generic.Dictionary<string,object> { { "view", view } });
        }
    }
}
