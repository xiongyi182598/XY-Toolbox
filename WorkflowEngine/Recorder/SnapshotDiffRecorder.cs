using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using XY_Deepening_Toolbox.WorkflowEngine.Models;

namespace XY_Deepening_Toolbox.WorkflowEngine.Recorder
{
    /// <summary>
    /// 3.5 逆向快照提取器 (T0 / T1 Diff-to-Workflow)：
    /// 不录制鼠标废操作，改造前后提取图元相对所属房间包围盒的归一化坐标 (u, v) 与状态指纹，
    /// 自动比对差异并生成可回放、可编辑的 WorkflowPipeline（.workflow.json）
    /// </summary>
    public static class SnapshotDiffRecorder
    {
        private class RoomBox
        {
            public string Key;
            public Extents3d Bounds;
        }

        public static SemanticSnapshot CaptureSnapshot(Database db, IEnumerable<ObjectId> scopeIds)
        {
            SemanticSnapshot snap = new SemanticSnapshot();
            if (db == null) return snap;
            snap.DrawingName = db.Filename ?? "";

            HashSet<ObjectId> filterSet = null;
            if (scopeIds != null)
            {
                filterSet = new HashSet<ObjectId>();
                foreach (ObjectId sid in scopeIds)
                {
                    if (!sid.IsNull && sid.IsValid && !sid.IsErased) filterSet.Add(sid);
                }
                if (filterSet.Count == 0) filterSet = null;
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                // 收集外部参照名称
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead, false) as BlockTableRecord;
                    if (btr != null && btr.IsFromExternalReference)
                    {
                        snap.XrefNames.Add(btr.Name ?? "");
                    }
                }

                ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(db);
                BlockTableRecord msBtr = (BlockTableRecord)tr.GetObject(msId, OpenMode.ForRead);

                List<RoomBox> rooms = new List<RoomBox>();
                List<Entity> candidates = new List<Entity>();

                foreach (ObjectId id in msBtr)
                {
                    Entity ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    snap.Layers.Add(ent.Layer ?? "");

                    Curve curve = ent as Curve;
                    if (curve != null && curve.Closed)
                    {
                        try
                        {
                            if (curve.Area > 1e5)
                            {
                                rooms.Add(new RoomBox
                                {
                                    Key = ent.Handle.ToString(),
                                    Bounds = curve.GeometricExtents
                                });
                            }
                        }
                        catch { }
                    }

                    if (filterSet == null || filterSet.Contains(id))
                    {
                        candidates.Add(ent);
                    }
                }

                foreach (Entity ent in candidates)
                {
                    Extents3d ext;
                    try { ext = ent.GeometricExtents; }
                    catch { continue; }

                    Point3d center = new Point3d(
                        (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                        (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                        0);

                    string roomKey = "GLOBAL";
                    double u = 0;
                    double v = 0;
                    foreach (RoomBox rb in rooms)
                    {
                        if (center.X >= rb.Bounds.MinPoint.X && center.X <= rb.Bounds.MaxPoint.X &&
                            center.Y >= rb.Bounds.MinPoint.Y && center.Y <= rb.Bounds.MaxPoint.Y)
                        {
                            roomKey = rb.Key;
                            double w = Math.Max(rb.Bounds.MaxPoint.X - rb.Bounds.MinPoint.X, 1.0);
                            double h = Math.Max(rb.Bounds.MaxPoint.Y - rb.Bounds.MinPoint.Y, 1.0);
                            u = (center.X - rb.Bounds.MinPoint.X) / w;
                            v = (center.Y - rb.Bounds.MinPoint.Y) / h;
                            break;
                        }
                    }

                    string blockName = "";
                    double rot = 0;
                    bool isMirrored = false;
                    BlockReference br = ent as BlockReference;
                    if (br != null)
                    {
                        blockName = br.Name ?? "";
                        rot = br.Rotation;
                        isMirrored = (br.ScaleFactors.X * br.ScaleFactors.Y < 0);
                    }
                    else if (ent is DBText)
                    {
                        rot = ((DBText)ent).Rotation;
                    }
                    else if (ent is MText)
                    {
                        rot = ((MText)ent).Rotation;
                    }

                    string hHex = ent.Handle.ToString();
                    snap.Entities[hHex] = new SemanticEntitySnapshot
                    {
                        HandleHex = hHex,
                        EntityType = ent.GetType().Name,
                        Layer = ent.Layer ?? "",
                        BlockName = blockName,
                        RoomKey = roomKey,
                        NormU = u,
                        NormV = v,
                        CenterX = center.X,
                        CenterY = center.Y,
                        Rotation = rot,
                        IsMirroredScale = isMirrored
                    };
                }

                tr.Commit();
            }

            return snap;
        }

