using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using FontWorkbench.Services;

namespace TextFilterWorkbench.Services
{
    /// <summary>
    /// 供用户选择的字体条目（区分 TTF 矢量字体与 SHX 西文+大字体工程组合）
    /// </summary>
    public class FontChoiceItem
    {
        public string DisplayName { get; set; }
        public bool IsShxCombo { get; set; }
        public string PrimaryFont { get; set; }
        public string BigFont { get; set; }
        public string SuggestedStyleTag { get; set; }
        public bool IsPreset { get; set; }

        public override string ToString()
        {
            return DisplayName ?? "";
        }
    }

    /// <summary>
    /// 批量换字体 / 改属性参数配置
    /// </summary>
    public class TextFontReplaceOptions
    {
        public FontChoiceItem TargetFont { get; set; }
        public string ExplicitStyleName { get; set; }
        public double? NewHeight { get; set; }
        public double? NewRotationDegrees { get; set; }
        public bool? SetVerticalStyle { get; set; }
        public short? NewColorIndex { get; set; }
        public string NewLayerName { get; set; }
        public bool PreserveVisualWidthFactor { get; set; }
        public double? OverrideWidthFactor { get; set; }
        public bool StripMTextInlineFonts { get; set; }
        public bool PenetrateBlocks { get; set; }
        public bool FlattenAbnormalNormal { get; set; }

        public TextFontReplaceOptions()
        {
            PreserveVisualWidthFactor = true;
            StripMTextInlineFonts = true;
            PenetrateBlocks = true;
            FlattenAbnormalNormal = true;
        }
    }

    /// <summary>
    /// 换字体执行结果统计
    /// </summary>
    public class TextFontReplaceResult
    {
        public int ModifiedTextCount { get; set; }
        public int MTextCleanedCount { get; set; }
        public int FlattenedNormalCount { get; set; }
        public int TianzhengSkippedCount { get; set; }
        public int XrefSkippedCount { get; set; }
        public string AppliedStyleName { get; set; }
    }

    /// <summary>
    /// 统一文字更换字体核心引擎（由 XGZ/HZT 快命令与 XTXD 文字看板共同调用）
    /// 特性：
    /// 1. 支持 TTF 与 SHX 工程大小字体组合；
    /// 2. 自动新建/复用专属 XY_F_* 样式，绝不破坏图纸原有样式（防止误伤未选文字）；
    /// 3. 默认保持原文字视觉宽度因子（防换字体后文字变胖压墙），自动剥离 MText 内联 \f/\F 格式覆写；
    /// 4. 支持穿透所选普通图块内文字并安全跳过外部参照，同时统计提醒天正自定义文字对象。
    /// </summary>
    public static class TextFontReplaceService
    {
        private static List<FontChoiceItem> _cachedCatalog;

