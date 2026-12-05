using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using LayerMappingWorkbench.Models;
using LayerMappingWorkbench.Services;

namespace XY_Deepening_Toolbox.WorkflowEngine.Adapters
{
    /// <summary>
    /// 图层映射适配器（桥接现有 LayerAlignmentEngine 与 ViewportCloneService）
    /// </summary>
    public static class LayerMappingAdapter
    {
        public static List<LayerMetaInfo> ScanDatabaseLayers(Database db)
        {
            return LayerAlignmentEngine.ScanDatabaseLayers(db);
        }

        public static Dictionary<string, LayerMapRule> LoadActiveRuleMap(Database db)
        {
            Dictionary<string, LayerMapRule> map = new Dictionary<string, LayerMapRule>(StringComparer.OrdinalIgnoreCase);

            try
            {
                Dictionary<string, LayerMapRule> session = LayerAlignmentEngine.GetSessionRules();
                if (session != null)
                {
                    foreach (KeyValuePair<string, LayerMapRule> kv in session)
                    {
                        if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                        {
                            map[kv.Key] = kv.Value;
                        }
                    }
                }
            }
            catch { }

            try
            {
                string dwgPath = db != null ? db.Filename : "";
                string csvPath = LayerAlignmentEngine.GetDefaultRuleFilePath(dwgPath);
                if (!string.IsNullOrEmpty(csvPath) && System.IO.File.Exists(csvPath))
                {
                    List<LayerMapRule> csvRules = LayerAlignmentEngine.LoadRulesFromCsv(csvPath);
                    foreach (LayerMapRule r in csvRules)
                    {
                        if (r != null && !string.IsNullOrEmpty(r.SourceLayer) && !map.ContainsKey(r.SourceLayer))
                        {
                            map[r.SourceLayer] = r;
                        }
                    }
                }
            }
            catch { }

            return map;
        }

        /// <summary>
        /// 筛选当前图中的建筑/结构底图图层（优先匹配显式指定与映射目标图层，其次按行业概念关键词匹配）
        /// </summary>
        public static HashSet<string> SelectArchitectureLayers(
            Database db,
            IEnumerable<string> explicitLayers,
            IEnumerable<string> conceptKeywords)
        {
            HashSet<string> selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (db == null) return selected;

            if (explicitLayers != null)
            {
                foreach (string lyr in explicitLayers)
                {
                    if (!string.IsNullOrEmpty(lyr)) selected.Add(lyr.Trim());
                }
                if (selected.Count > 0) return selected;
            }

            List<string> keywords = new List<string>();
            if (conceptKeywords != null)
            {
                foreach (string kw in conceptKeywords)
                {
                    if (!string.IsNullOrEmpty(kw)) keywords.Add(kw.Trim());
                }
            }

            Dictionary<string, LayerMapRule> ruleMap = LoadActiveRuleMap(db);
            List<LayerMetaInfo> layers = ScanDatabaseLayers(db);

            foreach (LayerMetaInfo meta in layers)
            {
                if (meta == null || string.IsNullOrEmpty(meta.Name)) continue;
                string name = meta.Name;
                if (string.Equals(name, "0", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Defpoints", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (name.Contains("|")) continue; // 跳过已是外部参照的图层

                string candidateText = name;
                LayerMapRule rule;
                if (ruleMap.TryGetValue(name, out rule) && rule != null && !string.IsNullOrEmpty(rule.TargetLayer))
                {
                    candidateText = name + " " + rule.TargetLayer;
                }

                string concept = "";
                try { concept = ViewportCloneService.ExtractConceptFromLayerName(name) ?? ""; } catch { }
                string cleaned = "";
                try { cleaned = LayerAlignmentEngine.CleanLayerName(name) ?? ""; } catch { }

                bool matched = false;
                foreach (string kw in keywords)
                {
                    if (candidateText.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        concept.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        cleaned.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        matched = true;
                        break;
                    }
                }
                if (matched)
                {
                    selected.Add(name);
                }
            }

            return selected;
        }

        /// <summary>
        /// 计算当前图层的已有规则命中率，并返回未命中图层列表（供 AI 兜底按需触发）
        /// </summary>
        public static double ComputeMappingHitRate(Database db, out List<string> unmappedLayers)
        {
            unmappedLayers = new List<string>();
            if (db == null) return 1.0;

            List<LayerMetaInfo> layers = ScanDatabaseLayers(db);
            Dictionary<string, LayerMapRule> ruleMap = LoadActiveRuleMap(db);
            int total = 0;
            int hit = 0;

            foreach (LayerMetaInfo meta in layers)
            {
                if (meta == null || string.IsNullOrEmpty(meta.Name)) continue;
                if (string.Equals(meta.Name, "0", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(meta.Name, "Defpoints", StringComparison.OrdinalIgnoreCase) ||
                    meta.Name.Contains("|"))
                {
                    continue;
                }

                total++;
                if (ruleMap.ContainsKey(meta.Name))
                {
                    hit++;
                }
                else
                {
                    unmappedLayers.Add(meta.Name);
                }
            }

            return total == 0 ? 1.0 : ((double)hit / (double)total);
        }

        public static bool TryGetModelSpaceBounds(Database db, Transaction tr, out Point3d minPt, out Point3d maxPt)
        {
            return ViewportCloneService.TryGetModelSpaceBounds(db, tr, out minPt, out maxPt);
        }

        public static bool SaveRulesToDefaultCsv(Database db, IEnumerable<LayerMapRule> rules)
        {
            string dwgPath = db != null ? db.Filename : "";
            string csvPath = LayerAlignmentEngine.GetDefaultRuleFilePath(dwgPath);
            if (string.IsNullOrEmpty(csvPath)) return false;
            return LayerAlignmentEngine.SaveRulesToCsv(csvPath, rules);
        }
    }
}