        public static WorkflowPipeline BuildPipelineFromDiff(SemanticSnapshot t0, SemanticSnapshot t1, Database db)
        {
            WorkflowPipeline pipeline = new WorkflowPipeline
            {
                Name = "逆向提取工作流 (" + DateTime.Now.ToString("HH:mm") + ")",
                Description = "由 T0/T1 语义快照差分自动提取生成"
            };

            if (t0 == null || t1 == null) return pipeline;

            int order = 1;

            // 1. 检测是否新挂载了外部参照 (XrefConvert)
            int newXrefCount = 0;
            foreach (string xr in t1.XrefNames)
            {
                if (!t0.XrefNames.Contains(xr)) newXrefCount++;
            }
            if (newXrefCount > 0)
            {
                StepNode xrefStep = new StepNode
                {
                    Order = order++,
                    Name = "1. 底图图层剥离转 Xref",
                    StepType = WorkflowStepType.XrefConvert,
                    Enabled = true,
                    PauseForPreview = false
                };
                pipeline.Steps.Add(xrefStep);
            }

            // 2. 分析共有句柄图元的镜像、旋转与房间内归一化坐标位移
            int mirroredCount = 0;
            int localRoomMoved = 0;
            int globalShifted = 0;
            double sumDx = 0;
            double sumDy = 0;

            foreach (KeyValuePair<string, SemanticEntitySnapshot> kv in t1.Entities)
            {
                SemanticEntitySnapshot s0;
                if (!t0.Entities.TryGetValue(kv.Key, out s0)) continue;
                SemanticEntitySnapshot s1 = kv.Value;

                bool mirChanged = (s0.IsMirroredScale != s1.IsMirroredScale);
                double dRot = Math.Abs(s1.Rotation - s0.Rotation);
                double dCenter = Math.Sqrt(Math.Pow(s1.CenterX - s0.CenterX, 2) + Math.Pow(s1.CenterY - s0.CenterY, 2));

                if (mirChanged || (dRot > 2.8 && dRot < 3.5))
                {
                    mirroredCount++;
                }

                if (dCenter > 10.0)
                {
                    globalShifted++;
                    sumDx += (s1.CenterX - s0.CenterX);
                    sumDy += (s1.CenterY - s0.CenterY);

                    if (!string.Equals(s0.RoomKey, "GLOBAL", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(s0.RoomKey, s1.RoomKey, StringComparison.OrdinalIgnoreCase))
                    {
                        double du = Math.Abs(s1.NormU - s0.NormU);
                        double dv = Math.Abs(s1.NormV - s0.NormV);
                        if (du > 0.05 || dv > 0.05) localRoomMoved++;
                    }
                }
            }

            if (mirroredCount > 0)
            {
                StepNode mirStep = new StepNode
                {
                    Order = order++,
                    Name = string.Format("2. 智能镜像与防反字 (检测到 {0} 处翻转)", mirroredCount),
                    StepType = WorkflowStepType.SmartMirrorGlobal,
                    Enabled = true,
                    PauseForPreview = true
                };
                pipeline.Steps.Add(mirStep);
            }

            if (localRoomMoved > 0)
            {
                StepNode topoStep = new StepNode
                {
                    Order = order++,
                    Name = string.Format("3. 房间约束定位/拓扑对齐 (检测到 {0} 处移位)", localRoomMoved),
                    StepType = WorkflowStepType.TopologyMatch,
                    Enabled = true,
                    PauseForPreview = true
                };
                pipeline.Steps.Add(topoStep);
            }

            // 3. 检测是否包含布局空间 -> 自动追加布局同步
            if (db != null)
            {
                bool hasLayout = false;
                try
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        DBDictionary ld = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                        foreach (DBDictionaryEntry entry in ld)
                        {
                            if (!string.Equals(entry.Key, "Model", StringComparison.OrdinalIgnoreCase))
                            {
                                hasLayout = true;
                                break;
                            }
                        }
                        tr.Commit();
                    }
                }
                catch { }

                if (hasLayout)
                {
                    pipeline.Steps.Add(new StepNode
                    {
                        Order = order++,
                        Name = "4. 模型与布局空间视口/图签同步",
                        StepType = WorkflowStepType.LayoutSync,
                        Enabled = true,
                        PauseForPreview = false
                    });
                }
            }

            pipeline.Steps.Add(new StepNode
            {
                Order = order++,
                Name = "5. 冲突审图与红云线检查",
                StepType = WorkflowStepType.RuleAudit,
                Enabled = true,
                PauseForPreview = false
            });

            return pipeline;
        }
    }
}
