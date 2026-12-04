using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using AcadColor = Autodesk.AutoCAD.Colors.Color;

namespace XYToolbox.BlockStyleWorkbench.Models
{
    /// <summary>
    /// 同名块作用范围模式
    /// </summary>
    public enum BlockEditScopeMode
    {
        /// <summary>
        /// 联动同名块（修改块定义，全图同名块同步变化）
        /// </summary>
        LinkedAllSameName = 0,

        /// <summary>
        /// 仅改当前块（独占模式：自动克隆新块定义替换当前块实例，绝不误伤其它同名块）
        /// </summary>
        ExclusiveCloneCurrent = 1
    }

    /// <summary>
    /// 图面拾取模式
    /// </summary>
    public enum BlockStylePickMode
    {
        /// <summary>
        /// 智能点选/空白拉框混合模式（带真实靶框：点中线条=单改该线；空白处拖拽=自动拉框批改）
        /// </summary>
        SmartPointOrBox = 0,

        /// <summary>
        /// 强制框选批改（右拉蓝框全包含 / 左拉绿框相交）
        /// </summary>
        ForceBox = 1,

        /// <summary>
        /// 整块统一刷样式（点选/框选图块一键全部修改）
        /// </summary>
        WholeBlock = 2,

        /// <summary>
        /// 智能识别内部线（选块后仅改被外轮廓包裹的内部构造/纹理线，保护外圈主轮廓与周围子块）
        /// </summary>
        WholeBlockInterior = 3,

        /// <summary>
        /// 点选同类内部线（点击 1 根样板内部线，智能联动同块内同色同层且非外轮廓的同类碎线）
        /// </summary>
        SimilarInteriorLines = 4
    }

    /// <summary>
    /// 块内样式修改实时参数状态
    /// </summary>
    public class BlockStyleSettings
    {
        public bool ModifyColor { get; set; }
        public AcadColor TargetColor { get; set; }

        public bool ModifyLinetype { get; set; }
        public string TargetLinetypeName { get; set; }

        public bool ModifyLinetypeScale { get; set; }
        public double TargetLinetypeScale { get; set; }

        public BlockEditScopeMode ScopeMode { get; set; }
        public BlockStylePickMode PickMode { get; set; }

        /// <summary>
        /// 保护文字与标注（DBText / MText / Attribute / Dimension / Leader）不被误刷
        /// </summary>
        public bool ProtectTextAndDimension { get; set; }

        /// <summary>
        /// 跳过填充图案（Hatch）
        /// </summary>
        public bool ProtectHatch { get; set; }

        public BlockStyleSettings()
        {
            ModifyColor = true;
            TargetColor = AcadColor.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 8);
            ModifyLinetype = false;
            TargetLinetypeName = "DASHED";
            ModifyLinetypeScale = false;
            TargetLinetypeScale = 1.0;
            ScopeMode = BlockEditScopeMode.LinkedAllSameName;
            PickMode = BlockStylePickMode.SmartPointOrBox;
            ProtectTextAndDimension = true;
            ProtectHatch = false;
        }

        public string GetColorDisplayName()
        {
            if (TargetColor == null) return "未选";
            if (TargetColor.IsByLayer) return "ByLayer(随层)";
            if (TargetColor.IsByBlock) return "ByBlock(随块)";
            if (TargetColor.IsByAci)
            {
                short idx = TargetColor.ColorIndex;
                switch (idx)
                {
                    case 1: return "1 红";
                    case 2: return "2 黄";
                    case 3: return "3 绿";
                    case 4: return "4 青";
                    case 5: return "5 蓝";
                    case 6: return "6 洋红";
                    case 7: return "7 白/黑";
                    case 8: return "8 深灰";
                    case 9: return "9 浅灰";
                    default: return "ACI " + idx;
                }
            }
            return string.Format("RGB({0},{1},{2})",
                TargetColor.ColorValue.R, TargetColor.ColorValue.G, TargetColor.ColorValue.B);
        }
    }

    /// <summary>
    /// 单个实体的修改前快照（用于命令内 U 撤销）
    /// </summary>
    public class EntityStyleSnapshot
    {
        public ObjectId EntityId { get; set; }
        public AcadColor OldColor { get; set; }
        public ObjectId OldLinetypeId { get; set; }
        public double OldLinetypeScale { get; set; }
    }

    /// <summary>
    /// 独占模式克隆替换块参照快照（用于命令内 U 撤销还原旧 BlockTableRecord）
    /// </summary>
    public class BlockRefRebindSnapshot
    {
        public ObjectId BlockRefId { get; set; }
        public ObjectId OldBlockTableRecordId { get; set; }
    }

    /// <summary>
    /// 一次交互批次的撤销记录
    /// </summary>
    public class BlockStyleUndoBatch
    {
        public List<EntityStyleSnapshot> EntitySnapshots { get; set; }
        public List<BlockRefRebindSnapshot> BlockRebinds { get; set; }
        public HashSet<ObjectId> RefreshRootBlockRefIds { get; set; }
        public int ModifiedCount { get; set; }

        public BlockStyleUndoBatch()
        {
            EntitySnapshots = new List<EntityStyleSnapshot>();
            BlockRebinds = new List<BlockRefRebindSnapshot>();
            RefreshRootBlockRefIds = new HashSet<ObjectId>();
        }
    }

    /// <summary>
    /// 单次修改操作反馈结果
    /// </summary>
    public class BlockStyleApplyResult
    {
        public int ModifiedEntities { get; set; }
        public int SkippedProtectedEntities { get; set; }
        public int SkippedXrefEntities { get; set; }
        public int ClonedBlockDefs { get; set; }
        public string Message { get; set; }
        public BlockStyleUndoBatch UndoBatch { get; set; }
    }
}