        public static List<FontChoiceItem> GetFontCatalog()
        {
            if (_cachedCatalog != null && _cachedCatalog.Count > 0)
            {
                return _cachedCatalog;
            }

            List<FontChoiceItem> catalog = new List<FontChoiceItem>();
            HashSet<string> seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. 置顶施工图最高频工程字体预设（严格校验本机已安装，且优先使用中文正体族名 宋体/仿宋 等，绝不收录 @ 竖排字体）
            AddTtfChoice(catalog, seenKeys, "★ [TTF] 宋体 (SimSun)", "宋体", "SimSun", true,
                new string[] { "宋体", "SimSun" });
            AddTtfChoice(catalog, seenKeys, "★ [TTF] 仿宋 (FangSong)", "仿宋", "FangSong", true,
                new string[] { "仿宋", "FangSong" });
            AddTtfChoice(catalog, seenKeys, "★ [TTF] 仿宋_GB2312", "仿宋_GB2312", "FS_GB2312", true,
                new string[] { "仿宋_GB2312", "FangSong_GB2312" });
            AddTtfChoice(catalog, seenKeys, "★ [TTF] 微软雅黑 (清晰现代)", "微软雅黑", "MSYH", true,
                new string[] { "微软雅黑", "Microsoft YaHei" });
            AddTtfChoice(catalog, seenKeys, "★ [TTF] 黑体 (SimHei)", "黑体", "SimHei", true,
                new string[] { "黑体", "SimHei" });
            AddTtfChoice(catalog, seenKeys, "★ [TTF] 楷体 (KaiTi)", "楷体", "KaiTi", true,
                new string[] { "楷体", "KaiTi" });
            AddTtfChoice(catalog, seenKeys, "★ [TTF] 等线 (DengXian)", "等线", "DengXian", true,
                new string[] { "等线", "DengXian" });
            AddTtfChoice(catalog, seenKeys, "★ [TTF] Arial", "Arial", "Arial", true,
                new string[] { "Arial" });

            AddShxPreset(catalog, seenKeys, "★ [SHX] 天正建筑工程 (tssdeng + hztxt)", "tssdeng.shx", "hztxt.shx", "TSSD_HZ");
            AddShxPreset(catalog, seenKeys, "★ [SHX] 国标施工图 (gbenor + gbcbig)", "gbenor.shx", "gbcbig.shx", "GB_CBIG");
            AddShxPreset(catalog, seenKeys, "★ [SHX] 常用工程字 (simplex + hztxt)", "simplex.shx", "hztxt.shx", "SIMPLEX_HZ");
            AddShxPreset(catalog, seenKeys, "★ [SHX] 经典单线字 (txt + hztxt)", "txt.shx", "hztxt.shx", "TXT_HZ");
            AddShxPreset(catalog, seenKeys, "★ [SHX] 细线体国标 (romans + gbcbig)", "romans.shx", "gbcbig.shx", "ROMANS_GB");

            // 2. 补充扫描本机全部已安装 TTF 字体（严格跳过以 @ 开头的竖向旋转字体，先中文族名后西文）
            try
            {
                List<string> cnTtf = new List<string>();
                List<string> enTtf = new List<string>();
                foreach (FontFamily fam in FontFamily.Families)
                {
                    if (string.IsNullOrEmpty(fam.Name) || fam.Name.StartsWith("@")) continue;
                    string zhName = "";
                    try { zhName = fam.GetName(2052); } catch { }
                    string bestName = (!string.IsNullOrEmpty(zhName) && !zhName.StartsWith("@")) ? zhName.Trim() : fam.Name.Trim();
                    string key = "TTF|" + bestName;
                    if (seenKeys.Contains(key) || seenKeys.Contains("TTF|" + fam.Name.Trim())) continue;

                    if (FontDiagnosisService.ContainsChinese(bestName)) cnTtf.Add(bestName);
                    else enTtf.Add(bestName);
                }
                cnTtf.Sort(StringComparer.CurrentCultureIgnoreCase);
                enTtf.Sort(StringComparer.OrdinalIgnoreCase);

                foreach (string name in cnTtf)
                {
                    AddTtfChoice(catalog, seenKeys, "[TTF] " + name, name, SanitizeStyleTag(name), false, null);
                }
                foreach (string name in enTtf)
                {
                    AddTtfChoice(catalog, seenKeys, "[TTF] " + name, name, SanitizeStyleTag(name), false, null);
                }
            }
            catch { }

            // 3. 补充 AutoCAD Fonts 目录中的常用 SHX 大字体配对
            try
            {
                List<string> bigFonts = FontDiagnosisService.GetAvailableBigFonts();
                List<string> westFonts = FontDiagnosisService.GetAvailableWesternFonts();
                string defaultWest = westFonts.Count > 0 ? westFonts[0] : "gbenor.shx";
                foreach (string bf in bigFonts)
                {
                    string key = "SHX|" + defaultWest.ToLowerInvariant() + "|" + bf.ToLowerInvariant();
                    if (seenKeys.Contains(key)) continue;
                    seenKeys.Add(key);
                    catalog.Add(new FontChoiceItem
                    {
                        DisplayName = string.Format("[SHX] {0} + {1}", defaultWest, bf),
                        IsShxCombo = true,
                        PrimaryFont = defaultWest,
                        BigFont = bf,
                        SuggestedStyleTag = SanitizeStyleTag(Path.GetFileNameWithoutExtension(defaultWest) + "_" + Path.GetFileNameWithoutExtension(bf)),
                        IsPreset = false
                    });
                }
            }
            catch { }

            _cachedCatalog = catalog;
            return catalog;
        }

