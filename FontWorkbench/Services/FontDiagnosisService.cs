using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.GraphicsInterface;
using FontWorkbench.Models;

namespace FontWorkbench.Services
{
    public class FontDiagnosisResult
    {
        public List<FontIssueItem> IssueItems { get; set; }
        public List<string> AvailableBigFonts { get; set; }
        public List<string> AvailableWesternFonts { get; set; }
        public List<string> AvailableTtfFonts { get; set; }
        public string RecommendedBigFont { get; set; }
        public string RecommendedWesternFont { get; set; }

        public FontDiagnosisResult()
        {
            IssueItems = new List<FontIssueItem>();
            AvailableBigFonts = new List<string>();
            AvailableWesternFonts = new List<string>();
            AvailableTtfFonts = new List<string>();
        }
    }

    public static class FontDiagnosisService
    {
        private const string FixHistoryRegApp = "XY_FONTFIX";
        private static HashSet<string> _installedTtfFamilies;

        // 常见中文字体优先级候选
        private static readonly string[] CandidateBigFonts = new string[]
        {
            "gbcbig.shx", "hztxt.shx", "hz.shx", "china.shx", "bigfont.shx", "extfont.shx", "extfont2.shx", "cht.shx"
        };

        // 常见西文字体优先级候选
        private static readonly string[] CandidateWesternFonts = new string[]
        {
            "gbenor.shx", "txt.shx", "simplex.shx", "romans.shx", "isocp.shx", "complex.shx"
        };

        // 常见中文矢量 TTF 字体
        private static readonly string[] CandidateTtfFonts = new string[]
        {
            "仿宋", "仿宋_GB2312", "微软雅黑", "宋体", "黑体", "楷体", "Arial"
        };

        /// <summary>
        /// 检查 SHX 字体是否存在于本机 AutoCAD 字体搜索路径
        /// </summary>
        public static bool CheckShxFontExists(string fontFileName)
        {
            if (string.IsNullOrEmpty(fontFileName)) return false;
            string fontName = fontFileName.Trim();
            if (string.IsNullOrEmpty(fontName)) return false;

            if (!fontName.EndsWith(".shx", StringComparison.OrdinalIgnoreCase))
            {
                fontName += ".shx";
            }

            try
            {
                string path = HostApplicationServices.Current.FindFile(fontName, null, FindFileHint.FontFile);
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) return true;
            }
            catch { }

            // 备用兜底：检查 AutoCAD 主程序 Fonts 目录及 ACAD 环境变量路径
            try
            {
                string acadEnv = HostApplicationServices.Current.GetEnvironmentVariable("ACAD");
                if (!string.IsNullOrEmpty(acadEnv))
                {
                    string[] dirs = acadEnv.Split(';');
                    foreach (string d in dirs)
                    {
                        if (string.IsNullOrEmpty(d)) continue;
                        string cand = Path.Combine(d.Trim(), fontName);
                        if (File.Exists(cand)) return true;
                    }
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// 检查 TTF 字体是否安装在 Windows 系统中
        /// </summary>
        public static bool CheckTtfFontExists(string typefaceName)
        {
            if (string.IsNullOrEmpty(typefaceName)) return false;
            string name = typefaceName.Trim();
            EnsureTtfFamiliesLoaded();
            return _installedTtfFamilies.Contains(name);
        }

        private static void EnsureTtfFamiliesLoaded()
        {
            if (_installedTtfFamilies != null) return;
            _installedTtfFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var fam in System.Drawing.FontFamily.Families)
                {
                    _installedTtfFamilies.Add(fam.Name);
                }
            }
            catch { }
        }

        /// <summary>
        /// 获取本机可用的大字体列表
        /// </summary>
        public static List<string> GetAvailableBigFonts()
        {
            List<string> list = new List<string>();
            foreach (string f in CandidateBigFonts)
            {
                if (CheckShxFontExists(f) && !list.Contains(f))
                {
                    list.Add(f);
                }
            }
            // 扫描 AutoCAD Fonts 目录补齐其他大字体
            try
            {
                string fontDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fonts");
                if (Directory.Exists(fontDir))
                {
                    foreach (string file in Directory.GetFiles(fontDir, "*.shx"))
                    {
                        string fn = Path.GetFileName(file).ToLower();
                        if ((fn.Contains("big") || fn.Contains("gb") || fn.Contains("hz")) && !list.Contains(fn))
                        {
                            list.Add(fn);
                        }
                    }
                }
            }
            catch { }

            if (list.Count == 0) list.Add("gbcbig.shx");
            return list;
        }

        /// <summary>
        /// 获取本机可用的西文 SHX 字体列表
        /// </summary>
        public static List<string> GetAvailableWesternFonts()
        {
            List<string> list = new List<string>();
            foreach (string f in CandidateWesternFonts)
            {
                if (CheckShxFontExists(f) && !list.Contains(f))
                {
                    list.Add(f);
                }
            }
            if (list.Count == 0) list.Add("gbenor.shx");
            return list;
        }

