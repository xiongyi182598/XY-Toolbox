using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace XY_Toolbox.XrefQuickEditWorkbench
{
    /// <summary>
    /// 外部参照拾取解析结果
    /// </summary>
    public class XrefPickTarget
    {
        public ObjectId XrefBtrId;
        public ObjectId XrefRefId;
        public string XrefName;
        public string XrefFilePath;
        public Matrix3d CumulativeTransform;
        public Handle NestedEntityHandle;
        public Point3d PickedPoint;
    }

    /// <summary>
    /// 外部参照滚动备份记录（用于误操作一键回滚）
    /// </summary>
    public class XrefBackupRecord
    {
        public string XrefName;
        public string OriginalFilePath;
        public string BackupFilePath;
        public ObjectId XrefBtrId;
        public DateTime CreatedAt;
        public string ActionDescription;
    }

    /// <summary>
    /// 外部参照（XREF）无感编辑与后台静默同步引擎
    /// </summary>
    public static class XrefQuickEditService
    {
        private static readonly Stack<XrefBackupRecord> _backupStack = new Stack<XrefBackupRecord>();
        private const int MaxBackupHistory = 8;

        /// <summary>
        /// 获取当前是否处于原生在位编辑（REFEDIT）状态
        /// </summary>
        public static bool IsInRefEditMode()
        {
            try
            {
                object val = Application.GetSystemVariable("REFEDITNAME");
                return val != null && !string.IsNullOrEmpty(val.ToString().Trim());
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 获取当前正在在位编辑的参照名称
        /// </summary>
        public static string GetActiveRefEditName()
        {
            try
            {
                object val = Application.GetSystemVariable("REFEDITNAME");
                return val != null ? val.ToString().Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static int BackupCount
        {
            get { return _backupStack.Count; }
        }

        /// <summary>
        /// 强制开启 VISRETAIN=1，防止重载参照后视口冻结与覆盖设置丢失
        /// </summary>
        public static void EnsureVisRetain()
        {
            try
            {
                Application.SetSystemVariable("VISRETAIN", (short)1);
            }
            catch { }
        }

        /// <summary>
        /// 预检目标 DWG 文件写锁（含 AutoCAD .dwl / .dwl2 锁文件与系统独占写测试）
        /// </summary>
        public static bool CheckXrefWriteLock(string dwgPath, out string lockReason)
        {
            lockReason = string.Empty;
            if (string.IsNullOrEmpty(dwgPath) || !File.Exists(dwgPath))
            {
                lockReason = "找不到外部参照物理文件：\n" + (dwgPath ?? "(空路径)");
                return false;
            }

            try
            {
                FileAttributes attr = File.GetAttributes(dwgPath);
                if ((attr & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                {
                    lockReason = "外部参照文件当前为【只读】属性，无法写入：\n" + dwgPath;
                    return false;
                }
            }
            catch { }

            // 1. 检查 AutoCAD .dwl / .dwl2 锁文件（可识别其他 CAD 窗口或局域网同事占用）
            try
            {
                string dwlPath = Path.ChangeExtension(dwgPath, ".dwl");
                string dwl2Path = Path.ChangeExtension(dwgPath, ".dwl2");
                string lockerInfo = string.Empty;

                if (File.Exists(dwl2Path))
                {
                    try { lockerInfo = File.ReadAllText(dwl2Path); } catch { }
                }
                else if (File.Exists(dwlPath))
                {
                    try { lockerInfo = File.ReadAllText(dwlPath); } catch { }
                }

                if (File.Exists(dwlPath) || File.Exists(dwl2Path))
                {
                    lockReason = "检测到外部参照文件正被另一个 CAD 窗口或同事打开占用，为防止文件损坏已拦截写入！\n\n文件：" + dwgPath;
                    if (!string.IsNullOrEmpty(lockerInfo))
                    {
                        string compact = lockerInfo.Replace("\r", " ").Replace("\n", " ").Trim();
                        if (compact.Length > 120) compact = compact.Substring(0, 120) + "...";
                        lockReason += "\n占用信息：" + compact;
                    }
                    return false;
                }
            }
            catch { }

            // 2. 操作系统级文件写占用测试
            try
            {
                using (FileStream fs = File.Open(dwgPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }
            }
            catch (System.Exception ex)
            {
                lockReason = "外部参照文件被占用，无法获取独占写权限：\n" + dwgPath + "\n\n系统信息：" + ex.Message;
                return false;
            }

            return true;
        }

        /// <summary>
        /// 为外部参照文件创建滚动备份快照，用于后续一键撤回
        /// </summary>
        public static XrefBackupRecord BackupXrefFile(string xrefName, string dwgPath, ObjectId xrefBtrId, string actionDesc)
        {
            if (string.IsNullOrEmpty(dwgPath) || !File.Exists(dwgPath)) return null;

            string backupDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "XY_Toolbox",
                "XrefBackups");

            if (!Directory.Exists(backupDir))
            {
                Directory.CreateDirectory(backupDir);
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string safeName = Path.GetFileNameWithoutExtension(dwgPath);
            string backupPath = Path.Combine(backupDir, string.Format("{0}_{1}.dwg", safeName, stamp));
            File.Copy(dwgPath, backupPath, true);

            XrefBackupRecord rec = new XrefBackupRecord();
            rec.XrefName = xrefName;
            rec.OriginalFilePath = dwgPath;
            rec.BackupFilePath = backupPath;
            rec.XrefBtrId = xrefBtrId;
            rec.CreatedAt = DateTime.Now;
            rec.ActionDescription = actionDesc;
            _backupStack.Push(rec);

            // 清理超出保留上限的旧备份文件
            try
            {
                FileInfo[] allBackups = new DirectoryInfo(backupDir).GetFiles("*.dwg");
                if (allBackups.Length > MaxBackupHistory * 2)
                {
                    Array.Sort(allBackups, delegate(FileInfo a, FileInfo b) { return b.LastWriteTime.CompareTo(a.LastWriteTime); });
                    for (int i = MaxBackupHistory * 2; i < allBackups.Length; i++)
                    {
                        try { allBackups[i].Delete(); } catch { }
                    }
                }
            }
            catch { }

            return rec;
        }

        /// <summary>
        /// 解析外部参照的完整磁盘路径（兼容相对路径）
        /// </summary>
        public static string ResolveXrefFullPath(Database hostDb, BlockTableRecord xrefBtr)
        {
            if (xrefBtr == null) return string.Empty;
            string rawPath = xrefBtr.PathName;
            if (string.IsNullOrEmpty(rawPath)) return string.Empty;

            try
            {
                if (Path.IsPathRooted(rawPath) && File.Exists(rawPath))
                {
                    return Path.GetFullPath(rawPath);
                }

                if (hostDb != null && !string.IsNullOrEmpty(hostDb.Filename))
                {
                    string hostDir = Path.GetDirectoryName(hostDb.Filename);
                    if (!string.IsNullOrEmpty(hostDir))
                    {
                        string combined = Path.GetFullPath(Path.Combine(hostDir, rawPath));
                        if (File.Exists(combined)) return combined;

                        string byName = Path.Combine(hostDir, Path.GetFileName(rawPath));
                        if (File.Exists(byName)) return Path.GetFullPath(byName);
                    }
                }
            }
            catch { }

            return rawPath;
        }

        /// <summary>
        /// 穿透拾取外部参照内的图元，解析其所属 XREF 定义、路径、累计变换矩阵与实体 Handle
        /// </summary>
        public static XrefPickTarget PickNestedXrefEntity(Document doc, string promptMsg, out string errorMsg)
        {
            errorMsg = string.Empty;
            if (doc == null) return null;

            Editor ed = doc.Editor;
            Database db = doc.Database;

            PromptNestedEntityOptions pneo = new PromptNestedEntityOptions(promptMsg);
            pneo.AllowNone = false;
            PromptNestedEntityResult pner = ed.GetNestedEntity(pneo);
            if (pner.Status != PromptStatus.OK) return null;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId[] containers = pner.GetContainers();
                Entity nestedEnt = tr.GetObject(pner.ObjectId, OpenMode.ForRead) as Entity;
                if (nestedEnt == null)
                {
                    errorMsg = "未获取到有效的嵌套图元。";
                    return null;
                }

                if (containers == null || containers.Length == 0)
                {
                    errorMsg = "您点选的是当前图纸的普通图元，不属于任何外部参照（XREF）。";
                    return null;
                }

                // GetContainers 返回顺序通常为从最内层块到最外层块
                // 查找直接包含该实体的外部参照块（若嵌套多层普通块，则继续向外找首个 XREF）
                ObjectId xrefRefId = ObjectId.Null;
                ObjectId xrefBtrId = ObjectId.Null;
                string xrefName = string.Empty;
                string xrefPath = string.Empty;
                Matrix3d cumulative = Matrix3d.Identity;

                for (int i = 0; i < containers.Length; i++)
                {
                    BlockReference br = tr.GetObject(containers[i], OpenMode.ForRead) as BlockReference;
                    if (br == null) continue;

                    BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (btr != null && btr.IsFromExternalReference)
                    {
                        xrefRefId = br.ObjectId;
                        xrefBtrId = btr.ObjectId;
                        xrefName = btr.Name;
                        xrefPath = ResolveXrefFullPath(db, btr);

                        // 累计从该外参块到宿主空间的完整变换矩阵
                        for (int j = containers.Length - 1; j >= i; j--)
                        {
                            BlockReference outerBr = tr.GetObject(containers[j], OpenMode.ForRead) as BlockReference;
                            if (outerBr != null)
                            {
                                cumulative = cumulative * outerBr.BlockTransform;
                            }
                        }
                        break;
                    }
                }

                if (xrefBtrId == ObjectId.Null)
                {
                    errorMsg = "您点选的是本地普通图块，不属于外部参照（XREF）。";
                    return null;
                }

                // 若选中的图元本身还被包在参照内部的嵌套普通块里，提醒其 Handle 仍处于内部块中
                XrefPickTarget target = new XrefPickTarget();
                target.XrefBtrId = xrefBtrId;
                target.XrefRefId = xrefRefId;
                target.XrefName = xrefName;
                target.XrefFilePath = xrefPath;
                target.CumulativeTransform = cumulative;
                target.NestedEntityHandle = nestedEnt.Handle;
                target.PickedPoint = pner.PickedPoint;

                tr.Commit();
                return target;
            }
        }

        /// <summary>
        /// 若当前所在空间（模型空间或当前布局）只挂载了一个已加载的外部参照，直接返回其信息（免去多选一步）
        /// </summary>
        public static XrefPickTarget TryGetSingleLoadedXref(Database db)
        {
            if (db == null) return null;
            List<XrefPickTarget> currentSpaceList = new List<XrefPickTarget>();
            List<XrefPickTarget> allList = new List<XrefPickTarget>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                    if (btr != null && btr.IsFromExternalReference && btr.IsResolved)
                    {
                        ObjectIdCollection refIds = btr.GetBlockReferenceIds(true, false);
                        if (refIds != null && refIds.Count > 0)
                        {
                            for (int i = 0; i < refIds.Count; i++)
                            {
                                BlockReference br = tr.GetObject(refIds[i], OpenMode.ForRead) as BlockReference;
                                if (br == null) continue;

                                XrefPickTarget t = new XrefPickTarget();
                                t.XrefBtrId = btr.ObjectId;
                                t.XrefRefId = br.ObjectId;
                                t.XrefName = btr.Name;
                                t.XrefFilePath = ResolveXrefFullPath(db, btr);
                                t.CumulativeTransform = br.BlockTransform;
                                allList.Add(t);

                                if (br.OwnerId == db.CurrentSpaceId)
                                {
                                    currentSpaceList.Add(t);
                                }
                            }
                        }
                    }
                }
                tr.Commit();
            }

            if (currentSpaceList.Count == 1) return currentSpaceList[0];
            return allList.Count == 1 ? allList[0] : null;
        }

        /// <summary>
        /// 轨1-功能A：隔空推入底图（将宿主图选中的图元逆变换坐标后直接写入 XREF 原文件并重载）
        /// </summary>
        public static bool PushHostEntitiesToXref(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            Database hostDb = doc.Database;
            Editor ed = doc.Editor;

            // 1. 选择宿主图中要推入外部参照的图元
            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n[隔空推入底图] 请框选或点选要写入外部参照的图元: ";
            PromptSelectionResult psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK || psr.Value.Count == 0)
            {
                message = "已取消操作。";
                return false;
            }

            ObjectId[] selectedIds = psr.Value.GetObjectIds();

            // 2. 确定目标外部参照
            XrefPickTarget target = TryGetSingleLoadedXref(hostDb);
            if (target == null)
            {
                string pickErr;
                target = PickNestedXrefEntity(doc, "\n[隔空推入底图] 请点选目标外部参照底图上的任意图元以锁定参照文件: ", out pickErr);
                if (target == null)
                {
                    message = string.IsNullOrEmpty(pickErr) ? "未指定目标外部参照，操作已取消。" : pickErr;
                    return false;
                }
            }
            else
            {
                ed.WriteMessage(string.Format("\n[隔空推入底图] 自动锁定当前唯一外部参照: 【{0}】", target.XrefName));
            }

            // 3. 写锁预检与滚动备份
            string lockReason;
            if (!CheckXrefWriteLock(target.XrefFilePath, out lockReason))
            {
                message = lockReason;
                return false;
            }

            BackupXrefFile(target.XrefName, target.XrefFilePath, target.XrefBtrId, "隔空推入图元");

            // 4. 后台打开 XREF Side-Database，将选中图元克隆并逆变换写入
            int pushedCount = 0;
            using (DocumentLock dl = doc.LockDocument())
            {
                Matrix3d invTransform = target.CumulativeTransform.Inverse();

                // 先过滤掉外部参照自身 BlockReference（防止套娃死循环）
                ObjectIdCollection cloneIds = new ObjectIdCollection();
                using (Transaction trHost = hostDb.TransactionManager.StartTransaction())
                {
                    for (int i = 0; i < selectedIds.Length; i++)
                    {
                        Entity ent = trHost.GetObject(selectedIds[i], OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        if (ent.ObjectId == target.XrefRefId) continue;

                        BlockReference testBr = ent as BlockReference;
                        if (testBr != null)
                        {
                            BlockTableRecord testBtr = trHost.GetObject(testBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                            if (testBtr != null && testBtr.IsFromExternalReference) continue;
                        }
                        cloneIds.Add(ent.ObjectId);
                    }
                    trHost.Commit();
                }

                if (cloneIds.Count == 0)
                {
                    message = "没有可推入的有效图元（已自动跳过外部参照自身）。";
                    return false;
                }

                using (Database xrefDb = new Database(false, true))
                {
                    xrefDb.ReadDwgFile(target.XrefFilePath, FileShare.ReadWrite, true, "");
                    xrefDb.CloseInput(true);

                    ObjectId xrefMsId;
                    using (Transaction trXref = xrefDb.TransactionManager.StartTransaction())
                    {
                        BlockTable xbt = (BlockTable)trXref.GetObject(xrefDb.BlockTableId, OpenMode.ForRead);
                        xrefMsId = xbt[BlockTableRecord.ModelSpace];
                        trXref.Commit();
                    }

                    IdMapping idMap = new IdMapping();
                    hostDb.WblockCloneObjects(cloneIds, xrefMsId, idMap, DuplicateRecordCloning.Ignore, false);

                    using (Transaction trXref = xrefDb.TransactionManager.StartTransaction())
                    {
                        LayerTable xlt = (LayerTable)trXref.GetObject(xrefDb.LayerTableId, OpenMode.ForRead);

                        foreach (ObjectId srcId in cloneIds)
                        {
                            if (!idMap.Contains(srcId)) continue;
                            IdPair pair = idMap[srcId];
                            if (pair == null || !pair.IsCloned || pair.Value == ObjectId.Null) continue;

                            Entity clonedEnt = trXref.GetObject(pair.Value, OpenMode.ForWrite) as Entity;
                            if (clonedEnt == null) continue;

                            // 应用逆矩阵将坐标还原到外部参照模型空间
                            try
                            {
                                clonedEnt.TransformBy(invTransform);
                            }
                            catch { }

                            // 清理可能带有的 XrefName| 前缀图层名
                            try
                            {
                                string curLay = clonedEnt.Layer;
                                int pipeIdx = curLay.LastIndexOf('|');
                                if (pipeIdx >= 0 && pipeIdx < curLay.Length - 1)
                                {
                                    string cleanLay = curLay.Substring(pipeIdx + 1);
                                    if (xlt.Has(cleanLay))
                                    {
                                        clonedEnt.Layer = cleanLay;
                                    }
                                }
                            }
                            catch { }

                            pushedCount++;
                        }

                        trXref.Commit();
                    }

                    xrefDb.SaveAs(target.XrefFilePath, DwgVersion.Current);
                }

                // 5. 写盘成功后，删除宿主图中的已推入图元
                if (pushedCount > 0)
                {
                    using (Transaction trDel = hostDb.TransactionManager.StartTransaction())
                    {
                        foreach (ObjectId id in cloneIds)
                        {
                            if (id.IsValid && !id.IsErased)
                            {
                                Entity ent = trDel.GetObject(id, OpenMode.ForWrite) as Entity;
                                if (ent != null) ent.Erase();
                            }
                        }
                        trDel.Commit();
                    }
                }

                // 6. 开启 VISRETAIN=1 并静默重载外部参照（保留已有视口图层设置）
                EnsureVisRetain();
                ObjectIdCollection reloadIds = new ObjectIdCollection();
                reloadIds.Add(target.XrefBtrId);
                hostDb.ReloadXrefs(reloadIds);
            }

            ForceRefreshXrefDisplay(doc, true);
            message = string.Format("成功将 {0} 个图元无感写入外部参照【{1}】并重载刷新！", pushedCount, target.XrefName);
            ed.WriteMessage("\n★ [XY工具箱] " + message);
            return true;
        }

        /// <summary>
        /// 轨1-功能B：隔空穿透删除底图图元（支持连续点选多个外参图元，一次性静默写回并重载）
        /// </summary>
        public static bool DeleteEntitiesFromXref(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            Database hostDb = doc.Database;
            Editor ed = doc.Editor;

            // 连续收集用户点选的外参图元 Handle（按参照文件分组，一次写盘最流畅）
            Dictionary<string, List<Handle>> handlesByPath = new Dictionary<string, List<Handle>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, XrefPickTarget> targetMetaByPath = new Dictionary<string, XrefPickTarget>(StringComparer.OrdinalIgnoreCase);

            int pickedTotal = 0;
            while (true)
            {
                string prompt = pickedTotal == 0
                    ? "\n[穿透删底图] 请点选外部参照中要删除的图元 (ESC或右键结束并同步): "
                    : string.Format("\n[穿透删底图] 已标记 {0} 个待删图元，继续点选或按回车/ESC确认同步删除: ", pickedTotal);

                string pickErr;
                XrefPickTarget pick = PickNestedXrefEntity(doc, prompt, out pickErr);
                if (pick == null)
                {
                    if (!string.IsNullOrEmpty(pickErr))
                    {
                        ed.WriteMessage("\n[提示] " + pickErr);
                        continue;
                    }
                    break;
                }

                if (!handlesByPath.ContainsKey(pick.XrefFilePath))
                {
                    handlesByPath[pick.XrefFilePath] = new List<Handle>();
                    targetMetaByPath[pick.XrefFilePath] = pick;
                }
                if (!handlesByPath[pick.XrefFilePath].Contains(pick.NestedEntityHandle))
                {
                    handlesByPath[pick.XrefFilePath].Add(pick.NestedEntityHandle);
                    pickedTotal++;
                    ed.WriteMessage(string.Format(" -> 已标记待删: 参照【{0}】Handle={1}", pick.XrefName, pick.NestedEntityHandle.ToString()));
                }
            }

            if (pickedTotal == 0)
            {
                message = "未标记任何待删除的底图图元。";
                return false;
            }

            int totalDeleted = 0;
            ObjectIdCollection reloadBtrIds = new ObjectIdCollection();

            using (DocumentLock dl = doc.LockDocument())
            {
                foreach (KeyValuePair<string, List<Handle>> kv in handlesByPath)
                {
                    string filePath = kv.Key;
                    XrefPickTarget meta = targetMetaByPath[filePath];

                    string lockReason;
                    if (!CheckXrefWriteLock(filePath, out lockReason))
                    {
                        message = lockReason;
                        return false;
                    }

                    BackupXrefFile(meta.XrefName, filePath, meta.XrefBtrId, string.Format("穿透删除 {0} 个图元", kv.Value.Count));

                    int fileDeleted = 0;
                    using (Database xrefDb = new Database(false, true))
                    {
                        xrefDb.ReadDwgFile(filePath, FileShare.ReadWrite, true, "");
                        xrefDb.CloseInput(true);

                        using (Transaction trXref = xrefDb.TransactionManager.StartTransaction())
                        {
                            for (int i = 0; i < kv.Value.Count; i++)
                            {
                                ObjectId id;
                                if (xrefDb.TryGetObjectId(kv.Value[i], out id) && id.IsValid && !id.IsErased)
                                {
                                    Entity ent = trXref.GetObject(id, OpenMode.ForWrite) as Entity;
                                    if (ent != null)
                                    {
                                        ent.Erase();
                                        fileDeleted++;
                                    }
                                }
                            }
                            trXref.Commit();
                        }

                        if (fileDeleted > 0)
                        {
                            xrefDb.SaveAs(filePath, DwgVersion.Current);
                            totalDeleted += fileDeleted;
                            if (!reloadBtrIds.Contains(meta.XrefBtrId))
                            {
                                reloadBtrIds.Add(meta.XrefBtrId);
                            }
                        }
                    }
                }

                if (reloadBtrIds.Count > 0)
                {
                    EnsureVisRetain();
                    hostDb.ReloadXrefs(reloadBtrIds);
                }
            }

            ForceRefreshXrefDisplay(doc, true);
            message = string.Format("已无感从外部参照原文件删除 {0} 个图元并重载刷新！", totalDeleted);
            ed.WriteMessage("\n★ [XY工具箱] " + message);
            return true;
        }

        /// <summary>
        /// 撤销最近一次后台静默写回操作（从滚动备份恢复源 DWG 并重载）
        /// </summary>
        public static bool RestoreLastXrefBackup(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;
            if (_backupStack.Count == 0)
            {
                message = "当前会话暂无可撤回的外部参照同步记录。";
                return false;
            }

            XrefBackupRecord rec = _backupStack.Peek();
            if (!File.Exists(rec.BackupFilePath))
            {
                _backupStack.Pop();
                message = "备份快照文件已丢失，无法撤回。";
                return false;
            }

            string lockReason;
            if (!CheckXrefWriteLock(rec.OriginalFilePath, out lockReason))
            {
                message = lockReason;
                return false;
            }

            using (DocumentLock dl = doc.LockDocument())
            {
                File.Copy(rec.BackupFilePath, rec.OriginalFilePath, true);
                EnsureVisRetain();

                if (rec.XrefBtrId != ObjectId.Null && rec.XrefBtrId.IsValid && !rec.XrefBtrId.IsErased)
                {
                    ObjectIdCollection reloadIds = new ObjectIdCollection();
                    reloadIds.Add(rec.XrefBtrId);
                    doc.Database.ReloadXrefs(reloadIds);
                }
            }

            _backupStack.Pop();
            ForceRefreshXrefDisplay(doc, true);
            message = string.Format("已将参照【{0}】还原至【{1}】前的快照并重载！", rec.XrefName, rec.ActionDescription);
            doc.Editor.WriteMessage("\n★ [XY工具箱] " + message);
            return true;
        }

        /// <summary>
        /// 轨2：一键无弹窗进出原生在位编辑（已进入则静默保存退出；未进入则跳过弹窗直接进入）
        /// </summary>
        public static bool ToggleSilentRefEdit(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            if (IsInRefEditMode())
            {
                EnsureVisRetain();
                string activeName = GetActiveRefEditName();
                doc.SendStringToExecute("_.-REFCLOSE _S ", true, false, false);
                message = string.Format("已触发静默保存并退出外部参照【{0}】编辑模式！", activeName);
                return true;
            }

            // 未进入编辑模式：引导点选外参后无弹窗静默进入
            Editor ed = doc.Editor;
            PromptEntityOptions peo = new PromptEntityOptions("\n[无感编辑参照] 请点击要编辑的外部参照底图: ");
            peo.AllowNone = false;
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK)
            {
                message = "已取消进入编辑。";
                return false;
            }

            string xrefName = string.Empty;
            string xrefPath = string.Empty;
            ObjectId xrefBtrId = ObjectId.Null;

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                BlockReference br = tr.GetObject(per.ObjectId, OpenMode.ForRead) as BlockReference;
                if (br != null)
                {
                    BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (btr != null && btr.IsFromExternalReference)
                    {
                        xrefBtrId = btr.ObjectId;
                        xrefName = btr.Name;
                        xrefPath = ResolveXrefFullPath(doc.Database, btr);
                    }
                }
                tr.Commit();
            }

            if (xrefBtrId == ObjectId.Null)
            {
                message = "您点击的不是外部参照（XREF），请点击外部参照底图！";
                return false;
            }

            string lockReason;
            if (!CheckXrefWriteLock(xrefPath, out lockReason))
            {
                message = lockReason;
                return false;
            }

            BackupXrefFile(xrefName, xrefPath, xrefBtrId, "无感进入在位编辑");

            // 利用点选坐标发送无弹窗命令行版本 _.-REFEDIT (确定所有嵌套对象并锁定工作集外图元)
            Point3d pt = per.PickedPoint;
            string cmd = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "_.-REFEDIT {0:F4},{1:F4} _O _A _Y ",
                pt.X, pt.Y);
            doc.SendStringToExecute(cmd, true, false, false);
            message = string.Format("正在无弹窗进入外部参照【{0}】编辑模式（如因镜像/非等比缩放被 CAD 拒绝，请改用「推入底图」或「穿透删底图」）。", xrefName);
            return true;
        }

        /// <summary>
        /// 静默放弃当前在位编辑（不保存退出）
        /// </summary>
        public static bool DiscardSilentRefEdit(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;
            if (!IsInRefEditMode())
            {
                message = "当前未处于在位编辑参照模式。";
                return false;
            }

            doc.SendStringToExecute("_.-REFCLOSE _D _Y ", true, false, false);
            message = "已发送静默放弃参照编辑指令。";
            return true;
        }

        /// <summary>
        /// 重载外部参照后，自动将本地原图层的视口冻结与覆盖样式同步给对应的 XREF / $0$ 前缀层，免去再点视口面板
        /// </summary>
        public static void AutoSyncViewportXrefLayersIfAny(Database db, Editor ed)
        {
            if (db == null) return;
            try
            {
                int pairedCount = 0;
                int vpFreezeSyncCount = 0;
                int vpOverrideSyncCount = 0;
                int globalSyncCount = 0;
                global::XY_Toolbox.ViewportLayerManager.SyncXrefPrefixedLayers(
                    db,
                    ed,
                    out pairedCount,
                    out vpFreezeSyncCount,
                    out vpOverrideSyncCount,
                    out globalSyncCount);

                if (ed != null && pairedCount > 0 && (vpFreezeSyncCount > 0 || vpOverrideSyncCount > 0))
                {
                    ed.WriteMessage(string.Format(
                        "\n[自动同步视口] 已自动对齐 {0} 对 XREF 图层（视口冻结 {1} 处、样式覆盖 {2} 处）。",
                        pairedCount, vpFreezeSyncCount, vpOverrideSyncCount));
                }
            }
            catch { }
        }

        /// <summary>
        /// 强制刷新外部参照图形显示缓存，避免 ReloadXrefs 后出现黑屏需手动敲 RE
        /// </summary>
        public static void ForceRefreshXrefDisplay(Document doc, bool queueRegenAllCommand)
        {
            if (doc == null) return;
            try
            {
                doc.Editor.Regen();
                doc.Editor.UpdateScreen();
            }
            catch { }

            if (queueRegenAllCommand)
            {
                try
                {
                    doc.SendStringToExecute("_.REGENALL ", true, false, false);
                }
                catch { }
            }
        }

        /// <summary>
        /// 通过 AutoCAD 原生文档命令队列重载指定外部参照并重生成，避免在 WinForms 上下文调用 ReloadXrefs 导致黑屏
        /// </summary>
        public static void QueueXrefReloadAndRegen(Document doc, string xrefName)
        {
            if (doc == null) return;
            try
            {
                string cmd = !string.IsNullOrEmpty(xrefName)
                    ? string.Format("_.-XREF _R \"{0}\" _.REGENALL ", xrefName)
                    : "_.-XREF _R * _.REGENALL ";
                doc.SendStringToExecute(cmd, true, false, false);
            }
            catch { }
        }

        /// <summary>
        /// 获取当前外部参照淡显度（XDWGFADECTL，范围 -90~90，<=0 表示无淡显即 100% 亮度）
        /// </summary>
        public static int GetXrefFadeControl()
        {
            try
            {
                object val = Application.GetSystemVariable("XDWGFADECTL");
                if (val != null)
                {
                    return Convert.ToInt32(val);
                }
            }
            catch { }
            return 50;
        }

        /// <summary>
        /// 获取当前外部参照直观亮度百分比（10%~100%）
        /// </summary>
        public static int GetXrefBrightnessPercent()
        {
            int fade = GetXrefFadeControl();
            if (fade <= 0) return 100;
            if (fade > 90) fade = 90;
            return 100 - fade;
        }

        /// <summary>
        /// 设置外部参照淡显度（XDWGFADECTL），并刷新视口显示
        /// </summary>
        public static bool SetXrefFadeControl(Document doc, int fadeValue, out string message)
        {
            message = string.Empty;
            if (fadeValue < -90) fadeValue = -90;
            if (fadeValue > 90) fadeValue = 90;

            try
            {
                Application.SetSystemVariable("XDWGFADECTL", (short)fadeValue);
                if (doc != null)
                {
                    try { doc.Editor.UpdateScreen(); } catch { }
                    try { Application.UpdateScreen(); } catch { }
                }
                int brightness = fadeValue <= 0 ? 100 : (100 - fadeValue);
                message = string.Format("参照亮度已调整为 {0}%（XDWGFADECTL={1}）。", brightness, fadeValue);
                return true;
            }
            catch (System.Exception ex)
            {
                message = "调整参照亮度失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 在常用参照亮度档位间循环切换：100%(原色) -> 70%(微淡) -> 50%(适中) -> 30%(较暗) -> 15%(极暗)
        /// </summary>
        public static bool CycleXrefBrightness(Document doc, out string message)
        {
            int currentFade = GetXrefFadeControl();
            int currentBrightness = currentFade <= 0 ? 100 : (100 - currentFade);

            int nextFade;
            if (currentBrightness >= 95) nextFade = 30;       // 70% 亮度
            else if (currentBrightness >= 65) nextFade = 50;  // 50% 亮度
            else if (currentBrightness >= 45) nextFade = 70;  // 30% 亮度
            else if (currentBrightness >= 25) nextFade = 85;  // 15% 亮度
            else nextFade = 0;                                // 100% 原色

            return SetXrefFadeControl(doc, nextFade, out message);
        }

        /// <summary>
        /// 统计当前图纸中已解析与未解析的外部参照数量
        /// </summary>
        public static void GetXrefSummary(Database db, out int resolvedCount, out int unresolvedCount)
        {
            resolvedCount = 0;
            unresolvedCount = 0;
            if (db == null) return;

            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId btrId in bt)
                    {
                        BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                        if (btr != null && btr.IsFromExternalReference && !btr.IsDependent)
                        {
                            if (btr.IsResolved) resolvedCount++;
                            else unresolvedCount++;
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
        }

        /// <summary>
        /// 一键解绑（绑定为内部块）当前图纸中的所有已解析外部参照
        /// </summary>
        public static bool BindAllXrefs(Document doc, bool insertMode, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            Database db = doc.Database;
            if (XrefProxyEditEngine.HasActiveProxySession(db))
            {
                message = "当前有正在解开编辑的外部参照，请先点击「保存还原」或「放弃还原」后再解绑参照。";
                return false;
            }

            ObjectIdCollection resolvedIds = new ObjectIdCollection();
            List<string> resolvedNames = new List<string>();
            List<string> unresolvedNames = new List<string>();

            try
            {
                using (DocumentLock dl = doc.LockDocument())
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        foreach (ObjectId btrId in bt)
                        {
                            BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                            if (btr != null && btr.IsFromExternalReference && !btr.IsDependent)
                            {
                                if (btr.IsResolved)
                                {
                                    resolvedIds.Add(btrId);
                                    resolvedNames.Add(btr.Name);
                                }
                                else
                                {
                                    unresolvedNames.Add(btr.Name);
                                }
                            }
                        }
                        tr.Commit();
                    }

                    if (resolvedIds.Count == 0)
                    {
                        if (unresolvedNames.Count > 0)
                        {
                            message = string.Format("检测到 {0} 个未加载/路径丢失的外部参照（{1}），无法解绑。",
                                unresolvedNames.Count, string.Join("、", unresolvedNames.ToArray()));
                        }
                        else
                        {
                            message = "当前图纸中没有外部参照需要解绑。";
                        }
                        return false;
                    }

                    db.BindXrefs(resolvedIds, insertMode);
                    ForceRefreshXrefDisplay(doc, true);
                }

                string modeText = insertMode ? "插入模式（无前缀）" : "绑定模式（保留前缀）";
                if (unresolvedNames.Count > 0)
                {
                    message = string.Format("已成功解绑 {0} 个外部参照（{1}）。\n另有 {2} 个未加载/丢失参照被跳过：{3}",
                        resolvedNames.Count, modeText, unresolvedNames.Count, string.Join("、", unresolvedNames.ToArray()));
                }
                else
                {
                    message = string.Format("已一键解绑全部 {0} 个外部参照（{1}）。\n如需撤销可按 Ctrl+Z。",
                        resolvedNames.Count, modeText);
                }
                return true;
            }
            catch (System.Exception ex)
            {
                message = "解绑外部参照失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 一键将当前图纸中的所有外部参照路径转换为相对路径（基于当前图纸所在目录）
        /// </summary>
        public static bool ConvertAllXrefsToRelativePath(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            Database db = doc.Database;
            if (XrefProxyEditEngine.HasActiveProxySession(db))
            {
                message = "当前有正在解开编辑的外部参照，请先点击「保存还原」或「放弃还原」后再设置相对路径。";
                return false;
            }

            string hostFile = db.Filename;
            if (string.IsNullOrEmpty(hostFile) || !Path.IsPathRooted(hostFile) || !File.Exists(hostFile))
            {
                message = "当前图纸尚未保存到本地磁盘，无法计算相对路径。\n请先按 Ctrl+S 保存当前图纸后再试。";
                return false;
            }

            string hostDir = Path.GetDirectoryName(Path.GetFullPath(hostFile));
            if (string.IsNullOrEmpty(hostDir))
            {
                message = "无法获取当前图纸所在目录。";
                return false;
            }

            int totalXrefs = 0;
            int updatedCount = 0;
            int alreadyRelCount = 0;
            List<string> crossDriveNames = new List<string>();
            List<string> unresolvedNames = new List<string>();

            try
            {
                using (DocumentLock dl = doc.LockDocument())
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId btrId in bt)
                    {
                        BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                        if (btr == null || !btr.IsFromExternalReference || btr.IsDependent) continue;

                        totalXrefs++;
                        string rawPath = btr.PathName ?? string.Empty;
                        string fullTargetPath = ResolveXrefFullPath(btr, rawPath, hostDir);

                        if (string.IsNullOrEmpty(fullTargetPath))
                        {
                            unresolvedNames.Add(btr.Name);
                            continue;
                        }

                        string relPath;
                        if (!TryComputeRelativePath(hostDir, fullTargetPath, out relPath))
                        {
                            crossDriveNames.Add(btr.Name);
                            continue;
                        }

                        string normalizedRaw = rawPath.Replace('/', '\\').Trim();
                        if (string.Equals(normalizedRaw, relPath, StringComparison.OrdinalIgnoreCase))
                        {
                            alreadyRelCount++;
                            continue;
                        }

                        btr.UpgradeOpen();
                        btr.PathName = relPath;
                        updatedCount++;
                    }
                    tr.Commit();
                }

                if (totalXrefs == 0)
                {
                    message = "当前图纸中没有外部参照。";
                    return false;
                }

                if (updatedCount > 0)
                {
                    ForceRefreshXrefDisplay(doc, false);
                }

                List<string> parts = new List<string>();
                if (updatedCount > 0)
                {
                    parts.Add(string.Format("已成功将 {0} 个外部参照设为相对路径。", updatedCount));
                }
                if (alreadyRelCount > 0)
                {
                    parts.Add(string.Format("{0} 个参照原本已是相对路径。", alreadyRelCount));
                }
                if (crossDriveNames.Count > 0)
                {
                    parts.Add(string.Format("{0} 个参照与当前图纸不在同一盘符，无法设为相对路径：{1}",
                        crossDriveNames.Count, string.Join("、", crossDriveNames.ToArray())));
                }
                if (unresolvedNames.Count > 0)
                {
                    parts.Add(string.Format("{0} 个参照路径丢失且未解析，已跳过：{1}",
                        unresolvedNames.Count, string.Join("、", unresolvedNames.ToArray())));
                }
                if (updatedCount > 0)
                {
                    parts.Add("提示：请按 Ctrl+S 保存图纸以持久化路径修改。");
                }

                message = string.Join("\n", parts.ToArray());
                return updatedCount > 0 || alreadyRelCount > 0;
            }
            catch (System.Exception ex)
            {
                message = "设置相对路径失败：" + ex.Message;
                return false;
            }
        }

        private static string ResolveXrefFullPath(BlockTableRecord btr, string rawPath, string hostDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(rawPath))
                {
                    if (Path.IsPathRooted(rawPath))
                    {
                        return Path.GetFullPath(rawPath);
                    }
                    string combined = Path.GetFullPath(Path.Combine(hostDir, rawPath));
                    if (File.Exists(combined)) return combined;
                }

                Database xrefDb = btr.GetXrefDatabase(false);
                if (xrefDb != null && !string.IsNullOrEmpty(xrefDb.Filename) && Path.IsPathRooted(xrefDb.Filename))
                {
                    return Path.GetFullPath(xrefDb.Filename);
                }

                if (!string.IsNullOrEmpty(rawPath) && !Path.IsPathRooted(rawPath))
                {
                    return Path.GetFullPath(Path.Combine(hostDir, rawPath));
                }
            }
            catch { }
            return string.Empty;
        }

        private static bool TryComputeRelativePath(string baseDir, string targetFilePath, out string relativePath)
        {
            relativePath = string.Empty;
            if (string.IsNullOrEmpty(baseDir) || string.IsNullOrEmpty(targetFilePath)) return false;

            string fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullTarget = Path.GetFullPath(targetFilePath);

            string rootBase = Path.GetPathRoot(fullBase);
            string rootTarget = Path.GetPathRoot(fullTarget);
            if (!string.Equals(rootBase, rootTarget, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string[] baseParts = fullBase.Split(new char[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            string[] targetParts = fullTarget.Split(new char[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

            int common = 0;
            int minLen = Math.Min(baseParts.Length, targetParts.Length);
            while (common < minLen && string.Equals(baseParts[common], targetParts[common], StringComparison.OrdinalIgnoreCase))
            {
                common++;
            }

            if (common == 0) return false;

            List<string> relSegments = new List<string>();
            int upCount = baseParts.Length - common;
            if (upCount == 0)
            {
                relSegments.Add(".");
            }
            else
            {
                for (int i = 0; i < upCount; i++)
                {
                    relSegments.Add("..");
                }
            }

            for (int i = common; i < targetParts.Length; i++)
            {
                relSegments.Add(targetParts[i]);
            }

            relativePath = string.Join("\\", relSegments.ToArray());
            return true;
        }

        private class XrefInstanceScanTarget
        {
            public ObjectId XrefBtrId;
            public string XrefName;
            public string XrefFilePath;
            public Matrix3d BlockTransform;
        }

        /// <summary>
        /// 框选删除外部参照底图内的二级普通块（自动支持左→右窗选包容、右→左交叉碰撞，免疫墙线与文字，支持撤回）
        /// </summary>
        public static bool DeleteNestedBlocksInBoxFromXref(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            Database hostDb = doc.Database;
            Editor ed = doc.Editor;

            if (XrefProxyEditEngine.HasActiveProxySession(hostDb))
            {
                message = "当前有正在解开编辑的外部参照，请先直接用 CAD 删除或点击「保存还原」后再使用框删二级块。";
                return false;
            }

            PromptPointOptions ppo1 = new PromptPointOptions("\n[框删底图二级块] 请指定框选第一角点: ");
            PromptPointResult ppr1 = ed.GetPoint(ppo1);
            if (ppr1.Status != PromptStatus.OK)
            {
                message = "已取消操作。";
                return false;
            }

            PromptCornerOptions pco = new PromptCornerOptions("\n[框删底图二级块] 请指定对角点 (左→右窗选包容 / 右→左交叉碰撞): ", ppr1.Value);
            PromptPointResult ppr2 = ed.GetCorner(pco);
            if (ppr2.Status != PromptStatus.OK)
            {
                message = "已取消操作。";
                return false;
            }

            bool isWindow = (ppr2.Value.X >= ppr1.Value.X);
            Matrix3d ucs = ed.CurrentUserCoordinateSystem;
            Point3d wp1 = ppr1.Value.TransformBy(ucs);
            Point3d wp2 = ppr2.Value.TransformBy(ucs);

            double boxMinX = Math.Min(wp1.X, wp2.X);
            double boxMaxX = Math.Max(wp1.X, wp2.X);
            double boxMinY = Math.Min(wp1.Y, wp2.Y);
            double boxMaxY = Math.Max(wp1.Y, wp2.Y);

            List<XrefInstanceScanTarget> candidateXrefs = new List<XrefInstanceScanTarget>();
            using (Transaction trHost = hostDb.TransactionManager.StartTransaction())
            {
                BlockTableRecord curSpace = (BlockTableRecord)trHost.GetObject(hostDb.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId eid in curSpace)
                {
                    BlockReference br = trHost.GetObject(eid, OpenMode.ForRead) as BlockReference;
                    if (br == null || br.IsErased) continue;

                    BlockTableRecord btr = trHost.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (btr == null || !btr.IsFromExternalReference || !btr.IsResolved) continue;

                    // 粗筛外部参照整体包围盒是否与选框相交
                    try
                    {
                        Extents3d ext = br.GeometricExtents;
                        if (ext.MaxPoint.X < boxMinX || ext.MinPoint.X > boxMaxX ||
                            ext.MaxPoint.Y < boxMinY || ext.MinPoint.Y > boxMaxY)
                        {
                            continue;
                        }
                    }
                    catch { }

                    Database xdb = btr.GetXrefDatabase(false);
                    string xPath = (xdb != null && !string.IsNullOrEmpty(xdb.Filename)) ? xdb.Filename : btr.PathName;
                    if (string.IsNullOrEmpty(xPath)) continue;
                    if (!Path.IsPathRooted(xPath) && !string.IsNullOrEmpty(hostDb.Filename) && Path.IsPathRooted(hostDb.Filename))
                    {
                        try { xPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(hostDb.Filename), xPath)); } catch { }
                    }
                    if (!File.Exists(xPath)) continue;

                    candidateXrefs.Add(new XrefInstanceScanTarget
                    {
                        XrefBtrId = br.BlockTableRecord,
                        XrefName = btr.Name,
                        XrefFilePath = xPath,
                        BlockTransform = br.BlockTransform
                    });
                }
                trHost.Commit();
            }

            if (candidateXrefs.Count == 0)
            {
                message = "框选范围内未检测到已加载的外部参照。";
                return false;
            }

            // 按源 DWG 路径分组（支持同一底图被多个参照实例引用）
            Dictionary<string, List<XrefInstanceScanTarget>> byPath = new Dictionary<string, List<XrefInstanceScanTarget>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidateXrefs.Count; i++)
            {
                XrefInstanceScanTarget item = candidateXrefs[i];
                if (!byPath.ContainsKey(item.XrefFilePath))
                {
                    byPath[item.XrefFilePath] = new List<XrefInstanceScanTarget>();
                }
                byPath[item.XrefFilePath].Add(item);
            }

            int totalDeleted = 0;
            ObjectIdCollection reloadBtrIds = new ObjectIdCollection();
            List<string> detailList = new List<string>();

            using (DocumentLock dl = doc.LockDocument())
            {
                foreach (KeyValuePair<string, List<XrefInstanceScanTarget>> kv in byPath)
                {
                    string filePath = kv.Key;
                    List<XrefInstanceScanTarget> instances = kv.Value;
                    XrefInstanceScanTarget firstMeta = instances[0];

                    List<ObjectId> hitIds = new List<ObjectId>();
                    HashSet<ObjectId> hitSet = new HashSet<ObjectId>();

                    using (Database xrefDb = new Database(false, true))
                    {
                        xrefDb.ReadDwgFile(filePath, FileShare.ReadWrite, true, "");
                        xrefDb.CloseInput(true);

                        using (Transaction trX = xrefDb.TransactionManager.StartTransaction())
                        {
                            BlockTable xbt = (BlockTable)trX.GetObject(xrefDb.BlockTableId, OpenMode.ForRead);
                            BlockTableRecord xMs = (BlockTableRecord)trX.GetObject(xbt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                            foreach (ObjectId subId in xMs)
                            {
                                BlockReference subBr = trX.GetObject(subId, OpenMode.ForRead) as BlockReference;
                                if (subBr == null || subBr.IsErased) continue;

                                BlockTableRecord subBtr = trX.GetObject(subBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                                if (subBtr == null || subBtr.IsFromExternalReference) continue;

                                // 跳过源图中关闭或冻结图层的二级块
                                try
                                {
                                    LayerTableRecord subLtr = trX.GetObject(subBr.LayerId, OpenMode.ForRead) as LayerTableRecord;
                                    if (subLtr != null && (subLtr.IsOff || subLtr.IsFrozen)) continue;
                                }
                                catch { }

                                Extents3d localExt;
                                try { localExt = subBr.GeometricExtents; }
                                catch { continue; }

                                bool hit = false;
                                for (int k = 0; k < instances.Count; k++)
                                {
                                    Matrix3d mat = instances[k].BlockTransform;
                                    Point3d[] corners = new Point3d[]
                                    {
                                        new Point3d(localExt.MinPoint.X, localExt.MinPoint.Y, localExt.MinPoint.Z).TransformBy(mat),
                                        new Point3d(localExt.MaxPoint.X, localExt.MinPoint.Y, localExt.MinPoint.Z).TransformBy(mat),
                                        new Point3d(localExt.MaxPoint.X, localExt.MaxPoint.Y, localExt.MinPoint.Z).TransformBy(mat),
                                        new Point3d(localExt.MinPoint.X, localExt.MaxPoint.Y, localExt.MinPoint.Z).TransformBy(mat)
                                    };

                                    double wMinX = double.MaxValue, wMaxX = double.MinValue;
                                    double wMinY = double.MaxValue, wMaxY = double.MinValue;
                                    for (int c = 0; c < corners.Length; c++)
                                    {
                                        if (corners[c].X < wMinX) wMinX = corners[c].X;
                                        if (corners[c].X > wMaxX) wMaxX = corners[c].X;
                                        if (corners[c].Y < wMinY) wMinY = corners[c].Y;
                                        if (corners[c].Y > wMaxY) wMaxY = corners[c].Y;
                                    }

                                    if (isWindow)
                                    {
                                        if (wMinX >= boxMinX && wMaxX <= boxMaxX && wMinY >= boxMinY && wMaxY <= boxMaxY)
                                        {
                                            hit = true;
                                            break;
                                        }
                                    }
                                    else
                                    {
                                        if (wMaxX >= boxMinX && wMinX <= boxMaxX && wMaxY >= boxMinY && wMinY <= boxMaxY)
                                        {
                                            hit = true;
                                            break;
                                        }
                                    }
                                }

                                if (hit && hitSet.Add(subId))
                                {
                                    hitIds.Add(subId);
                                }
                            }
                            trX.Commit();
                        }

                        if (hitIds.Count == 0) continue;

                        string lockReason;
                        if (!CheckXrefWriteLock(filePath, out lockReason))
                        {
                            message = lockReason;
                            return false;
                        }

                        BackupXrefFile(firstMeta.XrefName, filePath, firstMeta.XrefBtrId, string.Format("框删 {0} 个二级块", hitIds.Count));

                        int fileDeleted = 0;
                        using (Transaction trDel = xrefDb.TransactionManager.StartTransaction())
                        {
                            List<ObjectId> unlockedLayers = new List<ObjectId>();
                            for (int i = 0; i < hitIds.Count; i++)
                            {
                                Entity delEnt = trDel.GetObject(hitIds[i], OpenMode.ForRead) as Entity;
                                if (delEnt == null || delEnt.IsErased) continue;
                                try
                                {
                                    LayerTableRecord ltr = trDel.GetObject(delEnt.LayerId, OpenMode.ForRead) as LayerTableRecord;
                                    if (ltr != null && ltr.IsLocked)
                                    {
                                        ltr.UpgradeOpen();
                                        ltr.IsLocked = false;
                                        unlockedLayers.Add(ltr.ObjectId);
                                    }
                                }
                                catch { }

                                delEnt.UpgradeOpen();
                                delEnt.Erase();
                                fileDeleted++;
                            }

                            for (int i = 0; i < unlockedLayers.Count; i++)
                            {
                                try
                                {
                                    LayerTableRecord ltr = trDel.GetObject(unlockedLayers[i], OpenMode.ForWrite) as LayerTableRecord;
                                    if (ltr != null) ltr.IsLocked = true;
                                }
                                catch { }
                            }
                            trDel.Commit();
                        }

                        if (fileDeleted > 0)
                        {
                            xrefDb.SaveAs(filePath, DwgVersion.Current);
                            totalDeleted += fileDeleted;
                            detailList.Add(string.Format("【{0}】{1} 个", firstMeta.XrefName, fileDeleted));
                            if (!reloadBtrIds.Contains(firstMeta.XrefBtrId))
                            {
                                reloadBtrIds.Add(firstMeta.XrefBtrId);
                            }
                        }
                    }
                }

                if (reloadBtrIds.Count > 0)
                {
                    EnsureVisRetain();
                    hostDb.ReloadXrefs(reloadBtrIds);
                }
            }

            if (totalDeleted == 0)
            {
                message = string.Format("框选范围内未找到符合条件的底图二级块（模式：{0}）。", isWindow ? "窗选包容" : "交叉碰撞");
                return false;
            }

            ForceRefreshXrefDisplay(doc, true);
            message = string.Format("已从底图框选删除 {0} 个二级块（{1}，模式：{2}）！\n如需恢复可点击「撤回上次(XCH)」。",
                totalDeleted, string.Join("、", detailList.ToArray()), isWindow ? "窗选" : "交叉选");
            ed.WriteMessage("\n★ [XY工具箱] " + message.Replace("\n", " "));
            return true;
        }
    }
}
