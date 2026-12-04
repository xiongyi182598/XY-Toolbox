using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using XYToolbox.BlockStyleWorkbench.Models;
using XYToolbox.BlockStyleWorkbench.Services;
using XYToolbox.BlockStyleWorkbench.Views;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using AcadColorDialog = Autodesk.AutoCAD.Windows.ColorDialog;

[assembly: CommandClass(typeof(XYToolbox.BlockStyleWorkbench.Commands.BlockStyleCommands))]

namespace XYToolbox.BlockStyleWorkbench.Commands
{
    /// <summary>
    /// 块内图元颜色与线型极速修改命令集 (KYS / XKS / KYX / XY_BLOCKSTYLE)
    /// 支持：真实 CAD 拾取靶框点选 + 空白拉框、智能识别内部线 (I)、点选同类内部线 (K)、整块 (A)、吸管格式刷 (S)、联动/独占 (M)
    /// </summary>
    public class BlockStyleCommands
    {
        private static readonly BlockStyleSettings _settings = new BlockStyleSettings();
        private static readonly Stack<BlockStyleUndoBatch> _undoStack = new Stack<BlockStyleUndoBatch>();
        private static BlockStyleFloatingBar _floatingBar;
        private static bool _isCommandLoopActive = false;
        private static bool _isWaitingInGetSelection = false;
        private static string _pendingInterruptKeyword = null;

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const int VK_ESCAPE = 0x1B;

        [CommandMethod("KYS")]
        [CommandMethod("XKS")]
        [CommandMethod("KYX")]
        [CommandMethod("XY_BLOCKSTYLE")]
        public void CmdBlockStyle()
        {
            if (XY_Deepening_Toolbox.Commands.TryForwardToLatestType(typeof(BlockStyleCommands), "CmdBlockStyle")) return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            EnsureFloatingBarVisible(doc);
            if (_isCommandLoopActive)
            {
                return;
            }

            RunInteractiveLoop(doc);
        }

        private static void EnsureFloatingBarVisible(Document doc)
        {
            try
            {
                if (_floatingBar == null || _floatingBar.IsDisposed)
                {
                    _floatingBar = new BlockStyleFloatingBar(
                        _settings,
                        OnBarEyedropperClicked,
                        OnBarUndoClicked,
                        OnBarStartClicked,
                        OnBarPickModeChanged);
                    _floatingBar.FormClosed += delegate { _floatingBar = null; };
                    AcadApp.ShowModelessDialog(_floatingBar);
                }
                else
                {
                    _floatingBar.ReloadLinetypesFromActiveDoc();
                    _floatingBar.SyncFromSettings();
                    if (!_floatingBar.Visible) _floatingBar.Visible = true;
                }
                _floatingBar.UpdateUndoCount(_undoStack.Count);
            }
            catch { }
        }

        private static void OnBarPickModeChanged(BlockStylePickMode mode)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            string tip = GetModeInstructionText(mode);
            UpdateFloatingBarStatus(tip, Color.FromArgb(145, 215, 255));

            if (_isCommandLoopActive)
            {
                // 若正在等待交互拾取，优雅刷新命令行提示以匹配新模式
                if (_isWaitingInGetSelection)
                {
                    _pendingInterruptKeyword = GetModeKeyword(mode);
                    CancelActivePrompt(doc);
                }
            }
        }

