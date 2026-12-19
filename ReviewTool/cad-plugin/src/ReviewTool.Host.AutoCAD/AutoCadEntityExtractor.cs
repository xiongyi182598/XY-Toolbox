using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using ReviewTool.Core.Contracts;

namespace ReviewTool.Host.AutoCAD;

/// <summary>
/// AutoCAD 图纸标准化抽取器：支持全空间（Model + 全部布局 Layout）、图框分幅、
/// 块矩阵 ECS->WCS 递归展开、Xref 边界标记与代理实体无痕提取。
/// </summary>
public sealed class AutoCadEntityExtractor
{
    private const int MaxBlockRecursionDepth = 6;

    public DrawingSnapshot Extract(Document doc, string? profileId = null)
    {
        using var docLock = doc.LockDocument();
        return ExtractFromDatabase(doc.Database, doc.Name, profileId);
    }

    public DrawingSnapshot ExtractFromFile(string dwgPath, string? profileId = null)
    {
        var fullPath = Path.GetFullPath(dwgPath);
        foreach (Document openDoc in Application.DocumentManager)
        {
            if (string.Equals(Path.GetFullPath(openDoc.Name), fullPath, StringComparison.OrdinalIgnoreCase))
                return Extract(openDoc, profileId);
        }

        using var db = new Database(false, true);
        db.ReadDwgFile(fullPath, FileOpenMode.OpenForReadAndAllShare, true, string.Empty);
        db.CloseInput(true);
        return ExtractFromDatabase(db, fullPath, profileId);
    }

    private DrawingSnapshot ExtractFromDatabase(Database db, string docPath, string? profileId)
    {
        var docName = Path.GetFileName(docPath);
        var docId = ComputeDocId(docPath);

        var snapshot = new DrawingSnapshot
        {
            DocId = docId,
            DocName = string.IsNullOrWhiteSpace(docName) ? "Untitled.dwg" : docName,
            SnapshotMode = "full",
            ProfileId = profileId,
            Metadata = new DocumentMetadata
            {
                Unit = "mm",
                HostName = "AutoCAD",
                HostVersion = Application.Version.ToString(),
                ExtractedAt = DateTimeOffset.UtcNow,
            },
        };

        using var tr = db.TransactionManager.StartTransaction();

        // 1. 提取图层表并记录关闭/冻结图层（隐藏图元不参与审查，避免高亮指向空白区域）
        var hiddenLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var layerTable = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        foreach (ObjectId layerId in layerTable)
        {
            var layer = (LayerTableRecord)tr.GetObject(layerId, OpenMode.ForRead);
            if (layer.IsOff || layer.IsFrozen)
                hiddenLayers.Add(layer.Name);
            snapshot.Layers.Add(new LayerInfo
            {
                Name = layer.Name,
                ColorIndex = layer.Color.ColorIndex,
                Linetype = GetLinetypeName(tr, layer.LinetypeObjectId),
                IsLocked = layer.IsLocked,
                IsFrozen = layer.IsFrozen,
                IsOff = layer.IsOff,
                IsPlottable = layer.IsPlottable,
            });
        }

        // 2. 按 TabOrder 遍历全部空间（Model + 所有布局 Layout）
        var seenUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var layoutDict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
        var layouts = new List<Layout>();
        foreach (DBDictionaryEntry entry in layoutDict)
        {
            if (tr.GetObject(entry.Value, OpenMode.ForRead) is Layout layout)
                layouts.Add(layout);
        }

        foreach (var layout in layouts.OrderBy(l => l.TabOrder))
        {
            if (layout.BlockTableRecordId.IsNull)
                continue;
            if (tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead) is not BlockTableRecord spaceBtr)
                continue;

            var layoutName = layout.ModelType ? "Model" : layout.LayoutName;
            ExtractSpace(
                tr,
                spaceBtr,
                docId,
                layoutName,
                Matrix3d.Identity,
                Array.Empty<string>(),
                new HashSet<ObjectId>(),
                hiddenLayers,
                isXref: false,
                xrefPath: null,
                depth: 0,
                seenUids,
                snapshot);
        }

