using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using XY_Deepening_Toolbox.WorkflowEngine.Adapters;
using XY_Deepening_Toolbox.WorkflowEngine.Models;
using XY_Deepening_Toolbox.WorkflowEngine.Operators;

namespace XY_Deepening_Toolbox.WorkflowEngine.Engine
{
    /// <summary>
    /// 工作流核心执行引擎：
    /// 1. 前台活跃文档模式：支持单事务 Undo 包裹、断点暂停 + WorkflowTransientHost 幽灵预览确认；
    /// 2. Side-Database 后台批处理模式：基于 Database.ReadDwgFile 无界面批量执行并保存。
    /// </summary>
    public static class WorkflowRunner
    {
        public static WorkflowRunReport ExecuteInActiveDocument(
            Document doc,
            WorkflowPipeline pipeline,
            WorkflowExecutionContext ctx,
            Func<StepNode, string, bool> previewConfirmCallback)
        {
            WorkflowRunReport report = new WorkflowRunReport();
            if (doc == null || pipeline == null || pipeline.Steps == null)
            {
                report.Summary = "无效的文档或工作流管线。";
                return report;
            }
            if (ctx == null) ctx = new WorkflowExecutionContext();

            List<StepNode> ordered = SortEnabledSteps(pipeline.Steps);
            if (ordered.Count == 0)
            {
                report.Summary = "工作流中没有勾选启用的步骤。";
                return report;
            }

            using (doc.LockDocument())
            using (WorkflowRuntimeState.EnterReplayScope())
            using (WorkflowTransientHost previewHost = new WorkflowTransientHost())
            {
                foreach (StepNode step in ordered)
                {
                    if (step.PauseForPreview && previewConfirmCallback != null)
                    {
                        previewHost.ClearAll();
                        string previewMsg = BuildAndShowStepGhostPreview(doc.Database, step, ctx, previewHost);
                        try { doc.Editor.UpdateScreen(); } catch { }

                        bool proceed = previewConfirmCallback(step, previewMsg);
                        previewHost.ClearAll();
                        try { doc.Editor.UpdateScreen(); } catch { }

                        if (!proceed)
                        {
                            report.Cancelled = true;
                            report.StepLogs.Add(string.Format("[已中止] 用户在断点步骤 [{0}] 取消执行。", step.Name));
                            report.Summary = "用户已取消工作流执行（未对图纸落盘当前断点步骤）。";
                            return report;
                        }
                    }

                    ExecuteSingleStep(doc.Database, doc, doc.Editor, step, ctx, report);
                }
            }

            report.Success = true;
            report.Summary = string.Format("工作流执行完毕：共完成 {0} 个步骤，发现审图问题 {1} 处。",
                report.StepLogs.Count, report.AuditIssues.Count);
            return report;
        }

        /// <summary>
        /// 基于 Database.ReadDwgFile 的多文件无界面后台批处理（不触发瞬态预览、DIMREGEN 与 VLM 截图）
        /// </summary>
        public static List<WorkflowRunReport> ExecuteBatchOnFiles(
            IEnumerable<string> dwgPaths,
            WorkflowPipeline pipeline,
            WorkflowExecutionContext templateCtx,
            Action<string> progressLog)
        {
            List<WorkflowRunReport> reports = new List<WorkflowRunReport>();
            if (dwgPaths == null || pipeline == null || pipeline.Steps == null) return reports;
            List<StepNode> ordered = SortEnabledSteps(pipeline.Steps);
            if (ordered.Count == 0) return reports;

            using (WorkflowRuntimeState.EnterReplayScope())
            {
                foreach (string path in dwgPaths)
                {
                    WorkflowRunReport fileRep = new WorkflowRunReport();
                    if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    {
                        fileRep.Summary = "文件不存在: " + path;
                        reports.Add(fileRep);
                        continue;
                    }

                    try
                    {
                        if (progressLog != null) progressLog("正在后台处理: " + Path.GetFileName(path));
                        using (Database sideDb = new Database(false, true))
                        {
                            sideDb.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                            sideDb.CloseInput(true);

                            WorkflowExecutionContext fileCtx = CloneContextForSideDb(templateCtx, sideDb);
                            foreach (StepNode step in ordered)
                            {
                                ExecuteSingleStep(sideDb, null, null, step, fileCtx, fileRep);
                            }

                            sideDb.SaveAs(path, DwgVersion.Current);
                        }
                        fileRep.Success = true;
                        fileRep.Summary = string.Format("成功处理 {0} ({1} 步)", Path.GetFileName(path), fileRep.StepLogs.Count);
                    }
                    catch (Exception ex)
                    {
                        fileRep.Success = false;
                        fileRep.Summary = string.Format("处理失败 {0}: {1}", Path.GetFileName(path), ex.Message);
                    }

                    if (progressLog != null) progressLog(fileRep.Summary);
                    reports.Add(fileRep);
                }
            }

            return reports;
        }