        private static void OnBarEyedropperClicked()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (_isCommandLoopActive)
            {
                if (_isWaitingInGetSelection)
                {
                    _pendingInterruptKeyword = "S";
                    CancelActivePrompt(doc);
                }
                else
                {
                    doc.SendStringToExecute("S ", true, false, false);
                }
            }
            else
            {
                doc.SendStringToExecute("_.KYS S ", true, false, false);
            }
        }

        private static void OnBarUndoClicked()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (_isCommandLoopActive)
            {
                if (_isWaitingInGetSelection)
                {
                    _pendingInterruptKeyword = "U";
                    CancelActivePrompt(doc);
                }
                else
                {
                    doc.SendStringToExecute("U ", true, false, false);
                }
            }
            else
            {
                ExecuteUndoStep(doc);
            }
        }

        private static void OnBarStartClicked()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (!_isCommandLoopActive)
            {
                doc.SendStringToExecute("_.KYS ", true, false, false);
            }
        }

        private static void CancelActivePrompt(Document doc)
        {
            try
            {
                if (doc != null && doc.Window != null)
                {
                    PostMessage(doc.Window.Handle, WM_KEYDOWN, (IntPtr)VK_ESCAPE, IntPtr.Zero);
                    PostMessage(doc.Window.Handle, WM_KEYUP, (IntPtr)VK_ESCAPE, IntPtr.Zero);
                }
            }
            catch { }
        }

        private static void RunInteractiveLoop(Document doc)
        {
            Editor ed = doc.Editor;
            _isCommandLoopActive = true;
            _pendingInterruptKeyword = null;
            try
            {
                while (true)
                {
                    if (!string.IsNullOrEmpty(_pendingInterruptKeyword))
                    {
                        string kw = _pendingInterruptKeyword;
                        _pendingInterruptKeyword = null;
                        HandleKeyword(doc, kw);
                        continue;
                    }

                    // 1. 强制拉框模式 (B)：支持直接在图形上定角点拉蓝框/绿框
                    if (_settings.PickMode == BlockStylePickMode.ForceBox)
                    {
                        if (!RunForceBoxStep(doc)) break;
                        continue;
                    }

                    // 2. 点选同类内部线模式 (K)：直接显示真实 CAD 拾取靶框点选 1 根样板内部线
                    if (_settings.PickMode == BlockStylePickMode.SimilarInteriorLines)
                    {
                        if (!RunSimilarInteriorSeedStep(doc)) break;
                        continue;
                    }

                    // 3. 智能靶框点选/空白拉框 (P)、智能识别内部线 (I)、整块刷样式 (A)：
                    // 使用 PromptSelectionOptions (SingleOnly = true) —— 原生自带完整 CAD 拾取靶框，点线即选中、点空白即自动拖蓝/绿框！
                    if (!RunUnifiedPickBoxSelectionStep(doc)) break;
                }
            }
            finally
            {
                _isWaitingInGetSelection = false;
                _isCommandLoopActive = false;
                _pendingInterruptKeyword = null;
            }
        }

        private static bool RunUnifiedPickBoxSelectionStep(Document doc)
        {
            Editor ed = doc.Editor;
            string modeDesc = GetPickModeLabel(_settings.PickMode);
            string scopeDesc = _settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName ? "联动同名" : "仅改当前";
            string protectDesc = _settings.ProtectTextAndDimension ? "保文字" : "含文字";

            string promptMsg;
            if (_settings.PickMode == BlockStylePickMode.WholeBlockInterior)
            {
                promptMsg = string.Format(
                    "\n>> [块内改色 {0}/{1}/{2}] 请用靶框点选或框选图块(仅改内部线，外框与外部子块不变) [点框(P)/内部线(I)/同类(K)/拉框(B)/整块(A)/吸管(S)/范围(M)/选色(C)/线型(L)/文字(T)/撤销(U)]",
                    modeDesc, scopeDesc, protectDesc);
            }
            else if (_settings.PickMode == BlockStylePickMode.WholeBlock)
            {
                promptMsg = string.Format(
                    "\n>> [块内改色 {0}/{1}/{2}] 请用靶框点选或框选图块(整块统一修改) [点框(P)/内部线(I)/同类(K)/拉框(B)/整块(A)/吸管(S)/范围(M)/选色(C)/线型(L)/文字(T)/撤销(U)]",
                    modeDesc, scopeDesc, protectDesc);
            }
            else
            {
                promptMsg = string.Format(
                    "\n>> [块内改色 {0}/{1}/{2}] 请用靶框点选块内线条或点击空白处拉框 [点框(P)/内部线(I)/同类(K)/拉框(B)/整块(A)/吸管(S)/范围(M)/选色(C)/线型(L)/文字(T)/撤销(U)]",
                    modeDesc, scopeDesc, protectDesc);
            }

            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = promptMsg;
            pso.SingleOnly = true;
            pso.SinglePickInSpace = false;
            pso.RejectObjectsFromNonCurrentSpace = true;
            pso.RejectObjectsOnLockedLayers = false;

            AddStandardKeywords(pso.Keywords);
            pso.KeywordInput += delegate(object sender, SelectionTextInputEventArgs args)
            {
                string kw = (args != null && args.Input != null) ? args.Input.Trim().ToUpperInvariant() : "";
                if (!string.IsNullOrEmpty(kw))
                {
                    _pendingInterruptKeyword = kw;
                    CancelActivePrompt(doc);
                }
            };

            _isWaitingInGetSelection = true;
            PromptSelectionResult psr;
            try
            {
                psr = ed.GetSelection(pso);
            }
            finally
            {
                _isWaitingInGetSelection = false;
            }

            if (!string.IsNullOrEmpty(_pendingInterruptKeyword))
            {
                string kw = _pendingInterruptKeyword;
                _pendingInterruptKeyword = null;
                HandleKeyword(doc, kw);
                return true;
            }

            if (psr.Status == PromptStatus.Cancel)
            {
                return false;
            }

            if (psr.Status == PromptStatus.None)
            {
                return false;
            }

            if (psr.Status != PromptStatus.OK || psr.Value == null || psr.Value.Count == 0)
            {
                return true;
            }

            try
            {
                ed.SetImpliedSelection(new ObjectId[0]);
            }
            catch { }

            SelectedObject firstSo = psr.Value[0];
            if (firstSo == null) return true;

            CrossingOrWindowSelectedObject boxSo = firstSo as CrossingOrWindowSelectedObject;
            if (boxSo != null)
            {
                PickPointDescriptor[] pts = boxSo.GetPickPoints();
                if (pts != null && pts.Length >= 2)
                {
                    Matrix3d wcsToUcs = ed.CurrentUserCoordinateSystem.Inverse();
                    double minX = double.MaxValue, maxX = double.MinValue;
                    double minY = double.MaxValue, maxY = double.MinValue;
                    foreach (PickPointDescriptor ppd in pts)
                    {
                        Point3d up = ppd.PointOnLine.TransformBy(wcsToUcs);
                        if (up.X < minX) minX = up.X;
                        if (up.X > maxX) maxX = up.X;
                        if (up.Y < minY) minY = up.Y;
                        if (up.Y > maxY) maxY = up.Y;
                    }
                    bool isWindow = (boxSo.SelectionMethod == SelectionMethod.Window);
                    BlockStyleApplyResult res = BlockStyleEngine.ApplyToBoxSelection(
                        doc,
                        new Point3d(minX, minY, 0),
                        new Point3d(maxX, maxY, 0),
                        _settings,
                        isWindow);
                    HandleApplyResult(doc, res);
                    return true;
                }
            }

            PickPointSelectedObject pickSo = firstSo as PickPointSelectedObject;
            if (pickSo != null)
            {
                Point3d ucsPt = pickSo.PickPoint.PointOnLine.TransformBy(ed.CurrentUserCoordinateSystem.Inverse());
                PromptNestedEntityOptions pneo = new PromptNestedEntityOptions("");
                pneo.UseNonInteractivePickPoint = true;
                pneo.NonInteractivePickPoint = ucsPt;
                pneo.AllowNone = true;

                PromptNestedEntityResult pner = ed.GetNestedEntity(pneo);
                if (pner.Status == PromptStatus.OK && !pner.ObjectId.IsNull)
                {
                    ObjectId[] containers = pner.GetContainers();
                    BlockStyleApplyResult res = BlockStyleEngine.ApplyToNestedPick(doc, pner.ObjectId, containers, _settings);
                    HandleApplyResult(doc, res);
                    return true;
                }

                // 兜底：若选中的是外层图块参照，直接交由块模式处理
                if (_settings.PickMode == BlockStylePickMode.WholeBlock ||
                    _settings.PickMode == BlockStylePickMode.WholeBlockInterior)
                {
                    BlockStyleApplyResult res = BlockStyleEngine.ApplyToNestedPick(
                        doc, pickSo.ObjectId, new ObjectId[] { pickSo.ObjectId }, _settings);
                    HandleApplyResult(doc, res);
                }
            }

            return true;
        }

        private static bool RunSimilarInteriorSeedStep(Document doc)
        {
            Editor ed = doc.Editor;
            string scopeDesc = _settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName ? "联动同名" : "仅改当前";
            string protectDesc = _settings.ProtectTextAndDimension ? "保文字" : "含文字";

            PromptNestedEntityOptions pneo = new PromptNestedEntityOptions(
                string.Format("\n>> [点选同类内部线 {0}/{1}] 请用靶框点选块内 1 根样板内部线 [点框(P)/内部线(I)/拉框(B)/整块(A)/吸管(S)/范围(M)/选色(C)/线型(L)/文字(T)/撤销(U)]: ",
                    scopeDesc, protectDesc));
            AddStandardKeywords(pneo.Keywords);
            pneo.AllowNone = true;

            PromptNestedEntityResult pner = ed.GetNestedEntity(pneo);
            if (!string.IsNullOrEmpty(_pendingInterruptKeyword))
            {
                string kw = _pendingInterruptKeyword;
                _pendingInterruptKeyword = null;
                HandleKeyword(doc, kw);
                return true;
            }
            if (pner.Status == PromptStatus.Keyword)
            {
                HandleKeyword(doc, pner.StringResult);
                return true;
            }
            if (pner.Status == PromptStatus.None || pner.Status == PromptStatus.Cancel)
            {
                return false;
            }
            if (pner.Status == PromptStatus.OK && !pner.ObjectId.IsNull)
            {
                BlockStyleApplyResult res = BlockStyleEngine.ApplySimilarInteriorLines(
                    doc, pner.ObjectId, pner.GetContainers(), _settings);
                HandleApplyResult(doc, res);
            }
            return true;
        }

        private static bool RunForceBoxStep(Document doc)
        {
            Editor ed = doc.Editor;
            string scopeDesc = _settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName ? "联动同名" : "仅改当前";
            string protectDesc = _settings.ProtectTextAndDimension ? "保文字" : "含文字";

            PromptPointOptions ppo = new PromptPointOptions(
                string.Format("\n>> [强制拉框 {0}/{1}] 指定框选第1角点（右蓝框全包/左绿框相交）[点框(P)/内部线(I)/同类(K)/整块(A)/吸管(S)/范围(M)/选色(C)/线型(L)/文字(T)/撤销(U)]: ",
                    scopeDesc, protectDesc));
            AddStandardKeywords(ppo.Keywords);
            ppo.AllowNone = true;

            PromptPointResult ppr = ed.GetPoint(ppo);
            if (!string.IsNullOrEmpty(_pendingInterruptKeyword))
            {
                string kw = _pendingInterruptKeyword;
                _pendingInterruptKeyword = null;
                HandleKeyword(doc, kw);
                return true;
            }
            if (ppr.Status == PromptStatus.Keyword)
            {
                HandleKeyword(doc, ppr.StringResult);
                return true;
            }
            if (ppr.Status != PromptStatus.OK)
            {
                return false;
            }

            Point3d p1 = ppr.Value;
            PromptCornerOptions pco = new PromptCornerOptions(
                "\n>> 指定对角点（向右蓝框全包含 / 向左绿框相交）: ", p1);
            pco.UseDashedLine = true;
            pco.AllowNone = false;
            PromptPointResult ppr2 = ed.GetCorner(pco);
            if (ppr2.Status == PromptStatus.OK)
            {
                BlockStyleApplyResult res = BlockStyleEngine.ApplyToBoxSelection(doc, p1, ppr2.Value, _settings);
                HandleApplyResult(doc, res);
            }
            return true;
        }

        private static void AddStandardKeywords(KeywordCollection kws)
        {
            kws.Add("P", "P", "点框(P)");
            kws.Add("I", "I", "内部线(I)");
            kws.Add("K", "K", "同类(K)");
            kws.Add("B", "B", "拉框(B)");
            kws.Add("A", "A", "整块(A)");
            kws.Add("S", "S", "吸管(S)");
            kws.Add("M", "M", "范围(M)");
            kws.Add("C", "C", "选色(C)");
            kws.Add("L", "L", "线型(L)");
            kws.Add("T", "T", "文字(T)");
            kws.Add("H", "H", "填充(H)");
            kws.Add("U", "U", "撤销(U)");
        }

        private static void HandleApplyResult(Document doc, BlockStyleApplyResult res)
        {
            if (res == null) return;
            Editor ed = doc.Editor;

            if (res.ModifiedEntities > 0 && res.UndoBatch != null)
            {
                _undoStack.Push(res.UndoBatch);
                if (_floatingBar != null && !_floatingBar.IsDisposed)
                {
                    _floatingBar.UpdateUndoCount(_undoStack.Count);
                }

                string msg = string.Format("√ 已修改 {0} 个图元", res.ModifiedEntities);
                if (res.ClonedBlockDefs > 0)
                {
                    msg += string.Format("（独占克隆 {0} 个块定义）", res.ClonedBlockDefs);
                }
                if (res.SkippedProtectedEntities > 0)
                {
                    msg += string.Format("，跳过文字/填充保护 {0} 个", res.SkippedProtectedEntities);
                }
                if (res.SkippedXrefEntities > 0)
                {
                    msg += string.Format("，跳过外部参照 {0} 个", res.SkippedXrefEntities);
                }

                ed.WriteMessage("\n[XY 块样式] " + msg + "。\n");
                UpdateFloatingBarStatus(msg, Color.FromArgb(130, 235, 165));
            }
            else if (!string.IsNullOrEmpty(res.Message))
            {
                ed.WriteMessage("\n[XY 块样式] " + res.Message + "\n");
                UpdateFloatingBarStatus(res.Message, Color.FromArgb(255, 195, 110));
            }
            else if (res.SkippedProtectedEntities > 0)
            {
                string msg = string.Format("命中的 {0} 个图元处于[保护文字/填充]过滤中，未改动", res.SkippedProtectedEntities);
                ed.WriteMessage("\n[XY 块样式] " + msg + "\n");
                UpdateFloatingBarStatus(msg, Color.FromArgb(255, 195, 110));
            }
            else if (res.SkippedXrefEntities > 0)
            {
                string msg = "目标属于外部参照 (Xref)，不可直接改色";
                ed.WriteMessage("\n[XY 块样式] " + msg + "\n");
                UpdateFloatingBarStatus(msg, Color.FromArgb(255, 175, 110));
            }
            else
            {
                UpdateFloatingBarStatus("未识别到可改内部线或命中图元（可切换模式或扩大绿框）", Color.FromArgb(200, 180, 130));
            }
        }

        private static void HandleKeyword(Document doc, string kw)
        {
            Editor ed = doc.Editor;
            if (string.IsNullOrEmpty(kw)) return;

            if (kw == "P" || kw == "I" || kw == "K" || kw == "B" || kw == "A")
            {
                if (kw == "P") _settings.PickMode = BlockStylePickMode.SmartPointOrBox;
                else if (kw == "I") _settings.PickMode = BlockStylePickMode.WholeBlockInterior;
                else if (kw == "K") _settings.PickMode = BlockStylePickMode.SimilarInteriorLines;
                else if (kw == "B") _settings.PickMode = BlockStylePickMode.ForceBox;
                else _settings.PickMode = BlockStylePickMode.WholeBlock;

                SyncFloatingBar();
                string info = GetModeInstructionText(_settings.PickMode);
                ed.WriteMessage("\n★ " + info + "\n");
                UpdateFloatingBarStatus(info, Color.FromArgb(145, 215, 255));
            }
            else if (kw == "M")
            {
                _settings.ScopeMode = (_settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName)
                    ? BlockEditScopeMode.ExclusiveCloneCurrent
                    : BlockEditScopeMode.LinkedAllSameName;
                SyncFloatingBar();
                ed.WriteMessage("\n★ 范围切换：[{0}]。\n",
                    _settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName
                        ? "联动同名块（全图同类块同步变）"
                        : "仅改当前块（独占克隆新块定义，不伤其它同类块）");
            }
            else if (kw == "T")
            {
                _settings.ProtectTextAndDimension = !_settings.ProtectTextAndDimension;
                SyncFloatingBar();
                ed.WriteMessage("\n★ 保护文字与标注已{0}。\n", _settings.ProtectTextAndDimension ? "开启" : "关闭（将同步改文字/标注）");
            }
            else if (kw == "H")
            {
                _settings.ProtectHatch = !_settings.ProtectHatch;
                SyncFloatingBar();
                ed.WriteMessage("\n★ 跳过填充图案已{0}。\n", _settings.ProtectHatch ? "开启" : "关闭");
            }
            else if (kw == "S")
            {
                PromptNestedEntityOptions peo = new PromptNestedEntityOptions(
                    "\n>> [吸管格式刷] 请用靶框点选图面任意样板图元（支持直接穿透块内吸取）: ");
                peo.AllowNone = false;
                PromptNestedEntityResult per = ed.GetNestedEntity(peo);
                if (per.Status == PromptStatus.OK && !per.ObjectId.IsNull)
                {
                    AcadColor col;
                    string ltName;
                    double ltScale;
                    string desc;
                    if (BlockStyleEngine.SampleStyleFromNestedPick(doc, per.ObjectId, out col, out ltName, out ltScale, out desc))
                    {
                        _settings.TargetColor = col;
                        _settings.ModifyColor = true;
                        _settings.TargetLinetypeName = ltName;
                        _settings.ModifyLinetype = true;
                        _settings.TargetLinetypeScale = ltScale;
                        SyncFloatingBar();

                        string info = string.Format("√ 已吸取样板[{0}]：颜色={1}，线型={2}",
                            desc, _settings.GetColorDisplayName(), ltName);
                        ed.WriteMessage("\n" + info + "\n");
                        UpdateFloatingBarStatus(info, Color.FromArgb(130, 225, 255));
                    }
                }
            }
            else if (kw == "C")
            {
                try
                {
                    AcadColorDialog dlg = new AcadColorDialog();
                    dlg.IncludeByBlockByLayer = true;
                    if (_settings.TargetColor != null) dlg.Color = _settings.TargetColor;
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && dlg.Color != null)
                    {
                        _settings.TargetColor = dlg.Color;
                        _settings.ModifyColor = true;
                        SyncFloatingBar();
                        ed.WriteMessage("\n★ 已选定目标颜色：{0}\n", _settings.GetColorDisplayName());
                    }
                }
                catch { }
            }
            else if (kw == "L")
            {
                PromptStringOptions pso = new PromptStringOptions(
                    string.Format("\n>> 请输入目标线型名（如 Continuous / DASHED / HIDDEN / CENTER / DOT / ByLayer / ByBlock）[预设 <{0}>]: ",
                        _settings.TargetLinetypeName));
                pso.AllowSpaces = false;
                PromptResult pr = ed.GetString(pso);
                if (pr.Status == PromptStatus.OK && !string.IsNullOrEmpty(pr.StringResult))
                {
                    string ltName = pr.StringResult.Trim();
                    using (doc.LockDocument())
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        string err;
                        ObjectId ltId = BlockStyleEngine.EnsureLinetypeId(doc.Database, tr, ltName, out err);
                        tr.Commit();
                        if (!ltId.IsNull)
                        {
                            _settings.TargetLinetypeName = ltName;
                            _settings.ModifyLinetype = true;
                            if (_floatingBar != null && !_floatingBar.IsDisposed) _floatingBar.ReloadLinetypesFromActiveDoc();
                            SyncFloatingBar();
                            ed.WriteMessage("\n★ 已选定并加载目标线型：{0}\n", ltName);
                        }
                        else
                        {
                            ed.WriteMessage("\n[提示] " + err + "\n");
                        }
                    }
                }
            }
            else if (kw == "U")
            {
                ExecuteUndoStep(doc);
            }
        }

        private static void ExecuteUndoStep(Document doc)
        {
            if (_undoStack.Count == 0)
            {
                doc.Editor.WriteMessage("\n[XY 块样式] 当前没有可撤销的操作记录。\n");
                UpdateFloatingBarStatus("没有更多可撤销的操作", Color.FromArgb(200, 180, 130));
                return;
            }

            BlockStyleUndoBatch batch = _undoStack.Pop();
            BlockStyleEngine.UndoBatch(doc, batch);
            if (_floatingBar != null && !_floatingBar.IsDisposed)
            {
                _floatingBar.UpdateUndoCount(_undoStack.Count);
            }
            string msg = string.Format("<- 已撤回上一步修改（共还原 {0} 处）", batch.ModifiedCount);
            doc.Editor.WriteMessage("\n[XY 块样式] " + msg + "\n");
            UpdateFloatingBarStatus(msg, Color.FromArgb(170, 210, 255));
        }

        private static void SyncFloatingBar()
        {
            if (_floatingBar != null && !_floatingBar.IsDisposed)
            {
                _floatingBar.SyncFromSettings();
            }
        }

        private static void UpdateFloatingBarStatus(string text, Color color)
        {
            if (_floatingBar != null && !_floatingBar.IsDisposed)
            {
                _floatingBar.SetStatus(text, color);
            }
        }

        private static string GetPickModeLabel(BlockStylePickMode mode)
        {
            if (mode == BlockStylePickMode.ForceBox) return "拉框";
            if (mode == BlockStylePickMode.WholeBlock) return "整块";
            if (mode == BlockStylePickMode.WholeBlockInterior) return "内部线";
            if (mode == BlockStylePickMode.SimilarInteriorLines) return "同类内线";
            return "靶框点/框";
        }

        private static string GetModeKeyword(BlockStylePickMode mode)
        {
            if (mode == BlockStylePickMode.ForceBox) return "B";
            if (mode == BlockStylePickMode.WholeBlock) return "A";
            if (mode == BlockStylePickMode.WholeBlockInterior) return "I";
            if (mode == BlockStylePickMode.SimilarInteriorLines) return "K";
            return "P";
        }

        private static string GetModeInstructionText(BlockStylePickMode mode)
        {
            if (mode == BlockStylePickMode.WholeBlockInterior)
                return "[仅改内部线(I)] 点选或框选块：自动保护外轮廓和外围子块，只改内部构造/碎纹线";
            if (mode == BlockStylePickMode.SimilarInteriorLines)
                return "[同类内部线(K)] 用靶框点选 1 根内部碎纹，同块内同层同色纹理线一次全修改";
            if (mode == BlockStylePickMode.ForceBox)
                return "[强制拉框(B)] 直接定角点拉蓝框全包含/绿框相交批改";
            if (mode == BlockStylePickMode.WholeBlock)
                return "[整块修改(A)] 点选或框选图块，整块内几何全刷目标样式";
            return "[靶框点选/空白拉框(P)] 带靶框点单线直改，或点击空白处拉框";
        }
    }
}
