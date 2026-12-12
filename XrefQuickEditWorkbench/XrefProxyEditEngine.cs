using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace XY_Toolbox.XrefQuickEditWorkbench
{
    /// <summary>
    /// 持久化保存在宿主图字典中的外部参照代理会话信息（支持崩溃/重开恢复）
    /// </summary>
    public class XrefProxySession
    {
        public string XrefRefHandle { get; set; }
        public string OwnerSpaceHandle { get; set; }
        public string XrefName { get; set; }
        public string XrefFilePath { get; set; }
        public double[] MatrixValues { get; set; }
        public List<string> BaseLayerNames { get; set; }
        public List<string> OriginalHandles { get; set; }
        public long PostUnpackMaxHandle { get; set; }
        public DateTime StartedAt { get; set; }

        public XrefProxySession()
        {
            MatrixValues = new double[16];
            BaseLayerNames = new List<string>();
            OriginalHandles = new List<string>();
        }

        public Matrix3d ToMatrix3d()
        {
            if (MatrixValues == null || MatrixValues.Length != 16) return Matrix3d.Identity;
            return new Matrix3d(MatrixValues);
        }

        public void FromMatrix3d(Matrix3d mat)
        {
            MatrixValues = mat.ToArray();
        }
    }

    /// <summary>
    /// 外部参照透明解包代理引擎：彻底摆脱 REFEDIT 限制，像普通图元一样自由编辑并在同步/保存时差分回写
    /// </summary>
    public static class XrefProxyEditEngine
    {
        public const string ProxyRegAppName = "XY_XREF_PROXY_V1";
        private const string DictKey = "XY_XREF_PROXY_SESSIONS";

        private static bool _saveHookAttached = false;
        public static bool AutoSyncOnSave = false;
        public static bool IncludeAllNewEntitiesInSession = true;
        private static bool _isSyncingNow = false;
        public static string LastSyncSummary = string.Empty;

        /// <summary>
        /// 确保文档保存监听已挂载（Ctrl+S 自动触发同步并收拢）
        /// </summary>
        public static void EnsureSaveHookAttached()
        {
            if (_saveHookAttached) return;
            try
            {
                Application.DocumentManager.DocumentCreated += delegate(object sender, DocumentCollectionEventArgs e)
                {
                    if (e != null && e.Document != null)
                    {
                        AttachDocumentSaveHook(e.Document);
                    }
                };
                foreach (Document doc in Application.DocumentManager)
                {
                    AttachDocumentSaveHook(doc);
                }
                _saveHookAttached = true;
            }
            catch { }
        }

        private static readonly HashSet<IntPtr> _hookedDocs = new HashSet<IntPtr>();

        public static void AttachDocumentSaveHook(Document doc)
        {
            if (doc == null) return;
            try
            {
                IntPtr key = doc.UnmanagedObject;
                if (_hookedDocs.Contains(key)) return;
                doc.CommandWillStart += OnDocumentCommandWillStart;
                doc.CommandEnded += OnDocumentCommandEnded;
                _hookedDocs.Add(key);
            }
            catch { }
        }

        private static void OnDocumentCommandWillStart(object sender, CommandEventArgs e)
        {
            if (_isSyncingNow) return;
            if (e == null || string.IsNullOrEmpty(e.GlobalCommandName)) return;

            string cmd = e.GlobalCommandName.ToUpperInvariant();
            if (cmd != "QSAVE" && cmd != "SAVE") return;

            Document doc = sender as Document;
            if (doc == null) return;

            List<XrefProxySession> sessions = LoadSessions(doc.Database);
            if (sessions == null || sessions.Count == 0) return;

            if (!AutoSyncOnSave)
            {
                doc.Editor.WriteMessage("\n[外参快改] 提示：当前底图仍处于解开状态，改完后请点击面板上的「保存还原 (XTB)」写回底图。");
            }
        }

        private static void OnDocumentCommandEnded(object sender, CommandEventArgs e)
        {
            if (!AutoSyncOnSave || _isSyncingNow) return;
            if (e == null || string.IsNullOrEmpty(e.GlobalCommandName)) return;

            string cmd = e.GlobalCommandName.ToUpperInvariant();
            if (cmd != "QSAVE" && cmd != "SAVE") return;

            Document doc = sender as Document;
            if (doc == null) return;

            List<XrefProxySession> sessions = LoadSessions(doc.Database);
            if (sessions == null || sessions.Count == 0) return;

            _isSyncingNow = true;
            try
            {
                string msg;
                bool ok = CommitAndCollapseAll(doc, out msg);
                if (!string.IsNullOrEmpty(msg))
                {
                    doc.Editor.WriteMessage("\n[Ctrl+S 外参自动同步] " + msg);
                }
                if (!ok)
                {
                    doc.Editor.WriteMessage("\n[警告] 外部参照自动回写未完成，请手动点击「保存还原 (XTB)」。");
                }
            }
            finally
            {
                _isSyncingNow = false;
            }
        }

        /// <summary>
        /// 判断当前图纸是否存在正在展开的无感代理会话
        /// </summary>
        public static bool HasActiveProxySession(Database db)
        {
            List<XrefProxySession> list = LoadSessions(db);
            return list != null && list.Count > 0;
        }

        /// <summary>
        /// 获取当前图纸活跃代理会话快照（供渲染淡显服务同步状态）
        /// </summary>
        public static List<XrefProxySession> GetActiveSessionsSnapshot(Database db)
        {
            return LoadSessions(db);
        }

        /// <summary>
        /// 快速判断图元是否带有代理展开 XData 标记（用于渲染层 O(1) 过滤）
        /// </summary>
        public static bool HasProxyXDataFast(Entity ent)
        {
            if (ent == null) return false;
            try
            {
                using (ResultBuffer rb = ent.GetXDataForApplication(ProxyRegAppName))
                {
                    return rb != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static List<XrefProxySession> LoadSessions(Database db)
        {
            List<XrefProxySession> result = new List<XrefProxySession>();
            if (db == null) return result;

            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                    if (nod.Contains(DictKey))
                    {
                        Xrecord xrec = tr.GetObject(nod.GetAt(DictKey), OpenMode.ForRead) as Xrecord;
                        if (xrec != null && xrec.Data != null)
                        {
                            TypedValue[] vals = xrec.Data.AsArray();
                            if (vals != null && vals.Length > 0)
                            {
                                StringBuilder sb = new StringBuilder();
                                for (int i = 0; i < vals.Length; i++)
                                {
                                    if (vals[i].Value != null)
                                    {
                                        sb.Append(vals[i].Value.ToString());
                                    }
                                }
                                string json = sb.ToString();
                                if (!string.IsNullOrEmpty(json))
                                {
                                    JavaScriptSerializer ser = new JavaScriptSerializer();
                                    ser.MaxJsonLength = int.MaxValue;
                                    List<XrefProxySession> parsed = ser.Deserialize<List<XrefProxySession>>(json);
                                    if (parsed != null) result = parsed;
                                }
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }

            return result;
        }

        private static void SaveSessions(Database db, List<XrefProxySession> sessions)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
                if (sessions == null || sessions.Count == 0)
                {
                    if (nod.Contains(DictKey))
                    {
                        ObjectId oldId = nod.GetAt(DictKey);
                        nod.Remove(DictKey);
                        DBObject oldObj = tr.GetObject(oldId, OpenMode.ForWrite);
                        if (oldObj != null) oldObj.Erase();
                    }
                }
                else
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    ser.MaxJsonLength = int.MaxValue;
                    string json = ser.Serialize(sessions);

                    Xrecord xrec;
                    if (nod.Contains(DictKey))
                    {
                        xrec = (Xrecord)tr.GetObject(nod.GetAt(DictKey), OpenMode.ForWrite);
                    }
                    else
                    {
                        xrec = new Xrecord();
                        nod.SetAt(DictKey, xrec);
                        tr.AddNewlyCreatedDBObject(xrec, true);
                    }
                    // AutoCAD Xrecord 单个 DxfCode.Text 字符串有长度上限，必须按安全长度分片写入
                    const int chunkSize = 200;
                    List<TypedValue> tvList = new List<TypedValue>();
                    int offset = 0;
                    while (offset < json.Length)
                    {
                        int len = Math.Min(chunkSize, json.Length - offset);
                        if (offset + len < json.Length && char.IsHighSurrogate(json[offset + len - 1]))
                        {
                            len--;
                        }
                        if (len <= 0) len = 1;
                        tvList.Add(new TypedValue((int)DxfCode.Text, json.Substring(offset, len)));
                        offset += len;
                    }
                    xrec.Data = new ResultBuffer(tvList.ToArray());
                }
                tr.Commit();
            }
        }

        private static void EnsureRegApp(Database db, Transaction tr)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(ProxyRegAppName))
            {
                rat.UpgradeOpen();
                RegAppTableRecord rec = new RegAppTableRecord();
                rec.Name = ProxyRegAppName;
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }
        }

        /// <summary>
        /// 计算实体的几何与属性轻量指纹（覆盖位置、尺寸、文字、块姿态、线宽等，确保任何修改都能准确识别）
        /// </summary>
        private static string ComputeEntityFingerprint(Entity ent)
        {
            if (ent == null) return string.Empty;
            string minStr = "0,0,0";
            string maxStr = "0,0,0";
            bool needExtents = !(ent is Line || ent is Polyline || ent is DBText || ent is MText || ent is BlockReference || ent is Circle || ent is Arc);
            if (needExtents)
            {
                try
                {
                    Extents3d ext = ent.GeometricExtents;
                    minStr = string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3},{2:F3}", ext.MinPoint.X, ext.MinPoint.Y, ext.MinPoint.Z);
                    maxStr = string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3},{2:F3}", ext.MaxPoint.X, ext.MaxPoint.Y, ext.MaxPoint.Z);
                }
                catch { }
            }

            string layer = ent.Layer ?? string.Empty;
            int pipe = layer.LastIndexOf('|');
            if (pipe >= 0 && pipe < layer.Length - 1) layer = layer.Substring(pipe + 1);

            string lt = string.Empty;
            try { lt = ent.Linetype ?? string.Empty; } catch { }

            string extra = string.Empty;
            try
            {
                if (ent is Line)
                {
                    Line l = (Line)ent;
                    extra = string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3}->{2:F3},{3:F3}", l.StartPoint.X, l.StartPoint.Y, l.EndPoint.X, l.EndPoint.Y);
                }
                else if (ent is Polyline)
                {
                    Polyline pl = (Polyline)ent;
                    string pStart = pl.NumberOfVertices > 0 ? string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3}", pl.StartPoint.X, pl.StartPoint.Y) : "0,0";
                    string pEnd = pl.NumberOfVertices > 0 ? string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3}", pl.EndPoint.X, pl.EndPoint.Y) : "0,0";
                    extra = string.Format(CultureInfo.InvariantCulture, "V{0}|L{1:F3}|C{2}|{3}->{4}", pl.NumberOfVertices, pl.Length, pl.Closed ? 1 : 0, pStart, pEnd);
                }
                else if (ent is DBText)
                {
                    DBText t = (DBText)ent;
                    extra = string.Format(CultureInfo.InvariantCulture, "T:{0}|{1:F3},{2:F3}|R{3:F4}|H{4:F2}", t.TextString, t.Position.X, t.Position.Y, t.Rotation, t.Height);
                }
                else if (ent is MText)
                {
                    MText mt = (MText)ent;
                    extra = string.Format(CultureInfo.InvariantCulture, "M:{0}|{1:F3},{2:F3}|R{3:F4}|H{4:F2}", mt.Contents, mt.Location.X, mt.Location.Y, mt.Rotation, mt.TextHeight);
                }
                else if (ent is BlockReference)
                {
                    BlockReference br = (BlockReference)ent;
                    string defDigest = ComputeBlockDefinitionDigest(br);
                    extra = string.Format(CultureInfo.InvariantCulture, "B:{0}|{1:F3},{2:F3}|R{3:F4}|S{4:F3},{5:F3}|{6}", br.Name, br.Position.X, br.Position.Y, br.Rotation, br.ScaleFactors.X, br.ScaleFactors.Y, defDigest);
                }
                else if (ent is Circle)
                {
                    Circle c = (Circle)ent;
                    extra = string.Format(CultureInfo.InvariantCulture, "C:{0:F3},{1:F3}|R{2:F3}", c.Center.X, c.Center.Y, c.Radius);
                }
                else if (ent is Arc)
                {
                    Arc a = (Arc)ent;
                    extra = string.Format(CultureInfo.InvariantCulture, "A:{0:F3},{1:F3}|R{2:F3}|{3:F4}-{4:F4}", a.Center.X, a.Center.Y, a.Radius, a.StartAngle, a.EndAngle);
                }
                else if (ent is Hatch)
                {
                    Hatch h = (Hatch)ent;
                    extra = string.Format(CultureInfo.InvariantCulture, "H:{0}|{1:F2}", h.PatternName, h.Area);
                }
                else if (ent is Dimension)
                {
                    Dimension d = (Dimension)ent;
                    extra = string.Format(CultureInfo.InvariantCulture, "D:{0}|{1:F3}", d.DimensionText, d.Measurement);
                }
            }
            catch { }

            string rawFp = string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}",
                ent.GetType().Name,
                layer,
                ent.ColorIndex,
                lt,
                (int)ent.LineWeight,
                minStr,
                maxStr,
                extra);
            return rawFp.Length > 120 ? ComputeShortHash(rawFp) : rawFp;
        }

        private static string ComputeBlockDefinitionDigest(BlockReference br)
        {
            if (br == null || br.Database == null || br.BlockTableRecord == ObjectId.Null) return string.Empty;
            try
            {
                Transaction tr = br.Database.TransactionManager.TopTransaction;
                if (tr == null) return string.Empty;

                BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead, false) as BlockTableRecord;
                if (btr == null || btr.IsFromExternalReference || btr.IsLayout) return string.Empty;

                StringBuilder sb = new StringBuilder();
                int subCount = 0;
                foreach (ObjectId subId in btr)
                {
                    if (subId.IsNull || subId.IsErased) continue;
                    Entity sub = tr.GetObject(subId, OpenMode.ForRead, false) as Entity;
                    if (sub == null || sub.IsErased) continue;

                    subCount++;
                    sb.Append(sub.GetType().Name).Append(':').Append(sub.ColorIndex).Append(':');
                    if (sub is Line)
                    {
                        Line l = (Line)sub;
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0:F2},{1:F2}->{2:F2},{3:F2};", l.StartPoint.X, l.StartPoint.Y, l.EndPoint.X, l.EndPoint.Y);
                    }
                    else if (sub is Polyline)
                    {
                        Polyline pl = (Polyline)sub;
                        sb.AppendFormat(CultureInfo.InvariantCulture, "V{0}|L{1:F2};", pl.NumberOfVertices, pl.Length);
                    }
                    else if (sub is Circle)
                    {
                        Circle c = (Circle)sub;
                        sb.AppendFormat(CultureInfo.InvariantCulture, "C{0:F2},{1:F2}|R{2:F2};", c.Center.X, c.Center.Y, c.Radius);
                    }
                    else if (sub is DBText)
                    {
                        DBText t = (DBText)sub;
                        sb.AppendFormat(CultureInfo.InvariantCulture, "T{0}|{1:F2},{2:F2};", t.TextString, t.Position.X, t.Position.Y);
                    }
                    else if (sub is MText)
                    {
                        MText mt = (MText)sub;
                        sb.AppendFormat(CultureInfo.InvariantCulture, "M{0}|{1:F2},{2:F2};", mt.Contents, mt.Location.X, mt.Location.Y);
                    }
                    else
                    {
                        sb.Append(';');
                    }
                }
                sb.Insert(0, subCount.ToString(CultureInfo.InvariantCulture) + "#");
                return ComputeShortHash(sb.ToString());
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ComputeShortHash(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                StringBuilder sb = new StringBuilder(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++)
                {
                    sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }

        private static string SafeXDataString(string val, int maxLen)
        {
            if (string.IsNullOrEmpty(val)) return string.Empty;
            if (val.Length <= maxLen) return val;
            return "SHA256:" + ComputeShortHash(val);
        }

        private static bool IsSameXrefPath(string storedPath, string sessionPath)
        {
            if (string.IsNullOrEmpty(storedPath) || string.IsNullOrEmpty(sessionPath)) return false;
            if (storedPath.StartsWith("SHA256:", StringComparison.Ordinal))
            {
                return string.Equals(storedPath, "SHA256:" + ComputeShortHash(sessionPath.ToLowerInvariant()), StringComparison.Ordinal);
            }
            return storedPath.Equals(sessionPath, StringComparison.OrdinalIgnoreCase);
        }

        private static void WriteProxyXData(Entity ent, string xrefName, string xrefPath, string originHandle, string fingerprint)
        {
            string safePath = (!string.IsNullOrEmpty(xrefPath) && xrefPath.Length > 200)
                ? ("SHA256:" + ComputeShortHash(xrefPath.ToLowerInvariant()))
                : (xrefPath ?? string.Empty);

            ResultBuffer rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, ProxyRegAppName),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, SafeXDataString(xrefName, 200)),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, safePath),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, SafeXDataString(originHandle, 100)),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, SafeXDataString(fingerprint, 200))
            );
            ent.XData = rb;
        }

        private static bool TryReadProxyXData(Entity ent, out string xrefName, out string xrefPath, out string originHandle, out string fingerprint)
        {
            xrefName = string.Empty;
            xrefPath = string.Empty;
            originHandle = string.Empty;
            fingerprint = string.Empty;
            if (ent == null) return false;

            ResultBuffer rb = ent.GetXDataForApplication(ProxyRegAppName);
            if (rb == null) return false;

            TypedValue[] arr = rb.AsArray();
            if (arr == null || arr.Length < 1) return false;

            xrefName = (arr.Length > 1 && arr[1].Value != null) ? arr[1].Value.ToString() : string.Empty;
            xrefPath = (arr.Length > 2 && arr[2].Value != null) ? arr[2].Value.ToString() : string.Empty;
            originHandle = (arr.Length > 3 && arr[3].Value != null) ? arr[3].Value.ToString() : string.Empty;
            fingerprint = (arr.Length > 4 && arr[4].Value != null) ? arr[4].Value.ToString() : string.Empty;
            return true;
        }

        private static Handle ParseHandle(string hexStr)
        {
            long val = Convert.ToInt64(hexStr, 16);
            return new Handle(val);
        }

        /// <summary>
        /// 若实体所在图层被锁定，先临时解锁并记录以便后续恢复，避免 eOnLockedLayer 异常
        /// </summary>
        private static void UnlockEntityLayerIfNeeded(Transaction tr, Entity ent, List<ObjectId> unlockedLayerIds)
        {
            if (ent == null || unlockedLayerIds == null) return;
            try
            {
                LayerTableRecord ltr = tr.GetObject(ent.LayerId, OpenMode.ForRead) as LayerTableRecord;
                if (ltr != null && ltr.IsLocked)
                {
                    ltr.UpgradeOpen();
                    ltr.IsLocked = false;
                    if (!unlockedLayerIds.Contains(ltr.ObjectId))
                    {
                        unlockedLayerIds.Add(ltr.ObjectId);
                    }
                }
            }
            catch { }
        }

        private static void RestoreLockedLayers(Transaction tr, List<ObjectId> unlockedLayerIds)
        {
            if (unlockedLayerIds == null || unlockedLayerIds.Count == 0) return;
            for (int i = 0; i < unlockedLayerIds.Count; i++)
            {
                try
                {
                    LayerTableRecord ltr = tr.GetObject(unlockedLayerIds[i], OpenMode.ForWrite) as LayerTableRecord;
                    if (ltr != null) ltr.IsLocked = true;
                }
                catch { }
            }
        }

        /// <summary>
        /// 第一步（XZK）：无感展开外部参照为普通图元（零弹窗、全原生命令兼容）
        /// </summary>
        public static bool UnpackXrefForTransparentEdit(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            EnsureSaveHookAttached();
            Database hostDb = doc.Database;
            Editor ed = doc.Editor;

            // 1. 选取目标外部参照
            XrefPickTarget target = XrefQuickEditService.TryGetSingleLoadedXref(hostDb);
            if (target == null)
            {
                string err;
                target = XrefQuickEditService.PickNestedXrefEntity(doc, "\n[无感展开参照] 请点选要展开编辑的外部参照底图: ", out err);
                if (target == null)
                {
                    message = string.IsNullOrEmpty(err) ? "已取消展开。" : err;
                    return false;
                }
            }

            // 检查该参照是否已经处于展开态
            List<XrefProxySession> sessions = LoadSessions(hostDb);
            for (int i = 0; i < sessions.Count; i++)
            {
                if (sessions[i].XrefFilePath.Equals(target.XrefFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    message = string.Format("外部参照【{0}】当前已处于无感展开编辑状态，直接修改即可（按 Ctrl+S 或点 XTB 同步收拢）。", target.XrefName);
                    return true;
                }
            }

            // 2. 写锁预检与滚动快照备份
            string lockReason;
            if (!XrefQuickEditService.CheckXrefWriteLock(target.XrefFilePath, out lockReason))
            {
                message = lockReason;
                return false;
            }

            XrefQuickEditService.BackupXrefFile(target.XrefName, target.XrefFilePath, target.XrefBtrId, "无感展开前快照");

            int unpackedCount = 0;
            XrefProxySession newSession = new XrefProxySession();
            newSession.XrefName = target.XrefName;
            newSession.XrefFilePath = target.XrefFilePath;
            newSession.StartedAt = DateTime.Now;

            using (DocumentLock dl = doc.LockDocument())
            {
                Matrix3d blkTransform = Matrix3d.Identity;
                ObjectId hostSpaceId = hostDb.CurrentSpaceId;
                using (Transaction tr = hostDb.TransactionManager.StartTransaction())
                {
                    BlockReference br = tr.GetObject(target.XrefRefId, OpenMode.ForRead) as BlockReference;
                    if (br == null)
                    {
                        message = "未找到外部参照块引用。";
                        return false;
                    }

                    newSession.XrefRefHandle = br.Handle.ToString();
                    hostSpaceId = br.OwnerId;
                    newSession.OwnerSpaceHandle = hostSpaceId.Handle.ToString();
                    blkTransform = br.BlockTransform;
                    newSession.FromMatrix3d(blkTransform);
                    EnsureRegApp(hostDb, tr);
                    tr.Commit();
                }

                // 3. 后台读取源 DWG 并克隆到宿主模型空间
                using (Database xrefDb = new Database(false, true))
                {
                    xrefDb.ReadDwgFile(target.XrefFilePath, FileShare.ReadWrite, true, "");
                    xrefDb.CloseInput(true);

                    ObjectIdCollection srcIds = new ObjectIdCollection();
                    Dictionary<ObjectId, string> srcHandleById = new Dictionary<ObjectId, string>();

                    using (Transaction trXref = xrefDb.TransactionManager.StartTransaction())
                    {
                        LayerTable xlt = (LayerTable)trXref.GetObject(xrefDb.LayerTableId, OpenMode.ForRead);
                        foreach (ObjectId lid in xlt)
                        {
                            LayerTableRecord ltr = trXref.GetObject(lid, OpenMode.ForRead) as LayerTableRecord;
                            if (ltr != null && !string.IsNullOrEmpty(ltr.Name))
                            {
                                newSession.BaseLayerNames.Add(ltr.Name);
                            }
                        }

                        BlockTable xbt = (BlockTable)trXref.GetObject(xrefDb.BlockTableId, OpenMode.ForRead);
                        BlockTableRecord xMs = (BlockTableRecord)trXref.GetObject(xbt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                        foreach (ObjectId eid in xMs)
                        {
                            Entity ent = trXref.GetObject(eid, OpenMode.ForRead) as Entity;
                            if (ent != null && !ent.IsErased)
                            {
                                string hStr = ent.Handle.ToString();
                                srcIds.Add(eid);
                                srcHandleById[eid] = hStr;
                                newSession.OriginalHandles.Add(hStr);
                            }
                        }
                        trXref.Commit();
                    }

                    if (srcIds.Count > 0)
                    {
                        int skippedProxyOnUnpack;
                        Dictionary<ObjectId, ObjectId> clonedMap = SafeWblockCloneObjects(xrefDb, srcIds, hostSpaceId, out skippedProxyOnUnpack);

                        using (Transaction trHost = hostDb.TransactionManager.StartTransaction())
                        {
                            List<ObjectId> unlockedHostLayers = new List<ObjectId>();
                            foreach (ObjectId srcId in srcIds)
                            {
                                ObjectId destId;
                                if (!clonedMap.TryGetValue(srcId, out destId) || destId == ObjectId.Null) continue;

                                Entity clonedEnt = trHost.GetObject(destId, OpenMode.ForRead) as Entity;
                                if (clonedEnt == null) continue;

                                UnlockEntityLayerIfNeeded(trHost, clonedEnt, unlockedHostLayers);
                                clonedEnt.UpgradeOpen();

                                try
                                {
                                    clonedEnt.TransformBy(blkTransform);
                                }
                                catch { }

                                string hStr = srcHandleById[srcId];
                                string fp = ComputeEntityFingerprint(clonedEnt);
                                WriteProxyXData(clonedEnt, target.XrefName, target.XrefFilePath, hStr, fp);
                                unpackedCount++;
                            }

                            // 克隆完成后再隐藏原外部参照，避免克隆期间画面出现空窗黑屏
                            BlockReference origBr = trHost.GetObject(target.XrefRefId, OpenMode.ForRead) as BlockReference;
                            if (origBr != null && !origBr.IsErased)
                            {
                                UnlockEntityLayerIfNeeded(trHost, origBr, unlockedHostLayers);
                                origBr.UpgradeOpen();
                                origBr.Visible = false;
                            }

                            RestoreLockedLayers(trHost, unlockedHostLayers);
                            trHost.Commit();
                        }
                    }
                    else
                    {
                        using (Transaction trHost = hostDb.TransactionManager.StartTransaction())
                        {
                            List<ObjectId> unlockedHostLayers = new List<ObjectId>();
                            BlockReference origBr = trHost.GetObject(target.XrefRefId, OpenMode.ForRead) as BlockReference;
                            if (origBr != null && !origBr.IsErased)
                            {
                                UnlockEntityLayerIfNeeded(trHost, origBr, unlockedHostLayers);
                                origBr.UpgradeOpen();
                                origBr.Visible = false;
                            }
                            RestoreLockedLayers(trHost, unlockedHostLayers);
                            trHost.Commit();
                        }
                    }
                }

                try
                {
                    newSession.PostUnpackMaxHandle = hostDb.Handseed.Value - 1;
                }
                catch { }

                sessions.Add(newSession);
                SaveSessions(hostDb, sessions);
            }

            XrefHostFadeService.SyncWithDocument(doc, true);
            try { ed.UpdateScreen(); } catch { }
            message = string.Format("已无感展开参照【{0}】（共 {1} 个图元）！现在可像普通图元一样自由编辑，完成后按 Ctrl+S 或点「同步收拢(XTB)」自动回写。", target.XrefName, unpackedCount);
            ed.WriteMessage("\n★ [XY工具箱] " + message);
            return true;
        }

        /// <summary>
        /// 第二步（XTB / Ctrl+S）：将所有活跃代理会话差分回写到源 DWG 并收拢重载
        /// </summary>
        public static bool CommitAndCollapseAll(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            Database hostDb = doc.Database;
            Editor ed = doc.Editor;

            List<XrefProxySession> sessions = LoadSessions(hostDb);
            if (sessions == null || sessions.Count == 0)
            {
                message = "当前图纸没有处于无感展开状态的外部参照。";
                return false;
            }

            int totalModified = 0;
            int totalAdded = 0;
            int totalDeleted = 0;
            List<XrefProxySession> remainingSessions = new List<XrefProxySession>();
            ObjectIdCollection reloadBtrIds = new ObjectIdCollection();

            using (DocumentLock dl = doc.LockDocument())
            {
                for (int sIdx = 0; sIdx < sessions.Count; sIdx++)
                {
                    XrefProxySession session = sessions[sIdx];
                    string lockReason;
                    if (!XrefQuickEditService.CheckXrefWriteLock(session.XrefFilePath, out lockReason))
                    {
                        remainingSessions.Add(session);
                        ed.WriteMessage("\n[XTB 拦截] " + lockReason);
                        continue;
                    }

                    // 查找宿主 BlockReference 以获取 BtrId 与所在空间（兼容模型空间和布局图纸空间）
                    ObjectId xrefRefId = ObjectId.Null;
                    ObjectId xrefBtrId = ObjectId.Null;
                    ObjectId hostSpaceId = ObjectId.Null;
                    using (Transaction trFind = hostDb.TransactionManager.StartTransaction())
                    {
                        if (!string.IsNullOrEmpty(session.XrefRefHandle))
                        {
                            ObjectId id;
                            if (hostDb.TryGetObjectId(ParseHandle(session.XrefRefHandle), out id) && id.IsValid && !id.IsErased)
                            {
                                BlockReference br = trFind.GetObject(id, OpenMode.ForRead) as BlockReference;
                                if (br != null)
                                {
                                    xrefRefId = br.ObjectId;
                                    xrefBtrId = br.BlockTableRecord;
                                    hostSpaceId = br.OwnerId;
                                }
                            }
                        }
                        if (hostSpaceId == ObjectId.Null && !string.IsNullOrEmpty(session.OwnerSpaceHandle))
                        {
                            ObjectId spId;
                            if (hostDb.TryGetObjectId(ParseHandle(session.OwnerSpaceHandle), out spId) && spId.IsValid && !spId.IsErased)
                            {
                                hostSpaceId = spId;
                            }
                        }
                        if (hostSpaceId == ObjectId.Null)
                        {
                            BlockTable hbt = (BlockTable)trFind.GetObject(hostDb.BlockTableId, OpenMode.ForRead);
                            hostSpaceId = hbt[BlockTableRecord.ModelSpace];
                        }
                        trFind.Commit();
                    }

                    XrefQuickEditService.BackupXrefFile(session.XrefName, session.XrefFilePath, xrefBtrId, "差分同步并收拢");

                    Matrix3d invTransform = session.ToMatrix3d().Inverse();
                    HashSet<string> baseLayerSet = new HashSet<string>(session.BaseLayerNames ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

                    // 收集当前宿主模型空间属于该会话的实体
                    Dictionary<string, List<ObjectId>> existingByOriginHandle = new Dictionary<string, List<ObjectId>>(StringComparer.OrdinalIgnoreCase);
                    Dictionary<ObjectId, bool> modifiedFlag = new Dictionary<ObjectId, bool>();
                    List<ObjectId> extraNewEntities = new List<ObjectId>();
                    List<ObjectId> allEntitiesToCleanupFromHost = new List<ObjectId>();

                    using (Transaction trHost = hostDb.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord hMs = (BlockTableRecord)trHost.GetObject(hostSpaceId, OpenMode.ForRead);

                        foreach (ObjectId eid in hMs)
                        {
                            Entity ent = trHost.GetObject(eid, OpenMode.ForRead) as Entity;
                            if (ent == null || ent.IsErased || eid == xrefRefId) continue;

                            string xName, xPath, originH, oldFp;
                            if (TryReadProxyXData(ent, out xName, out xPath, out originH, out oldFp))
                            {
                                if (!IsSameXrefPath(xPath, session.XrefFilePath)) continue;

                                allEntitiesToCleanupFromHost.Add(eid);
                                if (!existingByOriginHandle.ContainsKey(originH))
                                {
                                    existingByOriginHandle[originH] = new List<ObjectId>();
                                }
                                existingByOriginHandle[originH].Add(eid);

                                string newFp = ComputeEntityFingerprint(ent);
                                modifiedFlag[eid] = !string.Equals(oldFp, newFp, StringComparison.Ordinal);
                            }
                            else
                            {
                                // 跳过其他外部参照块引用自身
                                BlockReference testXrefBr = ent as BlockReference;
                                if (testXrefBr != null)
                                {
                                    BlockTableRecord testXrefBtr = trHost.GetObject(testXrefBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                                    if (testXrefBtr != null && testXrefBtr.IsFromExternalReference) continue;
                                }

                                // 1. 按 Handle 水位线判定：解开底图之后、保存还原之前新画/新复制/新粘贴的全部图元（含 0 层与自定义层）
                                bool isCreatedDuringProxySession = (session.PostUnpackMaxHandle > 0)
                                    && (ent.Handle.Value > session.PostUnpackMaxHandle);

                                // 2. 按图层归属判定：带有 Xref| 前缀层或源参照业务图层（非 0 / Defpoints）
                                string lay = ent.Layer ?? string.Empty;
                                string cleanLay = lay;
                                int pipe = cleanLay.LastIndexOf('|');
                                bool hasXrefPrefix = false;
                                if (pipe > 0 && pipe < cleanLay.Length - 1)
                                {
                                    string prefix = cleanLay.Substring(0, pipe);
                                    if (prefix.Equals(session.XrefName, StringComparison.OrdinalIgnoreCase))
                                    {
                                        hasXrefPrefix = true;
                                        cleanLay = cleanLay.Substring(pipe + 1);
                                    }
                                }

                                bool isXrefBusinessLayer = !cleanLay.Equals("0", StringComparison.OrdinalIgnoreCase)
                                    && !cleanLay.Equals("Defpoints", StringComparison.OrdinalIgnoreCase)
                                    && baseLayerSet.Contains(cleanLay);

                                if ((IncludeAllNewEntitiesInSession && isCreatedDuringProxySession)
                                    || hasXrefPrefix
                                    || isXrefBusinessLayer)
                                {
                                    extraNewEntities.Add(eid);
                                    allEntitiesToCleanupFromHost.Add(eid);
                                }
                            }
                        }
                        trHost.Commit();
                    }

                    // 计算需要删除、替换修改、新增的清单
                    List<string> handlesToDeleteInXref = new List<string>();
                    ObjectIdCollection idsToCloneToXref = new ObjectIdCollection();
                    List<string> replaceOldHandles = new List<string>();
                    Dictionary<string, ObjectId> replaceSourceIdByHandle = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);

                    for (int hIdx = 0; hIdx < session.OriginalHandles.Count; hIdx++)
                    {
                        string origH = session.OriginalHandles[hIdx];
                        if (!existingByOriginHandle.ContainsKey(origH))
                        {
                            handlesToDeleteInXref.Add(origH);
                        }
                        else
                        {
                            List<ObjectId> matches = existingByOriginHandle[origH];
                            // 第 1 个匹配项：若指纹变化则替换，否则跳过不动（保留源 Handle）
                            ObjectId firstId = matches[0];
                            if (modifiedFlag.ContainsKey(firstId) && modifiedFlag[firstId])
                            {
                                idsToCloneToXref.Add(firstId);
                                replaceOldHandles.Add(origH);
                                replaceSourceIdByHandle[origH] = firstId;
                                totalModified++;
                            }
                            // 同一 Handle 多出的克隆/分裂副本：作为新增写入
                            for (int m = 1; m < matches.Count; m++)
                            {
                                idsToCloneToXref.Add(matches[m]);
                                totalAdded++;
                            }
                        }
                    }

                    for (int n = 0; n < extraNewEntities.Count; n++)
                    {
                        idsToCloneToXref.Add(extraNewEntities[n]);
                        totalAdded++;
                    }

                    bool hasAnyChanges = handlesToDeleteInXref.Count > 0 || idsToCloneToXref.Count > 0;
                    if (hasAnyChanges)
                    {
                        Dictionary<string, ObjectId> modifiedBlockDefsByName = CollectModifiedBlockDefinitions(hostDb, idsToCloneToXref);

                        using (Database xrefDb = new Database(false, true))
                        {
                            xrefDb.ReadDwgFile(session.XrefFilePath, FileShare.ReadWrite, true, "");
                            xrefDb.CloseInput(true);

                            // 若用户在解开期间用 REFEDIT 修改了二级块定义内部，先同步覆盖源 DWG 中的同名块定义
                            if (modifiedBlockDefsByName.Count > 0)
                            {
                                SyncModifiedBlockDefinitionsToXref(hostDb, xrefDb, modifiedBlockDefsByName);
                            }

                            ObjectId xrefMsId;
                            using (Transaction trX = xrefDb.TransactionManager.StartTransaction())
                            {
                                BlockTable xbt = (BlockTable)trX.GetObject(xrefDb.BlockTableId, OpenMode.ForRead);
                                xrefMsId = xbt[BlockTableRecord.ModelSpace];
                                trX.Commit();
                            }

                            Dictionary<ObjectId, ObjectId> clonedMap = new Dictionary<ObjectId, ObjectId>();
                            int skippedProxyCount = 0;
                            if (idsToCloneToXref.Count > 0)
                            {
                                clonedMap = SafeWblockCloneObjects(hostDb, idsToCloneToXref, xrefMsId, out skippedProxyCount);
                            }

                            using (Transaction trX = xrefDb.TransactionManager.StartTransaction())
                            {
                                List<ObjectId> unlockedXrefLayers = new List<ObjectId>();
                                LayerTable xlt = (LayerTable)trX.GetObject(xrefDb.LayerTableId, OpenMode.ForRead);

                                // 变换新克隆的图元并剥离 XData 与 Xref| 前缀
                                foreach (ObjectId srcId in idsToCloneToXref)
                                {
                                    ObjectId destId;
                                    if (!clonedMap.TryGetValue(srcId, out destId) || destId == ObjectId.Null) continue;

                                    Entity ent = trX.GetObject(destId, OpenMode.ForRead) as Entity;
                                    if (ent == null) continue;

                                    UnlockEntityLayerIfNeeded(trX, ent, unlockedXrefLayers);
                                    ent.UpgradeOpen();

                                    try { ent.TransformBy(invTransform); } catch { }

                                    try
                                    {
                                        string curLay = ent.Layer;
                                        int pIdx = curLay.LastIndexOf('|');
                                        if (pIdx >= 0 && pIdx < curLay.Length - 1)
                                        {
                                            string clean = curLay.Substring(pIdx + 1);
                                            if (xlt.Has(clean)) ent.Layer = clean;
                                        }
                                    }
                                    catch { }

                                    // 清除写入源文件中的代理 XData
                                    try
                                    {
                                        ent.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, ProxyRegAppName));
                                    }
                                    catch { }
                                }

                                // 删除已被删掉或被替换掉的旧 Handle
                                for (int d = 0; d < handlesToDeleteInXref.Count; d++)
                                {
                                    ObjectId oldId;
                                    if (xrefDb.TryGetObjectId(ParseHandle(handlesToDeleteInXref[d]), out oldId) && oldId.IsValid && !oldId.IsErased)
                                    {
                                        Entity delEnt = trX.GetObject(oldId, OpenMode.ForRead) as Entity;
                                        if (delEnt != null)
                                        {
                                            UnlockEntityLayerIfNeeded(trX, delEnt, unlockedXrefLayers);
                                            delEnt.UpgradeOpen();
                                            delEnt.Erase();
                                            totalDeleted++;
                                        }
                                    }
                                }

                                for (int r = 0; r < replaceOldHandles.Count; r++)
                                {
                                    string oldHandleStr = replaceOldHandles[r];
                                    ObjectId srcForReplace;
                                    // 仅当新图元确实克隆成功时才删除旧图元，防止代理实体克隆被跳过时误删底图原图元
                                    if (replaceSourceIdByHandle.TryGetValue(oldHandleStr, out srcForReplace) &&
                                        !clonedMap.ContainsKey(srcForReplace))
                                    {
                                        if (totalModified > 0) totalModified--;
                                        continue;
                                    }

                                    ObjectId oldId;
                                    if (xrefDb.TryGetObjectId(ParseHandle(oldHandleStr), out oldId) && oldId.IsValid && !oldId.IsErased)
                                    {
                                        Entity repEnt = trX.GetObject(oldId, OpenMode.ForRead) as Entity;
                                        if (repEnt != null)
                                        {
                                            UnlockEntityLayerIfNeeded(trX, repEnt, unlockedXrefLayers);
                                            repEnt.UpgradeOpen();
                                            repEnt.Erase();
                                        }
                                    }
                                }

                                RestoreLockedLayers(trX, unlockedXrefLayers);
                                trX.Commit();
                            }

                            DwgVersion saveVer = DwgVersion.Current;
                            try { saveVer = xrefDb.OriginalFileVersion; } catch { }
                            xrefDb.SaveAs(session.XrefFilePath, saveVer);
                        }
                    }

                    // 清理宿主图上的临时展开图元，恢复原 BlockReference 显示，并收集可清理的临时二级块定义
                    List<ObjectId> candidateBtrsToPurge = new List<ObjectId>();
                    using (Transaction trClean = hostDb.TransactionManager.StartTransaction())
                    {
                        List<ObjectId> unlockedLayers = new List<ObjectId>();
                        for (int c = 0; c < allEntitiesToCleanupFromHost.Count; c++)
                        {
                            ObjectId cid = allEntitiesToCleanupFromHost[c];
                            if (cid.IsValid && !cid.IsErased)
                            {
                                Entity cent = trClean.GetObject(cid, OpenMode.ForRead) as Entity;
                                if (cent != null)
                                {
                                    BlockReference subBr = cent as BlockReference;
                                    if (subBr != null && subBr.BlockTableRecord != ObjectId.Null && !candidateBtrsToPurge.Contains(subBr.BlockTableRecord))
                                    {
                                        candidateBtrsToPurge.Add(subBr.BlockTableRecord);
                                    }
                                    UnlockEntityLayerIfNeeded(trClean, cent, unlockedLayers);
                                    cent.UpgradeOpen();
                                    cent.Erase();
                                }
                            }
                        }

                        if (xrefRefId != ObjectId.Null && xrefRefId.IsValid && !xrefRefId.IsErased)
                        {
                            BlockReference br = trClean.GetObject(xrefRefId, OpenMode.ForRead) as BlockReference;
                            if (br != null)
                            {
                                UnlockEntityLayerIfNeeded(trClean, br, unlockedLayers);
                                br.UpgradeOpen();
                                br.Visible = true;
                                br.RecordGraphicsModified(true);
                            }
                        }
                        RestoreLockedLayers(trClean, unlockedLayers);
                        trClean.Commit();
                    }

                    // 清理宿主图残留的零引用临时二级块定义，防止下次解开参照时复用旧缓存
                    PurgeUnusedBlockDefinitions(hostDb, candidateBtrsToPurge);

                    if (xrefBtrId != ObjectId.Null && !reloadBtrIds.Contains(xrefBtrId))
                    {
                        reloadBtrIds.Add(xrefBtrId);
                    }
                }

                SaveSessions(hostDb, remainingSessions);

                if (reloadBtrIds.Count > 0)
                {
                    XrefQuickEditService.EnsureVisRetain();
                    hostDb.ReloadXrefs(reloadBtrIds);
                }
            }

            XrefHostFadeService.SyncWithDocument(doc, true);
            XrefQuickEditService.ForceRefreshXrefDisplay(doc, true);
            if (totalModified == 0 && totalAdded == 0 && totalDeleted == 0)
            {
                LastSyncSummary = string.Format("{0:HH:mm:ss} 已还原参照（未检测到有效改动）", DateTime.Now);
                message = "已还原外部参照显示（未检测到可写回底图的改动；若画在了0层或当前专业图层，图元已留在当前图纸）。";
            }
            else
            {
                LastSyncSummary = string.Format("{0:HH:mm:ss} 已写回底图: 改{1} 增{2} 删{3}", DateTime.Now, totalModified, totalAdded, totalDeleted);
                message = string.Format(
                    "已写回底图文件并重载！修改 {0} 个、新增 {1} 个、删除 {2} 个（未改动图元保持原 Handle）。",
                    totalModified, totalAdded, totalDeleted);
            }
            ed.WriteMessage("\n★ [外参快改] " + message);
            return remainingSessions.Count == 0;
        }

        /// <summary>
        /// 第三步（XFQ）：放弃本次展开修改，清空临时展开图元并还原外部参照显示（支持字典丢失时的强力兜底恢复）
        /// </summary>
        public static bool DiscardAllProxyEdits(Document doc, out string message)
        {
            message = string.Empty;
            if (doc == null) return false;

            Database hostDb = doc.Database;
            List<XrefProxySession> sessions = LoadSessions(hostDb);
            HashSet<string> sessionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (sessions != null)
            {
                for (int i = 0; i < sessions.Count; i++)
                {
                    if (!string.IsNullOrEmpty(sessions[i].XrefFilePath))
                    {
                        sessionPaths.Add(sessions[i].XrefFilePath);
                        sessionPaths.Add("SHA256:" + ComputeShortHash(sessions[i].XrefFilePath.ToLowerInvariant()));
                    }
                }
            }

            int cleanedEntCount = 0;
            int overlapCleanedCount = 0;
            int restoredXrefCount = 0;
            List<ObjectId> candidateBtrsToPurge = new List<ObjectId>();
            ObjectIdCollection reloadBtrIds = new ObjectIdCollection();

            using (DocumentLock dl = doc.LockDocument())
            {
                using (Transaction tr = hostDb.TransactionManager.StartTransaction())
                {
                    List<ObjectId> unlockedLayers = new List<ObjectId>();
                    BlockTable hbt = (BlockTable)tr.GetObject(hostDb.BlockTableId, OpenMode.ForRead);
                    List<ObjectId> spaceIdsToScan = new List<ObjectId>();
                    spaceIdsToScan.Add(hbt[BlockTableRecord.ModelSpace]);
                    if (hostDb.CurrentSpaceId != ObjectId.Null && !spaceIdsToScan.Contains(hostDb.CurrentSpaceId))
                    {
                        spaceIdsToScan.Add(hostDb.CurrentSpaceId);
                    }
                    if (sessions != null)
                    {
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            if (!string.IsNullOrEmpty(sessions[i].OwnerSpaceHandle))
                            {
                                ObjectId spId;
                                if (hostDb.TryGetObjectId(ParseHandle(sessions[i].OwnerSpaceHandle), out spId) && spId.IsValid && !spaceIdsToScan.Contains(spId))
                                {
                                    spaceIdsToScan.Add(spId);
                                }
                            }
                        }
                    }

                    // 收集场景中所有外部参照块引用的内部图元几何特征（按类型分桶 + 数值容差比对，避免 F1 字符串边界舍入漏检）
                    Dictionary<string, List<double[]>> xrefBoxesByType = new Dictionary<string, List<double[]>>(StringComparer.OrdinalIgnoreCase);
                    Dictionary<string, List<Point3d>> xrefBlockPtsByName = new Dictionary<string, List<Point3d>>(StringComparer.OrdinalIgnoreCase);
                    HashSet<string> xrefLayerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    for (int sIdx = 0; sIdx < spaceIdsToScan.Count; sIdx++)
                    {
                        BlockTableRecord hMs = tr.GetObject(spaceIdsToScan[sIdx], OpenMode.ForRead) as BlockTableRecord;
                        if (hMs == null) continue;

                        foreach (ObjectId eid in hMs)
                        {
                            Entity ent = tr.GetObject(eid, OpenMode.ForRead) as Entity;
                            if (ent == null || ent.IsErased) continue;

                            // 1. 清除所有带代理 XData 的展开图元
                            string xName, xPath, origH, fp;
                            if (TryReadProxyXData(ent, out xName, out xPath, out origH, out fp))
                            {
                                if (sessionPaths.Count == 0 || string.IsNullOrEmpty(xPath) || sessionPaths.Contains(xPath))
                                {
                                    BlockReference subBr = ent as BlockReference;
                                    if (subBr != null && subBr.BlockTableRecord != ObjectId.Null && !candidateBtrsToPurge.Contains(subBr.BlockTableRecord))
                                    {
                                        candidateBtrsToPurge.Add(subBr.BlockTableRecord);
                                    }
                                    UnlockEntityLayerIfNeeded(tr, ent, unlockedLayers);
                                    ent.UpgradeOpen();
                                    ent.Erase();
                                    cleanedEntCount++;
                                    continue;
                                }
                            }

                            // 2. 兜底恢复所有被隐藏的外部参照 BlockReference 显示，并收集其内部图元特征
                            BlockReference br = ent as BlockReference;
                            if (br != null)
                            {
                                BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                                if (btr != null && btr.IsFromExternalReference)
                                {
                                    if (!reloadBtrIds.Contains(br.BlockTableRecord))
                                    {
                                        reloadBtrIds.Add(br.BlockTableRecord);
                                    }
                                    if (!br.Visible)
                                    {
                                        UnlockEntityLayerIfNeeded(tr, br, unlockedLayers);
                                        br.UpgradeOpen();
                                        br.Visible = true;
                                        restoredXrefCount++;
                                    }

                                    Matrix3d xform = br.BlockTransform;
                                    foreach (ObjectId xEid in btr)
                                    {
                                        Entity xEnt = tr.GetObject(xEid, OpenMode.ForRead) as Entity;
                                        if (xEnt == null || xEnt.IsErased) continue;
                                        string cleanLay = xEnt.Layer ?? string.Empty;
                                        int pIdx = cleanLay.LastIndexOf('|');
                                        if (pIdx >= 0 && pIdx < cleanLay.Length - 1) cleanLay = cleanLay.Substring(pIdx + 1);
                                        xrefLayerNames.Add(cleanLay);

                                        BlockReference subBr = xEnt as BlockReference;
                                        if (subBr != null)
                                        {
                                            string subName = subBr.Name ?? string.Empty;
                                            int sp = subName.LastIndexOf('|');
                                            if (sp >= 0 && sp < subName.Length - 1) subName = subName.Substring(sp + 1);
                                            Point3d wPos = subBr.Position.TransformBy(xform);
                                            if (!xrefBlockPtsByName.ContainsKey(subName)) xrefBlockPtsByName[subName] = new List<Point3d>();
                                            xrefBlockPtsByName[subName].Add(wPos);
                                            continue;
                                        }

                                        try
                                        {
                                            Extents3d ext = xEnt.GeometricExtents;
                                            Point3d p1 = ext.MinPoint.TransformBy(xform);
                                            Point3d p2 = ext.MaxPoint.TransformBy(xform);
                                            double[] box = new double[]
                                            {
                                                Math.Min(p1.X, p2.X),
                                                Math.Min(p1.Y, p2.Y),
                                                Math.Max(p1.X, p2.X),
                                                Math.Max(p1.Y, p2.Y)
                                            };
                                            string tKey = xEnt.GetType().Name + "|" + cleanLay;
                                            if (!xrefBoxesByType.ContainsKey(tKey)) xrefBoxesByType[tKey] = new List<double[]>();
                                            xrefBoxesByType[tKey].Add(box);
                                        }
                                        catch { }
                                    }
                                }
                            }
                        }
                    }

                    // 3. 几何重合数值容差清理（容差 2.0 图形单位，彻底清除丢了 XData 或历史遗留的底图重叠副本）
                    if (xrefBoxesByType.Count > 0 || xrefBlockPtsByName.Count > 0)
                    {
                        const double tol = 2.0;
                        for (int sIdx = 0; sIdx < spaceIdsToScan.Count; sIdx++)
                        {
                            BlockTableRecord hMs = tr.GetObject(spaceIdsToScan[sIdx], OpenMode.ForRead) as BlockTableRecord;
                            if (hMs == null) continue;

                            foreach (ObjectId eid in hMs)
                            {
                                Entity ent = tr.GetObject(eid, OpenMode.ForRead) as Entity;
                                if (ent == null || ent.IsErased) continue;

                                BlockReference testBr = ent as BlockReference;
                                if (testBr != null)
                                {
                                    BlockTableRecord testBtr = tr.GetObject(testBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                                    if (testBtr != null && testBtr.IsFromExternalReference) continue;

                                    string bName = testBr.Name ?? string.Empty;
                                    int bp = bName.LastIndexOf('|');
                                    if (bp >= 0 && bp < bName.Length - 1) bName = bName.Substring(bp + 1);

                                    List<Point3d> pts;
                                    if (xrefBlockPtsByName.TryGetValue(bName, out pts))
                                    {
                                        Point3d pos = testBr.Position;
                                        bool matched = false;
                                        for (int k = 0; k < pts.Count; k++)
                                        {
                                            if (Math.Abs(pos.X - pts[k].X) <= tol && Math.Abs(pos.Y - pts[k].Y) <= tol)
                                            {
                                                matched = true;
                                                break;
                                            }
                                        }
                                        if (matched)
                                        {
                                            UnlockEntityLayerIfNeeded(tr, ent, unlockedLayers);
                                            ent.UpgradeOpen();
                                            ent.Erase();
                                            overlapCleanedCount++;
                                            continue;
                                        }
                                    }
                                }

                                string lay = ent.Layer ?? string.Empty;
                                int pIdx = lay.LastIndexOf('|');
                                if (pIdx >= 0 && pIdx < lay.Length - 1) lay = lay.Substring(pIdx + 1);
                                if (!xrefLayerNames.Contains(lay)) continue;

                                string tKey = ent.GetType().Name + "|" + lay;
                                List<double[]> boxes;
                                if (!xrefBoxesByType.TryGetValue(tKey, out boxes)) continue;

                                try
                                {
                                    Extents3d ext = ent.GeometricExtents;
                                    double minX = ext.MinPoint.X;
                                    double minY = ext.MinPoint.Y;
                                    double maxX = ext.MaxPoint.X;
                                    double maxY = ext.MaxPoint.Y;
                                    bool matched = false;
                                    for (int k = 0; k < boxes.Count; k++)
                                    {
                                        double[] b = boxes[k];
                                        if (Math.Abs(minX - b[0]) <= tol && Math.Abs(minY - b[1]) <= tol
                                            && Math.Abs(maxX - b[2]) <= tol && Math.Abs(maxY - b[3]) <= tol)
                                        {
                                            matched = true;
                                            break;
                                        }
                                    }
                                    if (matched)
                                    {
                                        UnlockEntityLayerIfNeeded(tr, ent, unlockedLayers);
                                        ent.UpgradeOpen();
                                        ent.Erase();
                                        overlapCleanedCount++;
                                    }
                                }
                                catch { }
                            }
                        }
                    }

                    // 同时按会话句柄精准确保隐藏的参照可见
                    if (sessions != null)
                    {
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            if (!string.IsNullOrEmpty(sessions[i].XrefRefHandle))
                            {
                                ObjectId id;
                                if (hostDb.TryGetObjectId(ParseHandle(sessions[i].XrefRefHandle), out id) && id.IsValid && !id.IsErased)
                                {
                                    BlockReference br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                                    if (br != null && !br.Visible)
                                    {
                                        UnlockEntityLayerIfNeeded(tr, br, unlockedLayers);
                                        br.UpgradeOpen();
                                        br.Visible = true;
                                        restoredXrefCount++;
                                    }
                                }
                            }
                        }
                    }

                    RestoreLockedLayers(tr, unlockedLayers);
                    tr.Commit();
                }

                PurgeUnusedBlockDefinitions(hostDb, candidateBtrsToPurge);
                SaveSessions(hostDb, new List<XrefProxySession>());

                if (reloadBtrIds.Count > 0)
                {
                    try
                    {
                        XrefQuickEditService.EnsureVisRetain();
                        hostDb.ReloadXrefs(reloadBtrIds);
                    }
                    catch { }
                }
            }

            XrefHostFadeService.SyncWithDocument(doc, true);
            XrefQuickEditService.ForceRefreshXrefDisplay(doc, true);
            int totalCleaned = cleanedEntCount + overlapCleanedCount;
            if (totalCleaned == 0 && restoredXrefCount == 0)
            {
                message = "未检测到隐藏的外部参照或残留重合图元。";
                return false;
            }

            message = string.Format(
                "已清理 {0} 个残留图元（标记 {1} + 重合 {2}），并恢复 {3} 个外部参照显示（支持 Ctrl+Z 撤回）。",
                totalCleaned, cleanedEntCount, overlapCleanedCount, restoredXrefCount);
            doc.Editor.WriteMessage("\n★ [外参快改] " + message);
            return true;
        }

        /// <summary>
        /// 安全跨库克隆：预先过滤禁止克隆的 ProxyEntity，若遇到嵌套或未声明限制触发 eNotAllowedForThisProxy，
        /// 自动采用二分拆批隔离坏对象，确保其余所有正常图元成功写入，彻底消除崩溃。
        /// </summary>
        private static Dictionary<ObjectId, ObjectId> SafeWblockCloneObjects(
            Database srcDb,
            ObjectIdCollection rawIds,
            ObjectId destOwnerId,
            out int skippedProxyCount)
        {
            Dictionary<ObjectId, ObjectId> result = new Dictionary<ObjectId, ObjectId>();
            skippedProxyCount = 0;
            if (srcDb == null || rawIds == null || rawIds.Count == 0 || destOwnerId == ObjectId.Null)
            {
                return result;
            }

            List<ObjectId> filtered = new List<ObjectId>(rawIds.Count);
            using (Transaction tr = srcDb.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in rawIds)
                {
                    if (id.IsNull || !id.IsValid || id.IsErased) continue;
                    DBObject obj = tr.GetObject(id, OpenMode.ForRead, false);
                    if (obj == null || obj.IsErased) continue;

                    ProxyEntity proxy = obj as ProxyEntity;
                    if (proxy != null)
                    {
                        // ProxyFlags bit 0x80 (128) = CloningAllowed
                        if ((proxy.ProxyFlags & 128) == 0)
                        {
                            skippedProxyCount++;
                            continue;
                        }
                    }
                    filtered.Add(id);
                }
                tr.Commit();
            }

            if (filtered.Count > 0)
            {
                CloneBatchRecursive(srcDb, filtered, 0, filtered.Count, destOwnerId, result, ref skippedProxyCount);
            }
            return result;
        }

        private static void CloneBatchRecursive(
            Database srcDb,
            List<ObjectId> ids,
            int start,
            int count,
            ObjectId destOwnerId,
            Dictionary<ObjectId, ObjectId> result,
            ref int skippedProxyCount)
        {
            if (count <= 0) return;

            ObjectIdCollection batch = new ObjectIdCollection();
            for (int i = 0; i < count; i++)
            {
                batch.Add(ids[start + i]);
            }

            try
            {
                IdMapping map = new IdMapping();
                srcDb.WblockCloneObjects(batch, destOwnerId, map, DuplicateRecordCloning.Ignore, false);
                for (int i = 0; i < count; i++)
                {
                    ObjectId sid = ids[start + i];
                    if (map.Contains(sid))
                    {
                        IdPair pair = map[sid];
                        if (pair != null && pair.IsCloned && pair.Value != ObjectId.Null)
                        {
                            result[sid] = pair.Value;
                        }
                    }
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                if (count == 1)
                {
                    skippedProxyCount++;
                    return;
                }

                int half = count / 2;
                CloneBatchRecursive(srcDb, ids, start, half, destOwnerId, result, ref skippedProxyCount);
                CloneBatchRecursive(srcDb, ids, start + half, count - half, destOwnerId, result, ref skippedProxyCount);
            }
        }

        private static Dictionary<string, ObjectId> CollectModifiedBlockDefinitions(Database hostDb, ObjectIdCollection idsToCloneToXref)
        {
            Dictionary<string, ObjectId> result = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            if (hostDb == null || idsToCloneToXref == null || idsToCloneToXref.Count == 0) return result;

            try
            {
                using (Transaction tr = hostDb.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in idsToCloneToXref)
                    {
                        if (id.IsNull || !id.IsValid || id.IsErased) continue;
                        BlockReference br = tr.GetObject(id, OpenMode.ForRead, false) as BlockReference;
                        if (br == null || br.BlockTableRecord == ObjectId.Null) continue;

                        BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead, false) as BlockTableRecord;
                        if (btr == null || btr.IsFromExternalReference || btr.IsLayout || string.IsNullOrEmpty(btr.Name)) continue;

                        if (!result.ContainsKey(btr.Name))
                        {
                            result[btr.Name] = btr.ObjectId;
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
            return result;
        }

        private static void SyncModifiedBlockDefinitionsToXref(Database hostDb, Database xrefDb, Dictionary<string, ObjectId> modifiedBlockDefsByName)
        {
            if (hostDb == null || xrefDb == null || modifiedBlockDefsByName == null || modifiedBlockDefsByName.Count == 0) return;

            foreach (KeyValuePair<string, ObjectId> kv in modifiedBlockDefsByName)
            {
                string blockName = kv.Key;
                ObjectId hostBtrId = kv.Value;
                if (string.IsNullOrEmpty(blockName) || hostBtrId == ObjectId.Null) continue;

                try
                {
                    ObjectId xrefBtrId = ObjectId.Null;
                    using (Transaction trX = xrefDb.TransactionManager.StartTransaction())
                    {
                        BlockTable xbt = (BlockTable)trX.GetObject(xrefDb.BlockTableId, OpenMode.ForRead);
                        if (xbt.Has(blockName))
                        {
                            BlockTableRecord xBtr = trX.GetObject(xbt[blockName], OpenMode.ForRead) as BlockTableRecord;
                            if (xBtr != null && !xBtr.IsFromExternalReference && !xBtr.IsLayout)
                            {
                                xrefBtrId = xBtr.ObjectId;
                                xBtr.UpgradeOpen();
                                foreach (ObjectId oldSubId in xBtr)
                                {
                                    if (oldSubId.IsNull || !oldSubId.IsValid || oldSubId.IsErased) continue;
                                    DBObject oldSub = trX.GetObject(oldSubId, OpenMode.ForWrite, false);
                                    if (oldSub != null && !oldSub.IsErased)
                                    {
                                        oldSub.Erase();
                                    }
                                }
                            }
                        }
                        trX.Commit();
                    }

                    if (xrefBtrId == ObjectId.Null) continue;

                    ObjectIdCollection hostSubIds = new ObjectIdCollection();
                    using (Transaction trH = hostDb.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord hBtr = trH.GetObject(hostBtrId, OpenMode.ForRead, false) as BlockTableRecord;
                        if (hBtr != null)
                        {
                            foreach (ObjectId subId in hBtr)
                            {
                                if (subId.IsNull || !subId.IsValid || subId.IsErased) continue;
                                hostSubIds.Add(subId);
                            }
                        }
                        trH.Commit();
                    }

                    if (hostSubIds.Count > 0)
                    {
                        int skipped;
                        Dictionary<ObjectId, ObjectId> clonedSubMap = SafeWblockCloneObjects(hostDb, hostSubIds, xrefBtrId, out skipped);

                        using (Transaction trCleanX = xrefDb.TransactionManager.StartTransaction())
                        {
                            LayerTable xlt = (LayerTable)trCleanX.GetObject(xrefDb.LayerTableId, OpenMode.ForRead);
                            foreach (ObjectId destSubId in clonedSubMap.Values)
                            {
                                if (destSubId.IsNull || !destSubId.IsValid || destSubId.IsErased) continue;
                                Entity subEnt = trCleanX.GetObject(destSubId, OpenMode.ForRead, false) as Entity;
                                if (subEnt == null) continue;

                                subEnt.UpgradeOpen();
                                try
                                {
                                    string curLay = subEnt.Layer;
                                    int pIdx = curLay.LastIndexOf('|');
                                    if (pIdx >= 0 && pIdx < curLay.Length - 1)
                                    {
                                        string clean = curLay.Substring(pIdx + 1);
                                        if (xlt.Has(clean)) subEnt.Layer = clean;
                                    }
                                }
                                catch { }

                                try
                                {
                                    subEnt.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, ProxyRegAppName));
                                }
                                catch { }
                            }
                            trCleanX.Commit();
                        }
                    }
                }
                catch { }
            }
        }

        private static void PurgeUnusedBlockDefinitions(Database db, List<ObjectId> candidateBtrIds)
        {
            if (db == null || candidateBtrIds == null || candidateBtrIds.Count == 0) return;
            try
            {
                ObjectIdCollection toPurge = new ObjectIdCollection();
                for (int i = 0; i < candidateBtrIds.Count; i++)
                {
                    ObjectId id = candidateBtrIds[i];
                    if (!id.IsNull && id.IsValid && !id.IsErased && !toPurge.Contains(id))
                    {
                        toPurge.Add(id);
                    }
                }
                if (toPurge.Count == 0) return;

                db.Purge(toPurge);
                if (toPurge.Count == 0) return;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId pid in toPurge)
                    {
                        if (pid.IsNull || !pid.IsValid || pid.IsErased) continue;
                        BlockTableRecord btr = tr.GetObject(pid, OpenMode.ForRead, false) as BlockTableRecord;
                        if (btr == null || btr.IsFromExternalReference || btr.IsLayout) continue;
                        btr.UpgradeOpen();
                        btr.Erase();
                    }
                    tr.Commit();
                }
            }
            catch { }
        }
    }
}
