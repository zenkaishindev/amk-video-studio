using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Amk
{
    public class PhotoAdjustments
    {
        public int Brightness { get; set; }
        public int ContrastAmount { get; set; }
        public int Blacks { get; set; }
        public int Whites { get; set; }
        public int Temperature { get; set; }
        public int Sharpness { get; set; }
        public int Saturation { get; set; }

        internal bool ValidColor()
        {
            return Math.Abs((long)Brightness) <= 100 && Math.Abs((long)ContrastAmount) <= 100 &&
                Math.Abs((long)Blacks) <= 100 && Math.Abs((long)Whites) <= 100 &&
                Math.Abs((long)Temperature) <= 100 && Math.Abs((long)Saturation) <= 100 && Sharpness >= 0 && Sharpness <= 100;
        }

        internal bool SameColor(PhotoAdjustments other)
        {
            return Brightness == other.Brightness && ContrastAmount == other.ContrastAmount && Blacks == other.Blacks &&
                Whites == other.Whites && Temperature == other.Temperature && Sharpness == other.Sharpness && Saturation == other.Saturation;
        }

        internal void CopyColorTo(PhotoAdjustments target)
        {
            target.Brightness = Brightness;
            target.ContrastAmount = ContrastAmount;
            target.Blacks = Blacks;
            target.Whites = Whites;
            target.Temperature = Temperature;
            target.Sharpness = Sharpness;
            target.Saturation = Saturation;
        }
    }

    public sealed class EditPreset : PhotoAdjustments
    {
        public string Name { get; set; }
        public int Mode { get; set; }
        public int Volume { get; set; }
        public int Look { get; set; }
        public int FadeInMs { get; set; }
        public int FadeOutMs { get; set; }

        public EditPreset() { Mode = 1; Volume = 100; }

        internal bool ValidValues()
        {
            return Mode >= 0 && Mode <= 2 && Volume >= 0 && Volume <= 100 && Look >= 0 && Look <= 2 &&
                FadeInMs >= 0 && FadeInMs <= 2000 && FadeOutMs >= 0 && FadeOutMs <= 2000 && ValidColor();
        }

        internal bool SameSettings(EditPreset other)
        {
            return other != null && Mode == other.Mode && Volume == other.Volume && Look == other.Look &&
                FadeInMs == other.FadeInMs && FadeOutMs == other.FadeOutMs && SameColor(other);
        }

        internal EditPreset NamedCopy()
        {
            var copy = (EditPreset)MemberwiseClone();
            copy.Name = (Name ?? "").Trim();
            if (copy.Name.Length == 0 || copy.Name.Length > 80 || copy.Name.Any(char.IsControl))
                throw new ArgumentException("Use um nome de 1 a 80 caracteres em uma única linha.");
            if (!ValidValues()) throw new ArgumentException("Confira o modo, o visual, o volume e as durações do áudio.");
            return copy;
        }
    }

    internal sealed partial class Studio
    {
        internal void StoreEditPreset(string originalName, EditPreset draft)
        {
            ObservePreset(originalName == null ? "add" : "change", () => StorePreset(originalName, draft));
        }

        void StorePreset(string originalName, EditPreset draft)
        {
            if (draft == null) throw new ArgumentNullException("draft");
            var saved = draft.NamedCopy();
            var next = new List<EditPreset>(Settings.Presets);
            int index = originalName == null ? -1 : FindPreset(originalName);
            if (next.Where((p, i) => i != index).Any(p => string.Equals(p.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Já existe um preset com esse nome. Escolha outro nome.");
            if (index < 0) next.Add(saved);
            else next[index] = saved;
            SavePresetList(next);
        }

        int FindPreset(string name)
        {
            int index = Settings.Presets.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new ArgumentException("Selecione um preset salvo.");
            return index;
        }

        internal void RemoveEditPreset(string name)
        {
            ObservePreset("remove", () =>
            {
                var next = new List<EditPreset>(Settings.Presets);
                next.RemoveAt(FindPreset(name));
                SavePresetList(next);
            });
        }

        void SavePresetList(List<EditPreset> next)
        {
            var previous = Settings.Presets;
            Settings.Presets = next;
            try { Settings.Save(); }
            catch { Settings.Presets = previous; throw; }
        }

        internal void ApplyEditPreset(EditPreset preset)
        {
            ObservePreset("preset", () => ApplyPresetValues(preset));
        }

        void ObservePreset(string operation, System.Action action)
        {
            var watch = Stopwatch.StartNew();
            try { action(); }
            catch (ArgumentException)
            {
                Diagnostics.Event("settings", operation, new Dictionary<string,object> { { "view", "presets" }, { "success", false } }, watch.Elapsed.TotalMilliseconds);
                throw;
            }
            catch (Exception ex)
            {
                Diagnostics.Failure("settings", operation, ex, new Dictionary<string,object> { { "view", "presets" } }, watch.Elapsed.TotalMilliseconds);
                throw;
            }
            SnapshotSettings(Active);
            Diagnostics.Event("settings", operation, new Dictionary<string,object> { { "view", "presets" }, { "success", true }, { "count", Settings.Presets.Count } }, watch.Elapsed.TotalMilliseconds);
        }

        void ApplyPresetValues(EditPreset preset)
        {
            if (busy) throw new InvalidOperationException("Aguarde o processamento para aplicar o preset.");
            if (preset == null || !preset.ValidValues()) throw new ArgumentException("Confira os ajustes do preset.");
            var previous = Settings.CurrentEdit();
            if (previous.SameSettings(preset)) return;
            Settings.SetEdit(preset);
            try { Settings.Save(); }
            catch { Settings.SetEdit(previous); throw; }
            bool sameTiming = previous.Mode == preset.Mode;
            bool onlyModeChanged = previous.SameColor(preset) && previous.Look == preset.Look && previous.Volume == preset.Volume &&
                previous.FadeInMs == preset.FadeInMs && previous.FadeOutMs == preset.FadeOutMs;
            Invalidate(null, sameTiming, onlyModeChanged);
            DrawWave();
            if (!sameTiming) SuggestSelection();
        }
    }
}
