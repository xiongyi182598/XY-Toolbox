using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using WorkTimeWorkbench.Models;

namespace WorkTimeWorkbench.Services
{
    /// <summary>
    /// 施工图工时底层隐藏与防篡改存储服务：
    /// 1. 仅写入 Database.NamedObjectsDictionary (Xrecord)，图面零可见实体，不受 PU/框选/LAYON 影响；
    /// 2. 采用 Base64 + HMAC-SHA256 防篡改签名校验，严防人为刻意修改工时或状态；
    /// 3. 附带本地异常崩溃心跳缓存与多图文件夹只读批量扫描导出。
    /// </summary>
    public static class WorkTimeStorageService
    {
        private const string NOD_KEY = "XY_WORKTIME_SEALED_V1";
        private const string HMAC_SECRET = "XY_TOOLBOX_WORKTIME_HMAC_SECRET_2026_V1";
        private const int CHUNK_SIZE = 180;

        private class SerializedEnvelope
        {
            public int v;
            public long ts;
            public int sc;
            public int fin;
            public string fa;
            public string fb;
            public string ofn;
            public string lsa;
            public string le;
            public List<string> dl; // "yyyy-MM-dd:seconds"
        }

        private class CrashCacheEntry
        {
            public string FilePath { get; set; }
            public long UnsavedSeconds { get; set; }
            public string TimestampUtc { get; set; }
        }

        private static readonly JavaScriptSerializer _json = new JavaScriptSerializer();

        private static string GetAppDataDir()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "XY_Toolbox");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        public static WorkTimeGlobalConfig LoadConfig()
        {
            try
            {
                string path = Path.Combine(GetAppDataDir(), "worktime_config.json");
                if (File.Exists(path))
                {
                    string raw = File.ReadAllText(path, Encoding.UTF8);
                    WorkTimeGlobalConfig cfg = _json.Deserialize<WorkTimeGlobalConfig>(raw);
                    if (cfg != null)
                    {
                        if (cfg.IdleTimeoutSeconds < 20) cfg.IdleTimeoutSeconds = 90;
                        if (cfg.GraceTailSeconds < 0 || cfg.GraceTailSeconds > cfg.IdleTimeoutSeconds) cfg.GraceTailSeconds = 12;
                        return cfg;
                    }
                }
            }
            catch { }
            return new WorkTimeGlobalConfig();
        }

        public static void SaveConfig(WorkTimeGlobalConfig cfg)
        {
            if (cfg == null) return;
            try
            {
                string path = Path.Combine(GetAppDataDir(), "worktime_config.json");
                File.WriteAllText(path, _json.Serialize(cfg), new UTF8Encoding(false));
            }
            catch { }
        }