        private static void AddTtfChoice(
            List<FontChoiceItem> catalog,
            HashSet<string> seenKeys,
            string display,
            string fallbackFace,
            string tag,
            bool isPreset,
            string[] candidateAliases)
        {
            string actualFace = fallbackFace;
            if (candidateAliases != null)
            {
                bool found = false;
                foreach (string cand in candidateAliases)
                {
                    string matchedLocal = ResolveInstalledTtfFaceName(cand);
                    if (!string.IsNullOrEmpty(matchedLocal))
                    {
                        actualFace = matchedLocal;
                        found = true;
                        break;
                    }
                }
                if (!found && isPreset)
                {
                    // 本机未实际安装该 TTF（如 Win10/11 常见缺 仿宋_GB2312）时，不加入顶部推荐以免触发替代体变粗
                    return;
                }
            }

            string key = "TTF|" + actualFace.Trim();
            if (!seenKeys.Add(key)) return;
            // 把其它同义别名也记入已见集合防重复
            if (candidateAliases != null)
            {
                foreach (string a in candidateAliases) seenKeys.Add("TTF|" + a.Trim());
            }

            catalog.Add(new FontChoiceItem
            {
                DisplayName = display,
                IsShxCombo = false,
                PrimaryFont = actualFace,
                BigFont = "",
                SuggestedStyleTag = tag,
                IsPreset = isPreset
            });
        }

        private static void AddShxPreset(
            List<FontChoiceItem> catalog,
            HashSet<string> seenKeys,
            string display,
            string primaryShx,
            string bigShx,
            string tag)
        {
            bool exists = FontDiagnosisService.CheckShxFontExists(primaryShx) &&
                          (string.IsNullOrEmpty(bigShx) || FontDiagnosisService.CheckShxFontExists(bigShx));
            if (!exists) return;

            string key = "SHX|" + primaryShx.ToLowerInvariant() + "|" + (bigShx ?? "").ToLowerInvariant();
            if (!seenKeys.Add(key)) return;

            catalog.Add(new FontChoiceItem
            {
                DisplayName = display,
                IsShxCombo = true,
                PrimaryFont = primaryShx,
                BigFont = bigShx,
                SuggestedStyleTag = tag,
                IsPreset = true
            });
        }

        private static string ResolveInstalledTtfFaceName(string candidate)
        {
            if (string.IsNullOrEmpty(candidate)) return "";
            try
            {
                foreach (FontFamily fam in FontFamily.Families)
                {
                    if (string.IsNullOrEmpty(fam.Name) || fam.Name.StartsWith("@")) continue;
                    string zh = "";
                    try { zh = fam.GetName(2052); } catch { }
                    if (string.Equals(fam.Name, candidate, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(zh) && string.Equals(zh, candidate, StringComparison.OrdinalIgnoreCase)))
                    {
                        return (!string.IsNullOrEmpty(zh) && !zh.StartsWith("@")) ? zh.Trim() : fam.Name.Trim();
                    }
                }
            }
            catch { }
            return "";
        }

        public static string GetPreviewStyleName(FontChoiceItem font)
        {
            return GetPreviewStyleName(font, false);
        }

        public static string GetPreviewStyleName(FontChoiceItem font, bool isVertical)
        {
            if (font == null) return "";
            string baseName = "XY_F_" + (string.IsNullOrEmpty(font.SuggestedStyleTag) ? SanitizeStyleTag(font.PrimaryFont) : font.SuggestedStyleTag);
            if (isVertical)
            {
                if (baseName.Length > 29) baseName = baseName.Substring(0, 29);
                baseName += "_V";
            }
            else if (baseName.Length > 31)
            {
                baseName = baseName.Substring(0, 31);
            }
            return baseName;
        }

        /// <summary>
        /// 按所选字体查找或安全创建专属文字样式（绝不覆盖/改动图纸原样式，避免误伤未选中文字）
        /// </summary>
        public static ObjectId GetOrCreateTextStyleForFont(
            Database db,
            Transaction tr,
            FontChoiceItem font,
            bool isVertical,
            out string resolvedStyleName)
        {
            resolvedStyleName = "";
            if (db == null || tr == null || font == null || string.IsNullOrEmpty(font.PrimaryFont))
            {
                return ObjectId.Null;
            }

            TextStyleTable st = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);

            // 1. 若图纸中已有同方向同字体的 XY_F_* 专属样式，优先复用
            string baseName = GetPreviewStyleName(font, isVertical);

