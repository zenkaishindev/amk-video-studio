using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Amk
{
    // Parse explicit local editing requests. A question only opens the caption inspector.
    internal sealed class CaptionCommand
    {
        internal string Kind = "open", Text, Font;
        internal double? Size, X, Y;
        internal bool All;
        static string Fold(string value)
        {
            return new string(value.Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                .ToArray()).ToLowerInvariant().Trim();
        }

        internal static CaptionCommand Parse(string prompt)
        {
            var cmd = new CaptionCommand();
            string raw = (prompt ?? "").Trim(), q = Fold(raw);
            if (raw.EndsWith("?") || Regex.IsMatch(q, @"^(como|onde|qual|quantas?|o que|por que|nao|explique|ensine)\b")) return cmd;
            var literal = Regex.Match(raw, @"^(?:adicione|adicionar|crie|criar|insira|inserir|coloque|colocar)\s+(?:(?:a|uma)\s+)?legenda(?:\s+manual)?\s*(?::\s*(.+)|[“""](.+)[”""])$", RegexOptions.IgnoreCase);
            if (literal.Success)
            {
                cmd.Text = (literal.Groups[1].Success ? literal.Groups[1].Value : literal.Groups[2].Value).Trim().Trim('“','”','"');
                if (cmd.Text.Length > 0) cmd.Kind = "add";
                return cmd;
            }
            if (Regex.IsMatch(q, @"^(?:gere|gerar|crie|criar|transcreva|transcrever|legende|legendar|detectar|detecte)\b") &&
                Regex.IsMatch(q, @"automatic|transcrev|transcre[rvt]|legende|legendar|detec|pela voz|da fala|do video")) { cmd.Kind = "generate"; return cmd; }
            if (!Regex.IsMatch(q, @"^(?:mova|mover|posicione|posicionar|coloque|colocar|centralize|centralizar|ajuste|ajustar|use|usar|mude|mudar|defina|definir|altere|alterar|aumente|reduza|aplique)\b")) return cmd;
            cmd.All = Regex.IsMatch(q, @"\b(todas|tudo|cada legenda)\b");
            if (Regex.IsMatch(q, @"\b(topo|cima|superior)\b")) cmd.Y = .15;
            else if (Regex.IsMatch(q, @"\b(baixo|inferior|rodape|base)\b")) cmd.Y = .85;
            if (Regex.IsMatch(q, @"\besquerda\b")) cmd.X = .25;
            else if (Regex.IsMatch(q, @"\bdireita\b")) cmd.X = .75;
            if (Regex.IsMatch(q, @"\b(centro|meio|centralize|centralizar)\b"))
            {
                if (!cmd.X.HasValue) cmd.X = .5;
                if (!cmd.Y.HasValue) cmd.Y = .5;
            }
            var size = Regex.Match(q, @"\b(?:tamanho|altura)\s*(?:de |em |para )?(\d{1,2}(?:[.,]\d+)?)\s*%?");
            if (size.Success) cmd.Size = double.Parse(size.Groups[1].Value.Replace(',','.'), CultureInfo.InvariantCulture);
            foreach (var font in Captions.Fonts)
                if (q.Contains(Fold(font))) { cmd.Font = font; break; }
            if (cmd.Font != null || cmd.Size.HasValue || cmd.X.HasValue || cmd.Y.HasValue) cmd.Kind = "style";
            return cmd;
        }
    }
}