        // =====================================================================
        // 1. 图纸内部 NOD 隐藏签名读取与写入
        // =====================================================================
        public static WorkTimeRecordData ReadFromDatabase(Database db)
        {
            WorkTimeRecordData data = new WorkTimeRecordData();
            if (db == null) return data;

            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DBDictionary nod = tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                    if (nod != null && nod.Contains(NOD_KEY))
                    {
                        Xrecord xrec = tr.GetObject(nod.GetAt(NOD_KEY), OpenMode.ForRead) as Xrecord;
                        if (xrec != null && xrec.Data != null)
                        {
                            StringBuilder sb = new StringBuilder();
                            foreach (TypedValue tv in xrec.Data)
                            {
                                if (tv.Value != null) sb.Append(tv.Value.ToString());
                            }
                            string raw = sb.ToString();
                            if (!string.IsNullOrEmpty(raw))
                            {
                                data = DecodeAndVerifySignedPayload(raw);
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }

            return data;
        }

        public static void WriteToDatabaseInTransaction(Database db, Transaction tr, WorkTimeRecordData data)
        {
            if (db == null || tr == null || data == null) return;

            string encoded = EncodeAndSignPayload(data);
            ResultBuffer rb = new ResultBuffer();
            for (int i = 0; i < encoded.Length; i += CHUNK_SIZE)
            {
                int len = Math.Min(CHUNK_SIZE, encoded.Length - i);
                rb.Add(new TypedValue((int)DxfCode.Text, encoded.Substring(i, len)));
            }

            DBDictionary nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (nod.Contains(NOD_KEY))
            {
                Xrecord xrec = (Xrecord)tr.GetObject(nod.GetAt(NOD_KEY), OpenMode.ForWrite);
                xrec.Data = rb;
            }
            else
            {
                nod.UpgradeOpen();
                Xrecord xrec = new Xrecord();
                xrec.Data = rb;
                nod.SetAt(NOD_KEY, xrec);
                tr.AddNewlyCreatedDBObject(xrec, true);
            }
            data.HasExistingRecord = true;
            data.IntegrityTamperDetected = false;
        }

        private static string EncodeAndSignPayload(WorkTimeRecordData data)
        {
            SerializedEnvelope env = new SerializedEnvelope();
            env.v = data.SchemaVersion > 0 ? data.SchemaVersion : 1;
            env.ts = Math.Max(0L, data.TotalActiveSeconds);
            env.sc = Math.Max(0, data.SessionCount);
            env.fin = data.IsFinalized ? 1 : 0;
            env.fa = data.FinalizedAt ?? "";
            env.fb = data.FinalizedBy ?? "";
            env.ofn = data.OriginFileName ?? "";
            env.lsa = data.LastSavedAt ?? "";
            env.le = data.LastEditor ?? "";
            env.dl = new List<string>();
            if (data.DailyLogs != null)
            {
                foreach (DailyWorkLog d in data.DailyLogs)
                {
                    if (!string.IsNullOrEmpty(d.Date) && d.ActiveSeconds > 0)
                    {
                        env.dl.Add(d.Date + ":" + d.ActiveSeconds.ToString());
                    }
                }
            }

            string json = _json.Serialize(env);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            string b64 = Convert.ToBase64String(bytes);
            string sig = ComputeHmacHex(b64);
            return b64 + "|" + sig;
        }

        private static WorkTimeRecordData DecodeAndVerifySignedPayload(string raw)
        {
            WorkTimeRecordData res = new WorkTimeRecordData();
            res.HasExistingRecord = true;

            int sep = raw.IndexOf('|');
            if (sep <= 0 || sep >= raw.Length - 1)
            {
                res.IntegrityTamperDetected = true;
                return res;
            }

            string b64 = raw.Substring(0, sep);
            string sig = raw.Substring(sep + 1);
            string expected = ComputeHmacHex(b64);
            if (!ConstantTimeEquals(sig, expected))
            {
                res.IntegrityTamperDetected = true;
                return res;
            }

            try
            {
                byte[] bytes = Convert.FromBase64String(b64);
                string json = Encoding.UTF8.GetString(bytes);
                SerializedEnvelope env = _json.Deserialize<SerializedEnvelope>(json);
                if (env == null)
                {
                    res.IntegrityTamperDetected = true;
                    return res;
                }

                res.SchemaVersion = env.v;
                res.TotalActiveSeconds = Math.Max(0L, env.ts);
                res.SessionCount = Math.Max(0, env.sc);
                res.IsFinalized = (env.fin == 1);
                res.FinalizedAt = env.fa ?? "";
                res.FinalizedBy = env.fb ?? "";
                res.OriginFileName = env.ofn ?? "";
                res.LastSavedAt = env.lsa ?? "";
                res.LastEditor = env.le ?? "";
                res.DailyLogs = new List<DailyWorkLog>();

                if (env.dl != null)
                {
                    foreach (string entry in env.dl)
                    {
                        int cIdx = entry.IndexOf(':');
                        if (cIdx > 0)
                        {
                            long sec;
                            if (long.TryParse(entry.Substring(cIdx + 1), out sec) && sec > 0)
                            {
                                res.DailyLogs.Add(new DailyWorkLog
                                {
                                    Date = entry.Substring(0, cIdx),
                                    ActiveSeconds = sec
                                });
                            }
                        }
                    }
                }
            }
            catch
            {
                res.IntegrityTamperDetected = true;
            }
            return res;
        }

        private static string ComputeHmacHex(string dataText)
        {
            using (HMACSHA256 hmac = new HMACSHA256(Encoding.UTF8.GetBytes(HMAC_SECRET)))
            {
                byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(dataText));
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        private static bool ConstantTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        // =====================================================================
        // 2. 崩溃闪退防丢工时心跳缓存
        // =====================================================================
        private static string GetCrashCachePath()
        {
            return Path.Combine(GetAppDataDir(), "worktime_crash_cache.json");
        }

        private static Dictionary<string, CrashCacheEntry> ReadCrashCacheMap()
        {
            try
            {
                string p = GetCrashCachePath();
                if (File.Exists(p))
                {
                    Dictionary<string, CrashCacheEntry> map =
                        _json.Deserialize<Dictionary<string, CrashCacheEntry>>(File.ReadAllText(p, Encoding.UTF8));
                    if (map != null) return new Dictionary<string, CrashCacheEntry>(map, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch { }
            return new Dictionary<string, CrashCacheEntry>(StringComparer.OrdinalIgnoreCase);
        }

        public static void SaveCrashHeartbeat(string filePath, long unsavedSeconds)
        {
            if (string.IsNullOrEmpty(filePath) || unsavedSeconds < 5) return;
            try
            {
                Dictionary<string, CrashCacheEntry> map = ReadCrashCacheMap();
                map[filePath] = new CrashCacheEntry
                {
                    FilePath = filePath,
                    UnsavedSeconds = unsavedSeconds,
                    TimestampUtc = DateTime.UtcNow.ToString("o")
                };
                File.WriteAllText(GetCrashCachePath(), _json.Serialize(map), new UTF8Encoding(false));
            }
            catch { }
        }

        public static long ConsumeCrashRecoverySeconds(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return 0;
            try
            {
                Dictionary<string, CrashCacheEntry> map = ReadCrashCacheMap();
                CrashCacheEntry entry;
                if (map.TryGetValue(filePath, out entry) && entry != null && entry.UnsavedSeconds > 0)
                {
                    long val = entry.UnsavedSeconds;
                    map.Remove(filePath);
                    File.WriteAllText(GetCrashCachePath(), _json.Serialize(map), new UTF8Encoding(false));
                    return val;
                }
            }
            catch { }
            return 0;
        }

        public static void ClearCrashHeartbeat(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return;
            try
            {
                Dictionary<string, CrashCacheEntry> map = ReadCrashCacheMap();
                if (map.Remove(filePath))
                {
                    File.WriteAllText(GetCrashCachePath(), _json.Serialize(map), new UTF8Encoding(false));
                }
            }
            catch { }
        }

        // =====================================================================
        // 3. 多图文件夹只读批量扫描与汇总导出
        // =====================================================================
        public static List<BatchDrawingWorkTimeRow> ScanFolderWorkTimes(string folderPath, bool includeSubDirs)
        {
            List<BatchDrawingWorkTimeRow> rows = new List<BatchDrawingWorkTimeRow>();
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return rows;

            SearchOption opt = includeSubDirs ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            string[] files = Directory.GetFiles(folderPath, "*.dwg", opt);

            foreach (string f in files)
            {
                BatchDrawingWorkTimeRow row = new BatchDrawingWorkTimeRow
                {
                    FileName = Path.GetFileName(f),
                    FullPath = f
                };

                string tempCopy = null;
                try
                {
                    using (Database db = new Database(false, true))
                    {
                        try
                        {
                            db.ReadDwgFile(f, FileOpenMode.OpenForReadAndAllShare, true, "");
                        }
                        catch
                        {
                            tempCopy = Path.Combine(Path.GetTempPath(), "xy_wt_" + Guid.NewGuid().ToString("N") + ".dwg");
                            File.Copy(f, tempCopy, true);
                            db.ReadDwgFile(tempCopy, FileOpenMode.OpenForReadAndAllShare, true, "");
                        }

                        WorkTimeRecordData data = ReadFromDatabase(db);
                        row.HasRecord = data.HasExistingRecord;
                        row.IsTampered = data.IntegrityTamperDetected;
                        row.TotalSeconds = data.TotalActiveSeconds;
                        row.SessionCount = data.SessionCount;
                        row.LastSavedAt = data.LastSavedAt;
                        row.LastEditor = data.LastEditor;
                        row.IsFinalized = data.IsFinalized;

                        if (data.IntegrityTamperDetected) row.StatusText = "⚠ 校验异常(疑似修改)";
                        else if (!data.HasExistingRecord) row.StatusText = "无工时记录";
                        else if (data.IsFinalized) row.StatusText = "🔒 已定稿封存";
                        else row.StatusText = "🟢 进行中";
                    }
                }
                catch
                {
                    row.StatusText = "读取失败/占锁";
                }
                finally
                {
                    if (!string.IsNullOrEmpty(tempCopy) && File.Exists(tempCopy))
                    {
                        try { File.Delete(tempCopy); } catch { }
                    }
                }

                rows.Add(row);
            }

            rows.Sort(delegate(BatchDrawingWorkTimeRow a, BatchDrawingWorkTimeRow b)
            {
                return b.TotalSeconds.CompareTo(a.TotalSeconds);
            });
            return rows;
        }

        public static void ExportBatchCsv(string outPath, IList<BatchDrawingWorkTimeRow> rows)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("文件名,状态,累计有效工时,累计小时(h),累计打开次数,最后保存时间,最后操作者,完整路径");
            if (rows != null)
            {
                foreach (BatchDrawingWorkTimeRow r in rows)
                {
                    double hours = r.TotalSeconds / 3600.0;
                    sb.AppendFormat("{0},{1},{2},{3:0.00},{4},{5},{6},{7}\r\n",
                        EscapeCsv(r.FileName),
                        EscapeCsv(r.StatusText),
                        EscapeCsv(FormatDurationHms(r.TotalSeconds)),
                        hours,
                        r.SessionCount,
                        EscapeCsv(r.LastSavedAt),
                        EscapeCsv(r.LastEditor),
                        EscapeCsv(r.FullPath));
                }
            }
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
        }

        public static string FormatDurationHms(long totalSeconds)
        {
            if (totalSeconds < 0) totalSeconds = 0;
            long h = totalSeconds / 3600;
            long m = (totalSeconds % 3600) / 60;
            long s = totalSeconds % 60;
            if (h > 0) return string.Format("{0}小时{1:00}分{2:00}秒", h, m, s);
            if (m > 0) return string.Format("{0}分{1:00}秒", m, s);
            return string.Format("{0}秒", s);
        }

        public static string FormatCompactHm(long totalSeconds)
        {
            if (totalSeconds < 0) totalSeconds = 0;
            long h = totalSeconds / 3600;
            long m = (totalSeconds % 3600) / 60;
            if (h > 0) return string.Format("{0}h{1:00}m", h, m);
            return string.Format("{0}m", m);
        }

        private static string EscapeCsv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Contains(",") || s.Contains("\"") || s.Contains("\r") || s.Contains("\n"))
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
    }
}
