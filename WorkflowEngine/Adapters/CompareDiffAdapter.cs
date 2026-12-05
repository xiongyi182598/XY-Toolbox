using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using DrawingCompareWorkbench.Models;
using DrawingCompareWorkbench.Services;

namespace XY_Deepening_Toolbox.WorkflowEngine.Adapters
{
    /// <summary>
    /// 图纸对比 Diff 适配器（桥接现有 DrawingCompareEngine）
    /// </summary>
    public static class CompareDiffAdapter
    {
        public static CompareResult ExecuteCompare(Document doc, CompareOptions opts)
        {
            return DrawingCompareEngine.ExecuteCompare(doc, opts);
        }

        public static List<DiffCluster> BuildSpatialClusters(List<CompareDiffItem> items, double clusterDistance)
        {
            return DrawingCompareEngine.BuildSpatialClusters(items, clusterDistance);
        }

        public static int GenerateOverlayClouds(Document doc, VisualOverlaySession session, IList<DiffCluster> clusters, bool withTagsAndNotes)
        {
            return DrawingCompareEngine.GenerateOverlayClouds(doc, session, clusters, withTagsAndNotes);
        }

        public static void ZoomToBounds(Document doc, Extents3d bounds)
        {
            DrawingCompareEngine.ZoomToBounds(doc, bounds);
        }
    }
}
