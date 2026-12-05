using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Amk
{
    internal sealed class HaloPreferences
    {
        // Direction of 30/11/2026: presentation >=5s AND real readiness; never optimize away.
        internal const int MinimumOpeningMilliseconds = 5000;
        internal const int PhraseIntervalMilliseconds = 2500;
        internal const int PhraseFadeMilliseconds = 200;
        internal const int EntryMilliseconds = 420;
        internal const int FloatMilliseconds = 3600;
        internal const int SheenMilliseconds = 2400;
        public int Schema { get; set; }
        public int Personality { get; set; }
        public bool ShowPhrases { get; set; }
        public bool ReducedMotion { get; set; }
        public string LastPhrase { get; set; }
        [ScriptIgnore] public bool CanSave { get; private set; }
        internal static readonly string[] Metal = {
            "Carregando o ódio para editar...", "Carregando a aura...", "Pensando em como ser foda...",
            "Afiando os cortes...", "Invocando o REAPER...", "Despertando o deus da edição...",
            "Carregando uma quantidade absurda de talento...", "Preparando o próximo edit insano...",
            "Hoje o algoritmo que lute.", "Transformando caos em arte...", "Aumentando sua aura de editor...",
            "Desbloqueando o modo divino...", "Calibrando a brutalidade dos efeitos...", "Carregando o ego criativo...",
            "Preparando o arsenal de edição...", "O básico ficou para trás.", "Procurando os limites... não encontrados.",
            "Preparando uma edição criminosa de tão boa...", "Alimentando o REAPER com criatividade...",
            "Carregando mais aura do que RAM...", "Despertando o monstro da edição...",
            "Preparando cortes desumanamente precisos...", "Carregando o talento. O resto é com você.",
            "Seu próximo edit vai ser absurdo.", "Enquanto uns editam, outros criam obras-primas.",
            "O comum não é uma opção.", "Transformando ideias em brutalidade audiovisual...", "Carregando o modo protagonista...",
            "Preparando uma dose ilegal de criatividade...", "Editores comuns, desculpem pelo transtorno."
        };
        // Latest owner direction: these five lines are the active opening rotation.
        // The historical collection above remains intact for continuity.
        internal static readonly string[] OpeningMetal = {
            "Carregando o ódio para editar...",
            "Aumentando sua aura de editor...",
            "Pensando em como ser foda...",
            "Despertando o monstro da edição...",
            "Preparando o caos criativo..."
        };
        internal static readonly string[] Clean = {
            "Carregando sua aura...", "Despertando a criatividade...", "Transformando caos em arte...",
            "Preparando seu arsenal criativo...", "Forjando novas possibilidades...", "Dominando cada quadro...",
            "Seu próximo grande anúncio começa aqui."
        };
        public HaloPreferences() { Schema = 1; ShowPhrases = true; CanSave = true; }
        static string PathFor(string folder) { return Path.Combine(folder ?? Library.Data, "aparencia-halo.json"); }
        internal static HaloPreferences Load(string folder = null)
        {
            string path = PathFor(folder);
            if (!File.Exists(path)) return new HaloPreferences();
            try
            {
                if (new FileInfo(path).Length > 16384) return new HaloPreferences { CanSave = false };
                var value = new JavaScriptSerializer { MaxJsonLength = 16384 }.Deserialize<HaloPreferences>(File.ReadAllText(path, Encoding.UTF8));
                if (value == null || value.Schema != 1 || value.Personality < 0 || value.Personality > 2)
                    return new HaloPreferences { CanSave = false };
                value.CanSave = true;
                if (value.LastPhrase != null && value.LastPhrase.Length > 240) value.LastPhrase = null;
                return value;
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException)) throw;
                return new HaloPreferences { CanSave = false };
            }
        }
        internal void Save(string folder = null)
        {
            if (!CanSave) throw new IOException("As preferências de aparência existentes precisam ser verificadas; o arquivo foi preservado.");
            if (Personality < 0 || Personality > 2) throw new ArgumentOutOfRangeException("Personality");
            string path = PathFor(folder), directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, ".halo-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        internal string ChoosePhrase(Random random, string current = null)
        {
            if (!ShowPhrases || Personality == 2) return null;
            var pool = (Personality == 1 ? Clean : OpeningMetal).Where(p => p != (current ?? LastPhrase)).ToArray();
            return pool[random.Next(pool.Length)];
        }
    }
}
