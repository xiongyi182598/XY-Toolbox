using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using WorkTimeWorkbench.Models;
using WorkTimeWorkbench.Services;
using WorkTimeWorkbench.Views;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(WorkTimeWorkbench.Commands.WorkTimeCommands))]

namespace WorkTimeWorkbench.Commands
{
    public class WorkTimeCommands
    {
        private static WorkTimeDashboardForm _activeForm;

        static WorkTimeCommands()
        {
            WorkTimeTrackerService.OnDashboardRequested += delegate
            {
                OpenDashboard();
            };
        }

        [CommandMethod("XYGS")]
        [CommandMethod("GS")]
        [CommandMethod("WORKTIME")]
        public void CmdOpenWorkTimeDashboard()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(WorkTimeCommands), "CmdOpenWorkTimeDashboard")) return;
            OpenDashboard();
        }

        [CommandMethod("XYGS_SEAL")]
        public void CmdFinalizeWorkTime()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(WorkTimeCommands), "CmdFinalizeWorkTime")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            WorkTimeSessionState st = WorkTimeTrackerService.GetSession(doc);
            if (st == null) return;
            if (st.PersistedRecord.IsFinalized)
            {
                doc.Editor.WriteMessage("\n🔒 [XY工时] 当前图纸已经是定稿封存状态。\n");
                return;
            }
            WorkTimeTrackerService.FinalizeCurrentDrawing(doc);
            doc.Editor.WriteMessage("\n🔒 [XY工时] 已将当前图纸定稿封存并停止计时（累计工时: {0}），请保存图纸永久固化。\n",
                WorkTimeStorageService.FormatDurationHms(st.LiveTotalSeconds));
        }

        public static void OpenDashboard()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            if (_activeForm != null && !_activeForm.IsDisposed)
            {
                if (_activeForm.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                    _activeForm.WindowState = System.Windows.Forms.FormWindowState.Normal;
                _activeForm.Visible = true;
                _activeForm.Activate();
                return;
            }

            _activeForm = new WorkTimeDashboardForm(doc);
            _activeForm.FormClosed += delegate { _activeForm = null; };
            AcadApp.ShowModelessDialog(_activeForm);
        }
    }
}
