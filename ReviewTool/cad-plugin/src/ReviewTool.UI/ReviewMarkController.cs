using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace ReviewTool.UI;

public sealed class ReviewMarkController
{
	private readonly UserControl _panel;

	private readonly ListBox _issueList;

	private readonly TextBlock _statusText;

	public ReviewMarkController(UserControl panel, ListBox issueList, TextBlock statusText)
	{
		_panel = panel;
		_issueList = issueList;
		_statusText = statusText;
	}

	public void OnGenerateMarksClick(object sender, RoutedEventArgs e)
	{
		//IL_007b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0086: Unknown result type (might be due to invalid IL or missing references)
		//IL_008d: Expected O, but got Unknown
		try
		{
			if (_issueList == null || _issueList.Items.Count == 0)
			{
				UpdateStatus("当前列表暂无问题，无需生成云线批注。");
				return;
			}
			Document mdiActiveDocument = AcadApp.DocumentManager.MdiActiveDocument;
			if ((DisposableWrapper)(object)mdiActiveDocument == (DisposableWrapper)null)
			{
				UpdateStatus("未检测到活动的 CAD 图纸文档。");
				return;
			}
			int num = 0;
			DocumentLock val = mdiActiveDocument.LockDocument();
			try
			{
				Transaction val2 = mdiActiveDocument.Database.TransactionManager.StartTransaction();
				try
				{
					EnsureReviewMarkLayer(mdiActiveDocument.Database, val2);
					BlockTableRecord btr = (BlockTableRecord)val2.GetObject(mdiActiveDocument.Database.CurrentSpaceId, (OpenMode)1);
					int num2 = 0;
					foreach (object item in (IEnumerable)_issueList.Items)
					{
						num2++;
						if (item == null)
						{
							continue;
						}
						object prop = GetProp(item, "Issue");
						if (prop == null)
						{
							continue;
						}
						string ruleId = Convert.ToString(GetProp(prop, "RuleId")) ?? "";
						string title = Convert.ToString(GetProp(prop, "Title")) ?? "";
						string severity = Convert.ToString(GetProp(prop, "Severity")) ?? "warning";
						if (!(GetProp(prop, "HighlightBBoxes") is IEnumerable enumerable))
						{
							continue;
						}
						double[] array = null;
						foreach (object item2 in enumerable)
						{
							array = ExtractBox(item2);
							if (array != null)
							{
								break;
							}
						}
						if (array != null)
						{
							DrawRevisionCloudAndLabel(btr, val2, array, num2, ruleId, title, severity);
							num++;
						}
					}
					val2.Commit();
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
			try
			{
				mdiActiveDocument.Editor.UpdateScreen();
			}
			catch
			{
			}
			UpdateStatus("已在 [_REVIEW_MARK] 图层生成 " + num + " 处审图云线批注。");
		}
		catch (System.Exception ex)
		{
			UpdateStatus("生成云线批注失败：" + ex.Message);
		}
	}

	public void OnClearMarksClick(object sender, RoutedEventArgs e)
	{
		//IL_0045: Unknown result type (might be due to invalid IL or missing references)
		//IL_0050: Unknown result type (might be due to invalid IL or missing references)
		//IL_0063: Unknown result type (might be due to invalid IL or missing references)
		//IL_0068: Unknown result type (might be due to invalid IL or missing references)
		//IL_006b: Unknown result type (might be due to invalid IL or missing references)
		//IL_009a: Unknown result type (might be due to invalid IL or missing references)
		//IL_009f: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a2: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			Document mdiActiveDocument = AcadApp.DocumentManager.MdiActiveDocument;
			if ((DisposableWrapper)(object)mdiActiveDocument == (DisposableWrapper)null)
			{
				UpdateStatus("未检测到活动的 CAD 图纸文档。");
				return;
			}
			int num = 0;
			DocumentLock val = mdiActiveDocument.LockDocument();
			try
			{
				Transaction val2 = mdiActiveDocument.Database.TransactionManager.StartTransaction();
				try
				{
					SymbolTableEnumerator enumerator = ((SymbolTable)(BlockTable)val2.GetObject(mdiActiveDocument.Database.BlockTableId, (OpenMode)0)).GetEnumerator();
					try
					{
						while (enumerator.MoveNext())
						{
							ObjectId current = enumerator.Current;
							DBObject @object = val2.GetObject(current, (OpenMode)0);
							BlockTableRecord val3 = (BlockTableRecord)(object)((@object is BlockTableRecord) ? @object : null);
							if ((DisposableWrapper)(object)val3 == (DisposableWrapper)null || !val3.IsLayout)
							{
								continue;
							}
							BlockTableRecordEnumerator enumerator2 = val3.GetEnumerator();
							try
							{
								while (enumerator2.MoveNext())
								{
									ObjectId current2 = enumerator2.Current;
									DBObject object2 = val2.GetObject(current2, (OpenMode)0);
									Entity val4 = (Entity)(object)((object2 is Entity) ? object2 : null);
									if (!((DisposableWrapper)(object)val4 == (DisposableWrapper)null) && !((DBObject)val4).IsErased && string.Equals(val4.Layer, "_REVIEW_MARK", StringComparison.OrdinalIgnoreCase))
									{
										((DBObject)val4).UpgradeOpen();
										((DBObject)val4).Erase(true);
										num++;
									}
								}
							}
							finally
							{
								((IDisposable)enumerator2)?.Dispose();
							}
						}
					}
					finally
					{
						((IDisposable)enumerator)?.Dispose();
					}
					val2.Commit();
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
			try
			{
				mdiActiveDocument.Editor.UpdateScreen();
			}
			catch
			{
			}
			UpdateStatus("已清除 [_REVIEW_MARK] 图层共 " + num + " 个审图批注图元。");
		}
		catch (System.Exception ex)
		{
			UpdateStatus("清除云线批注失败：" + ex.Message);
		}
	}

	private void UpdateStatus(string msg)
	{
		if (_statusText != null)
		{
			_statusText.Text = msg;
		}
	}

	private static void EnsureReviewMarkLayer(Database db, Transaction tr)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_000d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0013: Expected O, but got Unknown
		//IL_0026: Unknown result type (might be due to invalid IL or missing references)
		//IL_002c: Expected O, but got Unknown
		//IL_0051: Unknown result type (might be due to invalid IL or missing references)
		LayerTable val = (LayerTable)tr.GetObject(db.LayerTableId, (OpenMode)0);
		if (!((SymbolTable)val).Has("_REVIEW_MARK"))
		{
			((DBObject)val).UpgradeOpen();
			LayerTableRecord val2 = new LayerTableRecord();
			((SymbolTableRecord)val2).Name = "_REVIEW_MARK";
			val2.Color = Color.FromColorIndex((ColorMethod)195, (short)1);
			val2.IsPlottable = true;
			((SymbolTable)val).Add((SymbolTableRecord)(object)val2);
			tr.AddNewlyCreatedDBObject((DBObject)(object)val2, true);
		}
	}

	private static void DrawRevisionCloudAndLabel(BlockTableRecord btr, Transaction tr, double[] box, int index, string ruleId, string title, string severity)
	{
		//IL_0164: Unknown result type (might be due to invalid IL or missing references)
		//IL_016b: Expected O, but got Unknown
		//IL_01e1: Unknown result type (might be due to invalid IL or missing references)
		//IL_021a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0278: Unknown result type (might be due to invalid IL or missing references)
		//IL_027f: Expected O, but got Unknown
		//IL_02bc: Unknown result type (might be due to invalid IL or missing references)
		//IL_0307: Unknown result type (might be due to invalid IL or missing references)
		double num = Math.Min(box[0], box[2]);
		double num2 = Math.Min(box[1], box[3]);
		double num3 = Math.Max(box[0], box[2]);
		double num4 = Math.Max(box[1], box[3]);
		double num5 = num3 - num;
		double num6 = num4 - num2;
		if (num5 < 0.001 && num6 < 0.001)
		{
			num -= 5.0;
			num3 += 5.0;
			num2 -= 5.0;
			num4 += 5.0;
		}
		else if (num5 < 0.001)
		{
			double num7 = Math.Max(num6 * 0.5, 1.0);
			num -= num7;
			num3 += num7;
		}
		else if (num6 < 0.001)
		{
			double num8 = Math.Max(num5 * 0.05, 1.0);
			num2 -= num8;
			num4 += num8;
		}
		num5 = num3 - num;
		num6 = num4 - num2;
		double num9 = Math.Min(num5, num6);
		double num10 = Math.Max(num9 * 0.22, 0.4);
		num -= num10;
		num3 += num10;
		num2 -= num10;
		num4 += num10;
		num5 = num3 - num;
		num6 = num4 - num2;
		num9 = Math.Min(num5, num6);
		double step = Math.Max(num9 * 0.45, 0.8);
		Polyline val = new Polyline();
		((Entity)val).Layer = "_REVIEW_MARK";
		((Entity)val).ColorIndex = (string.Equals(severity, "error", StringComparison.OrdinalIgnoreCase) ? 1 : 2);
		val.Closed = true;
		List<Point2d> list = new List<Point2d>();
		AppendSegmentedEdge(list, num, num2, num3, num2, step);
		AppendSegmentedEdge(list, num3, num2, num3, num4, step);
		AppendSegmentedEdge(list, num3, num4, num, num4, step);
		AppendSegmentedEdge(list, num, num4, num, num2, step);
		for (int i = 0; i < list.Count; i++)
		{
			val.AddVertexAt(i, list[i], 0.24, 0.0, 0.0);
		}
		btr.AppendEntity((Entity)(object)val);
		tr.AddNewlyCreatedDBObject((DBObject)(object)val, true);
		string text = ((title.Length > 26) ? (title.Substring(0, 26) + "...") : title);
		double num11 = Math.Max(Math.Min(num9 * 0.55, 250.0), 1.2);
		DBText val2 = new DBText();
		((Entity)val2).Layer = "_REVIEW_MARK";
		((Entity)val2).ColorIndex = ((Entity)val).ColorIndex;
		val2.Height = num11;
		val2.Position = new Point3d(num, num4 + num11 * 0.35, 0.0);
		val2.TextString = "[" + index + "] " + ruleId + " " + text;
		btr.AppendEntity((Entity)(object)val2);
		tr.AddNewlyCreatedDBObject((DBObject)(object)val2, true);
	}

	private static void AppendSegmentedEdge(List<Point2d> pts, double x1, double y1, double x2, double y2, double step)
	{
		//IL_0042: Unknown result type (might be due to invalid IL or missing references)
		double num = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
		int num2 = Math.Max(1, (int)Math.Round(num / step));
		for (int i = 0; i < num2; i++)
		{
			double num3 = (double)i / (double)num2;
			pts.Add(new Point2d(x1 + (x2 - x1) * num3, y1 + (y2 - y1) * num3));
		}
	}

	private static object GetProp(object obj, string name)
	{
		if (obj == null)
		{
			return null;
		}
		PropertyInfo property = obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
		if (!(property != null))
		{
			return null;
		}
		return property.GetValue(obj, null);
	}

	private static double[] ExtractBox(object boxObj)
	{
		if (!(boxObj is IEnumerable enumerable))
		{
			return null;
		}
		List<double> list = new List<double>(4);
		foreach (object item in enumerable)
		{
			if (item != null)
			{
				list.Add(Convert.ToDouble(item));
				if (list.Count == 4)
				{
					break;
				}
			}
		}
		if (list.Count != 4)
		{
			return null;
		}
		return list.ToArray();
	}
}
