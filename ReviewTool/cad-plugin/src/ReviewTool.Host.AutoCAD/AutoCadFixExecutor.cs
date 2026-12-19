using System.Globalization;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using ReviewTool.Abstractions;
using ReviewTool.Core.Contracts;

namespace ReviewTool.Host.AutoCAD;

/// <summary>
/// 原子级一键修复执行器：统一加锁 + 单事务 Undo 组 + 锁定图层防误改保护。
/// </summary>
public sealed class AutoCadFixExecutor
{
    public FixExecutionSummary Execute(Document doc, IEnumerable<FixAction> actions)
    {
        var db = doc.Database;
        int applied = 0;
        int skippedLocked = 0;
        int skippedMissing = 0;
        var messages = new List<string>();

        using var docLock = doc.LockDocument();
        using var tr = db.TransactionManager.StartTransaction();
        var layerTable = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

        foreach (var action in actions)
        {
            if (action.ActionType == "manual_guide")
                continue;

            var handleHex = ExtractHandleFromUid(action.TargetUid);
            if (!long.TryParse(handleHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var handleVal))
            {
                skippedMissing++;
                messages.Add($"句柄格式无效: {action.TargetUid}");
                continue;
            }

            if (!db.TryGetObjectId(new Handle(handleVal), out var objId))
            {
                skippedMissing++;
                messages.Add($"当前图纸中未找到句柄: {handleHex}");
                continue;
            }

            if (objId.IsErased)
            {
                skippedMissing++;
                messages.Add($"图元已被删除或已修复: {handleHex}");
                continue;
            }

            if (tr.GetObject(objId, OpenMode.ForRead) is not Entity ent)
            {
                skippedMissing++;
                messages.Add($"句柄非可编辑图形实体: {handleHex}");
                continue;
            }

            // 校验所属图层是否被锁定
            if (layerTable.Has(ent.Layer))
            {
                var ltr = (LayerTableRecord)tr.GetObject(layerTable[ent.Layer], OpenMode.ForRead);
                if (ltr.IsLocked)
                {
                    skippedLocked++;
                    messages.Add($"跳过锁定图层 [{ent.Layer}] 图元 {handleHex}");
                    continue;
                }
            }

            ent.UpgradeOpen();
            if (ApplySingleFix(tr, db, layerTable, ent, action))
                applied++;
        }

        tr.Commit();
        return new FixExecutionSummary(applied, skippedLocked, skippedMissing, messages);
    }

    private static bool ApplySingleFix(
        Transaction tr,
        Database db,
        LayerTable layerTable,
        Entity ent,
        FixAction action)
    {
        switch (action.ActionType)
        {
            case "set_bylayer":
                ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256);
                ent.Linetype = "ByLayer";
                return true;

            case "change_layer":
                var targetLayer = GetParamString(action.Params, "target_layer");
                if (string.IsNullOrWhiteSpace(targetLayer))
                    return false;
                EnsureLayerExists(tr, db, layerTable, targetLayer!);
                ent.Layer = targetLayer;
                return true;

            case "delete_entity":
                ent.Erase(true);
                return true;

            case "close_polyline":
                if (ent is Polyline pl)
                {
                    pl.Closed = true;
                    return true;
                }
                return false;

            case "flatten_z_zero":
                FlattenEntityZ(ent);
                return true;

            case "replace_text":
                var oldText = GetParamString(action.Params, "old_text");
                var newText = GetParamString(action.Params, "new_text") ?? string.Empty;
                if (string.IsNullOrEmpty(oldText))
                    return false;
                if (ent is DBText dbTxt && dbTxt.TextString.Contains(oldText))
                {
                    dbTxt.TextString = dbTxt.TextString.Replace(oldText, newText);
                    return true;
                }
                if (ent is MText mTxt && mTxt.Contents.Contains(oldText))
                {
                    mTxt.Contents = mTxt.Contents.Replace(oldText, newText);
                    return true;
                }
                return false;

            case "fix_titleblock_attr":
                var tagName = GetParamString(action.Params, "tag_name");
                var newAttrVal = GetParamString(action.Params, "new_value") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(tagName) || ent is not BlockReference br)
                    return false;
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    if (tr.GetObject(attId, OpenMode.ForRead) is AttributeReference attRef
                        && string.Equals(attRef.Tag, tagName, StringComparison.OrdinalIgnoreCase))
                    {
                        attRef.UpgradeOpen();
                        attRef.TextString = newAttrVal;
                        return true;
                    }
                }
                return false;

            default:
                return false;
        }
    }

    private static void FlattenEntityZ(Entity ent)
    {
        switch (ent)
        {
            case Line line:
                line.StartPoint = new Point3d(line.StartPoint.X, line.StartPoint.Y, 0);
                line.EndPoint = new Point3d(line.EndPoint.X, line.EndPoint.Y, 0);
                break;
            case Polyline pl:
                pl.Elevation = 0;
                break;
            case Circle c:
                c.Center = new Point3d(c.Center.X, c.Center.Y, 0);
                break;
            case Arc a:
                a.Center = new Point3d(a.Center.X, a.Center.Y, 0);
                break;
            case DBText t:
                t.Position = new Point3d(t.Position.X, t.Position.Y, 0);
                break;
            case MText mt:
                mt.Location = new Point3d(mt.Location.X, mt.Location.Y, 0);
                break;
            case BlockReference br:
                br.Position = new Point3d(br.Position.X, br.Position.Y, 0);
                break;
        }
    }

    private static void EnsureLayerExists(Transaction tr, Database db, LayerTable layerTable, string layerName)
    {
        if (layerTable.Has(layerName))
            return;

        layerTable.UpgradeOpen();
        var rec = new LayerTableRecord { Name = layerName };
        layerTable.Add(rec);
        tr.AddNewlyCreatedDBObject(rec, true);
    }

    private static string ExtractHandleFromUid(string uid)
    {
        var idx = uid.LastIndexOf(':');
        return idx >= 0 && idx + 1 < uid.Length ? uid.Substring(idx + 1) : uid;
    }

    private static string? GetParamString(Dictionary<string, object?> parameters, string key)
    {
        if (!parameters.TryGetValue(key, out var val) || val is null)
            return null;
        return val is JsonElement je ? je.GetString() : val.ToString();
    }
}
