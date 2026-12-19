using System;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using XYToolbox.LinetypeScaleWorkbench.Models;
using XYToolbox.LinetypeScaleWorkbench.Services;
using XYToolbox.LinetypeScaleWorkbench.Views;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(XYToolbox.LinetypeScaleWorkbench.Commands.LinetypeScaleCommands))]

namespace XYToolbox.LinetypeScaleWorkbench.Commands
{
    /// <summary>
    /// 虚线比例智能调节命令集：
    /// 1. XXBL / XY_LINETYPE_SCALE：打开虚线比例智能调节面板（样板线微调 + 全图虚线清单）
    /// 2. XXGS：纯命令行极速虚线格式刷（点选样板线 -> 实时倍增/减半 -> 一键全图或框选同步）
    /// </summary>
    public class LinetypeScaleCommands
    {
        private static LinetypeScaleDialog _dialog;

        [CommandMethod("XXBL")]
        [CommandMethod("XY_LINETYPE_SCALE")]
        public void CmdLinetypeScalePanel()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(LinetypeScaleCommands), "CmdLinetypeScalePanel"))
                return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            if (_dialog == null || _dialog.IsDisposed)
            {
                _dialog = new LinetypeScaleDialog();
                _dialog.FormClosed += delegate { _dialog = null; };
                AcadApp.ShowModelessDialog(_dialog);
            }
            else
            {
                _dialog.RefreshAllFromActiveDoc();
                if (!_dialog.Visible) _dialog.Visible = true;
                _dialog.BringToFront();
            }
        }

        [CommandMethod("XXGS")]
        public void CmdLinetypeScaleQuickBrush()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(LinetypeScaleCommands), "CmdLinetypeScaleQuickBrush"))
                return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            // 1. 拾取样板线（支持穿透外部参照）
            PromptNestedEntityOptions pneo = new PromptNestedEntityOptions("\n[虚线比例刷] 请选择一根参考虚线或虚线块（支持穿透外部参照）: ");
            pneo.AllowNone = false;
            PromptNestedEntityResult pner = ed.GetNestedEntity(pneo);
            if (pner.Status != PromptStatus.OK) return;

            SampleEntityInfo sample = LinetypeScaleService.GetSampleFromNestedPick(doc, pner);
            if (sample == null || !sample.IsDashed)
            {
                ed.WriteMessage("\n所选图元不是虚线（有效线型为 Continuous 或未定义节距），已取消。");
                return;
            }

            string xrefTip = sample.IsFromXref ? string.Format(" [外部参照: {0}]", sample.XrefName) : "";
            string blockTip = sample.IsBlockReference
                ? string.Format(" [随层虚线块·含{0}条继承子线]", sample.InheritedSubEntityCount)
                : "";
            ed.WriteMessage("\n已选中样板{0}: [{1}]{2} (原始节距: {3}, 当前比例: {4})",
                xrefTip,
                sample.EffectiveLinetypeName,
                blockTip,
                LinetypeGroupInfo.FormatScale(sample.PatternLength),
                LinetypeGroupInfo.FormatScale(sample.CurrentScale));

            // 2. 实时调节样板线比例循环
            while (true)
            {
                PromptStringOptions pso = new PromptStringOptions(
                    string.Format("\n当前比例={0} | 输入新比例或 [加倍×2(D)/减半÷2(H)/×1.5(X)/÷1.5(C)/确认同步(Enter)]: ",
                        LinetypeGroupInfo.FormatScale(sample.CurrentScale)));
                pso.AllowSpaces = false;
                pso.DefaultValue = "";
                pso.UseDefaultValue = true;

                PromptResult pr = ed.GetString(pso);
                if (pr.Status == PromptStatus.Cancel) return;
                if (pr.Status != PromptStatus.OK) break;

                string input = (pr.StringResult ?? "").Trim();
                if (string.IsNullOrEmpty(input))
                {
                    break; // 回车确认，进入同步
                }

                double nextScale = -1.0;
                string upper = input.ToUpperInvariant();
                if (upper == "D") nextScale = LinetypeScaleService.RoundNice(sample.CurrentScale * 2.0);
                else if (upper == "H") nextScale = LinetypeScaleService.RoundNice(sample.CurrentScale * 0.5);
                else if (upper == "X") nextScale = LinetypeScaleService.RoundNice(sample.CurrentScale * 1.5);
                else if (upper == "C") nextScale = LinetypeScaleService.RoundNice(sample.CurrentScale / 1.5);
                else
                {
                    double parsed;
                    if (!double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) || parsed <= 1e-6)
                    {
                        ed.WriteMessage("\n无效输入，请输入大于 0 的数字或 D/H/X/C。");
                        continue;
                    }
                    nextScale = parsed;
                }

                if (LinetypeScaleService.UpdateSampleEntityScale(doc, sample.EntityId, nextScale, true))
                {
                    sample.CurrentScale = nextScale;
                }
            }

            // 3. 选择同步方式
            if (sample.IsFromXref)
            {
                PromptKeywordOptions xpko = new PromptKeywordOptions(
                    string.Format("\n[外参:{0}] 请选择写回方式 [写回外参同线型(A)/仅写回此线(O)] <A>: ", sample.XrefName));
                xpko.Keywords.Add("A");
                xpko.Keywords.Add("O");
                xpko.Keywords.Default = "A";
                xpko.AllowNone = true;

                PromptResult xpkr = ed.GetKeywords(xpko);
                if (xpkr.Status == PromptStatus.Cancel) return;

                string xkw = string.IsNullOrEmpty(xpkr.StringResult) ? "A" : xpkr.StringResult.ToUpperInvariant();
                bool syncAllInXref = (xkw == "A");
                string errMsg;
                int xCount = LinetypeScaleService.WriteBackXrefScale(doc, sample, syncAllInXref, true, out errMsg);
                if (!string.IsNullOrEmpty(errMsg) && xCount == 0)
                {
                    ed.WriteMessage("\n[虚线比例刷] 外参写回失败: {0}", errMsg);
                }
                else
                {
                    ed.WriteMessage("\n[虚线比例刷] 已写回外参 [{0}] 共 {1} 个图元并重载刷新{2}。",
                        sample.XrefName,
                        xCount,
                        string.IsNullOrEmpty(errMsg) ? "" : ("（提示: " + errMsg + "）"));
                }
                return;
            }

            PromptKeywordOptions pko = new PromptKeywordOptions(
                "\n请选择同步方式 [全图同线型(A)/框选同线型(S)/框选全部虚线按视觉折算(V)] <A>: ");
            pko.Keywords.Add("A");
            pko.Keywords.Add("S");
            pko.Keywords.Add("V");
            pko.Keywords.Default = "A";
            pko.AllowNone = true;

            PromptResult pkr = ed.GetKeywords(pko);
            if (pkr.Status == PromptStatus.Cancel) return;

            string kw = string.IsNullOrEmpty(pkr.StringResult) ? "A" : pkr.StringResult.ToUpperInvariant();
            LinetypeSyncMode mode = LinetypeSyncMode.SelectionAllDashed;
            if (kw == "A") mode = LinetypeSyncMode.AllSameLinetypeInSpace;
            else if (kw == "S") mode = LinetypeSyncMode.SelectionSameLinetype;

            ObjectId[] selIds = null;
            if (mode == LinetypeSyncMode.SelectionSameLinetype || mode == LinetypeSyncMode.SelectionAllDashed)
            {
                PromptSelectionOptions selOpts = new PromptSelectionOptions
                {
                    MessageForAdding = mode == LinetypeSyncMode.SelectionSameLinetype
                        ? string.Format("\n请框选要同步 [{0}] 比例的图元: ", sample.EffectiveLinetypeName)
                        : "\n请框选要同步虚线比例的图元（实线自动跳过）: "
                };
                PromptSelectionResult psr = ed.GetSelection(selOpts);
                if (psr.Status != PromptStatus.OK) return;
                selIds = psr.Value.GetObjectIds();
            }

            LinetypeScaleSettings settings = new LinetypeScaleSettings
            {
                VisualConvertCrossLinetype = true,
                EnablePlinegen = true,
                IncludeBlockDefinitions = false
            };

            int skippedLocked;
            int updated = LinetypeScaleService.SyncFromSample(doc, sample, mode, selIds, settings, out skippedLocked);
            ed.WriteMessage("\n[虚线比例刷] 同步完成：共更新 {0} 个虚线图元{1}。",
                updated,
                skippedLocked > 0 ? string.Format("（跳过锁定图层 {0} 个）", skippedLocked) : "");
        }
    }
}