            if (st.Has(baseName))
            {
                ObjectId existingId = st[baseName];
                TextStyleTableRecord existingRec = tr.GetObject(existingId, OpenMode.ForRead) as TextStyleTableRecord;
                if (existingRec != null && !existingRec.IsDependent &&
                    existingRec.IsVertical == isVertical && IsStyleMatchingFont(existingRec, font))
                {
                    resolvedStyleName = existingRec.Name;
                    return existingId;
                }
            }

            // 2. 生成唯一新样式名并安全写入 TextStyleTable
            string styleName = baseName;
            int idx = 1;
            while (st.Has(styleName))
            {
                idx++;
                string suffix = "_" + idx;
                int maxPrefix = Math.Max(4, 31 - suffix.Length);
                styleName = (baseName.Length > maxPrefix ? baseName.Substring(0, maxPrefix) : baseName) + suffix;
            }

            st.UpgradeOpen();
            TextStyleTableRecord newRec = new TextStyleTableRecord();
            newRec.Name = styleName;
            newRec.TextSize = 0.0; // 非固定字高，确保不覆盖各文字自身字高
            newRec.XScale = 1.0;
            newRec.IsVertical = isVertical;
            newRec.ObliquingAngle = 0.0;

            if (!font.IsShxCombo)
            {
                // 使用 PitchAndFamily = 2（比例变宽非强制等宽）确保宋体/仿宋按正体衬线正确渲染
                int charSet = IsCjkFontName(font.PrimaryFont) ? 134 : 0;
                newRec.Font = new FontDescriptor(font.PrimaryFont, false, false, charSet, 2);
                newRec.FileName = "";
                newRec.BigFontFileName = "";
            }
            else
            {
                newRec.FileName = font.PrimaryFont;
                newRec.BigFontFileName = font.BigFont ?? "";
                newRec.Font = new FontDescriptor("", false, false, 0, 0);
            }

            ObjectId newId = st.Add(newRec);
            tr.AddNewlyCreatedDBObject(newRec, true);
            resolvedStyleName = styleName;
            return newId;
        }

