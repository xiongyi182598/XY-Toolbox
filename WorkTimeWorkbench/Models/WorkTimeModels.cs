using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace WorkTimeWorkbench.Models
{
    public class DailyWorkLog
    {
        public string Date { get; set; }
        public long ActiveSeconds { get; set; }

        public DailyWorkLog()
        {
            Date = "";
        }
    }

    public class WorkTimeRecordData
    {
        public int SchemaVersion { get; set; }
        public long TotalActiveSeconds { get; set; }
        public int SessionCount { get; set; }
        public bool IsFinalized { get; set; }
        public string FinalizedAt { get; set; }
        public string FinalizedBy { get; set; }
        public string OriginFileName { get; set; }
        public string LastSavedAt { get; set; }
        public string LastEditor { get; set; }
        public List<DailyWorkLog> DailyLogs { get; set; }

        // 以下为运行时校验状态，不序列化进图纸
        public bool IntegrityTamperDetected { get; set; }
        public bool HasExistingRecord { get; set; }

        public WorkTimeRecordData()
        {
            SchemaVersion = 1;
            FinalizedAt = "";
            FinalizedBy = "";
            OriginFileName = "";
            LastSavedAt = "";
            LastEditor = "";
            DailyLogs = new List<DailyWorkLog>();
        }
    }

    public class WorkTimeGlobalConfig
    {
        public int IdleTimeoutSeconds { get; set; }
        public int GraceTailSeconds { get; set; }
        public bool ShowStatusBarPane { get; set; }

        public WorkTimeGlobalConfig()
        {
            IdleTimeoutSeconds = 90;
            GraceTailSeconds = 12;
            ShowStatusBarPane = true;
        }
    }

    public class WorkTimeSessionState
    {
        public Document Doc { get; set; }
        public Database Db { get; set; }
        public WorkTimeRecordData PersistedRecord { get; set; }
        public long UnsavedActiveSeconds { get; set; }
        public long UnsavedIdleTrimmedSeconds { get; set; }
        public Dictionary<string, long> UnsavedDailySeconds { get; set; }

        public DateTime LastActivityUtc { get; set; }
        public DateTime SessionStartUtc { get; set; }
        public bool IsActivelyCounting { get; set; }
        public bool IsPausedIdle { get; set; }
        public bool IsPausedFocusLost { get; set; }
        public bool PromptedSaveAsCheck { get; set; }
        public bool CrashRecoveryChecked { get; set; }
        public long SessionTotalActivityPings { get; set; }

        public long LiveTotalSeconds
        {
            get
            {
                long baseSec = PersistedRecord != null ? PersistedRecord.TotalActiveSeconds : 0;
                return baseSec + UnsavedActiveSeconds;
            }
        }

        public WorkTimeSessionState()
        {
            PersistedRecord = new WorkTimeRecordData();
            UnsavedDailySeconds = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            LastActivityUtc = DateTime.UtcNow;
            SessionStartUtc = DateTime.UtcNow;
        }
    }

    public class BatchDrawingWorkTimeRow
    {
        public string FileName { get; set; }
        public string FullPath { get; set; }
        public string StatusText { get; set; }
        public long TotalSeconds { get; set; }
        public int SessionCount { get; set; }
        public string LastSavedAt { get; set; }
        public string LastEditor { get; set; }
        public bool IsFinalized { get; set; }
        public bool IsTampered { get; set; }
        public bool HasRecord { get; set; }
    }
}
