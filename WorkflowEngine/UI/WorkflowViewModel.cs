using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using LayerMappingWorkbench.Models;
using LayerMappingWorkbench.Services;
using XY_Deepening_Toolbox.WorkflowEngine.Adapters;
using XY_Deepening_Toolbox.WorkflowEngine.Engine;
using XY_Deepening_Toolbox.WorkflowEngine.Models;
using XY_Deepening_Toolbox.WorkflowEngine.Recorder;

namespace XY_Deepening_Toolbox.WorkflowEngine.UI
{
    public enum MirrorDirectionMode
    {
        SameDirection = 0,
        MirrorLeftRight = 1,
        MirrorTopBottom = 2
    }

    public enum WorkflowScopeMode
    {
        FullDrawing = 0,
        ManualSelection = 1
    }

    /// <summary>
    /// 翻图工作流工作台状态与业务协调 ViewModel（严格保持与 UI 解耦与 C# 5 兼容）
    /// </summary>
    public class WorkflowViewModel
    {
        public WorkflowPipeline CurrentPipeline { get; set; }
        public WorkflowExecutionContext Context { get; set; }
        public MirrorDirectionMode MirrorMode { get; set; }
        public WorkflowScopeMode ScopeMode { get; set; }
        public SemanticSnapshot SnapshotT0 { get; set; }
        public List<AuditIssue> AuditIssues { get; private set; }

        public WorkflowViewModel()
        {
            CurrentPipeline = WorkflowPipeline.CreateDefaultTemplate();
            Context = new WorkflowExecutionContext();
            MirrorMode = MirrorDirectionMode.MirrorLeftRight;
            ScopeMode = WorkflowScopeMode.FullDrawing;
            AuditIssues = new List<AuditIssue>();
        }

        public static string GetWorkflowStorageDir()
        {
            string dir = Path.Combine(XY_Deepening_Toolbox.Commands.GetApplicationDirectory(), "workflows");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        public List<string> ListSavedWorkflowFiles()
        {
            List<string> list = new List<string>();
            try
            {
                string dir = GetWorkflowStorageDir();
                foreach (string f in Directory.GetFiles(dir, "*.workflow.json"))
                {
                    list.Add(f);
                }
            }
            catch { }
            return list;
        }

        public void LoadPresetByIndex(int index)
        {
            if (index == 0)
            {
                CurrentPipeline = WorkflowPipeline.CreateDefaultTemplate();
                return;
            }
            if (index == 1)
            {
                WorkflowPipeline p = new WorkflowPipeline { Name = "底图剥离 Xref 预处理" };
                p.Steps.Add(new StepNode { Order = 1, Name = "1. 建筑底图剥离转 Xref", StepType = WorkflowStepType.XrefConvert, Enabled = true, PauseForPreview = false });
                p.Steps.Add(new StepNode { Order = 2, Name = "2. 冲突审图与红云线标记", StepType = WorkflowStepType.RuleAudit, Enabled = false, PauseForPreview = false });
                CurrentPipeline = p;
                return;
            }
            if (index == 2)
            {
                WorkflowPipeline p = new WorkflowPipeline { Name = "纯镜像翻图 + 布局视口同步" };
                p.Steps.Add(new StepNode { Order = 1, Name = "1. 智能镜像与防反字", StepType = WorkflowStepType.SmartMirrorGlobal, Enabled = true, PauseForPreview = true });
                p.Steps.Add(new StepNode { Order = 2, Name = "2. 模型与布局空间同步", StepType = WorkflowStepType.LayoutSync, Enabled = true, PauseForPreview = false });
                p.Steps.Add(new StepNode { Order = 3, Name = "3. 冲突审图与红云线标记", StepType = WorkflowStepType.RuleAudit, Enabled = true, PauseForPreview = false });
                CurrentPipeline = p;
                return;
            }
            WorkflowPipeline auditOnly = new WorkflowPipeline { Name = "仅施工图冲突体检审图" };
            auditOnly.Steps.Add(new StepNode { Order = 1, Name = "1. 冲突审图与红云线标记", StepType = WorkflowStepType.RuleAudit, Enabled = true, PauseForPreview = false });
            CurrentPipeline = auditOnly;
        }

        public void MoveStep(int index, int delta)
        {
            if (CurrentPipeline == null || CurrentPipeline.Steps == null) return;
            int target = index + delta;
            if (index < 0 || index >= CurrentPipeline.Steps.Count || target < 0 || target >= CurrentPipeline.Steps.Count) return;

            StepNode item = CurrentPipeline.Steps[index];
            CurrentPipeline.Steps.RemoveAt(index);
            CurrentPipeline.Steps.Insert(target, item);
            for (int i = 0; i < CurrentPipeline.Steps.Count; i++)
            {
                CurrentPipeline.Steps[i].Order = i + 1;
            }
        }

        public void SyncContextBeforeRun(Database db)
        {
            if (Context == null) Context = new WorkflowExecutionContext();
            if (CurrentPipeline == null || CurrentPipeline.Steps == null) return;

            // 根据界面镜像方向同步开启/关闭全局镜像步骤与计算默认中心轴
            bool needMirror = (MirrorMode != MirrorDirectionMode.SameDirection);
            foreach (StepNode s in CurrentPipeline.Steps)
            {
                if (s.StepType == WorkflowStepType.SmartMirrorGlobal)
                {
                    if (!needMirror) s.Enabled = false;
                }
            }

            if (needMirror && !Context.HasAxis && db != null)
            {
                Point3d minPt, maxPt;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (LayerMappingAdapter.TryGetModelSpaceBounds(db, tr, out minPt, out maxPt))
                    {
                        double cx = (minPt.X + maxPt.X) * 0.5;
                        double cy = (minPt.Y + maxPt.Y) * 0.5;
                        if (MirrorMode == MirrorDirectionMode.MirrorLeftRight)
                        {
                            Context.AxisPt1 = new Point3d(cx, minPt.Y, 0);
                            Context.AxisPt2 = new Point3d(cx, maxPt.Y, 0);
                        }
                        else
                        {
                            Context.AxisPt1 = new Point3d(minPt.X, cy, 0);
                            Context.AxisPt2 = new Point3d(maxPt.X, cy, 0);
                        }
                        Context.HasAxis = true;
                    }
                    tr.Commit();
                }
            }

            if (ScopeMode == WorkflowScopeMode.FullDrawing)
            {
                Context.SelectedEntityIds.Clear();
            }
        }

