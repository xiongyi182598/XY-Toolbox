using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using DrawingCompareWorkbench.Services;
using DrawingCompareWorkbench.Views;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(DrawingCompareWorkbench.Commands.DrawingCompareCommands))]

namespace DrawingCompareWorkbench.Commands
{
    public class DrawingCompareCommands
    {
        private static DrawingCompareForm _activeForm;

        [CommandMethod("XYDB")]
        [CommandMethod("TDB")]
        [CommandMethod("XYCMP")]
        public void CmdOpenDrawingCompare()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(DrawingCompareCommands), "CmdOpenDrawingCompare")) return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            if (_activeForm != null && !_activeForm.IsDisposed)
            {
                _activeForm.FocusAndBringToFront();
                return;
            }

            _activeForm = new DrawingCompareForm(doc);
            _activeForm.FormClosed += delegate { _activeForm = null; };
            AcadApp.ShowModelessDialog(_activeForm);
        }

        [CommandMethod("XYDB_CLEAR")]
        public void CmdClearCompareOverlays()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(DrawingCompareCommands), "CmdClearCompareOverlays")) return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            DrawingCompareEngine.RestoreAndClearActive(doc, false);
            doc.Editor.WriteMessage("\n[XY图纸对比] 已还原原图颜色并清除所有「XY_对比_*」临时对比图层与图元。\n");
        }
    }
}