        private static void ExecuteSingleStep(
            Database db,
            Document activeDocOrNull,
            Editor edOrNull,
            StepNode step,
            WorkflowExecutionContext ctx,
            WorkflowRunReport report)
        {
            switch (step.StepType)
            {
                case WorkflowStepType.XrefConvert:
                    XrefConvertResult xrRes = XrefConvertOperator.Execute(db, edOrNull, ctx.XrefOptions);
                    report.StepLogs.Add("[Xref转换] " + xrRes.Message);
                    break;

                case WorkflowStepType.SmartMirrorGlobal:
                    if (!ctx.HasAxis)
                    {
                        Point3d minPt, maxPt;
                        using (Transaction tr = db.TransactionManager.StartTransaction())
                        {
                            if (LayerMappingAdapter.TryGetModelSpaceBounds(db, tr, out minPt, out maxPt))
                            {
                                double cx = (minPt.X + maxPt.X) * 0.5;
                                ctx.AxisPt1 = new Point3d(cx, minPt.Y, 0);
                                ctx.AxisPt2 = new Point3d(cx, maxPt.Y, 0);
                                ctx.HasAxis = true;
                            }
                            tr.Commit();
                        }
                    }
                    IEnumerable<ObjectId> mirrorIds = (ctx.SelectedEntityIds != null && ctx.SelectedEntityIds.Count > 0)
                        ? (IEnumerable<ObjectId>)ctx.SelectedEntityIds
                        : CollectAllModelIds(db);

                    SmartMirrorResult smRes = SmartMirrorOperator.ExecuteGlobalMirror(
                        db, ctx.AxisPt1, ctx.AxisPt2, mirrorIds, ctx.MirrorOptions);
                    report.StepLogs.Add("[全局镜像] " + smRes.Message);
                    break;

                case WorkflowStepType.SmartMirrorLocalRooms:
                    IEnumerable<ObjectId> poolIds = (ctx.SelectedEntityIds != null && ctx.SelectedEntityIds.Count > 0)
                        ? (IEnumerable<ObjectId>)ctx.SelectedEntityIds
                        : CollectAllModelIds(db);
                    bool horiz = true;
                    string axisDir;
                    if (step.Parameters != null && step.Parameters.TryGetValue("MirrorDirection", out axisDir) &&
                        string.Equals(axisDir, "Vertical", StringComparison.OrdinalIgnoreCase))
                    {
                        horiz = false;
                    }
                    SmartMirrorResult localRes = SmartMirrorOperator.ExecuteLocalRoomMirrors(
                        db, ctx.TargetRoomIds, poolIds, horiz, ctx.MirrorOptions);
                    report.StepLogs.Add("[局部镜像] " + localRes.Message);
                    break;

                case WorkflowStepType.TopologyMatch:
                    TopologyMatchResult topoRes = TopologyMatchOperator.Execute(db, ctx.TemplateRoomIds, ctx.TargetRoomIds);
                    report.StepLogs.Add("[拓扑匹配] " + topoRes.Message);
                    if (topoRes.VariantIssues != null) report.AuditIssues.AddRange(topoRes.VariantIssues);
                    break;

                case WorkflowStepType.LayoutSync:
                    LayoutSyncResult layRes = LayoutSyncOperator.Execute(db, edOrNull, ctx.LayoutOptions);
                    report.StepLogs.Add("[布局同步] " + layRes.Message);
                    break;

                case WorkflowStepType.RuleAudit:
                    bool allowVlm = (activeDocOrNull != null && step.Parameters != null &&
                        step.Parameters.ContainsKey("UseVlm") &&
                        string.Equals(step.Parameters["UseVlm"], "true", StringComparison.OrdinalIgnoreCase));
                    RuleAuditResult auditRes = RuleAuditOperator.Execute(db, activeDocOrNull, ctx.SelectedEntityIds, allowVlm);
                    report.StepLogs.Add("[冲突审图] " + auditRes.Message);
                    if (auditRes.Issues != null) report.AuditIssues.AddRange(auditRes.Issues);
                    break;
            }
        }