        /// <summary>
        /// 获取本机可用的 TTF 字体列表
        /// </summary>
        public static List<string> GetAvailableTtfFonts()
        {
            EnsureTtfFamiliesLoaded();
            List<string> list = new List<string>();
            foreach (string cand in CandidateTtfFonts)
            {
                if (_installedTtfFamilies.Contains(cand) && !list.Contains(cand))
                {
                    list.Add(cand);
                }
            }
            if (list.Count == 0) list.Add("仿宋");
            return list;
        }

        public static bool ContainsChinese(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= 0x4E00 && c <= 0x9FFF) ||
                    (c >= 0x3400 && c <= 0x4DBF) ||
                    (c >= 0x3000 && c <= 0x303F) ||
                    (c >= 0xFF00 && c <= 0xFFEF))
                {
                    return true;
                }
            }
            return false;
        }

        private static void RecordStyleUsage(
            Dictionary<ObjectId, int> styleCounts,
            Dictionary<ObjectId, bool> styleHasChinese,
            ObjectId styleId,
            string textContent)
        {
            if (styleId.IsNull || !styleId.IsValid) return;

            if (!styleCounts.ContainsKey(styleId))
            {
                styleCounts[styleId] = 0;
                styleHasChinese[styleId] = false;
            }
            styleCounts[styleId]++;

            if (!string.IsNullOrEmpty(textContent) && ContainsChinese(textContent))
            {
                styleHasChinese[styleId] = true;
            }
        }

        private static bool TryCleanMTextFontOverride(string contents, out string cleaned)
        {
            cleaned = contents;
            if (string.IsNullOrEmpty(contents)) return false;

            if (contents.IndexOf("\\f", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                cleaned = Regex.Replace(contents, @"\\[fF][^;]*;", "");
                return !string.Equals(contents, cleaned, StringComparison.Ordinal);
            }
            return false;
        }

        private static bool TryParsePositiveDouble(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(text)) return false;
            string trimmed = text.Trim();
            if (string.IsNullOrEmpty(trimmed)) return false;
            if (double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) && value > 0)
            {
                return true;
            }
            if (double.TryParse(trimmed, out value) && value > 0)
            {
                return true;
            }
            value = 0;
            return false;
        }

        private static bool ReadFixHistoryXData(TextStyleTableRecord rec, out string originalSummary)
        {
            originalSummary = null;
            if (rec == null) return false;
            try
            {
                ResultBuffer rb = rec.GetXDataForApplication(FixHistoryRegApp);
                if (rb == null) return false;
                using (rb)
                {
                    TypedValue[] vals = rb.AsArray();
                    if (vals != null && vals.Length >= 2 && vals[1].Value != null)
                    {
                        originalSummary = vals[1].Value.ToString();
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void WriteFixHistoryXData(Transaction tr, Database db, TextStyleTableRecord rec, string originalSummary)
        {
            if (tr == null || db == null || rec == null) return;
            try
            {
                RegAppTable rat = tr.GetObject(db.RegAppTableId, OpenMode.ForRead) as RegAppTable;
                if (rat != null && !rat.Has(FixHistoryRegApp))
                {
                    rat.UpgradeOpen();
                    RegAppTableRecord regRec = new RegAppTableRecord();
                    regRec.Name = FixHistoryRegApp;
                    rat.Add(regRec);
                    tr.AddNewlyCreatedDBObject(regRec, true);
                }

                string safeOrig = string.IsNullOrEmpty(originalSummary) ? "(未知)" : originalSummary;
                using (ResultBuffer rb = new ResultBuffer(
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName, FixHistoryRegApp),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, safeOrig),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))))
                {
                    rec.XData = rb;
                }
            }
            catch { }
        }

        private static bool TryParseTtfChoice(string choice, out string ttfFamily)
        {
            ttfFamily = null;
            if (string.IsNullOrEmpty(choice)) return false;

            string trimmed = choice.Trim();
            if (trimmed.StartsWith("[TTF]", StringComparison.OrdinalIgnoreCase))
            {
                string name = trimmed.Substring(5).Trim();
                if (!string.IsNullOrEmpty(name))
                {
                    ttfFamily = name;
                    return true;
                }
                return false;
            }

            if (!trimmed.EndsWith(".shx", StringComparison.OrdinalIgnoreCase) && CheckTtfFontExists(trimmed))
            {
                ttfFamily = trimmed;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 全面对当前 DWG 图纸的文字样式及图元使用情况进行体检诊断
        /// </summary>
        public static FontDiagnosisResult ScanDatabase(Database db)
        {
            FontDiagnosisResult result = new FontDiagnosisResult();
            result.AvailableBigFonts = GetAvailableBigFonts();
            result.AvailableWesternFonts = GetAvailableWesternFonts();
            result.AvailableTtfFonts = GetAvailableTtfFonts();

            result.RecommendedBigFont = result.AvailableBigFonts.Count > 0 ? result.AvailableBigFonts[0] : "gbcbig.shx";
            result.RecommendedWesternFont = result.AvailableWesternFonts.Count > 0 ? result.AvailableWesternFonts[0] : "gbenor.shx";

            // 将本机可用的常用 TTF 字体（宋体、黑体、仿宋、微软雅黑等）一并加入替换下拉列表
            foreach (string ttf in result.AvailableTtfFonts)
            {
                string ttfOption = "[TTF] " + ttf;
                if (!result.AvailableBigFonts.Contains(ttfOption))
                {
                    result.AvailableBigFonts.Add(ttfOption);
                }
            }

            // 统计每个 TextStyleId 对应的文字实体数量以及是否包含中文字符
            Dictionary<ObjectId, int> styleCounts = new Dictionary<ObjectId, int>();
            Dictionary<ObjectId, bool> styleHasChinese = new Dictionary<ObjectId, bool>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (bt != null)
                {
                    foreach (ObjectId btrId in bt)
                    {
                        BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                        if (btr == null) continue;

                        foreach (ObjectId entId in btr)
                        {
                            Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                            if (ent == null) continue;

                            DBText dbText = ent as DBText;
                            if (dbText != null)
                            {
                                RecordStyleUsage(styleCounts, styleHasChinese, dbText.TextStyleId, dbText.TextString);
                                continue;
                            }

                            MText mText = ent as MText;
                            if (mText != null)
                            {
                                RecordStyleUsage(styleCounts, styleHasChinese, mText.TextStyleId, mText.Contents);
                                continue;
                            }

                            BlockReference blockRef = ent as BlockReference;
                            if (blockRef != null)
                            {
                                if (blockRef.AttributeCollection != null)
                                {
                                    foreach (ObjectId attId in blockRef.AttributeCollection)
                                    {
                                        try
                                        {
                                            AttributeReference attRef = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                                            if (attRef == null) continue;

                                            string attText = attRef.TextString;
                                            if (attRef.IsMTextAttribute)
                                            {
                                                MText attMText = attRef.MTextAttribute;
                                                if (attMText != null)
                                                {
                                                    if (!string.IsNullOrEmpty(attMText.Contents))
                                                    {
                                                        attText = string.IsNullOrEmpty(attText)
                                                            ? attMText.Contents
                                                            : (attText + attMText.Contents);
                                                    }
                                                    if (attMText.TextStyleId.IsValid && !attMText.TextStyleId.IsNull && attMText.TextStyleId != attRef.TextStyleId)
                                                    {
                                                        RecordStyleUsage(styleCounts, styleHasChinese, attMText.TextStyleId, attMText.Contents);
                                                    }
                                                }
                                            }
                                            RecordStyleUsage(styleCounts, styleHasChinese, attRef.TextStyleId, attText);
                                        }
                                        catch { }
                                    }
                                }
                                continue;
                            }

                            Dimension dim = ent as Dimension;
                            if (dim != null)
                            {
                                ObjectId dimTextStyleId = ObjectId.Null;
                                ObjectId dimStyleId = dim.DimensionStyle;
                                if (dimStyleId.IsValid && !dimStyleId.IsNull)
                                {
                                    DimStyleTableRecord dstr = tr.GetObject(dimStyleId, OpenMode.ForRead) as DimStyleTableRecord;
                                    if (dstr != null) dimTextStyleId = dstr.Dimtxsty;
                                }
                                RecordStyleUsage(styleCounts, styleHasChinese, dimTextStyleId, dim.DimensionText);
                                continue;
                            }

                            Leader ldr = ent as Leader;
                            if (ldr != null)
                            {
                                string ldrText = null;
                                try
                                {
                                    if (ldr.Annotation.IsValid && !ldr.Annotation.IsNull)
                                    {
                                        MText annoMt = tr.GetObject(ldr.Annotation, OpenMode.ForRead) as MText;
                                        if (annoMt != null) ldrText = annoMt.Contents;
                                    }
                                }
                                catch { }
                                RecordStyleUsage(styleCounts, styleHasChinese, ldr.TextStyleId, ldrText);
                                continue;
                            }

                            MLeader ml = ent as MLeader;
                            if (ml != null)
                            {
                                string mlText = null;
                                if (ml.ContentType == ContentType.MTextContent)
                                {
                                    MText mlMText = ml.MText;
                                    if (mlMText != null) mlText = mlMText.Contents;
                                }
                                RecordStyleUsage(styleCounts, styleHasChinese, ml.TextStyleId, mlText);
                                continue;
                            }

                            Table tbl = ent as Table;
                            if (tbl != null)
                            {
                                try
                                {
                                    int rows = tbl.Rows.Count;
                                    int cols = tbl.Columns.Count;
                                    for (int r = 0; r < rows; r++)
                                    {
                                        for (int c = 0; c < cols; c++)
                                        {
                                            Cell cell = tbl.Cells[r, c];
                                            if (cell == null) continue;
                                            ObjectId cellStyleId = cell.TextStyleId.HasValue ? cell.TextStyleId.Value : ObjectId.Null;
                                            RecordStyleUsage(styleCounts, styleHasChinese, cellStyleId, cell.TextString);
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }

                // 诊断文字样式表
                TextStyleTable tst = tr.GetObject(db.TextStyleTableId, OpenMode.ForRead) as TextStyleTable;
                if (tst != null)
                {
                    foreach (ObjectId styleId in tst)
                    {
                        TextStyleTableRecord rec = tr.GetObject(styleId, OpenMode.ForRead) as TextStyleTableRecord;
                        if (rec == null) continue;

                        FontIssueItem item = new FontIssueItem();
                        item.TextStyleId = styleId;
                        item.StyleName = rec.Name;
                        item.IsDependent = rec.IsDependent;
                        item.OriginalPrimaryFont = rec.FileName ?? "";
                        item.OriginalBigFont = rec.BigFontFileName ?? "";
                        item.CurrentTextSize = rec.TextSize;
                        item.CurrentWidthFactor = rec.XScale;

                        string historyOrig;
                        if (ReadFixHistoryXData(rec, out historyOrig))
                        {
                            item.IsPreviouslyFixed = true;
                            item.OriginalHistorySummary = historyOrig;
                        }

                        bool isTtf = !string.IsNullOrEmpty(rec.Font.TypeFace);
                        item.IsTTF = isTtf;
                        item.OriginalTtfFace = isTtf ? rec.Font.TypeFace : "";

                        int count = 0;
                        styleCounts.TryGetValue(styleId, out count);
                        item.AffectedEntityCount = count;

                        bool hasChinese = false;
                        styleHasChinese.TryGetValue(styleId, out hasChinese);
                        item.HasChineseEntities = hasChinese;

                        // 缺失诊断
                        if (isTtf)
                        {
                            bool ttfExists = CheckTtfFontExists(item.OriginalTtfFace);
                            item.IsPrimaryMissing = !ttfExists;
                            item.IsBigFontMissing = false;

                            if (!ttfExists)
                            {
                                item.IssueType = FontIssueType.MissingTTF;
                                item.IssueDescription = string.Format("缺少矢量字体: {0}", item.OriginalTtfFace);
                                // 推荐智能替换
                                string ttfName = item.OriginalTtfFace;
                                if (ttfName.Contains("仿宋") && CheckTtfFontExists("仿宋"))
                                {
                                    item.TargetTtfFamily = "仿宋";
                                }
                                else if (ttfName.Contains("黑体") && CheckTtfFontExists("黑体"))
                                {
                                    item.TargetTtfFamily = "黑体";
                                }
                                else if (ttfName.Contains("楷体") && CheckTtfFontExists("楷体"))
                                {
                                    item.TargetTtfFamily = "楷体";
                                }
                                else
                                {
                                    item.TargetTtfFamily = result.AvailableTtfFonts.Count > 0 ? result.AvailableTtfFonts[0] : "仿宋";
                                }
                                item.TargetPrimaryFont = "";
                                item.TargetBigFont = "[TTF] " + item.TargetTtfFamily;
                                item.IsSelected = true;
                            }
                            else
                            {
                                item.IssueType = FontIssueType.Healthy;
                                item.IssueDescription = item.IsPreviouslyFixed
                                    ? string.Format("已由工具箱修复 (原: {0})", item.OriginalHistorySummary)
                                    : "正常 (矢量字体已安装)";
                                item.TargetTtfFamily = item.OriginalTtfFace;
                                item.TargetPrimaryFont = "";
                                item.TargetBigFont = "[TTF] " + item.OriginalTtfFace;
                                item.IsSelected = false;
                                item.Status = item.IsPreviouslyFixed ? "已修复(历史)" : "正常";
                            }
                        }
                        else
                        {
                            // SHX 字体诊断
                            bool hasPrimary = !string.IsNullOrEmpty(item.OriginalPrimaryFont);
                            bool primaryExists = hasPrimary ? CheckShxFontExists(item.OriginalPrimaryFont) : true;
                            item.IsPrimaryMissing = hasPrimary && !primaryExists;

                            bool hasBig = !string.IsNullOrEmpty(item.OriginalBigFont);
                            bool bigExists = hasBig ? CheckShxFontExists(item.OriginalBigFont) : true;
                            item.IsBigFontMissing = hasBig && !bigExists;

                            // 默认目标保留原有值（如果存在）
                            item.TargetPrimaryFont = primaryExists && hasPrimary ? item.OriginalPrimaryFont : result.RecommendedWesternFont;
                            item.TargetBigFont = bigExists && hasBig ? item.OriginalBigFont : result.RecommendedBigFont;

                            if (item.IsPrimaryMissing && item.IsBigFontMissing)
                            {
                                item.IssueType = FontIssueType.MissingBoth;
                                item.IssueDescription = string.Format("主字体({0})和大字体({1})均缺失", item.OriginalPrimaryFont, item.OriginalBigFont);
                                item.IsSelected = true;
                            }
                            else if (item.IsBigFontMissing)
                            {
                                item.IssueType = FontIssueType.MissingBigFont;
                                item.IssueDescription = string.Format("缺少大字体: {0} (导致中文显示为 ?????)", item.OriginalBigFont);
                                item.TargetPrimaryFont = hasPrimary ? item.OriginalPrimaryFont : result.RecommendedWesternFont;
                                item.TargetBigFont = result.RecommendedBigFont;
                                item.IsSelected = true;
                            }
                            else if (item.IsPrimaryMissing)
                            {
                                item.IssueType = FontIssueType.MissingPrimaryFont;
                                item.IssueDescription = string.Format("缺少西文字体: {0}", item.OriginalPrimaryFont);
                                item.TargetPrimaryFont = result.RecommendedWesternFont;
                                item.TargetBigFont = hasBig ? item.OriginalBigFont : result.RecommendedBigFont;
                                item.IsSelected = true;
                            }
                            else if (!hasBig && hasChinese)
                            {
                                // 单字节西文字体无大字体，但实际有中文内容 -> 必然显示为 ?????
                                item.IssueType = FontIssueType.NoBigFontForChinese;
                                item.IssueDescription = "未配置大字体但包含中文 (单字节字体导致中文显示为 ?????)";
                                item.TargetPrimaryFont = hasPrimary ? item.OriginalPrimaryFont : result.RecommendedWesternFont;
                                item.TargetBigFont = result.RecommendedBigFont;
                                item.IsSelected = true;
                            }
                            else
                            {
                                item.IssueType = FontIssueType.Healthy;
                                item.IssueDescription = item.IsPreviouslyFixed
                                    ? string.Format("已由工具箱修复 (原: {0})", item.OriginalHistorySummary)
                                    : "正常 (字体完整)";
                                item.IsSelected = false;
                                item.Status = item.IsPreviouslyFixed ? "已修复(历史)" : "正常";
                            }
                        }

                        result.IssueItems.Add(item);
                    }
                }

                tr.Commit();
            }

            // 排序：有问题的排在前面，按受影响图元数量降序排列
            result.IssueItems.Sort((a, b) =>
            {
                if (a.IssueType != FontIssueType.Healthy && b.IssueType == FontIssueType.Healthy) return -1;
                if (a.IssueType == FontIssueType.Healthy && b.IssueType != FontIssueType.Healthy) return 1;
                return b.AffectedEntityCount.CompareTo(a.AffectedEntityCount);
            });

            return result;
        }

        /// <summary>
        /// 执行批量字体修复 (带文档锁 DocumentLock 与外部参照 Xref 智能保护)
        /// </summary>
        public static void ApplyFontFixes(
            Document doc,
            Database db,
            IEnumerable<FontIssueItem> itemsToFix,
            bool updateAcadFmp,
            bool cleanMTextOverrides,
            out int stylesFixedCount,
            out int mtextsCleanedCount,
            out int fmpRulesAddedCount)
        {
            stylesFixedCount = 0;
            mtextsCleanedCount = 0;
            fmpRulesAddedCount = 0;

            if (db == null && doc != null) db = doc.Database;
            if (db == null) return;

            List<KeyValuePair<string, string>> fmpMappings = new List<KeyValuePair<string, string>>();
            HashSet<ObjectId> modifiedStyleIds = new HashSet<ObjectId>();
            Dictionary<ObjectId, double> styleHeightOverrides = new Dictionary<ObjectId, double>();
            Dictionary<ObjectId, double> styleWidthOverrides = new Dictionary<ObjectId, double>();

            DocumentLock docLock = null;
            if (doc != null)
            {
                try { docLock = doc.LockDocument(); } catch { }
            }

            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (FontIssueItem item in itemsToFix)
                    {
                        if (item.TextStyleId.IsNull || !item.TextStyleId.IsValid) continue;

                        // 外部参照 (XREF) 依赖的文字样式在宿主图中属于只读实体，通过写入 acad.fmp 映射规则全局自动解决
                        if (item.IsDependent)
                        {
                            item.Status = "已映射(参照)";
                            stylesFixedCount++;

                            if (updateAcadFmp)
                            {
                                if (item.IsTTF && !string.IsNullOrEmpty(item.OriginalTtfFace) && !string.IsNullOrEmpty(item.TargetTtfFamily))
                                {
                                    fmpMappings.Add(new KeyValuePair<string, string>(item.OriginalTtfFace, item.TargetTtfFamily));
                                }
                                else
                                {
                                    if (item.IsBigFontMissing && !string.IsNullOrEmpty(item.OriginalBigFont) && !string.IsNullOrEmpty(item.TargetBigFont))
                                    {
                                        fmpMappings.Add(new KeyValuePair<string, string>(item.OriginalBigFont, item.TargetBigFont));
                                    }
                                    if (item.IsPrimaryMissing && !string.IsNullOrEmpty(item.OriginalPrimaryFont) && !string.IsNullOrEmpty(item.TargetPrimaryFont))
                                    {
                                        fmpMappings.Add(new KeyValuePair<string, string>(item.OriginalPrimaryFont, item.TargetPrimaryFont));
                                    }
                                }
                            }
                            continue;
                        }

                        // 宿主图本地文字样式：直接安全修改文字样式表记录
                        try
                        {
                            TextStyleTableRecord rec = tr.GetObject(item.TextStyleId, OpenMode.ForWrite) as TextStyleTableRecord;
                            if (rec == null) continue;

                            // 保留最初的原字体历史记录（避免多次重换覆盖掉最初的原字体）
                            string historyOrig;
                            if (!ReadFixHistoryXData(rec, out historyOrig))
                            {
                                historyOrig = item.DisplaySummary;
                            }

                            string targetTtf;
                            bool applyAsTtf = TryParseTtfChoice(item.TargetBigFont, out targetTtf);
                            if (!applyAsTtf && item.IsTTF && string.IsNullOrEmpty(item.TargetBigFont) && !string.IsNullOrEmpty(item.TargetTtfFamily))
                            {
                                targetTtf = item.TargetTtfFamily;
                                applyAsTtf = true;
                            }

                            if (applyAsTtf && !string.IsNullOrEmpty(targetTtf))
                            {
                                // 必须先清空 SHX 路径再设置 FontDescriptor，否则部分 AutoCAD 版本会重置 Font
                                rec.FileName = "";
                                rec.BigFontFileName = "";
                                rec.Font = new FontDescriptor(targetTtf, false, false, 134, 0);
                                item.Status = "已修复(TTF)";
                                stylesFixedCount++;
                                modifiedStyleIds.Add(item.TextStyleId);

                                if (updateAcadFmp && item.IsTTF && !string.IsNullOrEmpty(item.OriginalTtfFace))
                                {
                                    fmpMappings.Add(new KeyValuePair<string, string>(item.OriginalTtfFace, targetTtf));
                                }
                            }
                            else
                            {
                                // SHX 字体替换：先清空 TTF 描述再设置 SHX 主字体与大字体
                                rec.Font = new FontDescriptor("", false, false, 0, 0);
                                if (!string.IsNullOrEmpty(item.TargetPrimaryFont))
                                {
                                    rec.FileName = item.TargetPrimaryFont;
                                }
                                rec.BigFontFileName = item.TargetBigFont ?? "";

                                item.Status = "已修复";
                                stylesFixedCount++;
                                modifiedStyleIds.Add(item.TextStyleId);

                                if (updateAcadFmp)
                                {
                                    if (item.IsBigFontMissing && !string.IsNullOrEmpty(item.OriginalBigFont) && !string.IsNullOrEmpty(item.TargetBigFont))
                                    {
                                        fmpMappings.Add(new KeyValuePair<string, string>(item.OriginalBigFont, item.TargetBigFont));
                                    }
                                    if (item.IsPrimaryMissing && !string.IsNullOrEmpty(item.OriginalPrimaryFont) && !string.IsNullOrEmpty(item.TargetPrimaryFont))
                                    {
                                        fmpMappings.Add(new KeyValuePair<string, string>(item.OriginalPrimaryFont, item.TargetPrimaryFont));
                                    }
                                }
                            }

                            // 可选修改字高与宽度因子（留空则保持当前默认）
                            double targetH;
                            if (TryParsePositiveDouble(item.TargetTextHeightText, out targetH))
                            {
                                rec.TextSize = targetH;
                                styleHeightOverrides[item.TextStyleId] = targetH;
                            }

                            double targetW;
                            if (TryParsePositiveDouble(item.TargetWidthFactorText, out targetW))
                            {
                                rec.XScale = targetW;
                                styleWidthOverrides[item.TextStyleId] = targetW;
                            }

                            WriteFixHistoryXData(tr, db, rec, historyOrig);
                        }
                        catch { }
                    }

                    // 清理 MText 行内字体硬编码覆盖 (严格跳过外部参照块，杜绝 eLockViolation / eNotApplicable)
                    if (cleanMTextOverrides)
                    {
                        try
                        {
                            BlockTable bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                            if (bt != null)
                            {
                                foreach (ObjectId btrId in bt)
                                {
                                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                                    if (btr == null || btr.IsFromExternalReference || btr.IsDependent) continue;

                                    foreach (ObjectId entId in btr)
                                    {
                                        try
                                        {
                                            Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                                            if (ent == null) continue;

                                            MText mt = ent as MText;
                                            if (mt != null)
                                            {
                                                string cleaned;
                                                if (TryCleanMTextFontOverride(mt.Contents, out cleaned))
                                                {
                                                    mt.UpgradeOpen();
                                                    mt.Contents = cleaned;
                                                    mtextsCleanedCount++;
                                                }
                                                continue;
                                            }

                                            BlockReference br = ent as BlockReference;
                                            if (br != null && br.AttributeCollection != null)
                                            {
                                                foreach (ObjectId attId in br.AttributeCollection)
                                                {
                                                    try
                                                    {
                                                        AttributeReference attRef = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                                                        if (attRef == null || !attRef.IsMTextAttribute) continue;

                                                        // 直接清理 TextString 中的行内字体格式，避免覆写 MTextAttribute 导致块内旋转/镜像方向改变
                                                        string rawText = attRef.TextString;
                                                        string cleaned;
                                                        if (TryCleanMTextFontOverride(rawText, out cleaned))
                                                        {
                                                            attRef.UpgradeOpen();
                                                            attRef.TextString = cleaned;
                                                            attRef.RecordGraphicsModified(true);
                                                            mtextsCleanedCount++;
                                                        }
                                                    }
                                                    catch { }
                                                }
                                                continue;
                                            }

                                            MLeader ml = ent as MLeader;
                                            if (ml != null && ml.ContentType == ContentType.MTextContent)
                                            {
                                                MText mlMt = ml.MText;
                                                if (mlMt != null)
                                                {
                                                    string cleaned;
                                                    if (TryCleanMTextFontOverride(mlMt.Contents, out cleaned))
                                                    {
                                                        mlMt.Contents = cleaned;
                                                        ml.UpgradeOpen();
                                                        ml.MText = mlMt;
                                                        mtextsCleanedCount++;
                                                    }
                                                }
                                            }
                                        }
                                        catch { }
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    tr.Commit();
                }

                // 字体切换或字高/宽度因子修改后，同步图元属性并对非默认左对齐文字重新按原 AlignmentPoint 对齐，保持居中/右对齐等原位不变
                if (modifiedStyleIds.Count > 0 || styleHeightOverrides.Count > 0 || styleWidthOverrides.Count > 0)
                {
                    using (Transaction alignTr = db.TransactionManager.StartTransaction())
                    {
                        BlockTable bt = alignTr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                        if (bt != null)
                        {
                            foreach (ObjectId btrId in bt)
                            {
                                BlockTableRecord btr = alignTr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                                if (btr == null || btr.IsFromExternalReference || btr.IsDependent) continue;

                                foreach (ObjectId entId in btr)
                                {
                                    try
                                    {
                                        Entity ent = alignTr.GetObject(entId, OpenMode.ForRead) as Entity;
                                        if (ent == null) continue;

                                        DBText dbTxt = ent as DBText;
                                        if (dbTxt != null)
                                        {
                                            ObjectId sid = dbTxt.TextStyleId;
                                            bool needAdjust = modifiedStyleIds.Contains(sid) && dbTxt.Justify != AttachmentPoint.BaseLeft;
                                            double hVal;
                                            if (styleHeightOverrides.TryGetValue(sid, out hVal))
                                            {
                                                dbTxt.UpgradeOpen();
                                                dbTxt.Height = hVal;
                                                needAdjust = dbTxt.Justify != AttachmentPoint.BaseLeft;
                                            }
                                            double wVal;
                                            if (styleWidthOverrides.TryGetValue(sid, out wVal))
                                            {
                                                dbTxt.UpgradeOpen();
                                                dbTxt.WidthFactor = wVal;
                                                needAdjust = dbTxt.Justify != AttachmentPoint.BaseLeft;
                                            }
                                            if (needAdjust)
                                            {
                                                dbTxt.UpgradeOpen();
                                                dbTxt.AdjustAlignment(db);
                                            }
                                            continue;
                                        }

                                        MText mt = ent as MText;
                                        if (mt != null)
                                        {
                                            double hVal;
                                            if (styleHeightOverrides.TryGetValue(mt.TextStyleId, out hVal))
                                            {
                                                mt.UpgradeOpen();
                                                mt.TextHeight = hVal;
                                            }
                                            continue;
                                        }

                                        BlockReference br = ent as BlockReference;
                                        if (br != null && br.AttributeCollection != null)
                                        {
                                            foreach (ObjectId attId in br.AttributeCollection)
                                            {
                                                try
                                                {
                                                    AttributeReference attRef = alignTr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                                                    if (attRef == null) continue;

                                                    ObjectId sid = attRef.TextStyleId;
                                                    bool needAdjust = modifiedStyleIds.Contains(sid) && attRef.Justify != AttachmentPoint.BaseLeft;
                                                    double hVal;
                                                    if (styleHeightOverrides.TryGetValue(sid, out hVal))
                                                    {
                                                        attRef.UpgradeOpen();
                                                        attRef.Height = hVal;
                                                        needAdjust = attRef.Justify != AttachmentPoint.BaseLeft;
                                                    }
                                                    double wVal;
                                                    if (styleWidthOverrides.TryGetValue(sid, out wVal))
                                                    {
                                                        attRef.UpgradeOpen();
                                                        attRef.WidthFactor = wVal;
                                                        needAdjust = attRef.Justify != AttachmentPoint.BaseLeft;
                                                    }
                                                    if (needAdjust)
                                                    {
                                                        attRef.UpgradeOpen();
                                                        attRef.AdjustAlignment(db);
                                                    }
                                                }
                                                catch { }
                                            }
                                        }
                                    }
                                    catch { }
                                }
                            }
                        }
                        alignTr.Commit();
                    }
                }
            }
            finally
            {
                if (docLock != null)
                {
                    try { docLock.Dispose(); } catch { }
                }
            }

            // 同步写入 acad.fmp
            if (updateAcadFmp && fmpMappings.Count > 0)
            {
                fmpRulesAddedCount = AppendToAcadFmp(fmpMappings);
            }

            // 触发全图显式重生成，确保所有视口文字立即脱去问号恢复显示
            try
            {
                if (doc != null && doc.Editor != null)
                {
                    doc.Editor.Regen();
                }
                else
                {
                    Editor ed = Application.DocumentManager.MdiActiveDocument.Editor;
                    if (ed != null) ed.Regen();
                }
            }
            catch { }
        }

        public static void ApplyFontFixes(
            Database db,
            IEnumerable<FontIssueItem> itemsToFix,
            bool updateAcadFmp,
            bool cleanMTextOverrides,
            out int stylesFixedCount,
            out int mtextsCleanedCount,
            out int fmpRulesAddedCount)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            ApplyFontFixes(doc, db, itemsToFix, updateAcadFmp, cleanMTextOverrides, out stylesFixedCount, out mtextsCleanedCount, out fmpRulesAddedCount);
        }

        /// <summary>
        /// 将缺失字体与替换字体的映射规则安全写入本机的 acad.fmp 映射表
        /// </summary>
        public static int AppendToAcadFmp(List<KeyValuePair<string, string>> mappings)
        {
            if (mappings == null || mappings.Count == 0) return 0;

            string fmpPath = GetAcadFmpPath();
            if (string.IsNullOrEmpty(fmpPath) || !File.Exists(fmpPath)) return 0;

            int addedCount = 0;
            try
            {
                string[] lines = File.ReadAllLines(fmpPath, Encoding.Default);
                HashSet<string> existingRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (string line in lines)
                {
                    string trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(";")) continue;
                    int semi = trimmed.IndexOf(';');
                    if (semi > 0)
                    {
                        string src = trimmed.Substring(0, semi).Trim();
                        existingRules.Add(src);
                    }
                }

                List<string> appendLines = new List<string>();
                appendLines.Add("");
                appendLines.Add("; --- [XY工具箱] 智能字体修复自动映射规则 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ---");

                foreach (var pair in mappings)
                {
                    string src = pair.Key.Trim();
                    string dst = pair.Value.Trim();
                    if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(dst)) continue;

                    string srcNoExt = Path.GetFileNameWithoutExtension(src);
                    string dstNoExt = Path.GetFileNameWithoutExtension(dst);

                    // 写入完整名规则 (如 tssdchn.shx;gbcbig.shx)
                    if (!existingRules.Contains(src))
                    {
                        appendLines.Add(string.Format("{0};{1}", src, dst));
                        existingRules.Add(src);
                        addedCount++;
                    }

                    // 写入无后缀名规则 (如 tssdchn;gbcbig.shx)
                    if (!string.Equals(src, srcNoExt, StringComparison.OrdinalIgnoreCase) && !existingRules.Contains(srcNoExt))
                    {
                        appendLines.Add(string.Format("{0};{1}", srcNoExt, dst));
                        existingRules.Add(srcNoExt);
                        addedCount++;
                    }
                }

                if (addedCount > 0)
                {
                    File.AppendAllLines(fmpPath, appendLines, Encoding.Default);
                }
            }
            catch { }

            return addedCount;
        }

        private static string GetAcadFmpPath()
        {
            try
            {
                object fontMapVar = Application.GetSystemVariable("FONTMAP");
                if (fontMapVar != null)
                {
                    string p = fontMapVar.ToString();
                    if (File.Exists(p)) return p;
                }
            }
            catch { }

            try
            {
                string p = HostApplicationServices.Current.FindFile("acad.fmp", null, FindFileHint.Default);
                if (File.Exists(p)) return p;
            }
            catch { }

            // 遍历 Roaming Autodesk 目录
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string autodeskDir = Path.Combine(appData, "Autodesk");
                if (Directory.Exists(autodeskDir))
                {
                    string[] matches = Directory.GetFiles(autodeskDir, "acad.fmp", SearchOption.AllDirectories);
                    if (matches != null && matches.Length > 0)
                    {
                        return matches[0];
                    }
                }
            }
            catch { }

            return null;
        }
    }
}
