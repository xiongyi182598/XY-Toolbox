using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace XY_Deepening_Toolbox.WorkflowEngine.Adapters
{
    /// <summary>
    /// 工作流独立瞬态图形宿主：仅管理工作流自身创建的幽灵预览对象，按对象引用逐一清除，绝不干扰旧插件瞬态图层
    /// </summary>
    public sealed class WorkflowTransientHost : IDisposable
    {
        private class PreviewItem
        {
            public Entity Ent;
            public IntegerCollection VpNums;
        }

        private readonly List<PreviewItem> _items = new List<PreviewItem>();

        public int Count
        {
            get { return _items.Count; }
        }

        public void AddPreviewEntity(Entity ent, TransientDrawingMode mode, int subDrawingMode)
        {
            if (ent == null) return;
            try
            {
                TransientManager tm = TransientManager.CurrentTransientManager;
                if (tm == null) return;
                IntegerCollection vpNums = new IntegerCollection();
                tm.AddTransient(ent, mode, subDrawingMode, vpNums);
                _items.Add(new PreviewItem { Ent = ent, VpNums = vpNums });
            }
            catch { }
        }

        public void AddPreviewEntities(IEnumerable<Entity> entities, TransientDrawingMode mode, int subDrawingMode)
        {
            if (entities == null) return;
            foreach (Entity ent in entities)
            {
                AddPreviewEntity(ent, mode, subDrawingMode);
            }
        }

        public void ClearAll()
        {
            TransientManager tm = null;
            try { tm = TransientManager.CurrentTransientManager; } catch { }

            for (int i = 0; i < _items.Count; i++)
            {
                PreviewItem item = _items[i];
                if (item == null || item.Ent == null) continue;
                try
                {
                    if (tm != null) tm.EraseTransient(item.Ent, item.VpNums);
                }
                catch { }
                try
                {
                    item.Ent.Dispose();
                }
                catch { }
            }
            _items.Clear();
        }

        public void Dispose()
        {
            ClearAll();
        }
    }
}