        /// <summary>
        /// 读取已选对象的示例字高与旋转角度，用于预填充 UI 避免把大图字误缩成 3.5mm
        /// </summary>
        public static bool TryGetSampleTextMetrics(
            Database db,
            IEnumerable<ObjectId> ids,
            out double sampleHeight,
            out double sampleRotationDeg)
        {
            sampleHeight = 0;
            sampleRotationDeg = 0;
            if (db == null || ids == null) return false;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    if (id.IsNull || !id.IsValid || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    if (ent is DBText)
                    {
                        DBText dt = (DBText)ent;
                        sampleHeight = dt.Height;
                        sampleRotationDeg = dt.Rotation * 180.0 / Math.PI;
                        tr.Commit();
                        return true;
                    }
                    if (ent is MText)
                    {
                        MText mt = (MText)ent;
                        sampleHeight = mt.TextHeight;
                        sampleRotationDeg = mt.Rotation * 180.0 / Math.PI;
                        tr.Commit();
                        return true;
                    }
                    if (ent is AttributeReference)
                    {
                        AttributeReference ar = (AttributeReference)ent;
                        sampleHeight = ar.Height;
                        sampleRotationDeg = ar.Rotation * 180.0 / Math.PI;
                        tr.Commit();
                        return true;
                    }
                }
                tr.Commit();
            }
            return false;
        }

        private static bool IsCjkFontName(string face)
        {
            if (string.IsNullOrEmpty(face)) return false;
            if (FontDiagnosisService.ContainsChinese(face)) return true;
            string low = face.ToLowerInvariant();
            return low.Contains("fangsong") || low.Contains("simsun") || low.Contains("simhei") ||
                   low.Contains("kaiti") || low.Contains("yahei") || low.Contains("dengxian") ||
                   low.Contains("mingliu") || low.Contains("youyuan") || low.Contains("lishu") ||
                   low.Contains("zhongsong") || low.Contains("song") || low.Contains("hei");
        }

        /// <summary>
        /// 对指定对象集合执行字体更换与批量属性修改
        /// </summary>
        public static TextFontReplaceResult ApplyBatchToIds(
            Document doc,
            IEnumerable<ObjectId> selectedIds,
            TextFontReplaceOptions options)
        {
            TextFontReplaceResult result = new TextFontReplaceResult();
            if (doc == null || selectedIds == null || options == null) return result;

            Database db = doc.Database;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId targetStyleId = ObjectId.Null;
                string styleName = "";

                if (options.TargetFont != null)
                {
                    bool wantVertical = (options.SetVerticalStyle == true);
                    targetStyleId = GetOrCreateTextStyleForFont(db, tr, options.TargetFont, wantVertical, out styleName);
                    result.AppliedStyleName = styleName;
                }
                else if (!string.IsNullOrEmpty(options.ExplicitStyleName))
                {
                    TextStyleTable st = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                    if (st.Has(options.ExplicitStyleName))
                    {
                        targetStyleId = st[options.ExplicitStyleName];
                        styleName = options.ExplicitStyleName;
                        result.AppliedStyleName = styleName;
                    }
                }

                bool layerValid = false;
                if (!string.IsNullOrEmpty(options.NewLayerName))
                {
                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    if (lt.Has(options.NewLayerName)) layerValid = true;
                }

                HashSet<ObjectId> visitedEntityIds = new HashSet<ObjectId>();
                HashSet<ObjectId> visitedBtrIds = new HashSet<ObjectId>();
                HashSet<ObjectId> modifiedBlockRefIds = new HashSet<ObjectId>();
                HashSet<ObjectId> modifiedBlockDefIds = new HashSet<ObjectId>();

                foreach (ObjectId id in selectedIds)
                {
                    if (id.IsNull || !id.IsValid || id.IsErased) continue;
                    ProcessSingleOrBlockId(
                        id, tr, db, options, targetStyleId, layerValid,
                        visitedEntityIds, visitedBtrIds, modifiedBlockRefIds, modifiedBlockDefIds, result, 0);
                }

                // 若直接穿透修改了块定义内部的文字，自动查找并刷新所有引用该块的图块实例显示
                foreach (ObjectId defId in modifiedBlockDefIds)
                {
                    if (defId.IsNull) continue;
                    BlockTableRecord defBtr = tr.GetObject(defId, OpenMode.ForRead) as BlockTableRecord;
                    if (defBtr == null || defBtr.IsLayout) continue;
                    try
                    {
                        ObjectIdCollection refs = defBtr.GetBlockReferenceIds(true, true);
                        foreach (ObjectId rId in refs) modifiedBlockRefIds.Add(rId);
                    }
                    catch { }
                }

                foreach (ObjectId brId in modifiedBlockRefIds)
                {
                    BlockReference br = tr.GetObject(brId, OpenMode.ForWrite, false, true) as BlockReference;
                    if (br != null && !br.IsErased)
                    {
                        try { br.RecordGraphicsModified(true); } catch { }
                    }
                }

                tr.Commit();
            }

            try
            {
                doc.Editor.Regen();
            }
            catch { }

            return result;
        }

        private static void ProcessSingleOrBlockId(
            ObjectId id,
            Transaction tr,
            Database db,
            TextFontReplaceOptions options,
            ObjectId targetStyleId,
            bool layerValid,
            HashSet<ObjectId> visitedEntityIds,
            HashSet<ObjectId> visitedBtrIds,
            HashSet<ObjectId> modifiedBlockRefIds,
            HashSet<ObjectId> modifiedBlockDefIds,
            TextFontReplaceResult result,
            int depth)
        {
            if (id.IsNull || !id.IsValid || id.IsErased || depth > 6) return;
            if (!visitedEntityIds.Add(id)) return;

            Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
            if (ent == null || ent.IsErased) return;

            if (ent.Database != db)
            {
                result.XrefSkippedCount++;
                return;
            }

            // 检测天正自定义文字对象（如 TDbText / TCH_TEXT）
            string rxName = "";
            try { rxName = ent.GetRXClass().Name ?? ""; } catch { }
            if (IsTianzhengCustomTextClass(rxName))
            {
                result.TianzhengSkippedCount++;
                return;
            }

            BlockReference br = ent as BlockReference;
            if (br != null)
            {
                BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (btr != null && (btr.IsFromExternalReference || btr.IsFromOverlayReference))
                {
                    result.XrefSkippedCount++;
                    return;
                }

                // 1. 修改块实例自带属性文字 AttributeReference
                if (br.AttributeCollection != null && br.AttributeCollection.Count > 0)
                {
                    foreach (ObjectId attId in br.AttributeCollection)
                    {
                        ProcessSingleOrBlockId(
                            attId, tr, db, options, targetStyleId, layerValid,
                            visitedEntityIds, visitedBtrIds, modifiedBlockRefIds, modifiedBlockDefIds, result, depth + 1);
                    }
                    modifiedBlockRefIds.Add(br.ObjectId);
                }

                // 2. 如允许穿透图块，继续修改块定义内部的文字图元
                if (options.PenetrateBlocks && btr != null && !btr.IsErased && !btr.IsDependent)
                {
                    modifiedBlockRefIds.Add(br.ObjectId);
                    if (visitedBtrIds.Add(btr.ObjectId))
                    {
                        List<ObjectId> childIds = new List<ObjectId>();
                        foreach (ObjectId cid in btr) childIds.Add(cid);
                        foreach (ObjectId cid in childIds)
                        {
                            ProcessSingleOrBlockId(
                                cid, tr, db, options, targetStyleId, layerValid,
                                visitedEntityIds, visitedBtrIds, modifiedBlockRefIds, modifiedBlockDefIds, result, depth + 1);
                        }
                    }
                }
                return;
            }

            // 修改单行/多行/属性文字实体本身 (AttributeReference 继承自 DBText，统一复用基类逻辑)
            bool changed = false;
            DBText dbTxt = ent as DBText;
            if (dbTxt != null)
            {
                dbTxt.UpgradeOpen();
                double origW = dbTxt.WidthFactor;
                if (origW <= 0) origW = 1.0;

                if (options.FlattenAbnormalNormal &&
                    !dbTxt.Normal.IsEqualTo(Vector3d.ZAxis, new Tolerance(1e-6, 1e-6)))
                {
                    Point3d oldPos = dbTxt.Position;
                    Point3d oldAlign = dbTxt.AlignmentPoint;
                    Vector3d dirEcs = new Vector3d(Math.Cos(dbTxt.Rotation), Math.Sin(dbTxt.Rotation), 0.0);
                    Vector3d dirWcs = dirEcs.TransformBy(dbTxt.Ecs);
                    double preservedRot = Math.Atan2(dirWcs.Y, dirWcs.X);

                    dbTxt.Normal = Vector3d.ZAxis;
                    dbTxt.Position = oldPos;
                    if (dbTxt.HorizontalMode != TextHorizontalMode.TextLeft ||
                        dbTxt.VerticalMode != TextVerticalMode.TextBase)
                    {
                        dbTxt.AlignmentPoint = oldAlign;
                    }
                    if (!options.NewRotationDegrees.HasValue)
                    {
                        dbTxt.Rotation = preservedRot;
                    }
                    result.FlattenedNormalCount++;
                    changed = true;
                }

                if (options.NewHeight.HasValue && options.NewHeight.Value > 0)
                {
                    dbTxt.Height = options.NewHeight.Value;
                    changed = true;
                }
                if (options.NewRotationDegrees.HasValue)
                {
                    dbTxt.Rotation = options.NewRotationDegrees.Value * Math.PI / 180.0;
                    changed = true;
                }
                if (!targetStyleId.IsNull)
                {
                    dbTxt.TextStyleId = targetStyleId;
                    if (options.OverrideWidthFactor.HasValue && options.OverrideWidthFactor.Value > 0)
                    {
                        dbTxt.WidthFactor = options.OverrideWidthFactor.Value;
                    }
                    else if (options.PreserveVisualWidthFactor)
                    {
                        dbTxt.WidthFactor = origW;
                    }
                    changed = true;
                }
                else if (options.OverrideWidthFactor.HasValue && options.OverrideWidthFactor.Value > 0)
                {
                    dbTxt.WidthFactor = options.OverrideWidthFactor.Value;
                    changed = true;
                }
                changed |= ApplyCommonColorAndLayer(dbTxt, options, layerValid);
                if (changed)
                {
                    if (dbTxt.HorizontalMode != TextHorizontalMode.TextLeft ||
                        dbTxt.VerticalMode != TextVerticalMode.TextBase)
                    {
                        try { dbTxt.AdjustAlignment(db); } catch { }
                    }
                    dbTxt.RecordGraphicsModified(true);
                    if (!(dbTxt is AttributeReference) && !dbTxt.OwnerId.IsNull) modifiedBlockDefIds.Add(dbTxt.OwnerId);
                    result.ModifiedTextCount++;
                }
                return;
            }

            MText mTxt = ent as MText;
            if (mTxt != null)
            {
                mTxt.UpgradeOpen();
                if (options.FlattenAbnormalNormal &&
                    !mTxt.Normal.IsEqualTo(Vector3d.ZAxis, new Tolerance(1e-6, 1e-6)))
                {
                    Vector3d dirWcs = mTxt.Direction;
                    mTxt.Normal = Vector3d.ZAxis;
                    if (!options.NewRotationDegrees.HasValue)
                    {
                        mTxt.Rotation = Math.Atan2(dirWcs.Y, dirWcs.X);
                    }
                    result.FlattenedNormalCount++;
                    changed = true;
                }
                if (options.NewHeight.HasValue && options.NewHeight.Value > 0)
                {
                    mTxt.TextHeight = options.NewHeight.Value;
                    changed = true;
                }
                if (options.NewRotationDegrees.HasValue)
                {
                    mTxt.Rotation = options.NewRotationDegrees.Value * Math.PI / 180.0;
                    changed = true;
                }
                if (!targetStyleId.IsNull)
                {
                    mTxt.TextStyleId = targetStyleId;
                    changed = true;
                }
                if (options.StripMTextInlineFonts && !string.IsNullOrEmpty(mTxt.Contents))
                {
                    string raw = mTxt.Contents;
                    if (raw.IndexOf("\\f", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        raw.IndexOf("\\F", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string cleaned = Regex.Replace(raw, @"(?<!\\)\\[fF][^;]*;", "");
                        if (!string.Equals(raw, cleaned, StringComparison.Ordinal))
                        {
                            mTxt.Contents = cleaned;
                            result.MTextCleanedCount++;
                            changed = true;
                        }
                    }
                }
                changed |= ApplyCommonColorAndLayer(mTxt, options, layerValid);
                if (changed)
                {
                    mTxt.RecordGraphicsModified(true);
                    if (!mTxt.OwnerId.IsNull) modifiedBlockDefIds.Add(mTxt.OwnerId);
                    result.ModifiedTextCount++;
                }
            }
        }

        private static bool ApplyCommonColorAndLayer(Entity ent, TextFontReplaceOptions options, bool layerValid)
        {
            bool changed = false;
            if (options.NewColorIndex.HasValue)
            {
                short c = options.NewColorIndex.Value;
                if (c == 256)
                    ent.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByLayer, 256);
                else if (c == 0)
                    ent.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByBlock, 0);
                else if (c >= 1 && c <= 255)
                    ent.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, c);
                changed = true;
            }
            if (layerValid)
            {
                ent.Layer = options.NewLayerName;
                changed = true;
            }
            return changed;
        }

        private static bool IsStyleMatchingFont(TextStyleTableRecord rec, FontChoiceItem font)
        {
            if (rec == null || font == null) return false;
            if (!font.IsShxCombo)
            {
                string face = rec.Font.TypeFace ?? "";
                return string.Equals(face.Trim(), font.PrimaryFont.Trim(), StringComparison.OrdinalIgnoreCase);
            }
            string fn = Path.GetFileName(rec.FileName ?? "");
            string bfn = Path.GetFileName(rec.BigFontFileName ?? "");
            return string.Equals(fn, font.PrimaryFont, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(bfn, font.BigFont ?? "", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsTianzhengCustomTextClass(string rxName)
        {
            if (string.IsNullOrEmpty(rxName)) return false;
            return (rxName.StartsWith("TDb", StringComparison.OrdinalIgnoreCase) ||
                    rxName.StartsWith("TCH", StringComparison.OrdinalIgnoreCase)) &&
                   (rxName.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rxName.IndexOf("Label", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rxName.IndexOf("Room", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string SanitizeStyleTag(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "FONT";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (ch == ' ' || ch == '<' || ch == '>' || ch == '/' || ch == '\\' ||
                    ch == '"' || ch == ':' || ch == ';' || ch == '?' || ch == '*' ||
                    ch == '|' || ch == ',' || ch == '=' || ch == '`')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
                }
                else
                {
                    sb.Append(ch);
                }
            }
            string res = sb.ToString().Trim('_');
            return string.IsNullOrEmpty(res) ? "FONT" : res;
        }
    }
}
