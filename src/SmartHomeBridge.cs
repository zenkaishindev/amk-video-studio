using System;
namespace Amk
{
    internal sealed partial class SmartEditView
    {
        internal string CurrentHomeProjectPath { get { return projectPath; } }
        internal bool HasHomeRecoverable { get { return FindRecoverableMontage() != null; } }
        internal Action<string, string> ExportPublished { get; set; }
    }
}