        private static string BuildAndShowStepGhostPreview(
            Database db,
            StepNode step,
            WorkflowExecutionContext ctx,
            WorkflowTransientHost host)
        {
            if (db == null || host == null) return "即将执行: " + step.Name;

            if (step.StepType == WorkflowStepType.SmartMirrorGlobal && ctx.HasAxis)
            {
                Matrix3d mirrorMat = Matrix3d.Mirroring(new Line3d(ctx.AxisPt1, ctx.AxisPt2));
                Line axisVis = new Line(ctx.AxisPt1, ctx.AxisPt2);
                axisVis.Color = Color.FromColorIndex(ColorMethod.ByAci, 4); // 青色轴线预览
                host.AddPreviewEntity(axisVis, TransientDrawingMode.DirectTopmost, 128);

                int count = 0;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    IEnumerable<ObjectId> ids = (ctx.SelectedEntityIds != null && ctx.SelectedEntityIds.Count > 0)
                        ? (IEnumerable<ObjectId>)ctx.SelectedEntityIds
                        : CollectAllModelIds(db);

                    foreach (ObjectId id in ids)
                    {
                        if (count >= 250) break; // 限制幽灵预览数量，保证百万图元图纸瞬时无卡顿
                        Entity ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                        if (ent == null || ent.IsErased) continue;
                        try
                        {
                            Entity ghost = ent.Clone() as Entity;
                            if (ghost != null)
                            {
                                ghost.TransformBy(mirrorMat);
                                ghost.Color = Color.FromColorIndex(ColorMethod.ByAci, 3); // 绿色幽灵预览
                                host.AddPreviewEntity(ghost, TransientDrawingMode.Main, 128);
                                count++;
                            }
                        }
                        catch { }
                    }
                    tr.Commit();
                }

                return string.Format("步骤 [{0}] 已在图面生成 {1} 个绿色幽灵预览图形，是否确认落盘提交？", step.Name, count);
            }

            return string.Format("即将执行断点步骤 [{0}]，是否确认继续？", step.Name);
        }

        private static List<StepNode> SortEnabledSteps(List<StepNode> steps)
        {
            List<StepNode> list = new List<StepNode>();
            foreach (StepNode s in steps)
            {
                if (s != null && s.Enabled) list.Add(s);
            }
            list.Sort(delegate(StepNode a, StepNode b) { return a.Order.CompareTo(b.Order); });
            return list;
        }

        private static List<ObjectId> CollectAllModelIds(Database db)
        {
            List<ObjectId> ids = new List<ObjectId>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(db);
                BlockTableRecord msBtr = (BlockTableRecord)tr.GetObject(msId, OpenMode.ForRead);
                foreach (ObjectId id in msBtr) ids.Add(id);
                tr.Commit();
            }
            return ids;
        }

        private static WorkflowExecutionContext CloneContextForSideDb(WorkflowExecutionContext tpl, Database sideDb)
        {
            WorkflowExecutionContext c = new WorkflowExecutionContext();
            if (tpl != null)
            {
                c.HasAxis = tpl.HasAxis;
                c.AxisPt1 = tpl.AxisPt1;
                c.AxisPt2 = tpl.AxisPt2;
                c.XrefOptions = tpl.XrefOptions ?? new XrefConvertOptions();
                c.MirrorOptions = tpl.MirrorOptions ?? new SmartMirrorOptions();
                c.LayoutOptions = tpl.LayoutOptions ?? new LayoutSyncOptions();
            }
            return c;
        }
    }
}
