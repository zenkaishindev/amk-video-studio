using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Amk
{
    internal static class AssistantFeedback
    {
        internal const int DescriptionLimit = 6000, ExpectedLimit = 3000, ContextLimit = 6000, VersionLimit = 80;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string DefaultFolder { get { return Path.Combine(Library.Data, "Relatos do assistente"); } }

        internal static string Format(string description, string expected, string context, string version, DateTime when)
        {
            description = Field(description, DescriptionLimit, "Descrição");
            if (description.Length == 0) throw new ArgumentException("Descreva o que aconteceu antes de salvar o relato.", "description");
            expected = Field(expected, ExpectedLimit, "Resultado esperado");
            context = Field(context, ContextLimit, "Contexto");
            version = Field(version, VersionLimit, "Versão");

            var text = new StringBuilder();
            text.AppendLine("Relato do assistente AMK").AppendLine();
            text.Append("Data e hora · ").AppendLine(when.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture));
            if (version.Length > 0) text.Append("Versão · ").AppendLine(version);
            text.AppendLine().AppendLine("O que aconteceu").AppendLine(description);
            if (expected.Length > 0) text.AppendLine().AppendLine("O que você esperava").AppendLine(expected);
            if (context.Length > 0) text.AppendLine().AppendLine("Contexto escolhido por você").AppendLine(context);
            return text.ToString();
        }

        static string Field(string value, int limit, string label)
        {
            if (String.IsNullOrWhiteSpace(value)) return String.Empty;
            value = value.Trim();
            if (value.Length > limit)
                throw new ArgumentException(label + " permite até " + limit + " caracteres.");
            foreach (char c in value)
                if (Char.IsControl(c) && c != '\r' && c != '\n' && c != '\t')
                    throw new ArgumentException(label + " contém um caractere de controle inválido.");
            try { Utf8.GetByteCount(value); }
            catch (EncoderFallbackException) { throw new ArgumentException(label + " contém um caractere incompleto."); }
            return value;
        }

        internal static string Save(string folder, string description, string expected, string context, string version, DateTime when)
        {
            string contents = Format(description, expected, context, version, when);
            if (String.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Escolha uma pasta para o relato.", "folder");
            string directory = Directory.CreateDirectory(Path.GetFullPath(folder)).FullName;
            string id = when.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N");
            string path = Path.Combine(directory, "Relato_" + id + ".txt");
            string stage = Path.Combine(directory, "." + id + ".tmp");
            bool staged = false;
            try
            {
                using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    staged = true;
                    byte[] bytes = Utf8.GetBytes(contents);
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                File.Move(stage, path);
                staged = false;
                return path;
            }
            finally
            {
                if (staged) File.Delete(stage);
            }
        }
    }
}