        public void CaptureT0(Database db)
        {
            IEnumerable<ObjectId> scope = (ScopeMode == WorkflowScopeMode.ManualSelection && Context.SelectedEntityIds.Count > 0)
                ? (IEnumerable<ObjectId>)Context.SelectedEntityIds
                : null;
            SnapshotT0 = SnapshotDiffRecorder.CaptureSnapshot(db, scope);
        }

        public bool ExtractPipelineFromT1(Database db, out string message)
        {
            if (SnapshotT0 == null)
            {
                message = "请先点击「📸 采集改造前 T0」，完成手动翻图示范后再提取 T1 差异。";
                return false;
            }
            IEnumerable<ObjectId> scope = (ScopeMode == WorkflowScopeMode.ManualSelection && Context.SelectedEntityIds.Count > 0)
                ? (IEnumerable<ObjectId>)Context.SelectedEntityIds
                : null;
            SemanticSnapshot t1 = SnapshotDiffRecorder.CaptureSnapshot(db, scope);
            WorkflowPipeline extracted = SnapshotDiffRecorder.BuildPipelineFromDiff(SnapshotT0, t1, db);
            if (extracted == null || extracted.Steps.Count == 0)
            {
                message = "未检测到足够的改造前后差异，请确认已完成示范操作。";
                return false;
            }
            CurrentPipeline = extracted;
            message = string.Format("成功提取 {0} 个自动化工作流步骤！", extracted.Steps.Count);
            return true;
        }

        public void UpdateAuditIssues(IEnumerable<AuditIssue> issues)
        {
            AuditIssues.Clear();
            if (issues != null) AuditIssues.AddRange(issues);
        }

        /// <summary>
        /// 尝试从 VLM 文本建议中解析出简单平移动作（如“向左移动 150”），并经确认后安全落盘执行
        /// </summary>
        public bool TryApplySuggestedShift(Document doc, AuditIssue issue, out string resultMsg)
        {
            resultMsg = "";
            if (doc == null || issue == null || string.IsNullOrEmpty(issue.EntityHandle))
            {
                resultMsg = "缺少目标图元句柄，无法应用位移。";
                return false;
            }

            Vector3d shift;
            if (!TryParseDirectionalShift(issue.VlmSuggestion, out shift))
            {
                resultMsg = "AI 建议中未包含明确的方向+毫米距离（例如“向左移 150mm”），请双击定位后手动微调。";
                return false;
            }

            long hVal;
            if (!long.TryParse(issue.EntityHandle, System.Globalization.NumberStyles.HexNumber, null, out hVal))
            {
                resultMsg = "无效的图元句柄: " + issue.EntityHandle;
                return false;
            }

            using (doc.LockDocument())
            using (WorkflowRuntimeState.EnterReplayScope())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                Handle h = new Handle(hVal);
                ObjectId oid;
                if (!doc.Database.TryGetObjectId(h, out oid) || oid.IsNull || oid.IsErased)
                {
                    resultMsg = "未在当前图中找到目标实体。";
                    return false;
                }
                Entity ent = tr.GetObject(oid, OpenMode.ForWrite, false) as Entity;
                if (ent == null || ent.IsErased)
                {
                    resultMsg = "目标实体不可写或已删除。";
                    return false;
                }
                ent.TransformBy(Matrix3d.Displacement(shift));
                tr.Commit();
            }

            try { doc.Editor.UpdateScreen(); } catch { }
            resultMsg = string.Format("已按建议偏移 ({0:0.#}, {1:0.#}) mm。", shift.X, shift.Y);
            return true;
        }

        private static bool TryParseDirectionalShift(string text, out Vector3d shift)
        {
            shift = new Vector3d(0, 0, 0);
            if (string.IsNullOrEmpty(text)) return false;

            Match mNum = Regex.Match(text, @"(\d+(\.\d+)?)\s*(mm|毫米)?", RegexOptions.IgnoreCase);
            if (!mNum.Success) return false;
            double dist;
            if (!double.TryParse(mNum.Groups[1].Value, out dist) || dist <= 0 || dist > 5000) return false;

            if (text.Contains("左")) { shift = new Vector3d(-dist, 0, 0); return true; }
            if (text.Contains("右")) { shift = new Vector3d(dist, 0, 0); return true; }
            if (text.Contains("上")) { shift = new Vector3d(0, dist, 0); return true; }
            if (text.Contains("下")) { shift = new Vector3d(0, -dist, 0); return true; }
            return false;
        }

        public static bool ApplyAiLayerMappingsToCsv(Database db, Dictionary<string, string> mappings)
        {
            if (db == null || mappings == null || mappings.Count == 0) return false;
            Dictionary<string, LayerMapRule> existing = LayerMappingAdapter.LoadActiveRuleMap(db);
            foreach (KeyValuePair<string, string> kv in mappings)
            {
                if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrEmpty(kv.Value)) continue;
                existing[kv.Key] = new LayerMapRule(kv.Key, kv.Value, true);
            }
            return LayerMappingAdapter.SaveRulesToDefaultCsv(db, existing.Values);
        }
    }
}
