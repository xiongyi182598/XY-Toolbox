using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using XY_Deepening_Toolbox.WorkflowEngine.UI;

[assembly: CommandClass(typeof(XY_Deepening_Toolbox.WorkflowEngine.Commands.WorkflowCommands))]

namespace XY_Deepening_Toolbox.WorkflowEngine.Commands
{
    public class WorkflowCommands
    {
        [CommandMethod("XYFT")]
        [CommandMethod("XYWF")]
        [CommandMethod("XY_WORKFLOW")]
        public static void OpenWorkflowWorkbench()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(WorkflowCommands), "OpenWorkflowWorkbench")) return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            WorkflowWorkbenchDialog.ShowDialog(doc);
        }
    }
}