        tr.Commit();
        return snapshot;
    }

    private static void ExtractSpace(
        Transaction tr,
        BlockTableRecord spaceBtr,
        string docId,
        string layoutName,
        Matrix3d parentTransform,
        string[] blockPath,
        HashSet<ObjectId> activeBtrChain,
        HashSet<string> hiddenLayers,
        bool isXref,
        string? xrefPath,
        int depth,
        HashSet<string> seenUids,
        DrawingSnapshot snapshot,
        Extents3d? activeClipBounds = null)
    {
        foreach (ObjectId entId in spaceBtr)
        {
            if (tr.GetObject(entId, OpenMode.ForRead) is not Entity ent)
                continue;
            if (!ent.Visible || hiddenLayers.Contains(ent.Layer))
                continue;

            var dto = ConvertEntity(
                tr,
                ent,
                docId,
                layoutName,
                parentTransform,
                blockPath,
                isXref,
                xrefPath);

            if (dto is not null && IsWithinClipBounds(dto.BBox, activeClipBounds) && seenUids.Add(dto.Uid))
            {
                snapshot.Entities.Add(dto);
                if (IsLikelyTitleBlock(dto, depth))
                {
                    AddDeduplicatedSheetFrame(snapshot.Sheets, BuildSheetFrame(dto));
                }
            }

            // 同步抽取增强属性块（如“图名图号”）中可见的属性文字，保留真实 Handle 与包围盒以支持精准高亮与原位改字
            if (ent is BlockReference attrOwnerBr)
            {
                foreach (ObjectId attId in attrOwnerBr.AttributeCollection)
                {
                    if (tr.GetObject(attId, OpenMode.ForRead) is AttributeReference attRef
                        && attRef.Visible
                        && !attRef.Invisible
                        && !hiddenLayers.Contains(attRef.Layer)
                        && !string.IsNullOrWhiteSpace(attRef.TextString))
                    {
                        var attDto = ConvertEntity(
                            tr,
                            attRef,
                            docId,
                            layoutName,
                            parentTransform,
                            blockPath.Concat(new[] { ent.Handle.ToString() }).ToArray(),
                            isXref,
                            xrefPath);
                        if (attDto is not null && IsWithinClipBounds(attDto.BBox, activeClipBounds) && seenUids.Add(attDto.Uid))
                            snapshot.Entities.Add(attDto);
                    }
                }
            }

            // 递归展开嵌套块与外部参照（动态块必须读取已应用参数变形与可见性状态的匿名 BlockTableRecord，而非未变形母版 DynamicBlockTableRecord）
            if (ent is BlockReference br && depth < MaxBlockRecursionDepth)
            {
                var targetBtrId = br.BlockTableRecord;
                if (targetBtrId.IsNull || activeBtrChain.Contains(targetBtrId))
                    continue;

                if (tr.GetObject(targetBtrId, OpenMode.ForRead) is not BlockTableRecord childBtr)
                    continue;
                if (childBtr.IsLayout || (childBtr.IsFromExternalReference && childBtr.IsUnloaded))
                    continue;

                var childIsXref = isXref || childBtr.IsFromExternalReference;
                var childXrefPath = xrefPath ?? (childBtr.IsFromExternalReference ? childBtr.PathName : null);
                var nextPath = blockPath.Concat(new[] { ent.Handle.ToString() }).ToArray();
                var nextTransform = parentTransform * br.BlockTransform;
                var nextClip = activeClipBounds ?? (depth == 0 ? TryGetSpatialFilterBounds(tr, br) : null);

                activeBtrChain.Add(targetBtrId);
                try
                {
                    ExtractSpace(
                        tr,
                        childBtr,
                        docId,
                        layoutName,
                        nextTransform,
                        nextPath,
                        activeBtrChain,
                        hiddenLayers,
                        childIsXref,
                        childXrefPath,
                        depth + 1,
                        seenUids,
                        snapshot,
                        nextClip);
                }
                finally
                {
                    activeBtrChain.Remove(targetBtrId);
                }
            }

            // 非破坏性展开天正/海龙自定义代理对象（如 TCH_TEXT）内的隐藏文字，供只读审查使用
            if (ent is ProxyEntity proxyEntity && depth < MaxBlockRecursionDepth)
            {
                using var exploded = new DBObjectCollection();
                try
                {
                    proxyEntity.Explode(exploded);
                }
                catch
                {
                    // 部分自定义代理禁止 Explode，安全跳过
                }

                var proxyPath = blockPath.Concat(new[] { ent.Handle.ToString() }).ToArray();
                var proxySource = xrefPath ?? $"proxy:{proxyEntity.GetRXClass().Name}";
                int childIdx = 0;
                foreach (DBObject obj in exploded)
                {
                    try
                    {
                        if (obj is Entity childEnt && childEnt.Visible && !hiddenLayers.Contains(childEnt.Layer))
                        {
                            var childDto = ConvertEntity(
                                tr,
                                childEnt,
                                docId,
                                layoutName,
                                parentTransform,
                                proxyPath,
                                isXref: true,
                                xrefPath: proxySource,
                                syntheticHandleOverride: $"{ent.Handle.ToString().PadLeft(12, '0')}{childIdx:X4}");
                            if (childDto is not null && IsWithinClipBounds(childDto.BBox, activeClipBounds) && seenUids.Add(childDto.Uid))
                                snapshot.Entities.Add(childDto);
                        }
                    }
                    finally
                    {
                        childIdx++;
                        obj.Dispose();
                    }
                }
            }
        }
    }

    private static Extents3d? TryGetSpatialFilterBounds(Transaction tr, BlockReference br)
    {
        try
        {
            if (br.ExtensionDictionary.IsNull)
                return null;
            if (tr.GetObject(br.ExtensionDictionary, OpenMode.ForRead) is not DBDictionary extDict
                || !extDict.Contains("ACAD_FILTER"))
                return null;
            if (tr.GetObject(extDict.GetAt("ACAD_FILTER"), OpenMode.ForRead) is not DBDictionary filterDict
                || !filterDict.Contains("SPATIAL"))
                return null;
            if (tr.GetObject(filterDict.GetAt("SPATIAL"), OpenMode.ForRead) is SpatialFilter sf
                && sf.Definition.Enabled
                && !sf.Inverted)
            {
                return sf.GetQueryBounds(br);
            }
        }
        catch
        {
            // 非标准裁剪滤波器安全降级
        }
        return null;
    }

    private static bool IsWithinClipBounds(double[] bbox, Extents3d? clipBounds)
    {
        if (clipBounds is null || bbox.Length < 4)
            return true;
        var cb = clipBounds.Value;
        return bbox[2] >= cb.MinPoint.X - 1.0
            && bbox[0] <= cb.MaxPoint.X + 1.0
            && bbox[3] >= cb.MinPoint.Y - 1.0
            && bbox[1] <= cb.MaxPoint.Y + 1.0;
    }

    private static DrawingEntity? ConvertEntity(
        Transaction tr,
        Entity ent,
        string docId,
        string layoutName,
        Matrix3d transform,
        string[] blockPath,
        bool isXref,
        string? xrefPath,
        string? syntheticHandleOverride = null)
    {
        var handle = syntheticHandleOverride ?? ent.Handle.ToString();
        var uid = $"{docId}:{layoutName}:{handle}";
        var bbox = TryGetBBox(ent, transform, out var zMin, out var zMax);

        var dto = new DrawingEntity
        {
            Uid = uid,
            Handle = handle,
            LayoutName = layoutName,
            Layer = ent.Layer,
            ColorIndex = ent.ColorIndex,
            Linetype = ent.Linetype ?? "ByLayer",
            ZMin = zMin,
            ZMax = zMax,
            BBox = bbox,
            IsReadonlyXref = isXref,
            IsInBlock = blockPath.Length > 0,
            XrefSourcePath = xrefPath,
        };

        switch (ent)
        {
            case Line line:
                dto.EntityType = "line";
                var p1 = line.StartPoint.TransformBy(transform);
                var p2 = line.EndPoint.TransformBy(transform);
                dto.Geometry = new EntityGeometry
                {
                    Points = new List<double[]> { new[] { p1.X, p1.Y }, new[] { p2.X, p2.Y } },
                    Length = p1.DistanceTo(p2),
                };
                break;

            case Polyline pline:
                dto.EntityType = "polyline";
                var pts = new List<double[]>(pline.NumberOfVertices);
                for (int i = 0; i < pline.NumberOfVertices; i++)
                {
                    var wp = pline.GetPoint3dAt(i).TransformBy(transform);
                    pts.Add(new[] { wp.X, wp.Y });
                }
                dto.Geometry = new EntityGeometry
                {
                    Points = pts,
                    Closed = pline.Closed,
                    Length = pline.Length,
                };
                break;

            case Circle circle:
                dto.EntityType = "circle";
                var c = circle.Center.TransformBy(transform);
                dto.Geometry = new EntityGeometry
                {
                    Center = new[] { c.X, c.Y },
                    Radius = circle.Radius,
                    Closed = true,
                    Length = 2 * Math.PI * circle.Radius,
                };
                break;

            case Arc arc:
                dto.EntityType = "arc";
                var ac = arc.Center.TransformBy(transform);
                dto.Geometry = new EntityGeometry
                {
                    Center = new[] { ac.X, ac.Y },
                    Radius = arc.Radius,
                    StartAngle = arc.StartAngle,
                    EndAngle = arc.EndAngle,
                    Length = arc.Length,
                };
                break;

            case DBText txt:
                dto.EntityType = "text";
                dto.TextInfo = new ReviewTool.Core.Contracts.TextInfo
                {
                    RawText = txt.TextString,
                    PlainText = txt.TextString,
                    StyleName = txt.TextStyleName,
                    Height = txt.Height,
                    Rotation = txt.Rotation,
                };
                break;

            case MText mtxt:
                dto.EntityType = "mtext";
                dto.BBox = TryGetMTextTightBBox(mtxt, transform, dto.BBox);
                dto.TextInfo = new ReviewTool.Core.Contracts.TextInfo
                {
                    RawText = mtxt.Contents,
                    PlainText = mtxt.Text,
                    StyleName = mtxt.TextStyleName,
                    Height = mtxt.TextHeight,
                    Rotation = mtxt.Rotation,
                };
                break;

            case MLeader mleader:
                if (mleader.ContentType == ContentType.MTextContent && mleader.MText is not null)
                {
                    dto.EntityType = "mtext";
                    dto.TextInfo = new ReviewTool.Core.Contracts.TextInfo
                    {
                        RawText = mleader.MText.Contents,
                        PlainText = mleader.MText.Text,
                        StyleName = mleader.MText.TextStyleName,
                        Height = mleader.MText.TextHeight,
                        Rotation = mleader.MText.Rotation,
                    };
                }
                else
                {
                    dto.EntityType = "unknown";
                }
                break;

            case Dimension dim:
                dto.EntityType = "dimension";
                dto.DimInfo = new DimensionInfo
                {
                    MeasuredValue = dim.Measurement,
                    OverrideText = string.IsNullOrWhiteSpace(dim.DimensionText) ? null : dim.DimensionText,
                    DimStyle = dim.DimensionStyleName,
                    DimScale = dim.Dimscale > 0 ? dim.Dimscale : 1.0,
                };
                break;

            case Viewport:
                dto.EntityType = "viewport";
                break;

            case Table tbl:
                dto.EntityType = "block_ref";
                dto.SemanticRole = "table";
                var cells = new List<TableCellInfo>();
                for (int r = 0; r < tbl.Rows.Count; r++)
                {
                    for (int cIdx = 0; cIdx < tbl.Columns.Count; cIdx++)
                    {
                        var cellText = tbl.Cells[r, cIdx].TextString;
                        if (!string.IsNullOrWhiteSpace(cellText))
                        {
                            cells.Add(new TableCellInfo
                            {
                                Row = r,
                                Col = cIdx,
                                Text = cellText.Trim(),
                            });
                        }
                    }
                }
                dto.TableInfo = new TableInfo
                {
                    Rows = tbl.Rows.Count,
                    Cols = tbl.Columns.Count,
                    Cells = cells,
                };
                break;

            case BlockReference br:
                dto.EntityType = "block_ref";
                var btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                var effBtr = br.IsDynamicBlock
                    ? (BlockTableRecord)tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead)
                    : btr;
                var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    if (tr.GetObject(attId, OpenMode.ForRead) is AttributeReference attRef)
                        attrs[attRef.Tag] = attRef.TextString;
                }
                dto.BlockInfo = new BlockInfo
                {
                    BlockName = btr.Name,
                    EffectiveName = effBtr.Name,
                    Scale = new[] { br.ScaleFactors.X, br.ScaleFactors.Y, br.ScaleFactors.Z },
                    Rotation = br.Rotation,
                    Attributes = attrs,
                    BlockPath = blockPath.ToList(),
                };
                break;

            case Hatch:
                dto.EntityType = "hatch";
                break;

            case ProxyEntity proxy:
                dto.EntityType = "proxy";
                dto.ProxyInfo = ExtractProxyNonDestructively(proxy);
                break;

            default:
                dto.EntityType = "unknown";
                break;
        }

        dto.GeometryHash = ComputeGeometryHash(dto);
        return dto;
    }

    private static ProxyInfo ExtractProxyNonDestructively(ProxyEntity proxy)
    {
        var props = new Dictionary<string, object?>();
        bool explodedOk = false;
        using var exploded = new DBObjectCollection();
        try
        {
            proxy.Explode(exploded);
            explodedOk = exploded.Count > 0;
            props["exploded_child_count"] = exploded.Count;
        }
        catch
        {
            // 部分自定义代理禁止 Explode，回退仅保留类元信息
        }
        finally
        {
            foreach (DBObject obj in exploded)
                obj.Dispose();
        }

        return new ProxyInfo
        {
            RxClass = proxy.GetRXClass().Name,
            ExtractedByExplode = explodedOk,
            ExtensionProps = props,
        };
    }

    private static bool IsLikelyTitleBlock(DrawingEntity dto, int depth)
    {
        // 允许顶层或一层外框嵌套内的大图框（如海龙/A0~A4标准图框），屏蔽深层内部子块
        if (depth > 1 || dto.BlockInfo is null) return false;

        var width = dto.BBox[2] - dto.BBox[0];
        var height = dto.BBox[3] - dto.BBox[1];
        if (width < 180.0 || height < 120.0)
            return false;

        var name = dto.BlockInfo.EffectiveName;
        var hasFrameName = name.IndexOf("图框", StringComparison.OrdinalIgnoreCase) >= 0
               || name.IndexOf("图签", StringComparison.OrdinalIgnoreCase) >= 0
               || name.IndexOf("图幅", StringComparison.OrdinalIgnoreCase) >= 0
               || name.IndexOf("TITLE", StringComparison.OrdinalIgnoreCase) >= 0
               || name.IndexOf("FRAME", StringComparison.OrdinalIgnoreCase) >= 0
               || name.StartsWith("TK", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("HL", StringComparison.OrdinalIgnoreCase)
               || System.Text.RegularExpressions.Regex.IsMatch(name, @"^A[0-4]($|[-_\s加长])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        return hasFrameName
               || dto.BlockInfo.Attributes.ContainsKey("DRAWING_NO")
               || dto.BlockInfo.Attributes.ContainsKey("DWG_NO")
               || dto.BlockInfo.Attributes.ContainsKey("TUHAO")
               || dto.BlockInfo.Attributes.ContainsKey("图号");
    }

    private static void AddDeduplicatedSheetFrame(List<SheetFrame> sheets, SheetFrame candidate)
    {
        bool IsContained(double[] inner, double[] outer) =>
            inner[0] >= outer[0] - 5.0 && inner[1] >= outer[1] - 5.0
            && inner[2] <= outer[2] + 5.0 && inner[3] <= outer[3] + 5.0;

        // 若新候选完全被同布局已有大图框包含，则丢弃子块
        if (sheets.Any(s => s.LayoutName == candidate.LayoutName && IsContained(candidate.BBox, s.BBox)))
            return;

        // 若新候选更大并包含已有小块，替换掉之前的内部子块
        sheets.RemoveAll(s => s.LayoutName == candidate.LayoutName && IsContained(s.BBox, candidate.BBox));
        sheets.Add(candidate);
    }

    private static SheetFrame BuildSheetFrame(DrawingEntity tb)
    {
        var attrs = tb.BlockInfo?.Attributes ?? new Dictionary<string, string>();
        string? FindAttr(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (attrs.TryGetValue(k, out var val) && !string.IsNullOrWhiteSpace(val))
                    return val.Trim();
            }
            return null;
        }

        return new SheetFrame
        {
            SheetId = $"{tb.LayoutName}:{tb.Handle}",
            LayoutName = tb.LayoutName,
            DrawingNo = FindAttr("DRAWING_NO", "DWG_NO", "TUHAO", "图号", "编号"),
            DrawingTitle = FindAttr("DRAWING_NAME", "DWG_TITLE", "TUMING", "图名", "图纸名称"),
            ScaleText = FindAttr("SCALE", "BILI", "比例"),
            TitleBlockUid = tb.Uid,
            BBox = tb.BBox,
        };
    }

    private static double[] TryGetMTextTightBBox(MText mtxt, Matrix3d transform, double[] fallback)
    {
        try
        {
            var pts = mtxt.GetBoundingPoints();
            if (pts is null || pts.Count == 0)
                return fallback;

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (Point3d p in pts)
            {
                var wp = p.TransformBy(transform);
                if (wp.X < minX) minX = wp.X;
                if (wp.Y < minY) minY = wp.Y;
                if (wp.X > maxX) maxX = wp.X;
                if (wp.Y > maxY) maxY = wp.Y;
            }
            if (minX <= maxX && minY <= maxY)
                return new[] { minX, minY, maxX, maxY };
        }
        catch
        {
            // 空多行文字或异常代理情况回退至 GeometricExtents
        }
        return fallback;
    }

    private static double[] TryGetBBox(Entity ent, Matrix3d transform, out double zMin, out double zMax)
    {
        try
        {
            var ext = ent.GeometricExtents;
            ext.TransformBy(transform);
            zMin = ext.MinPoint.Z;
            zMax = ext.MaxPoint.Z;
            return new[] { ext.MinPoint.X, ext.MinPoint.Y, ext.MaxPoint.X, ext.MaxPoint.Y };
        }
        catch
        {
            zMin = 0.0;
            zMax = 0.0;
            return new[] { 0.0, 0.0, 0.0, 0.0 };
        }
    }

    private static string GetLinetypeName(Transaction tr, ObjectId ltId)
    {
        if (ltId.IsNull) return "Continuous";
        return tr.GetObject(ltId, OpenMode.ForRead) is LinetypeTableRecord rec ? rec.Name : "Continuous";
    }

    private static string ComputeDocId(string path)
    {
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes((path ?? string.Empty).ToLowerInvariant()));
        return BitConverter.ToString(bytes, 0, 6).Replace("-", string.Empty).ToLowerInvariant();
    }

    private static string ComputeGeometryHash(DrawingEntity dto)
    {
        var textKey = dto.TextInfo?.PlainText ?? string.Empty;
        var raw = string.Format(
            CultureInfo.InvariantCulture,
            "{0}|{1}|{2:F2},{3:F2},{4:F2},{5:F2}|{6:F3},{7:F3}|{8}",
            dto.EntityType,
            dto.Layer,
            dto.BBox[0],
            dto.BBox[1],
            dto.BBox[2],
            dto.BBox[3],
            dto.ZMin,
            dto.ZMax,
            textKey);
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
        return "sha256:" + BitConverter.ToString(bytes, 0, 8).Replace("-", string.Empty).ToLowerInvariant();
    }
}
