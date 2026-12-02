using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using WinColor = System.Drawing.Color;

[assembly: ExtensionApplication(typeof(XY_ProjectSync.ProjectSyncApp))]
[assembly: CommandClass(typeof(XY_ProjectSync.ProjectSyncService))]

namespace XY_ProjectSync
{
    public class ProjectSyncApp : IExtensionApplication
    {
        private static Timer _hookTimer;
        private static int _lastHookedControlHash = 0;

        public void Initialize()
        {
            try
            {
                TryHookSidebar();
                _hookTimer = new Timer();
                _hookTimer.Interval = 2000;
                _hookTimer.Tick += delegate { TryHookSidebar(); };
                _hookTimer.Start();
            }
            catch { }
        }

        public void Terminate()
        {
            try
            {
                if (_hookTimer != null)
                {
                    _hookTimer.Stop();
                    _hookTimer.Dispose();
                    _hookTimer = null;
                }
            }
            catch { }
        }

        public static void TryHookSidebar()
        {
            try
            {
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                Type commandsType = null;
                foreach (Assembly asm in loaded)
                {
                    Type t = asm.GetType("XY_Deepening_Toolbox.Commands", false);
                    if (t != null)
                    {
                        commandsType = t;
                        break;
                    }
                }
                if (commandsType == null) return;

                FieldInfo ctrlField = commandsType.GetField("_control", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (ctrlField == null) return;

                Control ctrl = ctrlField.GetValue(null) as Control;
                if (ctrl == null || ctrl.IsDisposed) return;

                int hash = ctrl.GetHashCode();
                if (hash == _lastHookedControlHash) return;

                Action injectAction = delegate
                {
                    if (ctrl.IsDisposed) return;
                    if (ctrl.GetHashCode() == _lastHookedControlHash) return;

                    Type ctrlType = ctrl.GetType();
                    MethodInfo mCreate = ctrlType.GetMethod("CreateCategorySection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    MethodInfo mAdd = ctrlType.GetMethod("AddItemRowToSection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    MethodInfo mReg = ctrlType.GetMethod("RegisterSection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    MethodInfo mRelayout = ctrlType.GetMethod("RelayoutSections", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    MethodInfo mSend = ctrlType.GetMethod("SendCadCommand", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

                    if (mCreate == null || mAdd == null || mReg == null || mRelayout == null) return;

                    object secPm = mCreate.Invoke(ctrl, new object[] { "项目协同", 3, true });
                    if (secPm == null) return;

                    Action actSp = delegate
                    {
                        if (mSend != null) mSend.Invoke(ctrl, new object[] { "XYSP " });
                        else
                        {
                            Document d = AcadApp.DocumentManager.MdiActiveDocument;
                            if (d != null) d.SendStringToExecute("XYSP ", true, false, false);
                        }
                    };

                    Action actPm = delegate
                    {
                        if (mSend != null) mSend.Invoke(ctrl, new object[] { "XYPM " });
                        else
                        {
                            Document d = AcadApp.DocumentManager.MdiActiveDocument;
                            if (d != null) d.SendStringToExecute("XYPM ", true, false, false);
                        }
                    };

                    Action actWb = delegate
                    {
                        if (mSend != null) mSend.Invoke(ctrl, new object[] { "XYWB " });
                        else ProjectSyncService.CmdOpenWorkbench();
                    };

                    mAdd.Invoke(ctrl, new object[] {
                        secPm, "🏷️", "空间标记", "XYSP",
                        "空间标记与工作量预设 (XYSP / XYTAG)\n指定空间边界图层、点选房间自动划界并插入专属空间块（配置复杂/简单立面数与大样数量），支持显隐与不打印切换",
                        actSp
                    });
                    mAdd.Invoke(ctrl, new object[] {
                        secPm, "📤", "推送立项", "XYPM",
                        "推送立项 (XYPM / PM / TOWB)\n优先读取专属空间块与边界层面积，同时兼容传统图纸提取，一键发送至项目管理工作台",
                        actPm
                    });
                    mAdd.Invoke(ctrl, new object[] {
                        secPm, "🌐", "打开工作台", "XYWB",
                        "打开工作台 (XYWB)\n在浏览器中打开室内设计项目管理工作台",
                        actWb
                    });

                    mReg.Invoke(ctrl, new object[] { secPm });
                    mRelayout.Invoke(ctrl, null);
                    _lastHookedControlHash = ctrl.GetHashCode();
                };

                if (ctrl.InvokeRequired) ctrl.BeginInvoke(injectAction);
                else injectAction();
            }
            catch { }
        }
    }

    public class ExtractedTextItem
    {
        public string Text { get; set; }
        public string Tag { get; set; }
        public string Layer { get; set; }
        public Point2d Position { get; set; }
        public double Height { get; set; }
        public string SourceType { get; set; }
    }

    public class ExtractedPolyRegion
    {
        public List<Point2d> Vertices { get; set; }
        public double AreaSqm { get; set; }
        public string Layer { get; set; }
        public Point2d Center { get; set; }
        public string SourceType { get; set; }
        public string HandleStr { get; set; }
    }

    public class ExtractedSpaceTag
    {
        [ScriptIgnore]
        public ObjectId TagId { get; set; }
        public string HandleStr { get; set; }
        public Point2d Position { get; set; }
        public string Name { get; set; }
        public double Area { get; set; }
        public int ElevComplex { get; set; }
        public int ElevSimple { get; set; }
        public int DetailCeiling { get; set; }
        public int DetailFloor { get; set; }
        public int DetailWall { get; set; }
        public int DetailCabinet { get; set; }
        public int DetailDoor { get; set; }
        public string BoundaryLayer { get; set; }
        public string BoundaryHandle { get; set; }
        public double TagScale { get; set; }
    }

    public class SpaceConfigData
    {
        public string Name { get; set; }
        public int ElevComplex { get; set; }
        public int ElevSimple { get; set; }
        public int DetailCeiling { get; set; }
        public int DetailFloor { get; set; }
        public int DetailWall { get; set; }
        public int DetailCabinet { get; set; }
        public int DetailDoor { get; set; }
        public double TagScale { get; set; }
    }

    public class SpaceDraftItem
    {
        public bool Selected { get; set; }
        public string Name { get; set; }
        public double Area { get; set; }
        public string Scale { get; set; } // small | medium | large
        public string Source { get; set; }
        public int ElevComplex { get; set; }
        public int ElevSimple { get; set; }
        public int DetailCeiling { get; set; }
        public int DetailFloor { get; set; }
        public int DetailWall { get; set; }
        public int DetailCabinet { get; set; }
        public int DetailDoor { get; set; }
        public string TagHandle { get; set; }
        public string BoundaryLayer { get; set; }
    }

    public class SpacePresetSpec
    {
        public string DisplayName { get; set; }
        public string[] Keywords { get; set; }
        public int ElevComplex { get; set; }
        public int ElevSimple { get; set; }
        public int Ceiling { get; set; }
        public int Floor { get; set; }
        public int Wall { get; set; }
        public int Cabinet { get; set; }
        public int Door { get; set; }
    }

    public static class ProjectSyncService
    {
        public const string SPACE_TAG_BLOCK = "XY_SPACE_TAG";
        public const string DEFAULT_BOUNDARY_LAYER = "XY_空间划分";
        public const string DEFAULT_TAG_LAYER = "XY_空间标识";
        public const string DEFAULT_DETAIL_LAYER = "XY_空间深化信息";
        public const string DEFAULT_SERVER_URL = "http://10.96.19.53:3001";

        private static readonly string ConfigPath = Path.Combine(
            Path.GetDirectoryName(typeof(ProjectSyncService).Assembly.Location) ?? AppDomain.CurrentDomain.BaseDirectory,
            "pm_config.ini"
        );

        public const string MODE_COMMERCIAL = "commercial";
        public const string MODE_RESIDENTIAL = "residential";

        public static readonly SpacePresetSpec[] CommercialSpacePresets = new SpacePresetSpec[]
        {
            new SpacePresetSpec { DisplayName = "前厅大堂", Keywords = new string[] { "大堂", "前厅" }, ElevComplex = 4, ElevSimple = 0, Ceiling = 1, Floor = 1, Wall = 2, Cabinet = 2, Door = 1 },
            new SpacePresetSpec { DisplayName = "接待前台", Keywords = new string[] { "前台", "接待" }, ElevComplex = 3, ElevSimple = 1, Ceiling = 1, Floor = 1, Wall = 2, Cabinet = 2, Door = 0 },
            new SpacePresetSpec { DisplayName = "开放办公区", Keywords = new string[] { "开放办公", "办公区", "工位", "大厅" }, ElevComplex = 1, ElevSimple = 3, Ceiling = 1, Floor = 1, Wall = 1, Cabinet = 0, Door = 0 },
            new SpacePresetSpec { DisplayName = "总经理室", Keywords = new string[] { "董事长", "总经理", "总裁", "总监" }, ElevComplex = 2, ElevSimple = 2, Ceiling = 1, Floor = 0, Wall = 2, Cabinet = 2, Door = 1 },
            new SpacePresetSpec { DisplayName = "独立办公室", Keywords = new string[] { "办公", "经理", "主管", "财务", "行政", "人事" }, ElevComplex = 1, ElevSimple = 3, Ceiling = 1, Floor = 0, Wall = 1, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "会议室", Keywords = new string[] { "会议", "培训", "洽谈", "多功能" }, ElevComplex = 2, ElevSimple = 2, Ceiling = 1, Floor = 0, Wall = 2, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "茶水吧", Keywords = new string[] { "茶水", "吧台", "水吧", "咖啡", "收银" }, ElevComplex = 3, ElevSimple = 1, Ceiling = 1, Floor = 1, Wall = 1, Cabinet = 2, Door = 0 },
            new SpacePresetSpec { DisplayName = "公卫", Keywords = new string[] { "公卫", "男卫", "女卫", "无障碍", "卫生间", "洗手间", "厕所" }, ElevComplex = 2, ElevSimple = 2, Ceiling = 2, Floor = 2, Wall = 2, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "展厅", Keywords = new string[] { "展厅", "展示", "品牌" }, ElevComplex = 3, ElevSimple = 1, Ceiling = 1, Floor = 1, Wall = 2, Cabinet = 2, Door = 0 },
            new SpacePresetSpec { DisplayName = "包厢/餐饮区", Keywords = new string[] { "包厢", "卡座", "餐饮", "堂食", "就餐", "餐厅" }, ElevComplex = 2, ElevSimple = 2, Ceiling = 1, Floor = 1, Wall = 2, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "电梯厅/走道", Keywords = new string[] { "电梯厅", "公共走道", "公区走廊", "走廊", "过道" }, ElevComplex = 1, ElevSimple = 2, Ceiling = 1, Floor = 1, Wall = 1, Cabinet = 0, Door = 1 },
            new SpacePresetSpec { DisplayName = "门头外立面", Keywords = new string[] { "门头", "外立面", "店招" }, ElevComplex = 2, ElevSimple = 0, Ceiling = 1, Floor = 1, Wall = 2, Cabinet = 0, Door = 1 },
            new SpacePresetSpec { DisplayName = "档案/打印/更衣", Keywords = new string[] { "档案", "打印", "资料", "更衣", "备餐" }, ElevComplex = 0, ElevSimple = 4, Ceiling = 0, Floor = 0, Wall = 1, Cabinet = 2, Door = 1 },
            new SpacePresetSpec { DisplayName = "弱电/库房", Keywords = new string[] { "弱电", "库房", "储藏", "机房" }, ElevComplex = 0, ElevSimple = 2, Ceiling = 0, Floor = 0, Wall = 0, Cabinet = 0, Door = 0 }
        };

        public static readonly SpacePresetSpec[] ResidentialSpacePresets = new SpacePresetSpec[]
        {
            new SpacePresetSpec { DisplayName = "客厅", Keywords = new string[] { "客厅", "起居" }, ElevComplex = 1, ElevSimple = 3, Ceiling = 1, Floor = 0, Wall = 1, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "餐厅", Keywords = new string[] { "餐厅", "早餐厅" }, ElevComplex = 1, ElevSimple = 2, Ceiling = 1, Floor = 0, Wall = 1, Cabinet = 1, Door = 0 },
            new SpacePresetSpec { DisplayName = "主卧", Keywords = new string[] { "主卧" }, ElevComplex = 1, ElevSimple = 3, Ceiling = 1, Floor = 0, Wall = 1, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "次卧", Keywords = new string[] { "次卧", "卧室", "客房", "儿童房", "老人房" }, ElevComplex = 1, ElevSimple = 3, Ceiling = 0, Floor = 0, Wall = 1, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "卫生间", Keywords = new string[] { "卫生间", "主卫", "客卫", "公卫", "洗手间", "厕所" }, ElevComplex = 2, ElevSimple = 2, Ceiling = 1, Floor = 1, Wall = 1, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "厨房", Keywords = new string[] { "厨房", "中厨", "西厨" }, ElevComplex = 3, ElevSimple = 1, Ceiling = 1, Floor = 1, Wall = 1, Cabinet = 2, Door = 0 },
            new SpacePresetSpec { DisplayName = "阳台", Keywords = new string[] { "阳台", "露台" }, ElevComplex = 0, ElevSimple = 2, Ceiling = 0, Floor = 1, Wall = 0, Cabinet = 0, Door = 0 },
            new SpacePresetSpec { DisplayName = "玄关", Keywords = new string[] { "玄关", "门厅" }, ElevComplex = 1, ElevSimple = 1, Ceiling = 0, Floor = 1, Wall = 1, Cabinet = 1, Door = 0 },
            new SpacePresetSpec { DisplayName = "书房", Keywords = new string[] { "书房", "茶室" }, ElevComplex = 1, ElevSimple = 3, Ceiling = 0, Floor = 0, Wall = 1, Cabinet = 1, Door = 0 },
            new SpacePresetSpec { DisplayName = "衣帽间", Keywords = new string[] { "衣帽间" }, ElevComplex = 2, ElevSimple = 2, Ceiling = 0, Floor = 0, Wall = 1, Cabinet = 3, Door = 1 },
            new SpacePresetSpec { DisplayName = "地下室/影音", Keywords = new string[] { "地下室", "影音", "健身" }, ElevComplex = 2, ElevSimple = 2, Ceiling = 1, Floor = 0, Wall = 2, Cabinet = 1, Door = 1 },
            new SpacePresetSpec { DisplayName = "走廊/储藏", Keywords = new string[] { "走廊", "过道", "储藏" }, ElevComplex = 0, ElevSimple = 2, Ceiling = 0, Floor = 0, Wall = 0, Cabinet = 0, Door = 0 }
        };

        public static SpacePresetSpec[] GetPresetsForMode(string mode)
        {
            return string.Equals(mode, MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase)
                ? ResidentialSpacePresets
                : CommercialSpacePresets;
        }

        public static string[] GetQuickSpacesForMode(string mode)
        {
            return string.Equals(mode, MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase)
                ? new string[] { "客厅", "餐厅", "主卧", "次卧", "卫生间", "厨房", "阳台", "玄关", "书房" }
                : new string[] { "前厅大堂", "开放办公", "会议室", "接待台", "总经理室", "茶水吧", "公卫", "展厅", "包厢" };
        }

        private static readonly string[] NonDesignKeywords = new string[]
        {
            "楼梯", "电梯井", "管井", "强电井", "弱电井", "风井", "排烟井",
            "消防前室", "合用前室", "消火栓", "配电间", "水泵房", "空调机房",
            "排风", "核心筒", "空调板", "雨棚", "设备平台"
        };

        private static readonly string[] NoiseKeywords = new string[]
        {
            "说明", "做法", "参见", "详图", "索引", "节点", "比例", "图号",
            "图名", "标高", "以下", "以上", "完成面", "建筑", "结构", "平面图",
            "立面图", "天花图", "布置图", "尺寸图", "大样", "备注", "设计",
            "审核", "校对", "绘图", "单位", "日期", "版本", "阶段", "施工图",
            "乳胶漆", "涂料", "壁纸", "墙布", "瓷砖", "地砖", "木地板", "石材",
            "大理石", "饰面板", "木饰面", "饰面", "护墙", "木作", "硬包", "软包",
            "岩板", "烤漆", "墙板", "吊顶", "铝板", "水磨石", "微水泥", "艺术漆",
            "格栅", "不锈钢", "玻璃", "镜面", "吸音板", "石膏板", "铝扣板",
            "防水", "找平", "哑光", "柔光",
            "房间名称", "空间名称", "工程名称", "项目名称", "块名称", "缩略图",
            "图例", "数量", "编号", "位置", "灯带", "吊灯", "射灯", "筒灯",
            "壁灯", "吸顶灯", "开关", "插座", "室内机", "灯具", "配电箱"
        };

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        public static void FocusCadView(Document doc)
        {
            try
            {
                if (doc != null && doc.Window != null) SetFocus(doc.Window.Handle);
                else if (AcadApp.MainWindow != null) SetFocus(AcadApp.MainWindow.Handle);
            }
            catch { }
        }

        public static void RunDocCommand(Document doc, string cmdName)
        {
            if (doc == null || string.IsNullOrEmpty(cmdName)) return;
            try
            {
                FocusCadView(doc);
                string prefix = string.IsNullOrEmpty(doc.CommandInProgress) ? "" : "\x1B\x1B";
                doc.SendStringToExecute(prefix + "_" + cmdName + " ", true, false, false);
            }
            catch { }
        }

        [CommandMethod("XYSP")]
        [CommandMethod("XYTAG")]
        public static void CmdSpaceTagTool()
        {
            ProjectSyncApp.TryHookSidebar();
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                SpaceTagForm.ShowOrActivate(doc);
            }
            catch (System.Exception ex)
            {
                doc.Editor.WriteMessage("\n[XYSP 异常] " + ex.Message);
            }
        }

        [CommandMethod("XYSP_PICKROOM")]
        public static void CmdPickRoomInteractive()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            PickRoomsInteractiveLoop(doc);
        }

        [CommandMethod("XYSP_PICKPOLY")]
        public static void CmdPickPolyInteractive()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            SelectPolylinesInsertInteractive(doc);
        }

        [CommandMethod("XYSP_PICKLAYER")]
        public static void CmdPickLayerInteractive()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            PickBoundaryLayerInteractive(doc);
        }

        [CommandMethod("XYSP_READTAG")]
        public static void CmdReadTagInteractive()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            ReadTagAndSelectInteractive(doc);
        }

        [CommandMethod("XYSP_BRUSHTAG")]
        public static void CmdBrushTagInteractive()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            BrushExistingTagsInteractive(doc);
        }

        [CommandMethod("XYSP_PUSH")]
        public static void CmdPushFromPanel()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            DirectPushOrPreviewFromPanel(doc);
            SpaceTagForm.NotifyDrawingChanged(doc);
        }

        [CommandMethod("XYTAGV")]
        public static void CmdToggleTagVisibility()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string boundaryLayer = LoadBoundaryLayer();
            bool visible = ToggleLayerVisibility(doc, boundaryLayer, false);
            doc.Editor.WriteMessage(string.Format("\n[空间标记] 边界层（{0}）已切换为：{1}",
                boundaryLayer, visible ? "显示" : "隐藏"));
        }

        [CommandMethod("XYTAGG")]
        public static void CmdToggleGrayDetailVisibility()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            bool visible = ToggleLayerVisibility(doc, DEFAULT_DETAIL_LAYER, false);
            doc.Editor.WriteMessage(string.Format("\n[空间标记] 250灰色深化明细文字（{0}）已切换为：{1}",
                DEFAULT_DETAIL_LAYER, visible ? "显示" : "隐藏"));
        }

        [CommandMethod("XYWB")]
        public static void CmdOpenWorkbench()
        {
            try
            {
                string apiBase = LoadServerUrl();
                string webUrl = ResolveWebUrl(apiBase, "");
                System.Diagnostics.Process.Start(webUrl);
            }
            catch (System.Exception ex)
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null) doc.Editor.WriteMessage("\n[打开工作台失败] " + ex.Message);
            }
        }

        [CommandMethod("XYPM")]
        [CommandMethod("PM")]
        [CommandMethod("TOWB")]
        public static void CmdSendToWorkbench()
        {
            ProjectSyncApp.TryHookSidebar();
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            try
            {
                PromptKeywordOptions pko = new PromptKeywordOptions(
                    "\n[工作台联动] 请选择拾取方式 [框选范围与图元(W)/先选设计范围边界(B)/逐个点选封闭房间(P)/拾取闭合区域轮廓线(L)] <W>:"
                );
                pko.Keywords.Add("W");
                pko.Keywords.Add("B");
                pko.Keywords.Add("P");
                pko.Keywords.Add("L");
                pko.AllowNone = true;

                PromptResult pkr = ed.GetKeywords(pko);
                if (pkr.Status == PromptStatus.Cancel) return;
                string mode = (pkr.Status == PromptStatus.None || string.IsNullOrEmpty(pkr.StringResult))
                    ? "W"
                    : pkr.StringResult.ToUpperInvariant();

                string projCode = "";
                string projName = "";
                string dwgFile = Path.GetFileName(doc.Name ?? "");
                List<SpaceDraftItem> spaces = new List<SpaceDraftItem>();

                if (mode == "P")
                {
                    spaces = PickRoomsByTraceBoundary(doc, ed);
                    ParseProjectInfoFromDwgName(dwgFile, out projCode, out projName);
                }
                else
                {
                    List<List<Point2d>> designBounds = new List<List<Point2d>>();
                    if (mode == "B")
                    {
                        designBounds = SelectDesignBoundaryPolylines(doc, ed);
                        if (designBounds.Count == 0)
                        {
                            ed.WriteMessage("\n未选中有效闭合边界，操作已取消。");
                            return;
                        }
                    }

                    PromptSelectionOptions pso = new PromptSelectionOptions();
                    pso.MessageForAdding = mode == "L"
                        ? "\n请框选包含【空间标记块 / 闭合区域轮廓线】的图纸范围："
                        : (mode == "B"
                            ? "\n请框选该设计范围区域的平面图与图框（范围外空间将自动过滤）："
                            : "\n请框选本次需要推送立项的平面图（可一并框选图框提取项目名称）：");

                    PromptSelectionResult psr = ed.GetSelection(pso);
                    if (psr.Status != PromptStatus.OK || psr.Value == null) return;

                    ExtractFromSelection(
                        doc,
                        psr.Value.GetObjectIds(),
                        mode == "L",
                        designBounds,
                        out projCode,
                        out projName,
                        out spaces
                    );

                    if (string.IsNullOrEmpty(projName) && string.IsNullOrEmpty(projCode))
                    {
                        ParseProjectInfoFromDwgName(dwgFile, out projCode, out projName);
                    }
                    else if (string.IsNullOrEmpty(projCode))
                    {
                        string tmpName;
                        ParseProjectInfoFromDwgName(dwgFile, out projCode, out tmpName);
                    }
                }

                using (ProjectSyncPreviewForm dlg = new ProjectSyncPreviewForm(doc, projCode, projName, dwgFile, spaces))
                {
                    AcadApp.ShowModalDialog(dlg);
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[XYPM 异常] " + ex.Message);
            }
        }

        public static void ExtractCurrentSpaceDraft(
            Document doc,
            out string projCode,
            out string projName,
            out string dwgFile,
            out List<SpaceDraftItem> spaces)
        {
            projCode = "";
            projName = "";
            dwgFile = Path.GetFileName((doc != null ? doc.Name : "") ?? "");
            spaces = new List<SpaceDraftItem>();
            if (doc == null) return;

            List<ObjectId> ids = new List<ObjectId>();
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                if (space != null)
                {
                    foreach (ObjectId id in space) ids.Add(id);
                }
                tr.Commit();
            }
            ExtractFromSelection(doc, ids.ToArray(), false, null, out projCode, out projName, out spaces, true);
            if (string.IsNullOrEmpty(projName) && string.IsNullOrEmpty(projCode))
            {
                ParseProjectInfoFromDwgName(dwgFile, out projCode, out projName);
            }
            else if (string.IsNullOrEmpty(projCode))
            {
                string tmp;
                ParseProjectInfoFromDwgName(dwgFile, out projCode, out tmp);
            }
        }

        public static string ResolveWebUrl(string serverBase, string queryString)
        {
            string clean = (serverBase ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(clean)) clean = DEFAULT_SERVER_URL;
            Uri u = new Uri(clean);
            string suffix = string.IsNullOrEmpty(queryString) ? "/" : "/?" + queryString.TrimStart('?');

            // HTTPS、标准 80/443 端口（如 Cloudflare Tunnel / Nginx / NAS）一律直接同源单端口访问
            if (string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase) || u.Port == 80 || u.Port == 443)
            {
                return string.Format("{0}://{1}{2}", u.Scheme, u.Authority, suffix);
            }

            bool isSinglePortWeb = false;
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                using (WebClient wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    string health = wc.DownloadString(clean + "/api/health");
                    if (!string.IsNullOrEmpty(health) && health.IndexOf("\"singlePortWeb\":true", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isSinglePortWeb = true;
                    }
                }
            }
            catch { }

            if (isSinglePortWeb)
            {
                return string.Format("{0}://{1}{2}", u.Scheme, u.Authority, suffix);
            }
            // 仅当后端未托管静态产物（纯本地 Vite 5173 开发联调）时回退到 5173
            return string.Format("{0}://{1}:5173{2}", u.Scheme, u.Host, suffix);
        }

        public static bool PushDraftToWorkbench(
            string baseUrl,
            string projCode,
            string projName,
            string projectMode,
            string dwgFile,
            List<SpaceDraftItem> spaces,
            bool openBrowser,
            out int draftId,
            out int pushedCount,
            out string errorMsg,
            string cadKey = null)
        {
            draftId = 0;
            pushedCount = 0;
            errorMsg = "";

            string server = (baseUrl ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(server))
            {
                errorMsg = "工作台后端地址为空（默认 " + DEFAULT_SERVER_URL + "）";
                return false;
            }
            SaveServerUrl(server);

            List<Dictionary<string, object>> selectedSpaces = new List<Dictionary<string, object>>();
            if (spaces != null)
            {
                foreach (SpaceDraftItem sp in spaces)
                {
                    if (!sp.Selected || string.IsNullOrEmpty(sp.Name)) continue;

                    Dictionary<string, object> details = new Dictionary<string, object>();
                    details["ceiling"] = sp.DetailCeiling;
                    details["floor"] = sp.DetailFloor;
                    details["wall"] = sp.DetailWall;
                    details["cabinet"] = sp.DetailCabinet;
                    details["door"] = sp.DetailDoor;

                    Dictionary<string, object> item = new Dictionary<string, object>();
                    item["name"] = sp.Name;
                    item["area"] = Math.Round(sp.Area, 2);
                    item["scale"] = sp.Scale ?? "medium";
                    item["source"] = sp.Source ?? "CAD拾取";
                    item["elevComplex"] = sp.ElevComplex;
                    item["elevSimple"] = sp.ElevSimple;
                    item["details"] = details;
                    if (!string.IsNullOrEmpty(sp.TagHandle)) item["tagHandle"] = sp.TagHandle;
                    if (!string.IsNullOrEmpty(sp.BoundaryLayer)) item["boundaryLayer"] = sp.BoundaryLayer;
                    selectedSpaces.Add(item);
                }
            }

            if (selectedSpaces.Count == 0)
            {
                errorMsg = "没有可推送的勾选空间（请至少保留 1 个空间）";
                return false;
            }

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["projectCode"] = (projCode ?? "").Trim();
            payload["projectName"] = (projName ?? "").Trim();
            payload["projectMode"] = string.Equals(projectMode, MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase)
                ? MODE_RESIDENTIAL
                : MODE_COMMERCIAL;
            payload["dwgFile"] = dwgFile ?? "";
            payload["spaces"] = selectedSpaces;

            JavaScriptSerializer js = new JavaScriptSerializer();
            string json = js.Serialize(payload);

            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                string effectiveKey = cadKey != null ? cadKey.Trim() : LoadCadKey();
                if (cadKey != null) SaveCadKey(effectiveKey);

                using (WebClient wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    wc.Headers[HttpRequestHeader.ContentType] = "application/json; charset=utf-8";
                    if (!string.IsNullOrEmpty(effectiveKey))
                    {
                        wc.Headers["X-Cad-Key"] = effectiveKey;
                    }
                    string respText = wc.UploadString(server + "/api/cad/drafts", "POST", json);
                    Dictionary<string, object> resp = js.Deserialize<Dictionary<string, object>>(respText);
                    draftId = Convert.ToInt32(resp["id"]);
                    pushedCount = selectedSpaces.Count;

                    if (openBrowser)
                    {
                        string webUrl = ResolveWebUrl(server, "cadDraftId=" + draftId);
                        System.Diagnostics.Process.Start(webUrl);
                    }
                    return true;
                }
            }
            catch (System.Exception ex)
            {
                errorMsg = ex.Message;
                return false;
            }
        }

        public static void OpenPreviewForCurrentSpace(Document doc)
        {
            if (doc == null) return;
            string projCode, projName, dwgFile;
            List<SpaceDraftItem> spaces;
            ExtractCurrentSpaceDraft(doc, out projCode, out projName, out dwgFile, out spaces);
            using (ProjectSyncPreviewForm dlg = new ProjectSyncPreviewForm(doc, projCode, projName, dwgFile, spaces))
            {
                AcadApp.ShowModalDialog(dlg);
            }
        }

        public static void DirectPushOrPreviewFromPanel(Document doc)
        {
            if (doc == null) return;
            string projCode, projName, dwgFile;
            List<SpaceDraftItem> spaces;
            ExtractCurrentSpaceDraft(doc, out projCode, out projName, out dwgFile, out spaces);

            // 若当前图面已打专属空间块且有勾选空间，直接一步推送草稿并打开 Web 工作台
            bool hasTagged = false;
            foreach (SpaceDraftItem sp in spaces)
            {
                if (sp.Selected && string.Equals(sp.Source, "专属空间块", StringComparison.OrdinalIgnoreCase))
                {
                    hasTagged = true;
                    break;
                }
            }

            if (hasTagged)
            {
                int draftId, pushedCount;
                string errMsg;
                if (PushDraftToWorkbench(
                    LoadServerUrl(),
                    projCode,
                    projName,
                    LoadProjectMode(),
                    dwgFile,
                    spaces,
                    true,
                    out draftId,
                    out pushedCount,
                    out errMsg))
                {
                    doc.Editor.WriteMessage(string.Format("\n  ★ 已一键推送 {0} 个空间到工作台（草稿 #{1}）并打开浏览器。", pushedCount, draftId));
                    if (SpaceTagForm.CurrentInstance != null && !SpaceTagForm.CurrentInstance.IsDisposed)
                    {
                        SpaceTagForm.CurrentInstance.ShowPushedStatus(pushedCount, draftId);
                    }
                    return;
                }
                MessageBox.Show("直接推送工作台失败（将打开预审窗口供检查）：\n" + errMsg, "推送提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            // 兼容：图面尚未打专属块时，弹出预览窗核对老图提取结果
            using (ProjectSyncPreviewForm dlg = new ProjectSyncPreviewForm(doc, projCode, projName, dwgFile, spaces))
            {
                AcadApp.ShowModalDialog(dlg);
            }
        }

        public static SpacePresetSpec InferPresetByName(string spaceName, string mode = null)
        {
            string activeMode = string.IsNullOrEmpty(mode) ? LoadProjectMode() : mode;
            SpacePresetSpec[] primary = GetPresetsForMode(activeMode);
            SpacePresetSpec[] secondary = string.Equals(activeMode, MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase)
                ? CommercialSpacePresets
                : ResidentialSpacePresets;

            if (!string.IsNullOrEmpty(spaceName))
            {
                foreach (SpacePresetSpec p in primary)
                {
                    foreach (string kw in p.Keywords)
                    {
                        if (spaceName.Contains(kw)) return p;
                    }
                }
                foreach (SpacePresetSpec p in secondary)
                {
                    foreach (string kw in p.Keywords)
                    {
                        if (spaceName.Contains(kw)) return p;
                    }
                }
            }
            if (string.Equals(activeMode, MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase))
            {
                return new SpacePresetSpec
                {
                    DisplayName = spaceName ?? "",
                    ElevComplex = 1,
                    ElevSimple = 3,
                    Ceiling = 0,
                    Floor = 0,
                    Wall = 1,
                    Cabinet = 1,
                    Door = 0
                };
            }
            return new SpacePresetSpec
            {
                DisplayName = spaceName ?? "",
                ElevComplex = 1,
                ElevSimple = 3,
                Ceiling = 1,
                Floor = 0,
                Wall = 1,
                Cabinet = 0,
                Door = 1
            };
        }

        public static void ApplyPresetToDraft(SpaceDraftItem item, string mode = null)
        {
            SpacePresetSpec p = InferPresetByName(item.Name, mode);
            item.ElevComplex = p.ElevComplex;
            item.ElevSimple = p.ElevSimple;
            item.DetailCeiling = p.Ceiling;
            item.DetailFloor = p.Floor;
            item.DetailWall = p.Wall;
            item.DetailCabinet = p.Cabinet;
            item.DetailDoor = p.Door;
        }

        public static string FormatDetailsSummary(SpaceConfigData cfg)
        {
            List<string> parts = new List<string>();
            if (cfg.DetailCeiling > 0) parts.Add("天" + cfg.DetailCeiling);
            if (cfg.DetailFloor > 0) parts.Add("地" + cfg.DetailFloor);
            if (cfg.DetailWall > 0) parts.Add("墙" + cfg.DetailWall);
            if (cfg.DetailCabinet > 0) parts.Add("柜" + cfg.DetailCabinet);
            if (cfg.DetailDoor > 0) parts.Add("门" + cfg.DetailDoor);
            return parts.Count > 0 ? string.Join(" ", parts.ToArray()) : "无";
        }

        public static string FormatDetailsRaw(SpaceConfigData cfg)
        {
            return string.Format("天={0};地={1};墙={2};柜={3};门={4}",
                cfg.DetailCeiling, cfg.DetailFloor, cfg.DetailWall, cfg.DetailCabinet, cfg.DetailDoor);
        }

        public static void ParseDetailsRaw(string raw, out int ceiling, out int floor, out int wall, out int cabinet, out int door)
        {
            ceiling = 0; floor = 0; wall = 0; cabinet = 0; door = 0;
            if (string.IsNullOrEmpty(raw)) return;
            string[] tokens = raw.Split(new char[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string tk in tokens)
            {
                string[] kv = tk.Split('=');
                if (kv.Length != 2) continue;
                int v = 0;
                int.TryParse(kv[1].Trim(), out v);
                v = Math.Max(0, v);
                string k = kv[0].Trim().ToLowerInvariant();
                if (k == "天" || k == "ceiling") ceiling = v;
                else if (k == "地" || k == "floor") floor = v;
                else if (k == "墙" || k == "wall") wall = v;
                else if (k == "柜" || k == "cabinet") cabinet = v;
                else if (k == "门" || k == "door") door = v;
            }
        }

        public static string BuildTagSummaryLine(double area, SpaceConfigData cfg)
        {
            return BuildTagDetailOnlyLine(cfg);
        }

        public static string BuildTagDetailOnlyLine(SpaceConfigData cfg)
        {
            string elevPart = (cfg.ElevComplex + cfg.ElevSimple) > 0
                ? string.Format("立:{0}复{1}简", cfg.ElevComplex, cfg.ElevSimple)
                : "立:免";
            string detPart = FormatDetailsSummary(cfg);
            return string.Format("{0} | 样:{1}", elevPart, detPart);
        }

        public static void EnsureLayer(Transaction tr, Database db, string layerName, short colorIndex, bool plottable)
        {
            if (string.IsNullOrEmpty(layerName)) return;
            LayerTable lt = tr.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;
            if (lt == null) return;
            if (!lt.Has(layerName))
            {
                lt.UpgradeOpen();
                LayerTableRecord ltr = new LayerTableRecord();
                ltr.Name = layerName;
                ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, colorIndex);
                ltr.IsPlottable = plottable;
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
        }

        public static bool ToggleLayerVisibility(Document doc, string layerName, bool regen = true)
        {
            bool nextVisible = true;
            if (doc == null || string.IsNullOrEmpty(layerName)) return nextVisible;
            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                EnsureLayer(tr, doc.Database, layerName,
                    string.Equals(layerName, DEFAULT_DETAIL_LAYER, StringComparison.OrdinalIgnoreCase) ? (short)250 : (short)4,
                    !string.Equals(layerName, DEFAULT_DETAIL_LAYER, StringComparison.OrdinalIgnoreCase));
                LayerTable lt = tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead) as LayerTable;
                if (lt != null && lt.Has(layerName))
                {
                    LayerTableRecord ltr = tr.GetObject(lt[layerName], OpenMode.ForWrite) as LayerTableRecord;
                    if (ltr != null)
                    {
                        nextVisible = ltr.IsOff;
                        ltr.IsOff = !nextVisible;
                    }
                }
                doc.Database.TransactionManager.QueueForGraphicsFlush();
                tr.Commit();
            }
            try { if (regen) doc.Editor.Regen(); else doc.Editor.UpdateScreen(); }
            catch { try { doc.Editor.UpdateScreen(); } catch { } }
            return nextVisible;
        }

        public static bool ToggleLayerPlottable(Document doc, string layerName)
        {
            bool nextPlot = false;
            if (doc == null || string.IsNullOrEmpty(layerName)) return nextPlot;
            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                EnsureLayer(tr, doc.Database, layerName,
                    string.Equals(layerName, DEFAULT_DETAIL_LAYER, StringComparison.OrdinalIgnoreCase) ? (short)250 : (short)4,
                    false);
                LayerTable lt = tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead) as LayerTable;
                if (lt != null && lt.Has(layerName))
                {
                    LayerTableRecord ltr = tr.GetObject(lt[layerName], OpenMode.ForWrite) as LayerTableRecord;
                    if (ltr != null)
                    {
                        nextPlot = !ltr.IsPlottable;
                        ltr.IsPlottable = nextPlot;
                    }
                }
                tr.Commit();
            }
            return nextPlot;
        }

        public static void GetLayerStates(
            Document doc,
            string boundaryLayer,
            out bool boundaryVisible,
            out bool boundaryPlot,
            out bool grayVisible,
            out bool grayPlot)
        {
            boundaryVisible = true;
            boundaryPlot = false;
            grayVisible = true;
            grayPlot = false;
            if (doc == null) return;
            try
            {
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    LayerTable lt = tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead) as LayerTable;
                    if (lt != null)
                    {
                        if (!string.IsNullOrEmpty(boundaryLayer) && lt.Has(boundaryLayer))
                        {
                            LayerTableRecord bLtr = tr.GetObject(lt[boundaryLayer], OpenMode.ForRead) as LayerTableRecord;
                            if (bLtr != null)
                            {
                                boundaryVisible = !bLtr.IsOff;
                                boundaryPlot = bLtr.IsPlottable;
                            }
                        }
                        if (lt.Has(DEFAULT_DETAIL_LAYER))
                        {
                            LayerTableRecord gLtr = tr.GetObject(lt[DEFAULT_DETAIL_LAYER], OpenMode.ForRead) as LayerTableRecord;
                            if (gLtr != null)
                            {
                                grayVisible = !gLtr.IsOff;
                                grayPlot = gLtr.IsPlottable;
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
        }

        public static ObjectId EnsureChineseTextStyle(Transaction tr, Database db)
        {
            const string styleName = "XY_SPACE_FONT";
            TextStyleTable tst = tr.GetObject(db.TextStyleTableId, OpenMode.ForRead) as TextStyleTable;
            if (tst != null)
            {
                if (tst.Has(styleName)) return tst[styleName];
                tst.UpgradeOpen();
                TextStyleTableRecord tstr = new TextStyleTableRecord();
                tstr.Name = styleName;
                tstr.Font = new Autodesk.AutoCAD.GraphicsInterface.FontDescriptor("Microsoft YaHei", false, false, 134, 34);
                ObjectId id = tst.Add(tstr);
                tr.AddNewlyCreatedDBObject(tstr, true);
                return id;
            }
            return db.Textstyle;
        }

        private static void PopulateSpaceTagBlockDef(BlockTableRecord btr, ObjectId cnStyleId)
        {
            // 按三行居中清晰样式构建：第1行 黄色空间名 -> 第2行 黄色面积 -> 第3行 250灰色深化明细（预留充足上下行距）
            btr.AppendEntity(CreateAttDef("SPACE_NAME", "空间名称", "未命名空间", new Point3d(0, 310, 0), 240.0, 2, false, cnStyleId, DEFAULT_TAG_LAYER));
            btr.AppendEntity(CreateAttDef("AREA_TEXT", "显示面积", "0.0㎡", new Point3d(0, -10, 0), 140.0, 2, false, cnStyleId, DEFAULT_TAG_LAYER));
            btr.AppendEntity(CreateAttDef("SUMMARY", "深化摘要", "立:1复3简 | 样:无", new Point3d(0, -260, 0), 112.0, 250, false, cnStyleId, DEFAULT_DETAIL_LAYER));

            // 隐藏结构化属性
            btr.AppendEntity(CreateAttDef("AREA_SQM", "面积", "0", new Point3d(0, -450, 0), 80.0, 8, true, cnStyleId, DEFAULT_TAG_LAYER));
            btr.AppendEntity(CreateAttDef("ELEV_COMPLEX", "复杂立面数", "1", new Point3d(0, -530, 0), 80.0, 8, true, cnStyleId, DEFAULT_TAG_LAYER));
            btr.AppendEntity(CreateAttDef("ELEV_SIMPLE", "简单立面数", "3", new Point3d(0, -610, 0), 80.0, 8, true, cnStyleId, DEFAULT_TAG_LAYER));
            btr.AppendEntity(CreateAttDef("DETAILS", "大样数量", "", new Point3d(0, -690, 0), 80.0, 8, true, cnStyleId, DEFAULT_TAG_LAYER));
            btr.AppendEntity(CreateAttDef("BOUNDARY_LAYER", "边界图层", DEFAULT_BOUNDARY_LAYER, new Point3d(0, -770, 0), 80.0, 8, true, cnStyleId, DEFAULT_TAG_LAYER));
            btr.AppendEntity(CreateAttDef("BOUNDARY_HANDLE", "边界句柄", "", new Point3d(0, -850, 0), 80.0, 8, true, cnStyleId, DEFAULT_TAG_LAYER));
        }

        public static ObjectId EnsureSpaceTagBlockDef(Transaction tr, Database db)
        {
            EnsureLayer(tr, db, DEFAULT_TAG_LAYER, 2, true);
            EnsureLayer(tr, db, DEFAULT_DETAIL_LAYER, 250, false);
            ObjectId cnStyleId = EnsureChineseTextStyle(tr, db);
            BlockTable bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
            if (bt.Has(SPACE_TAG_BLOCK))
            {
                ObjectId existId = bt[SPACE_TAG_BLOCK];
                BlockTableRecord existBtr = tr.GetObject(existId, OpenMode.ForRead) as BlockTableRecord;
                if (existBtr != null)
                {
                    bool needsUpgrade = false;
                    bool hasAreaText = false;
                    foreach (ObjectId eid in existBtr)
                    {
                        Entity ent = tr.GetObject(eid, OpenMode.ForRead) as Entity;
                        if (ent is Circle || ent is Line)
                        {
                            needsUpgrade = true;
                            break;
                        }
                        AttributeDefinition ad = ent as AttributeDefinition;
                        if (ad != null)
                        {
                            if (string.Equals(ad.Tag, "AREA_TEXT", StringComparison.OrdinalIgnoreCase)) hasAreaText = true;
                            if (ad.TextStyleId != cnStyleId) needsUpgrade = true;
                            if (string.Equals(ad.Tag, "SPACE_NAME", StringComparison.OrdinalIgnoreCase) &&
                                Math.Max(ad.Position.Y, ad.AlignmentPoint.Y) < 290.0)
                            {
                                needsUpgrade = true;
                            }
                            if (string.Equals(ad.Tag, "SUMMARY", StringComparison.OrdinalIgnoreCase) &&
                                Math.Min(ad.Position.Y, ad.AlignmentPoint.Y) > -245.0)
                            {
                                needsUpgrade = true;
                            }
                        }
                    }
                    if (!hasAreaText) needsUpgrade = true;

                    if (needsUpgrade)
                    {
                        existBtr.UpgradeOpen();
                        List<ObjectId> oldIds = new List<ObjectId>();
                        foreach (ObjectId eid in existBtr) oldIds.Add(eid);
                        foreach (ObjectId eid in oldIds)
                        {
                            Entity ent = tr.GetObject(eid, OpenMode.ForWrite) as Entity;
                            if (ent != null && !ent.IsErased) ent.Erase();
                        }
                        PopulateSpaceTagBlockDef(existBtr, cnStyleId);
                    }
                }
                return existId;
            }

            bt.UpgradeOpen();
            BlockTableRecord btr = new BlockTableRecord();
            btr.Name = SPACE_TAG_BLOCK;
            btr.Origin = Point3d.Origin;
            PopulateSpaceTagBlockDef(btr, cnStyleId);

            ObjectId defId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);
            return defId;
        }

        private static AttributeDefinition CreateAttDef(
            string tag,
            string prompt,
            string defaultVal,
            Point3d pos,
            double height,
            short colorIdx,
            bool invisible,
            ObjectId textStyleId,
            string layerName)
        {
            AttributeDefinition ad = new AttributeDefinition(pos, defaultVal, tag, prompt, textStyleId);
            ad.Height = height;
            ad.ColorIndex = colorIdx;
            ad.Layer = string.IsNullOrEmpty(layerName) ? DEFAULT_TAG_LAYER : layerName;
            ad.Invisible = invisible;
            ad.HorizontalMode = TextHorizontalMode.TextCenter;
            ad.VerticalMode = TextVerticalMode.TextVerticalMid;
            ad.AlignmentPoint = pos;
            ad.LockPositionInBlock = false;
            return ad;
        }

        public static void InsertOrUpdateSpaceTag(
            Document doc,
            Point3d insertPt,
            double areaSqm,
            string boundaryLayer,
            string boundaryHandle,
            SpaceConfigData cfg,
            ObjectId existingTagId)
        {
            Database db = doc.Database;
            double requestedScale = (cfg != null && cfg.TagScale > 0.05) ? cfg.TagScale : LoadTagScale();
            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(tr, db, DEFAULT_TAG_LAYER, 2, true);
                EnsureLayer(tr, db, DEFAULT_DETAIL_LAYER, 250, false);
                ObjectId cnStyleId = EnsureChineseTextStyle(tr, db);
                ObjectId defId = EnsureSpaceTagBlockDef(tr, db);
                BlockTableRecord btrDef = tr.GetObject(defId, OpenMode.ForRead) as BlockTableRecord;

                Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                values["SPACE_NAME"] = cfg.Name;
                values["AREA_TEXT"] = Math.Round(areaSqm, 1).ToString("F1") + "㎡";
                values["SUMMARY"] = BuildTagDetailOnlyLine(cfg);
                values["AREA_SQM"] = Math.Round(areaSqm, 2).ToString("F2");
                values["ELEV_COMPLEX"] = cfg.ElevComplex.ToString();
                values["ELEV_SIMPLE"] = cfg.ElevSimple.ToString();
                values["DETAILS"] = FormatDetailsRaw(cfg);
                values["BOUNDARY_LAYER"] = boundaryLayer ?? DEFAULT_BOUNDARY_LAYER;
                values["BOUNDARY_HANDLE"] = boundaryHandle ?? "";

                BlockReference targetBlk = null;
                bool isNewBlock = false;

                if (!existingTagId.IsNull && !existingTagId.IsErased)
                {
                    BlockReference existing = tr.GetObject(existingTagId, OpenMode.ForWrite) as BlockReference;
                    if (existing != null && !existing.IsErased)
                    {
                        targetBlk = existing;
                        if (cfg != null && cfg.TagScale > 0.05)
                        {
                            existing.ScaleFactors = new Scale3d(cfg.TagScale);
                        }
                        else if (existing.ScaleFactors.X <= 0.05)
                        {
                            existing.ScaleFactors = new Scale3d(requestedScale);
                        }
                    }
                }

                if (targetBlk == null)
                {
                    BlockTableRecord space = tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite) as BlockTableRecord;
                    targetBlk = new BlockReference(insertPt, defId);
                    targetBlk.Layer = DEFAULT_TAG_LAYER;
                    targetBlk.ScaleFactors = new Scale3d(requestedScale);
                    space.AppendEntity(targetBlk);
                    tr.AddNewlyCreatedDBObject(targetBlk, true);
                    isNewBlock = true;
                }

                // 收集当前块内已有的属性引用以便就地升级与同步排版
                Dictionary<string, AttributeReference> existingAtts = new Dictionary<string, AttributeReference>(StringComparer.OrdinalIgnoreCase);
                if (!isNewBlock)
                {
                    foreach (ObjectId attId in targetBlk.AttributeCollection)
                    {
                        if (attId.IsErased) continue;
                        AttributeReference att = tr.GetObject(attId, OpenMode.ForWrite) as AttributeReference;
                        if (att != null && !att.IsErased)
                        {
                            string k = (att.Tag ?? "").Trim().ToUpperInvariant();
                            if (!existingAtts.ContainsKey(k)) existingAtts[k] = att;
                        }
                    }
                }

                foreach (ObjectId entId in btrDef)
                {
                    if (entId.IsErased) continue;
                    AttributeDefinition attDef = tr.GetObject(entId, OpenMode.ForRead) as AttributeDefinition;
                    if (attDef == null || attDef.Constant) continue;
                    string tagKey = (attDef.Tag ?? "").Trim().ToUpperInvariant();
                    string txtVal = values.ContainsKey(tagKey) ? values[tagKey] : attDef.TextString;

                    AttributeReference attRef;
                    if (existingAtts.ContainsKey(tagKey))
                    {
                        attRef = existingAtts[tagKey];
                        attRef.SetAttributeFromBlock(attDef, targetBlk.BlockTransform);
                        attRef.TextStyleId = cnStyleId;
                        attRef.Layer = attDef.Layer;
                        attRef.ColorIndex = attDef.ColorIndex;
                        attRef.TextString = txtVal;
                    }
                    else
                    {
                        attRef = new AttributeReference();
                        attRef.SetAttributeFromBlock(attDef, targetBlk.BlockTransform);
                        attRef.TextStyleId = cnStyleId;
                        attRef.Layer = attDef.Layer;
                        attRef.ColorIndex = attDef.ColorIndex;
                        attRef.TextString = txtVal;
                        targetBlk.AttributeCollection.AppendAttribute(attRef);
                        tr.AddNewlyCreatedDBObject(attRef, true);
                    }
                }

                db.TransactionManager.QueueForGraphicsFlush();
                tr.Commit();
            }
            try { doc.Editor.UpdateScreen(); } catch { }
        }

        public static bool TryReadSpaceTag(Transaction tr, BlockReference blk, Matrix3d transform, out ExtractedSpaceTag tagData)
        {
            tagData = null;
            if (blk == null) return false;
            BlockTableRecord btr = tr.GetObject(blk.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || !string.Equals(btr.Name, SPACE_TAG_BLOCK, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            tagData = new ExtractedSpaceTag();
            tagData.TagId = blk.ObjectId;
            tagData.HandleStr = blk.Handle.ToString();
            tagData.TagScale = Math.Round(Math.Max(0.2, Math.Abs(blk.ScaleFactors.X)), 2);
            Point3d p3 = blk.Position.TransformBy(transform);
            tagData.Position = new Point2d(p3.X, p3.Y);

            foreach (ObjectId attId in blk.AttributeCollection)
            {
                AttributeReference att = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                if (att == null) continue;
                string k = (att.Tag ?? "").Trim().ToUpperInvariant();
                string v = CleanCadText(att.TextString);
                if (k == "SPACE_NAME") tagData.Name = v;
                else if (k == "AREA_SQM") { double a; if (double.TryParse(v, out a)) tagData.Area = a; }
                else if (k == "ELEV_COMPLEX") { int c; if (int.TryParse(v, out c)) tagData.ElevComplex = Math.Max(0, c); }
                else if (k == "ELEV_SIMPLE") { int s; if (int.TryParse(v, out s)) tagData.ElevSimple = Math.Max(0, s); }
                else if (k == "DETAILS")
                {
                    int dc, df, dw, dcb, dd;
                    ParseDetailsRaw(v, out dc, out df, out dw, out dcb, out dd);
                    tagData.DetailCeiling = dc;
                    tagData.DetailFloor = df;
                    tagData.DetailWall = dw;
                    tagData.DetailCabinet = dcb;
                    tagData.DetailDoor = dd;
                }
                else if (k == "BOUNDARY_LAYER") tagData.BoundaryLayer = v;
                else if (k == "BOUNDARY_HANDLE") tagData.BoundaryHandle = v;
            }

            return !string.IsNullOrEmpty(tagData.Name);
        }

        private static List<List<Point2d>> SelectDesignBoundaryPolylines(Document doc, Editor ed)
        {
            List<List<Point2d>> bounds = new List<List<Point2d>>();
            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n请选择代表【本次设计范围】的闭合多段线边界（可多选，回车确认）：";
            PromptSelectionResult psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK || psr.Value == null) return bounds;

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in psr.Value.GetObjectIds())
                {
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    ExtractedPolyRegion reg = TryExtractPolyRegion(ent, Matrix3d.Identity);
                    if (reg != null && reg.Vertices.Count >= 3)
                    {
                        bounds.Add(reg.Vertices);
                    }
                }
                tr.Commit();
            }
            return bounds;
        }

        public static List<SpaceDraftItem> PickRoomsByTraceBoundary(Document doc, Editor ed)
        {
            List<SpaceDraftItem> result = new List<SpaceDraftItem>();
            HashSet<string> seen = new HashSet<string>();
            List<ExtractedTextItem> modelTexts = ExtractAllTextsInCurrentSpace(doc);

            while (true)
            {
                PromptPointOptions ppo = new PromptPointOptions(
                    string.Format("\n[点选模式 已拾取 {0} 间] 请点击设计范围内的房间内部空白处（回车/右键完成）：", result.Count)
                );
                ppo.AllowNone = true;
                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status != PromptStatus.OK) break;

                Point3d pt = ppr.Value;
                Point2d pt2d = new Point2d(pt.X, pt.Y);
                ExtractedPolyRegion foundRegion = null;

                try
                {
                    DBObjectCollection boundaryObjs = ed.TraceBoundary(pt, true);
                    if (boundaryObjs != null && boundaryObjs.Count > 0)
                    {
                        double minArea = double.MaxValue;
                        foreach (DBObject obj in boundaryObjs)
                        {
                            Entity bEnt = obj as Entity;
                            if (bEnt != null)
                            {
                                ExtractedPolyRegion reg = TryExtractPolyRegion(bEnt, Matrix3d.Identity);
                                if (reg != null && reg.AreaSqm > 0.2 && reg.AreaSqm < minArea)
                                {
                                    minArea = reg.AreaSqm;
                                    foundRegion = reg;
                                }
                            }
                            obj.Dispose();
                        }
                    }
                }
                catch { }

                string matchedName = "";
                double matchedArea = 0;
                string sourceDesc = "点选闭合轮廓";

                if (foundRegion != null)
                {
                    matchedArea = Math.Round(foundRegion.AreaSqm, 2);
                    List<ExtractedTextItem> inside = new List<ExtractedTextItem>();
                    foreach (ExtractedTextItem t in modelTexts)
                    {
                        if (IsPointInPolygon(t.Position, foundRegion.Vertices)) inside.Add(t);
                    }
                    matchedName = PickBestSpaceNameFromTexts(inside, ref matchedArea);
                }

                if (string.IsNullOrEmpty(matchedName))
                {
                    ExtractedTextItem nearest = FindNearestRoomText(modelTexts, pt2d, 5000.0);
                    if (nearest != null)
                    {
                        double parsedArea;
                        matchedName = ParseSpaceTextAndArea(nearest.Text, out parsedArea);
                        if (matchedArea <= 0 && parsedArea > 0) matchedArea = parsedArea;
                        sourceDesc = foundRegion != null ? "点选轮廓+邻近文字" : "点选邻近文字";
                    }
                }

                if (string.IsNullOrEmpty(matchedName))
                {
                    matchedName = string.Format("未命名空间-{0}", result.Count + 1);
                }

                string uniqueKey = matchedName + "_" + Math.Round(matchedArea, 1).ToString();
                if (!seen.Contains(uniqueKey))
                {
                    seen.Add(uniqueKey);
                    SpaceDraftItem item = new SpaceDraftItem
                    {
                        Selected = !IsLikelyNonDesignSpace(matchedName),
                        Name = matchedName,
                        Area = matchedArea,
                        Scale = CalcScaleFromArea(matchedArea),
                        Source = sourceDesc
                    };
                    ApplyPresetToDraft(item);
                    result.Add(item);
                    ed.WriteMessage(string.Format("\n  + 已拾取：{0}（面积：{1}㎡）", matchedName, matchedArea));
                }
                else
                {
                    ed.WriteMessage(string.Format("\n  * 已存在：{0}，跳过重复。", matchedName));
                }
            }

            return result;
        }

        private static List<ExtractedTextItem> ExtractAllTextsInCurrentSpace(Document doc)
        {
            List<ExtractedTextItem> texts = new List<ExtractedTextItem>();
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                if (space != null)
                {
                    foreach (ObjectId id in space)
                    {
                        Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent != null) CollectFromEntity(tr, ent, Matrix3d.Identity, texts, null, null, 0);
                    }
                }
                tr.Commit();
            }
            return texts;
        }

        private static void ExtractFromSelection(
            Document doc,
            ObjectId[] ids,
            bool onlyClosedContours,
            List<List<Point2d>> designBounds,
            out string projectCode,
            out string projectName,
            out List<SpaceDraftItem> spaces,
            bool skipLegacyIfSpaceTagsExist = false)
        {
            projectCode = "";
            projectName = "";
            spaces = new List<SpaceDraftItem>();

            string configuredBoundaryLayer = LoadBoundaryLayer();
            List<ExtractedTextItem> allTexts = new List<ExtractedTextItem>();
            List<ExtractedPolyRegion> allRegions = new List<ExtractedPolyRegion>();
            List<ExtractedSpaceTag> spaceTags = new List<ExtractedSpaceTag>();

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    CollectFromEntity(tr, ent, Matrix3d.Identity, allTexts, allRegions, spaceTags, 0);
                }
                tr.Commit();
            }

            ExtractProjectMetadata(allTexts, out projectCode, out projectName);

            if (designBounds != null && designBounds.Count > 0)
            {
                allTexts = allTexts.Where(t => IsPointInAnyPolygon(t.Position, designBounds)).ToList();
                allRegions = allRegions.Where(r => IsPointInAnyPolygon(r.Center, designBounds)).ToList();
                spaceTags = spaceTags.Where(st => IsPointInAnyPolygon(st.Position, designBounds)).ToList();
            }

            List<ExtractedPolyRegion> roomRegions = allRegions
                .Where(r => r.AreaSqm >= 0.5 && r.AreaSqm <= 50000.0)
                .OrderBy(r => IsPreferredBoundaryLayer(r.Layer, configuredBoundaryLayer) ? 0 : 1)
                .ThenBy(r => r.AreaSqm)
                .ToList();

            if (onlyClosedContours)
            {
                List<ExtractedPolyRegion> preferred = roomRegions
                    .Where(r => IsPreferredBoundaryLayer(r.Layer, configuredBoundaryLayer))
                    .ToList();
                if (preferred.Count > 0) roomRegions = preferred;
            }

            HashSet<int> usedTextIndices = new HashSet<int>();
            HashSet<int> claimedRegionIndices = new HashSet<int>();
            HashSet<string> addedNames = new HashSet<string>();

            // 优先级 1：读取 XY_SPACE_TAG 专属空间属性块，并与边界图层实时几何面积绑定
            foreach (ExtractedSpaceTag tag in spaceTags)
            {
                int matchedRegIdx = -1;
                if (!string.IsNullOrEmpty(tag.BoundaryHandle))
                {
                    for (int ri = 0; ri < roomRegions.Count; ri++)
                    {
                        if (!claimedRegionIndices.Contains(ri) && roomRegions[ri].HandleStr == tag.BoundaryHandle)
                        {
                            matchedRegIdx = ri;
                            break;
                        }
                    }
                }
                if (matchedRegIdx < 0)
                {
                    for (int ri = 0; ri < roomRegions.Count; ri++)
                    {
                        if (claimedRegionIndices.Contains(ri)) continue;
                        if (IsPointInPolygon(tag.Position, roomRegions[ri].Vertices))
                        {
                            // 若未指定句柄，优先匹配空间边界层或面积最贴近的闭合轮廓
                            if (IsPreferredBoundaryLayer(roomRegions[ri].Layer, configuredBoundaryLayer) ||
                                string.Equals(roomRegions[ri].Layer, tag.BoundaryLayer, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedRegIdx = ri;
                                break;
                            }
                            if (matchedRegIdx < 0) matchedRegIdx = ri;
                        }
                    }
                }

                double finalArea = tag.Area;
                string finalLayer = tag.BoundaryLayer ?? configuredBoundaryLayer;
                if (matchedRegIdx >= 0)
                {
                    claimedRegionIndices.Add(matchedRegIdx);
                    finalArea = Math.Round(roomRegions[matchedRegIdx].AreaSqm, 2);
                    finalLayer = roomRegions[matchedRegIdx].Layer;

                    // 同时认领重叠在同一个专属空间块上的其他边界轮廓（如海龙区域线 + XY_空间划分并存），防止拆出 -2 重复空间
                    double overlapLimit = Math.Max(finalArea * 2.2, 60.0);
                    for (int ri = 0; ri < roomRegions.Count; ri++)
                    {
                        if (claimedRegionIndices.Contains(ri)) continue;
                        if (roomRegions[ri].AreaSqm <= overlapLimit && IsPointInPolygon(tag.Position, roomRegions[ri].Vertices))
                        {
                            claimedRegionIndices.Add(ri);
                        }
                    }

                    // 消耗该区域内的同空间非专属文字，避免重复提取
                    for (int i = 0; i < allTexts.Count; i++)
                    {
                        if (IsPointInPolygon(allTexts[i].Position, roomRegions[matchedRegIdx].Vertices))
                        {
                            ExtractedTextItem ti = allTexts[i];
                            double dArea;
                            string pTi = ParseSpaceTextAndArea(ti.Text, out dArea);
                            bool isAliasOfTag = !string.IsNullOrEmpty(pTi) &&
                                                (pTi == tag.Name || tag.Name.Contains(pTi) || pTi.Contains(tag.Name) ||
                                                 (tag.Name.Contains("卧") && pTi.Contains("卧")));
                            bool isOtherRoomAttr = !string.IsNullOrEmpty(ti.Tag) &&
                                                   !IsTitleBlockTag(ti.Tag) &&
                                                   !string.IsNullOrEmpty(pTi) &&
                                                   !isAliasOfTag &&
                                                   HasRoomKeyword(pTi);
                            if (!isOtherRoomAttr) usedTextIndices.Add(i);
                        }
                    }
                }
                else
                {
                    // 无外框时消耗附近同名文字
                    for (int i = 0; i < allTexts.Count; i++)
                    {
                        if (usedTextIndices.Contains(i)) continue;
                        if (allTexts[i].Position.GetDistanceTo(tag.Position) < 800.0 && allTexts[i].Text.Contains(tag.Name))
                        {
                            usedTextIndices.Add(i);
                        }
                    }
                }

                string normName = DeduplicateName(tag.Name, addedNames);
                spaces.Add(new SpaceDraftItem
                {
                    Selected = !IsLikelyNonDesignSpace(tag.Name),
                    Name = normName,
                    Area = Math.Round(finalArea, 2),
                    Scale = CalcScaleFromArea(finalArea),
                    Source = "专属空间块",
                    ElevComplex = tag.ElevComplex,
                    ElevSimple = tag.ElevSimple,
                    DetailCeiling = tag.DetailCeiling,
                    DetailFloor = tag.DetailFloor,
                    DetailWall = tag.DetailWall,
                    DetailCabinet = tag.DetailCabinet,
                    DetailDoor = tag.DetailDoor,
                    TagHandle = tag.HandleStr,
                    BoundaryLayer = finalLayer
                });
            }

            if (skipLegacyIfSpaceTagsExist && spaceTags.Count > 0) return;

            // 优先级 2（兼容老图纸）：尚未被专属块认领的闭合区域轮廓 + 内部文字
            for (int ri = 0; ri < roomRegions.Count; ri++)
            {
                if (claimedRegionIndices.Contains(ri)) continue;
                ExtractedPolyRegion reg = roomRegions[ri];
                if (reg.AreaSqm < 1.2) continue;

                List<ExtractedTextItem> insideTexts = new List<ExtractedTextItem>();
                for (int i = 0; i < allTexts.Count; i++)
                {
                    if (usedTextIndices.Contains(i)) continue;
                    if (IsPointInPolygon(allTexts[i].Position, reg.Vertices)) insideTexts.Add(allTexts[i]);
                }
                if (insideTexts.Count == 0) continue;

                double parsedArea = reg.AreaSqm;
                bool isPreferredLayer = IsPreferredBoundaryLayer(reg.Layer, configuredBoundaryLayer);
                string roomName = PickBestSpaceNameFromTexts(insideTexts, ref parsedArea, !isPreferredLayer);
                if (string.IsNullOrEmpty(roomName)) continue;

                int candidateRoomCount = 0;
                foreach (ExtractedTextItem it in insideTexts)
                {
                    double dummy;
                    if (!string.IsNullOrEmpty(ParseSpaceTextAndArea(it.Text, out dummy))) candidateRoomCount++;
                }
                if (candidateRoomCount > 6) continue;

                for (int i = 0; i < allTexts.Count; i++)
                {
                    if (IsPointInPolygon(allTexts[i].Position, reg.Vertices))
                    {
                        ExtractedTextItem ti = allTexts[i];
                        double dummyArea;
                        string parsedTi = ParseSpaceTextAndArea(ti.Text, out dummyArea);
                        bool isOtherRoomAttr = !string.IsNullOrEmpty(ti.Tag) &&
                                               !IsTitleBlockTag(ti.Tag) &&
                                               !string.IsNullOrEmpty(parsedTi) &&
                                               parsedTi != roomName &&
                                               HasRoomKeyword(parsedTi);
                        if (!isOtherRoomAttr)
                        {
                            usedTextIndices.Add(i);
                        }
                    }
                }

                string normName = DeduplicateName(roomName, addedNames);
                SpaceDraftItem item = new SpaceDraftItem
                {
                    Selected = !IsLikelyNonDesignSpace(roomName),
                    Name = normName,
                    Area = Math.Round(reg.AreaSqm, 2),
                    Scale = CalcScaleFromArea(reg.AreaSqm),
                    Source = isPreferredLayer ? "边界轮廓+文字" : "闭合边界+文字",
                    BoundaryLayer = reg.Layer
                };
                ApplyPresetToDraft(item);
                spaces.Add(item);
            }

            // 优先级 3（兼容老图纸）：无闭合边界的房间属性块/文字
            if (!onlyClosedContours)
            {
                for (int i = 0; i < allTexts.Count; i++)
                {
                    if (usedTextIndices.Contains(i)) continue;
                    ExtractedTextItem t = allTexts[i];
                    if (t.SourceType == "表格文字") continue;
                    if (!string.IsNullOrEmpty(t.Tag) && IsTitleBlockTag(t.Tag)) continue;

                    double inlineArea = 0;
                    string candidate = ParseSpaceTextAndArea(t.Text, out inlineArea);
                    if (string.IsNullOrEmpty(candidate)) continue;

                    if (inlineArea <= 0) inlineArea = FindNearbyAreaText(allTexts, i, usedTextIndices);
                    if (inlineArea <= 0 && !IsRoomLayerOrRoomKeyword(t.Layer, candidate)) continue;

                    string normName = DeduplicateName(candidate, addedNames);
                    SpaceDraftItem item = new SpaceDraftItem
                    {
                        Selected = !IsLikelyNonDesignSpace(candidate),
                        Name = normName,
                        Area = Math.Round(inlineArea, 2),
                        Scale = CalcScaleFromArea(inlineArea),
                        Source = t.SourceType + (inlineArea > 0 ? "+文字面积" : "")
                    };
                    ApplyPresetToDraft(item);
                    spaces.Add(item);
                }
            }
        }

        private static void CollectFromEntity(
            Transaction tr,
            Entity ent,
            Matrix3d transform,
            List<ExtractedTextItem> texts,
            List<ExtractedPolyRegion> regions,
            List<ExtractedSpaceTag> spaceTags,
            int depth)
        {
            if (ent == null || depth > 5 || !ent.Visible) return;

            if (ent is AttributeDefinition) return;

            if (ent is DBText)
            {
                DBText txt = (DBText)ent;
                string content = CleanCadText(txt.TextString);
                if (!string.IsNullOrEmpty(content))
                {
                    Point3d p3 = txt.Position.TransformBy(transform);
                    texts.Add(new ExtractedTextItem
                    {
                        Text = content, Tag = "", Layer = ent.Layer,
                        Position = new Point2d(p3.X, p3.Y), Height = txt.Height, SourceType = "单行文字"
                    });
                }
                return;
            }

            if (ent is MText)
            {
                MText mt = (MText)ent;
                string content = CleanCadText(mt.Text);
                if (!string.IsNullOrEmpty(content))
                {
                    Point3d p3 = mt.Location.TransformBy(transform);
                    texts.Add(new ExtractedTextItem
                    {
                        Text = content, Tag = "", Layer = ent.Layer,
                        Position = new Point2d(p3.X, p3.Y), Height = mt.TextHeight, SourceType = "多行文字"
                    });
                }
                return;
            }

            if (ent is MLeader)
            {
                MLeader ml = (MLeader)ent;
                if (ml.ContentType == ContentType.MTextContent && ml.MText != null)
                {
                    string content = CleanCadText(ml.MText.Text);
                    if (!string.IsNullOrEmpty(content))
                    {
                        Point3d p3 = ml.MText.Location.TransformBy(transform);
                        texts.Add(new ExtractedTextItem
                        {
                            Text = content, Tag = "", Layer = ent.Layer,
                            Position = new Point2d(p3.X, p3.Y), Height = ml.MText.TextHeight, SourceType = "多重引线"
                        });
                    }
                }
                return;
            }

            if (ent is Table)
            {
                Table tbl = (Table)ent;
                Point3d origin = tbl.Position.TransformBy(transform);
                for (int r = 0; r < tbl.Rows.Count; r++)
                {
                    for (int c = 0; c < tbl.Columns.Count; c++)
                    {
                        string cellTxt = CleanCadText(tbl.Cells[r, c].TextString);
                        if (!string.IsNullOrEmpty(cellTxt))
                        {
                            texts.Add(new ExtractedTextItem
                            {
                                Text = cellTxt, Tag = "", Layer = ent.Layer,
                                Position = new Point2d(origin.X, origin.Y), Height = 100, SourceType = "表格文字"
                            });
                        }
                    }
                }
                return;
            }

            if (ent is BlockReference)
            {
                BlockReference blk = (BlockReference)ent;

                // 若为专属空间标记块 XY_SPACE_TAG，单独读取结构化属性后直接返回，不走普通文字提取
                if (spaceTags != null)
                {
                    ExtractedSpaceTag tagData;
                    if (TryReadSpaceTag(tr, blk, transform, out tagData))
                    {
                        spaceTags.Add(tagData);
                        return;
                    }
                }

                foreach (ObjectId attId in blk.AttributeCollection)
                {
                    AttributeReference att = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                    if (att != null && !att.Invisible)
                    {
                        string content = CleanCadText(att.TextString);
                        if (!string.IsNullOrEmpty(content))
                        {
                            Point3d p3 = att.Position.TransformBy(transform);
                            texts.Add(new ExtractedTextItem
                            {
                                Text = content,
                                Tag = (att.Tag ?? "").Trim().ToUpperInvariant(),
                                Layer = att.Layer,
                                Position = new Point2d(p3.X, p3.Y),
                                Height = att.Height,
                                SourceType = "属性块"
                            });
                        }
                    }
                }

                Matrix3d nextTransform = transform * blk.BlockTransform;
                BlockTableRecord btr = tr.GetObject(blk.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (btr != null && !btr.IsFromExternalReference)
                {
                    foreach (ObjectId subId in btr)
                    {
                        Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                        if (subEnt != null) CollectFromEntity(tr, subEnt, nextTransform, texts, regions, spaceTags, depth + 1);
                    }
                }
                return;
            }

            if (regions != null && (ent is Polyline || ent is Polyline2d))
            {
                ExtractedPolyRegion reg = TryExtractPolyRegion(ent, transform);
                if (reg != null)
                {
                    regions.Add(reg);
                    return;
                }
            }

            if (ent is Line || ent is Arc || ent is Circle || ent is Ellipse || ent is Spline ||
                ent is Hatch || ent is Dimension || ent is Solid || ent is Wipeout || ent is Polyline3d)
            {
                return;
            }

            string rxName = ent.GetRXClass() != null ? ent.GetRXClass().Name : "";
            if (!string.IsNullOrEmpty(rxName) && depth < 2)
            {
                try
                {
                    DBObjectCollection exploded = new DBObjectCollection();
                    ent.Explode(exploded);
                    foreach (DBObject obj in exploded)
                    {
                        Entity subEnt = obj as Entity;
                        if (subEnt != null)
                        {
                            int beforeCount = texts.Count;
                            CollectFromEntity(tr, subEnt, transform, texts, regions, spaceTags, depth + 1);
                            for (int i = beforeCount; i < texts.Count; i++) texts[i].SourceType = "天正/自定义对象";
                        }
                        obj.Dispose();
                    }
                }
                catch { }
            }
        }

        public static ExtractedPolyRegion TryExtractPolyRegion(Entity ent, Matrix3d transform)
        {
            List<Point2d> pts = new List<Point2d>();
            double rawArea = 0;

            if (ent is Polyline)
            {
                Polyline pl = (Polyline)ent;
                if (!pl.Closed && pl.NumberOfVertices >= 3)
                {
                    if (pl.GetPoint2dAt(0).GetDistanceTo(pl.GetPoint2dAt(pl.NumberOfVertices - 1)) > 5.0) return null;
                }
                if (pl.NumberOfVertices < 3) return null;
                for (int i = 0; i < pl.NumberOfVertices; i++)
                {
                    Point3d p = pl.GetPoint3dAt(i).TransformBy(transform);
                    pts.Add(new Point2d(p.X, p.Y));
                }
                rawArea = Math.Abs(pl.Area);
            }
            else if (ent is Polyline2d)
            {
                Polyline2d pl2 = (Polyline2d)ent;
                if (!pl2.Closed) return null;
                rawArea = Math.Abs(pl2.Area);
                foreach (ObjectId vId in pl2)
                {
                    Vertex2d v = vId.GetObject(OpenMode.ForRead) as Vertex2d;
                    if (v != null)
                    {
                        Point3d p = v.Position.TransformBy(transform);
                        pts.Add(new Point2d(p.X, p.Y));
                    }
                }
            }

            if (pts.Count < 3 || rawArea <= 0) return null;

            double scaleFactor = GetMatrixScale(transform);
            double realRawArea = rawArea * scaleFactor * scaleFactor;
            double areaSqm = realRawArea > 10000.0 ? realRawArea / 1000000.0 : realRawArea;

            double sumX = 0, sumY = 0;
            foreach (Point2d p in pts) { sumX += p.X; sumY += p.Y; }

            return new ExtractedPolyRegion
            {
                Vertices = pts,
                AreaSqm = areaSqm,
                Layer = ent.Layer,
                Center = new Point2d(sumX / pts.Count, sumY / pts.Count),
                SourceType = "闭合轮廓",
                HandleStr = ent.ObjectId.IsNull ? "" : ent.Handle.ToString()
            };
        }

        private static double GetMatrixScale(Matrix3d m)
        {
            Vector3d vx = new Vector3d(m[0, 0], m[1, 0], m[2, 0]);
            double len = vx.Length;
            return len > 1e-6 ? len : 1.0;
        }

        private static string CleanCadText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = Regex.Replace(raw, @"\\P|\r\n|\r|\n", " ");
            s = Regex.Replace(s, @"\\[fFhHwWcCqQaAToOlLkKpPxX][^;]*;", "");
            s = s.Replace("{", "").Replace("}", "");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s;
        }

        private static bool IsProjectPlaceholder(string val)
        {
            if (string.IsNullOrEmpty(val)) return true;
            string s = val.Trim();
            return s == "工程名称" || s == "项目名称" || s == "项目编号" || s == "工程编号" ||
                   s == "房间名称" || s == "空间名称" || s == "图纸名称" || s == "图名" ||
                   s == "未命名" || s == "XXX" || s == "xxx";
        }

        private static void ExtractProjectMetadata(List<ExtractedTextItem> allTexts, out string code, out string name)
        {
            code = "";
            name = "";

            foreach (ExtractedTextItem t in allTexts)
            {
                if (!string.IsNullOrEmpty(t.Tag))
                {
                    if (string.IsNullOrEmpty(name) &&
                        !IsProjectPlaceholder(t.Text) &&
                        (t.Tag.Contains("项目名称") || t.Tag.Contains("工程名称") || t.Tag == "PROJECT" || t.Tag == "PRJ_NAME" || t.Tag == "PROJECT_NAME"))
                    {
                        name = t.Text;
                    }
                    if (string.IsNullOrEmpty(code) &&
                        !IsProjectPlaceholder(t.Text) &&
                        (t.Tag.Contains("项目编号") || t.Tag.Contains("工程编号") || t.Tag == "PRJ_NO" || t.Tag == "PROJECT_NO" || t.Tag == "CODE"))
                    {
                        code = t.Text;
                    }
                }
            }

            if (string.IsNullOrEmpty(name))
            {
                foreach (ExtractedTextItem t in allTexts)
                {
                    Match m = Regex.Match(t.Text, @"^(?:项目名称|工程名称)\s*[:：]\s*(.+)$");
                    if (m.Success && !IsProjectPlaceholder(m.Groups[1].Value))
                    {
                        name = m.Groups[1].Value.Trim();
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(code))
            {
                foreach (ExtractedTextItem t in allTexts)
                {
                    Match m = Regex.Match(t.Text, @"^(?:项目编号|工程编号)\s*[:：]\s*([A-Za-z0-9\-_]+)$");
                    if (m.Success && !IsProjectPlaceholder(m.Groups[1].Value))
                    {
                        code = m.Groups[1].Value.Trim();
                        break;
                    }
                }
            }
        }

        private static void ParseProjectInfoFromDwgName(string dwgFile, out string code, out string name)
        {
            code = "";
            name = "";
            if (string.IsNullOrEmpty(dwgFile)) return;
            string baseName = Path.GetFileNameWithoutExtension(dwgFile);
            Match m = Regex.Match(baseName, @"^([A-Za-z0-9]{2,12})[\-_](.+)$");
            if (m.Success)
            {
                code = m.Groups[1].Value;
                name = m.Groups[2].Value;
            }
            else
            {
                name = baseName;
                code = "CAD-" + DateTime.Now.ToString("yyMMdd");
            }
        }

        private static bool IsTitleBlockTag(string tag)
        {
            return tag.Contains("图名") || tag.Contains("图号") || tag.Contains("比例") ||
                   tag.Contains("日期") || tag.Contains("项目") || tag.Contains("工程") ||
                   tag.Contains("审核") || tag.Contains("校对") || tag.Contains("绘图") ||
                   tag.Contains("专业") || tag.Contains("阶段") || tag.Contains("图纸") ||
                   tag == "SHEET" || tag == "SCALE" || tag == "DATE" || tag == "VERSION";
        }

        private static string PickBestSpaceNameFromTexts(List<ExtractedTextItem> texts, ref double area, bool requireRoomHint = false)
        {
            string best = "";
            int bestScore = -1;
            foreach (ExtractedTextItem t in texts)
            {
                if (!string.IsNullOrEmpty(t.Tag) && IsTitleBlockTag(t.Tag)) continue;
                double inlineArea = 0;
                string parsed = ParseSpaceTextAndArea(t.Text, out inlineArea);
                if (string.IsNullOrEmpty(parsed)) continue;

                bool hasKeyword = HasRoomKeyword(parsed);
                bool hasAttrTag = !string.IsNullOrEmpty(t.Tag);
                bool hasRoomHint = hasKeyword || hasAttrTag || IsRoomLayerOrRoomKeyword(t.Layer, parsed);
                if (requireRoomHint && !hasRoomHint && inlineArea <= 0) continue;

                int score = 10;
                if (hasKeyword) score += 30;
                if (hasAttrTag) score += 25;
                if (IsRoomLayerOrRoomKeyword(t.Layer, parsed)) score += 5;
                if (inlineArea > 0)
                {
                    score += 10;
                    if (area <= 0) area = inlineArea;
                }
                if (parsed.Length >= 2 && parsed.Length <= 10) score += 5;

                if (score > bestScore) { bestScore = score; best = parsed; }
            }
            return best;
        }

        private static string ParseSpaceTextAndArea(string raw, out double inlineArea)
        {
            inlineArea = 0;
            if (string.IsNullOrEmpty(raw)) return "";

            string s = raw.Trim();
            Match areaMatch = Regex.Match(
                s,
                @"(?:[Ss面积=：\s]*\(?(\d+(?:\.\d+)?)\s*(?:㎡|m2|m²|M2|M²|平米|平方米|平)\)?)+\s*$"
            );
            if (areaMatch.Success)
            {
                double val;
                if (double.TryParse(areaMatch.Groups[1].Value, out val) && val > 0.5 && val < 100000)
                {
                    inlineArea = val;
                    s = s.Substring(0, areaMatch.Index).Trim(' ', '-', '—', '/', ':', '：', '(', '（', ')', '）');
                }
            }

            if (s.Length < 2 || s.Length > 20) return "";
            if (Regex.IsMatch(s, @"^[+\-±]?\d+(\.\d+)?$")) return "";
            if (Regex.IsMatch(s, @"^[A-Za-z0-9\-_/.:×xX\*]+$")) return "";
            if (Regex.IsMatch(s, @"^1:\d+$")) return "";

            foreach (string noise in NoiseKeywords)
            {
                if (s.Contains(noise)) return "";
            }
            return s;
        }

        private static double FindNearbyAreaText(List<ExtractedTextItem> texts, int centerIdx, HashSet<int> used)
        {
            Point2d p = texts[centerIdx].Position;
            double bestDist = 2500.0;
            double foundArea = 0;
            int foundIdx = -1;

            for (int i = 0; i < texts.Count; i++)
            {
                if (i == centerIdx || used.Contains(i)) continue;
                double d = p.GetDistanceTo(texts[i].Position);
                if (d > bestDist) continue;
                Match m = Regex.Match(texts[i].Text, @"^(?:[Ss面积=：\s]*)?(\d+(?:\.\d+)?)\s*(?:㎡|m2|m²|M2|M²|平米|平方米)$");
                if (m.Success)
                {
                    double v;
                    if (double.TryParse(m.Groups[1].Value, out v) && v > 0.5 && v < 100000)
                    {
                        bestDist = d;
                        foundArea = v;
                        foundIdx = i;
                    }
                }
            }
            if (foundIdx >= 0) used.Add(foundIdx);
            return foundArea;
        }

        private static ExtractedTextItem FindNearestRoomText(List<ExtractedTextItem> texts, Point2d pt, double maxDist)
        {
            ExtractedTextItem best = null;
            double bestDist = maxDist;
            foreach (ExtractedTextItem t in texts)
            {
                double dummy;
                if (string.IsNullOrEmpty(ParseSpaceTextAndArea(t.Text, out dummy))) continue;
                double d = pt.GetDistanceTo(t.Position);
                if (d < bestDist) { bestDist = d; best = t; }
            }
            return best;
        }

        public static bool IsPreferredBoundaryLayer(string layer, string configuredLayer)
        {
            if (string.IsNullOrEmpty(layer)) return false;
            if (!string.IsNullOrEmpty(configuredLayer) &&
                string.Equals(layer, configuredLayer, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return IsHailongAreaLayer(layer);
        }

        private static bool IsHailongAreaLayer(string layer)
        {
            if (string.IsNullOrEmpty(layer)) return false;
            string l = layer.ToUpperInvariant();
            return l.Contains("区域") || l.Contains("轮廓") || l.Contains("空间划分") ||
                   l.Contains("AREA") || l.Contains("ROOM") || l.Contains("ZONE");
        }

        private static bool HasRoomKeyword(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string[] roomWords = new string[]
            {
                "厅", "室", "区", "吧", "房", "间", "馆", "廊", "台", "厨", "卫",
                "库", "店", "堂", "饮", "餐", "商", "财", "档", "更", "印", "洽",
                "董", "总", "梯", "展", "玄关", "阳台", "露台", "办公", "会议", "接待", "包厢", "休息"
            };
            foreach (string w in roomWords)
            {
                if (text.Contains(w)) return true;
            }
            return false;
        }

        private static bool IsRoomLayerOrRoomKeyword(string layer, string text)
        {
            if (IsHailongAreaLayer(layer)) return true;
            if (!string.IsNullOrEmpty(layer))
            {
                string l = layer.ToUpperInvariant();
                if (l.Contains("房间") || l.Contains("空间") || l.Contains("FJMC")) return true;
            }
            return HasRoomKeyword(text);
        }

        public static bool IsLikelyNonDesignSpace(string name)
        {
            foreach (string kw in NonDesignKeywords)
            {
                if (name.Contains(kw)) return true;
            }
            return false;
        }

        public static string CalcScaleFromArea(double areaSqm, string mode = null)
        {
            string activeMode = string.IsNullOrEmpty(mode) ? LoadProjectMode() : mode;
            if (string.Equals(activeMode, MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase))
            {
                if (areaSqm > 0 && areaSqm < 15.0) return "small";
                if (areaSqm >= 45.0) return "large";
                return "medium";
            }
            if (areaSqm > 0 && areaSqm < 35.0) return "small";
            if (areaSqm >= 150.0) return "large";
            return "medium";
        }

        private static string DeduplicateName(string name, HashSet<string> existing)
        {
            if (!existing.Contains(name)) { existing.Add(name); return name; }
            int idx = 2;
            while (existing.Contains(name + "-" + idx)) idx++;
            string unique = name + "-" + idx;
            existing.Add(unique);
            return unique;
        }

        private static bool IsPointInAnyPolygon(Point2d pt, List<List<Point2d>> polygons)
        {
            foreach (List<Point2d> poly in polygons)
            {
                if (IsPointInPolygon(pt, poly)) return true;
            }
            return false;
        }

        public static bool IsPointInPolygon(Point2d pt, List<Point2d> poly)
        {
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = poly[i].X, yi = poly[i].Y;
                double xj = poly[j].X, yj = poly[j].Y;
                bool intersect = ((yi > pt.Y) != (yj > pt.Y)) &&
                                 (pt.X < (xj - xi) * (pt.Y - yi) / ((yj - yi) == 0 ? 1e-9 : (yj - yi)) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        private static Dictionary<string, string> ReadConfigDict()
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(ConfigPath)) return dict;
                string[] lines = File.ReadAllLines(ConfigPath, Encoding.UTF8);
                foreach (string raw in lines)
                {
                    string line = (raw ?? "").Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    int idx = line.IndexOf('=');
                    if (idx > 0)
                    {
                        dict[line.Substring(0, idx).Trim()] = line.Substring(idx + 1).Trim();
                    }
                    else if (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             line.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        dict["server_url"] = line;
                    }
                }
            }
            catch { }
            return dict;
        }

        private static void WriteConfigDict(Dictionary<string, string> dict)
        {
            try
            {
                List<string> lines = new List<string>();
                foreach (KeyValuePair<string, string> kv in dict)
                {
                    lines.Add(kv.Key + "=" + kv.Value);
                }
                File.WriteAllLines(ConfigPath, lines.ToArray(), Encoding.UTF8);
            }
            catch { }
        }

        public static string LoadServerUrl()
        {
            Dictionary<string, string> dict = ReadConfigDict();
            if (dict.ContainsKey("server_url") && !string.IsNullOrEmpty(dict["server_url"]))
            {
                return dict["server_url"];
            }
            return DEFAULT_SERVER_URL;
        }

        public static void SaveServerUrl(string url)
        {
            Dictionary<string, string> dict = ReadConfigDict();
            dict["server_url"] = (url ?? "").Trim();
            WriteConfigDict(dict);
        }

        public static string LoadCadKey()
        {
            Dictionary<string, string> dict = ReadConfigDict();
            if (dict.ContainsKey("cad_key") && !string.IsNullOrEmpty(dict["cad_key"]))
            {
                return dict["cad_key"];
            }
            return "";
        }

        public static void SaveCadKey(string key)
        {
            Dictionary<string, string> dict = ReadConfigDict();
            dict["cad_key"] = (key ?? "").Trim();
            WriteConfigDict(dict);
        }

        public static string LoadBoundaryLayer()
        {
            Dictionary<string, string> dict = ReadConfigDict();
            if (dict.ContainsKey("boundary_layer") && !string.IsNullOrEmpty(dict["boundary_layer"]))
            {
                return dict["boundary_layer"];
            }
            return DEFAULT_BOUNDARY_LAYER;
        }

        public static void SaveBoundaryLayer(string layerName)
        {
            Dictionary<string, string> dict = ReadConfigDict();
            dict["boundary_layer"] = string.IsNullOrEmpty((layerName ?? "").Trim())
                ? DEFAULT_BOUNDARY_LAYER
                : layerName.Trim();
            WriteConfigDict(dict);
        }

        public static string LoadProjectMode()
        {
            Dictionary<string, string> dict = ReadConfigDict();
            if (dict.ContainsKey("project_mode") &&
                string.Equals(dict["project_mode"], MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase))
            {
                return MODE_RESIDENTIAL;
            }
            return MODE_COMMERCIAL;
        }

        public static bool HasPendingNextDll()
        {
            try
            {
                string dir = Path.GetDirectoryName(typeof(ProjectSyncService).Assembly.Location) ?? "";
                if (string.IsNullOrEmpty(dir)) return false;
                return File.Exists(Path.Combine(dir, "XY_ProjectSync_next.dll"));
            }
            catch { return false; }
        }

        public static void SaveProjectMode(string mode)
        {
            Dictionary<string, string> dict = ReadConfigDict();
            dict["project_mode"] = string.Equals(mode, MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase)
                ? MODE_RESIDENTIAL
                : MODE_COMMERCIAL;
            WriteConfigDict(dict);
        }

        public static double LoadTagScale()
        {
            Dictionary<string, string> dict = ReadConfigDict();
            if (dict.ContainsKey("tag_scale"))
            {
                double v;
                if (double.TryParse(dict["tag_scale"], out v) && v >= 0.2 && v <= 10.0)
                {
                    return Math.Round(v, 2);
                }
            }
            return 1.0;
        }

        public static void SaveTagScale(double scale)
        {
            double s = Math.Max(0.2, Math.Min(10.0, Math.Round(scale, 2)));
            Dictionary<string, string> dict = ReadConfigDict();
            dict["tag_scale"] = s.ToString("F2");
            WriteConfigDict(dict);
        }

        public static List<ExtractedSpaceTag> GetAllSpaceTagsInCurrentSpace(Document doc)
        {
            List<ExtractedSpaceTag> list = new List<ExtractedSpaceTag>();
            if (doc == null) return list;
            try
            {
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                    if (space != null)
                    {
                        foreach (ObjectId id in space)
                        {
                            if (id.IsErased) continue;
                            BlockReference blk = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                            if (blk == null) continue;
                            ExtractedSpaceTag td;
                            if (TryReadSpaceTag(tr, blk, Matrix3d.Identity, out td))
                            {
                                list.Add(td);
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
            return list;
        }

        public static List<ExtractedSpaceTag> ReadSelectedSpaceTags(Document doc)
        {
            List<ExtractedSpaceTag> list = new List<ExtractedSpaceTag>();
            if (doc == null) return list;
            try
            {
                PromptSelectionResult psr = doc.Editor.SelectImplied();
                if (psr.Status != PromptStatus.OK || psr.Value == null) return list;
                ObjectId[] ids = psr.Value.GetObjectIds();
                if (ids == null || ids.Length == 0) return list;

                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in ids)
                    {
                        if (id.IsNull || id.IsErased) continue;
                        BlockReference blk = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (blk == null) continue;
                        ExtractedSpaceTag td;
                        if (TryReadSpaceTag(tr, blk, Matrix3d.Identity, out td))
                        {
                            list.Add(td);
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
            return list;
        }

        public static bool UpdateSpaceTagConfigById(Document doc, ObjectId tagId, SpaceConfigData cfg)
        {
            if (doc == null || tagId.IsNull || tagId.IsErased || cfg == null) return false;
            try
            {
                ExtractedSpaceTag cur = null;
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    BlockReference blk = tr.GetObject(tagId, OpenMode.ForRead) as BlockReference;
                    if (blk == null || blk.IsErased || !TryReadSpaceTag(tr, blk, Matrix3d.Identity, out cur))
                    {
                        tr.Commit();
                        return false;
                    }
                    tr.Commit();
                }

                InsertOrUpdateSpaceTag(
                    doc,
                    Point3d.Origin,
                    cur.Area,
                    string.IsNullOrEmpty(cur.BoundaryLayer) ? LoadBoundaryLayer() : cur.BoundaryLayer,
                    cur.BoundaryHandle ?? "",
                    cfg,
                    tagId
                );
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static int UpdateMultipleSpaceTagsKeepNames(Document doc, List<ObjectId> tagIds, SpaceConfigData cfg)
        {
            if (doc == null || tagIds == null || tagIds.Count == 0 || cfg == null) return 0;
            int updated = 0;
            foreach (ObjectId id in tagIds)
            {
                if (id.IsNull || id.IsErased) continue;
                try
                {
                    ExtractedSpaceTag cur = null;
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        BlockReference blk = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (blk != null && !blk.IsErased)
                        {
                            TryReadSpaceTag(tr, blk, Matrix3d.Identity, out cur);
                        }
                        tr.Commit();
                    }
                    if (cur == null) continue;

                    SpaceConfigData brushed = new SpaceConfigData
                    {
                        Name = cur.Name,
                        ElevComplex = cfg.ElevComplex,
                        ElevSimple = cfg.ElevSimple,
                        DetailCeiling = cfg.DetailCeiling,
                        DetailFloor = cfg.DetailFloor,
                        DetailWall = cfg.DetailWall,
                        DetailCabinet = cfg.DetailCabinet,
                        DetailDoor = cfg.DetailDoor,
                        TagScale = cfg.TagScale
                    };
                    InsertOrUpdateSpaceTag(
                        doc,
                        Point3d.Origin,
                        cur.Area,
                        string.IsNullOrEmpty(cur.BoundaryLayer) ? LoadBoundaryLayer() : cur.BoundaryLayer,
                        cur.BoundaryHandle ?? "",
                        brushed,
                        id
                    );
                    updated++;
                }
                catch { }
            }
            return updated;
        }

        public static int ResizeAndUpgradeAllTagsInCurrentSpace(Document doc, double newScale)
        {
            if (doc == null) return 0;
            double s = Math.Max(0.2, Math.Min(10.0, Math.Round(newScale, 2)));
            SaveTagScale(s);
            List<ExtractedSpaceTag> tags = GetAllSpaceTagsInCurrentSpace(doc);
            int count = 0;
            foreach (ExtractedSpaceTag t in tags)
            {
                SpaceConfigData cfg = new SpaceConfigData
                {
                    Name = t.Name,
                    ElevComplex = t.ElevComplex,
                    ElevSimple = t.ElevSimple,
                    DetailCeiling = t.DetailCeiling,
                    DetailFloor = t.DetailFloor,
                    DetailWall = t.DetailWall,
                    DetailCabinet = t.DetailCabinet,
                    DetailDoor = t.DetailDoor,
                    TagScale = s
                };
                InsertOrUpdateSpaceTag(
                    doc,
                    Point3d.Origin,
                    t.Area,
                    string.IsNullOrEmpty(t.BoundaryLayer) ? LoadBoundaryLayer() : t.BoundaryLayer,
                    t.BoundaryHandle ?? "",
                    cfg,
                    t.TagId
                );
                count++;
            }
            return count;
        }

        public static int DeleteSpaceTagsByIds(Document doc, List<ObjectId> tagIds)
        {
            if (doc == null || tagIds == null || tagIds.Count == 0) return 0;
            int erased = 0;
            try
            {
                using (DocumentLock dl = doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in tagIds)
                    {
                        if (id.IsNull || id.IsErased) continue;
                        Entity ent = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                        if (ent != null && !ent.IsErased)
                        {
                            ent.Erase();
                            erased++;
                        }
                    }
                    doc.Database.TransactionManager.QueueForGraphicsFlush();
                    tr.Commit();
                }
                doc.Editor.SetImpliedSelection(new ObjectId[0]);
                doc.Editor.UpdateScreen();
            }
            catch { }
            return erased;
        }

        public static void ZoomAndSelectSpaceTag(Document doc, ObjectId tagId, Point2d pt, double areaSqm)
        {
            if (doc == null) return;
            try
            {
                using (doc.LockDocument())
                {
                    using (ViewTableRecord vtr = doc.Editor.GetCurrentView())
                    {
                        Matrix3d wcsToDcs = Matrix3d.Rotation(vtr.ViewTwist, Vector3d.ZAxis, Point3d.Origin) *
                                            Matrix3d.WorldToPlane(new Plane(vtr.Target, vtr.ViewDirection));
                        Point3d dcsPt = new Point3d(pt.X, pt.Y, 0.0).TransformBy(wcsToDcs);
                        vtr.CenterPoint = new Point2d(dcsPt.X, dcsPt.Y);
                        double targetH = Math.Max(4500.0, areaSqm > 1.0 ? Math.Sqrt(areaSqm) * 2800.0 : 5200.0);
                        if (vtr.Height > 14000.0 || vtr.Height < 1800.0)
                        {
                            double ratio = vtr.Width / Math.Max(1.0, vtr.Height);
                            vtr.Height = targetH;
                            vtr.Width = targetH * ratio;
                        }
                        doc.Editor.SetCurrentView(vtr);
                    }
                }
                if (!tagId.IsNull && !tagId.IsErased)
                {
                    doc.Editor.SetImpliedSelection(new ObjectId[] { tagId });
                }
                FocusCadView(doc);
            }
            catch { }
        }

        public static void PickRoomsInteractiveLoop(Document doc)
        {
            if (doc == null) return;
            Editor ed = doc.Editor;
            SpaceTagForm.NotifyPickingState(true);
            try
            {
                while (true)
                {
                    SpaceTagForm inst = SpaceTagForm.CurrentInstance;
                    SpaceConfigData promptCfg = (inst != null && !inst.IsDisposed)
                        ? inst.CollectConfigCopy()
                        : new SpaceConfigData
                        {
                            Name = "客厅",
                            ElevComplex = 1,
                            ElevSimple = 3,
                            DetailCeiling = 1,
                            DetailFloor = 0,
                            DetailWall = 1,
                            DetailCabinet = 1,
                            DetailDoor = 1
                        };

                    PromptPointOptions ppo = new PromptPointOptions(
                        string.Format("\n[连续插块: {0}] 请点击房间内部空白处（点左侧面板可随时切空间名）[切换空间名(N)] <回车/右键结束>:", promptCfg.Name)
                    );
                    ppo.Keywords.Add("N");
                    ppo.AllowNone = true;

                    PromptPointResult ppr = ed.GetPoint(ppo);
                    if (ppr.Status == PromptStatus.Keyword &&
                        string.Equals(ppr.StringResult, "N", StringComparison.OrdinalIgnoreCase))
                    {
                        PromptStringOptions pso = new PromptStringOptions(
                            string.Format("\n请输入下一个空间名称（如 客厅/餐厅/主卧/卫生间/厨房） <{0}>:", promptCfg.Name)
                        );
                        pso.AllowSpaces = false;
                        pso.UseDefaultValue = true;
                        pso.DefaultValue = promptCfg.Name;
                        PromptResult psr = ed.GetString(pso);
                        if (psr.Status == PromptStatus.OK && !string.IsNullOrEmpty((psr.StringResult ?? "").Trim()))
                        {
                            string nextName = psr.StringResult.Trim();
                            if (inst != null && !inst.IsDisposed)
                            {
                                inst.SetSpaceNameFromCommand(nextName);
                            }
                        }
                        continue;
                    }

                    if (ppr.Status != PromptStatus.OK) break;

                    // 取点后再读一次最新面板配置（方便点面板按钮后直接在图纸点下一间）
                    inst = SpaceTagForm.CurrentInstance;
                    SpaceConfigData cfg = (inst != null && !inst.IsDisposed) ? inst.CollectConfigCopy() : promptCfg;
                    string boundaryLayer = (inst != null && !inst.IsDisposed) ? inst.GetBoundaryLayer() : LoadBoundaryLayer();
                    if (string.IsNullOrEmpty(boundaryLayer)) boundaryLayer = DEFAULT_BOUNDARY_LAYER;
                    SaveBoundaryLayer(boundaryLayer);

                    Point3d clickPt = ppr.Value;
                    Point2d clickPt2d = new Point2d(clickPt.X, clickPt.Y);

                    double areaSqm = 0;
                    string boundaryHandle = "";
                    ObjectId existingTagId = ObjectId.Null;

                    List<KeyValuePair<ObjectId, ExtractedPolyRegion>> existingRegions = new List<KeyValuePair<ObjectId, ExtractedPolyRegion>>();
                    List<KeyValuePair<ObjectId, ExtractedSpaceTag>> existingTags = new List<KeyValuePair<ObjectId, ExtractedSpaceTag>>();

                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                        if (space != null)
                        {
                            foreach (ObjectId id in space)
                            {
                                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                                if (ent == null || !ent.Visible) continue;
                                if ((ent is Polyline || ent is Polyline2d) &&
                                    IsPreferredBoundaryLayer(ent.Layer, boundaryLayer))
                                {
                                    ExtractedPolyRegion reg = TryExtractPolyRegion(ent, Matrix3d.Identity);
                                    if (reg != null && reg.AreaSqm >= 0.5)
                                    {
                                        existingRegions.Add(new KeyValuePair<ObjectId, ExtractedPolyRegion>(id, reg));
                                    }
                                }
                                else if (ent is BlockReference)
                                {
                                    ExtractedSpaceTag td;
                                    if (TryReadSpaceTag(tr, (BlockReference)ent, Matrix3d.Identity, out td))
                                    {
                                        existingTags.Add(new KeyValuePair<ObjectId, ExtractedSpaceTag>(id, td));
                                    }
                                }
                            }
                        }
                        tr.Commit();
                    }

                    ExtractedPolyRegion matchedReg = null;
                    double minMatchedArea = double.MaxValue;
                    foreach (KeyValuePair<ObjectId, ExtractedPolyRegion> kv in existingRegions)
                    {
                        if (IsPointInPolygon(clickPt2d, kv.Value.Vertices) && kv.Value.AreaSqm < minMatchedArea)
                        {
                            minMatchedArea = kv.Value.AreaSqm;
                            matchedReg = kv.Value;
                        }
                    }

                    if (matchedReg != null)
                    {
                        areaSqm = Math.Round(matchedReg.AreaSqm, 2);
                        boundaryHandle = matchedReg.HandleStr;
                        foreach (KeyValuePair<ObjectId, ExtractedSpaceTag> kvTag in existingTags)
                        {
                            if (kvTag.Value.BoundaryHandle == boundaryHandle ||
                                IsPointInPolygon(kvTag.Value.Position, matchedReg.Vertices))
                            {
                                existingTagId = kvTag.Key;
                                break;
                            }
                        }
                    }
                    else
                    {
                        try
                        {
                            DBObjectCollection bObjs = ed.TraceBoundary(clickPt, true);
                            if (bObjs != null && bObjs.Count > 0)
                            {
                                Entity bestEnt = null;
                                ExtractedPolyRegion bestReg = null;
                                double minA = double.MaxValue;
                                foreach (DBObject obj in bObjs)
                                {
                                    Entity be = obj as Entity;
                                    if (be != null)
                                    {
                                        ExtractedPolyRegion r = TryExtractPolyRegion(be, Matrix3d.Identity);
                                        if (r != null && r.AreaSqm >= 0.5 && r.AreaSqm < minA)
                                        {
                                            if (bestEnt != null) bestEnt.Dispose();
                                            minA = r.AreaSqm;
                                            bestEnt = be;
                                            bestReg = r;
                                            continue;
                                        }
                                    }
                                    obj.Dispose();
                                }
                                if (bestEnt != null && bestReg != null)
                                {
                                    using (DocumentLock dl = doc.LockDocument())
                                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                                    {
                                        EnsureLayer(tr, doc.Database, boundaryLayer, 4, false);
                                        BlockTableRecord space = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite) as BlockTableRecord;
                                        bestEnt.Layer = boundaryLayer;
                                        space.AppendEntity(bestEnt);
                                        tr.AddNewlyCreatedDBObject(bestEnt, true);
                                        boundaryHandle = bestEnt.Handle.ToString();
                                        areaSqm = Math.Round(bestReg.AreaSqm, 2);
                                        tr.Commit();
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    InsertOrUpdateSpaceTag(doc, clickPt, areaSqm, boundaryLayer, boundaryHandle, cfg, existingTagId);
                    ed.WriteMessage(string.Format("\n  ★ 已{0}空间块：{1}（{2:F2}㎡ | {3}）",
                        existingTagId.IsNull ? "插入" : "更新",
                        cfg.Name, areaSqm, BuildTagSummaryLine(areaSqm, cfg)));
                    SpaceTagForm.NotifyDrawingChanged(doc);
                }
            }
            finally
            {
                SpaceTagForm.NotifyPickingState(false);
            }
        }

        public static void SelectPolylinesInsertInteractive(Document doc)
        {
            if (doc == null) return;
            SpaceTagForm inst = SpaceTagForm.CurrentInstance;
            string boundaryLayer = (inst != null && !inst.IsDisposed) ? inst.GetBoundaryLayer() : LoadBoundaryLayer();
            if (string.IsNullOrEmpty(boundaryLayer)) boundaryLayer = DEFAULT_BOUNDARY_LAYER;
            SaveBoundaryLayer(boundaryLayer);
            SpaceConfigData cfg = (inst != null && !inst.IsDisposed)
                ? inst.CollectConfigCopy()
                : new SpaceConfigData { Name = "客厅", ElevComplex = 1, ElevSimple = 3 };

            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n请选择需要插入/更新空间标记块的闭合多段线：";
            PromptSelectionResult psr = doc.Editor.GetSelection(pso);
            if (psr.Status != PromptStatus.OK || psr.Value == null) return;

            List<ExtractedSpaceTag> existingTags = GetAllSpaceTagsInCurrentSpace(doc);
            List<Tuple<Point3d, double, string, string, ObjectId, string>> targets =
                new List<Tuple<Point3d, double, string, string, ObjectId, string>>();

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in psr.Value.GetObjectIds())
                {
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    ExtractedPolyRegion reg = TryExtractPolyRegion(ent, Matrix3d.Identity);
                    if (reg != null && reg.AreaSqm >= 0.5)
                    {
                        ObjectId matchedTagId = ObjectId.Null;
                        string matchedName = null;
                        foreach (ExtractedSpaceTag et in existingTags)
                        {
                            if (et.BoundaryHandle == ent.Handle.ToString() || IsPointInPolygon(et.Position, reg.Vertices))
                            {
                                matchedTagId = et.TagId;
                                matchedName = et.Name;
                                break;
                            }
                        }
                        targets.Add(Tuple.Create(
                            new Point3d(reg.Center.X, reg.Center.Y, 0),
                            Math.Round(reg.AreaSqm, 2),
                            ent.Layer,
                            ent.Handle.ToString(),
                            matchedTagId,
                            matchedName
                        ));
                    }
                }
                tr.Commit();
            }

            int seq = 0;
            foreach (Tuple<Point3d, double, string, string, ObjectId, string> t in targets)
            {
                string targetName = t.Item5.IsNull
                    ? (targets.Count > 1 ? string.Format("{0}-{1}", cfg.Name, ++seq) : cfg.Name)
                    : (string.IsNullOrEmpty(t.Item6) ? cfg.Name : t.Item6);

                SpaceConfigData itemCfg = new SpaceConfigData
                {
                    Name = targetName,
                    ElevComplex = cfg.ElevComplex,
                    ElevSimple = cfg.ElevSimple,
                    DetailCeiling = cfg.DetailCeiling,
                    DetailFloor = cfg.DetailFloor,
                    DetailWall = cfg.DetailWall,
                    DetailCabinet = cfg.DetailCabinet,
                    DetailDoor = cfg.DetailDoor
                };
                InsertOrUpdateSpaceTag(doc, t.Item1, t.Item2, t.Item3, t.Item4, itemCfg, t.Item5);
            }
            doc.Editor.WriteMessage(string.Format("\n  ★ 已处理 {0} 个闭合边界的空间标记块。", targets.Count));
            SpaceTagForm.NotifyDrawingChanged(doc);
        }

        public static void PickBoundaryLayerInteractive(Document doc)
        {
            if (doc == null) return;
            PromptEntityOptions peo = new PromptEntityOptions("\n请点选图面中代表【空间划分边界】的多段线：");
            peo.SetRejectMessage("\n请选择多段线（Polyline / Polyline2d）！");
            peo.AddAllowedClass(typeof(Polyline), true);
            peo.AddAllowedClass(typeof(Polyline2d), true);
            PromptEntityResult per = doc.Editor.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                Entity ent = tr.GetObject(per.ObjectId, OpenMode.ForRead) as Entity;
                if (ent != null)
                {
                    SaveBoundaryLayer(ent.Layer);
                    if (SpaceTagForm.CurrentInstance != null && !SpaceTagForm.CurrentInstance.IsDisposed)
                    {
                        SpaceTagForm.CurrentInstance.SetBoundaryLayerText(ent.Layer);
                    }
                    doc.Editor.WriteMessage("\n[空间边界层] 已切换为：" + ent.Layer);
                }
                tr.Commit();
            }
        }

        public static void ReadTagAndSelectInteractive(Document doc)
        {
            if (doc == null) return;
            PromptEntityOptions peo = new PromptEntityOptions("\n请点选图面已有的 XY_SPACE_TAG 空间标记块：");
            peo.SetRejectMessage("\n请选择空间标记块！");
            peo.AddAllowedClass(typeof(BlockReference), true);
            PromptEntityResult per = doc.Editor.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            ExtractedSpaceTag td = null;
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                BlockReference blk = tr.GetObject(per.ObjectId, OpenMode.ForRead) as BlockReference;
                TryReadSpaceTag(tr, blk, Matrix3d.Identity, out td);
                tr.Commit();
            }

            if (td != null)
            {
                doc.Editor.SetImpliedSelection(new ObjectId[] { per.ObjectId });
                if (SpaceTagForm.CurrentInstance != null && !SpaceTagForm.CurrentInstance.IsDisposed)
                {
                    SpaceTagForm.CurrentInstance.SyncFromDocumentState();
                }
            }
            else
            {
                doc.Editor.WriteMessage("\n所选图块不是 XY_SPACE_TAG 空间标记块。");
            }
        }

        public static void BrushExistingTagsInteractive(Document doc)
        {
            if (doc == null) return;
            SpaceTagForm inst = SpaceTagForm.CurrentInstance;
            SpaceConfigData cfg = (inst != null && !inst.IsDisposed)
                ? inst.CollectConfigCopy()
                : new SpaceConfigData { Name = "客厅", ElevComplex = 1, ElevSimple = 3 };

            PromptSelectionOptions pso = new PromptSelectionOptions();
            pso.MessageForAdding = "\n请选择需要批量应用当前【立面与大样配置】的已有空间标记块（保留各自空间名与面积）：";
            PromptSelectionResult psr = doc.Editor.GetSelection(pso);
            if (psr.Status != PromptStatus.OK || psr.Value == null) return;

            List<ObjectId> tagIds = new List<ObjectId>();
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in psr.Value.GetObjectIds())
                {
                    BlockReference blk = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                    ExtractedSpaceTag td;
                    if (TryReadSpaceTag(tr, blk, Matrix3d.Identity, out td))
                    {
                        tagIds.Add(id);
                    }
                }
                tr.Commit();
            }

            int updated = UpdateMultipleSpaceTagsKeepNames(doc, tagIds, cfg);
            doc.Editor.WriteMessage(string.Format("\n  ★ 已将当前立面与大样配置批量刷新到 {0} 个空间标记块。", updated));
            SpaceTagForm.NotifyDrawingChanged(doc);
        }
    }

    // 非模态空间标记块与边界配置面板（XYSP / XYTAG）：支持CAD自由操作与双向实时修改
    public class SpaceTagForm : Form
    {
        private static SpaceTagForm _instance;
        private Document _doc;
        private readonly List<ObjectId> _editingTagIds = new List<ObjectId>();
        private readonly List<ExtractedSpaceTag> _allTags = new List<ExtractedSpaceTag>();

        private Panel _pnlLeft;
        private Panel _pnlRight;
        private Button _btnModeCommercial;
        private Button _btnModeResidential;
        private Panel _pnlQuickPills;
        private Button _btnToggleBoundaryVis;
        private Button _btnToggleBoundaryPlot;
        private Button _btnToggleGrayVis;
        private Button _btnToggleGrayPlot;
        private TextBox _txtBoundaryLayer;
        private Panel _pnlModeBanner;
        private Label _lblModeStatus;
        private Button _btnModeAction;
        private Button _btnToggleList;
        private ComboBox _cmbSpaceName;
        private CheckBox _chkAutoPreset;
        private NumericUpDown _numComplex;
        private NumericUpDown _numSimple;
        private NumericUpDown _numCeiling;
        private NumericUpDown _numFloor;
        private NumericUpDown _numWall;
        private NumericUpDown _numCabinet;
        private NumericUpDown _numDoor;
        private NumericUpDown _numTagScale;
        private Label _lblEstimate;
        private Label _lblSyncTip;
        private Label _lblListSummary;
        private DataGridView _gridSpaces;

        private string _projectMode = ProjectSyncService.MODE_COMMERCIAL;
        private Timer _liveSyncTimer;
        private Timer _cmdRefreshTimer;
        private bool _suppressPresetFill = false;
        private bool _suppressSyncBack = false;
        private bool _suppressGridEvents = false;
        private bool _isListExpanded = true;
        private bool _isPickingLoop = false;

        public static SpaceTagForm CurrentInstance
        {
            get { return _instance; }
        }

        public static void ShowOrActivate(Document doc)
        {
            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new SpaceTagForm(doc);
                AcadApp.ShowModelessDialog(null, _instance, false);
            }
            else
            {
                if (_instance.WindowState == FormWindowState.Minimized)
                {
                    _instance.WindowState = FormWindowState.Normal;
                }
                _instance.AttachToDocument(doc);
                _instance.Show();
                _instance.BringToFront();
            }
        }

        public static void NotifyDrawingChanged(Document doc)
        {
            if (_instance == null || _instance.IsDisposed) return;
            try
            {
                if (_instance.InvokeRequired)
                {
                    _instance.BeginInvoke(new Action(delegate { _instance.OnExternalDrawingChanged(doc); }));
                }
                else
                {
                    _instance.OnExternalDrawingChanged(doc);
                }
            }
            catch { }
        }

        public static void NotifyPickingState(bool picking)
        {
            if (_instance == null || _instance.IsDisposed) return;
            try
            {
                if (_instance.InvokeRequired)
                {
                    _instance.BeginInvoke(new Action(delegate { _instance.SetPickingVisualState(picking); }));
                }
                else
                {
                    _instance.SetPickingVisualState(picking);
                }
            }
            catch { }
        }

        public SpaceTagForm(Document doc)
        {
            _doc = doc;
            _projectMode = ProjectSyncService.LoadProjectMode();
            InitializeTimers();
            InitializeUI();
            _suppressSyncBack = true;
            ApplyProjectModeUI(_projectMode, true);
            _suppressSyncBack = false;
            AttachGlobalAndDocEvents();
            SyncFromDocumentState();
        }

        private void InitializeTimers()
        {
            _liveSyncTimer = new Timer();
            _liveSyncTimer.Interval = 120;
            _liveSyncTimer.Tick += delegate
            {
                _liveSyncTimer.Stop();
                FlushEditToSelectedSingleTag();
            };

            _cmdRefreshTimer = new Timer();
            _cmdRefreshTimer.Interval = 140;
            _cmdRefreshTimer.Tick += delegate
            {
                _cmdRefreshTimer.Stop();
                if (!this.IsDisposed) SyncFromDocumentState();
            };
        }

        private void InitializeUI()
        {
            string pendingTag = ProjectSyncService.HasPendingNextDll() ? " [检测到新版待重启CAD生效]" : "";
            this.Text = "XY工具箱 → 空间边界与专属标记面板 (非模态 · 工装/家装双模式)" + pendingTag;
            this.Size = new Size(1020, 600);
            this.MinimumSize = new Size(558, 582);
            this.FormBorderStyle = FormBorderStyle.Sizable;
            this.MaximizeBox = true;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new System.Drawing.Font("Microsoft YaHei UI", 9F);
            this.AcceptButton = null;
            this.CancelButton = null;

            _pnlLeft = new Panel
            {
                Dock = DockStyle.Left,
                Width = 540,
                Padding = new Padding(0)
            };

            // 0. 顶部业态模式切换（工装 vs 家装）
            Label lblProjectMode = new Label
            {
                Text = "预设模式:",
                Location = new Point(14, 14),
                Width = 66,
                Font = new System.Drawing.Font("Microsoft YaHei UI", 9F, FontStyle.Bold)
            };
            _btnModeCommercial = new Button
            {
                Text = "🏢 工装模式（办公/商业/餐饮）",
                Location = new Point(82, 8),
                Width = 218,
                Height = 28,
                FlatStyle = FlatStyle.Flat
            };
            _btnModeCommercial.Click += delegate
            {
                ApplyProjectModeUI(ProjectSyncService.MODE_COMMERCIAL, _editingTagIds.Count != 1);
            };
            _btnModeResidential = new Button
            {
                Text = "🏠 家装模式（私宅/大平层/别墅）",
                Location = new Point(306, 8),
                Width = 220,
                Height = 28,
                FlatStyle = FlatStyle.Flat
            };
            _btnModeResidential.Click += delegate
            {
                ApplyProjectModeUI(ProjectSyncService.MODE_RESIDENTIAL, _editingTagIds.Count != 1);
            };

            // 1. 边界图层与250灰字明细层控制
            GroupBox grpLayer = new GroupBox
            {
                Text = "1. 图层显隐与不打印控制（黄字空间名/面积可打印 · 250灰字支持独立关闭）",
                Location = new Point(14, 42),
                Size = new Size(512, 92)
            };

            Label lblLyr = new Label { Text = "边界图层:", Location = new Point(10, 26), Width = 62 };
            _txtBoundaryLayer = new TextBox
            {
                Location = new Point(74, 22),
                Width = 136,
                Text = ProjectSyncService.LoadBoundaryLayer()
            };

            Button btnPickLayer = new Button { Text = "吸管拾取", Location = new Point(214, 21), Width = 78, Height = 26 };
            btnPickLayer.Click += delegate
            {
                ProjectSyncService.SaveBoundaryLayer(GetBoundaryLayer());
                ProjectSyncService.RunDocCommand(GetActiveDoc(), "XYSP_PICKLAYER");
            };

            _btnToggleBoundaryVis = new Button { Text = "边界:显示中", Location = new Point(298, 21), Width = 98, Height = 26 };
            _btnToggleBoundaryVis.Click += delegate
            {
                Document d = GetActiveDoc();
                if (d == null) return;
                string lyr = GetBoundaryLayer();
                ProjectSyncService.SaveBoundaryLayer(lyr);
                bool vis = ProjectSyncService.ToggleLayerVisibility(d, lyr, true);
                RefreshLayerStateButtons();
                SetSyncTip(vis ? "空间边界层已显示" : "空间边界层已隐藏");
            };

            _btnToggleBoundaryPlot = new Button { Text = "边界:禁打印", Location = new Point(402, 21), Width = 100, Height = 26 };
            _btnToggleBoundaryPlot.Click += delegate
            {
                Document d = GetActiveDoc();
                if (d == null) return;
                string lyr = GetBoundaryLayer();
                ProjectSyncService.SaveBoundaryLayer(lyr);
                bool plot = ProjectSyncService.ToggleLayerPlottable(d, lyr);
                RefreshLayerStateButtons();
                SetSyncTip(plot ? "空间边界层已设为【允许打印】" : "空间边界层已设为【禁止打印】");
            };

            Label lblGray = new Label { Text = "250灰字:", Location = new Point(10, 58), Width = 62 };
            Label lblGrayDesc = new Label
            {
                Text = "XY_空间深化信息 (立面/大样灰字)",
                Location = new Point(74, 58),
                Width = 218,
                ForeColor = WinColor.FromArgb(100, 116, 139)
            };

            _btnToggleGrayVis = new Button { Text = "灰字:显示中", Location = new Point(298, 53), Width = 98, Height = 26 };
            _btnToggleGrayVis.Click += delegate
            {
                Document d = GetActiveDoc();
                if (d == null) return;
                bool vis = ProjectSyncService.ToggleLayerVisibility(d, ProjectSyncService.DEFAULT_DETAIL_LAYER, true);
                RefreshLayerStateButtons();
                SetSyncTip(vis ? "250灰字（立面/大样明细）已显示" : "250灰字已隐藏（图面仅保留黄色空间名与面积）");
            };

            _btnToggleGrayPlot = new Button { Text = "灰字:禁打印", Location = new Point(402, 53), Width = 100, Height = 26 };
            _btnToggleGrayPlot.Click += delegate
            {
                Document d = GetActiveDoc();
                if (d == null) return;
                bool plot = ProjectSyncService.ToggleLayerPlottable(d, ProjectSyncService.DEFAULT_DETAIL_LAYER);
                RefreshLayerStateButtons();
                SetSyncTip(plot ? "250灰字已设为【允许打印】" : "250灰字已设为【禁止打印（推荐）】");
            };

            grpLayer.Controls.AddRange(new Control[]
            {
                lblLyr, _txtBoundaryLayer, btnPickLayer, _btnToggleBoundaryVis, _btnToggleBoundaryPlot,
                lblGray, lblGrayDesc, _btnToggleGrayVis, _btnToggleGrayPlot
            });

            // 2. 当前联动状态条 + 展开/收起列表按钮
            _pnlModeBanner = new Panel
            {
                Location = new Point(14, 140),
                Size = new Size(404, 34),
                BackColor = WinColor.FromArgb(239, 246, 255),
                BorderStyle = BorderStyle.FixedSingle
            };

            _lblModeStatus = new Label
            {
                Text = "新增模式：选好空间名后点击【连续点选房间插块】",
                Location = new Point(8, 8),
                Width = 310,
                Height = 18,
                ForeColor = WinColor.FromArgb(30, 64, 175),
                Font = new System.Drawing.Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold)
            };

            _btnModeAction = new Button
            {
                Text = "退出编辑",
                Location = new Point(322, 4),
                Width = 76,
                Height = 24,
                Visible = false
            };
            _btnModeAction.Click += OnModeActionClick;
            _pnlModeBanner.Controls.AddRange(new Control[] { _lblModeStatus, _btnModeAction });

            _btnToggleList = new Button
            {
                Text = "收起清单 ◀",
                Location = new Point(424, 140),
                Width = 102,
                Height = 34
            };
            _btnToggleList.Click += OnToggleSpaceList;

            // 3. 中部：空间名称 + 快捷胶囊 + 立面复杂度 + 大样数量 + 标记大小
            GroupBox grpSpace = new GroupBox
            {
                Text = "2. 空间属性块配置（图面选中块后修改即刻同步更新）",
                Location = new Point(14, 180),
                Size = new Size(512, 308)
            };

            Label lblName = new Label { Text = "空间名称:", Location = new Point(12, 28), Width = 66 };
            _cmbSpaceName = new ComboBox
            {
                Location = new Point(80, 24),
                Width = 128,
                DropDownStyle = ComboBoxStyle.DropDown
            };
            _cmbSpaceName.SelectedIndexChanged += delegate
            {
                if (_suppressPresetFill) return;
                OnSpaceNamePickedOrApplied(true);
            };
            _cmbSpaceName.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    OnSpaceNamePickedOrApplied(false);
                }
            };
            _cmbSpaceName.Leave += delegate
            {
                if (_editingTagIds.Count == 1 && !_suppressSyncBack)
                {
                    FlushEditToSelectedSingleTag();
                }
            };

            Button btnApplyName = new Button { Text = "改名", Location = new Point(212, 23), Width = 46, Height = 25 };
            btnApplyName.Click += delegate { OnSpaceNamePickedOrApplied(false); };

            Button btnReadExisting = new Button { Text = "点选块读取", Location = new Point(264, 23), Width = 114, Height = 25 };
            btnReadExisting.Click += delegate { ProjectSyncService.RunDocCommand(GetActiveDoc(), "XYSP_READTAG"); };

            Button btnResetPreset = new Button { Text = "恢复名称推荐值", Location = new Point(384, 23), Width = 120, Height = 25 };
            btnResetPreset.Click += delegate
            {
                ApplyPresetFromName(_cmbSpaceName.Text);
                ScheduleLiveSyncIfSingleEditing();
            };

            // 常用空间一键快捷胶囊容器（随工装/家装模式动态切换）
            _pnlQuickPills = new Panel
            {
                Location = new Point(10, 54),
                Size = new Size(496, 28)
            };
            grpSpace.Controls.Add(_pnlQuickPills);

            Label lblElev = new Label { Text = "立面数量:", Location = new Point(12, 92), Width = 66 };
            Label lblC = new Label { Text = "复杂造型面", Location = new Point(80, 92), Width = 68, ForeColor = WinColor.FromArgb(180, 83, 9) };
            _numComplex = CreateStepper(150, 88, 12, 1);
            Label lblS = new Label { Text = "常规简单面", Location = new Point(206, 92), Width = 68 };
            _numSimple = CreateStepper(276, 88, 12, 3);

            _chkAutoPreset = new CheckBox
            {
                Text = "切名称自动套用推荐参数",
                Location = new Point(332, 90),
                Width = 174,
                Height = 22,
                Checked = true
            };

            // 快捷立面预设胶囊
            int px = 80;
            object[][] elevPresets = new object[][]
            {
                new object[] { "1复3简", 1, 3 },
                new object[] { "2复2简", 2, 2 },
                new object[] { "4面全复", 4, 0 },
                new object[] { "4面全简", 0, 4 },
                new object[] { "仅1复面", 1, 0 },
                new object[] { "免立面", 0, 0 }
            };
            foreach (object[] ep in elevPresets)
            {
                string txt = (string)ep[0];
                int ec = (int)ep[1];
                int es = (int)ep[2];
                Button b = new Button { Text = txt, Location = new Point(px, 119), Width = 66, Height = 24 };
                b.Click += delegate
                {
                    _suppressSyncBack = true;
                    _numComplex.Value = ec;
                    _numSimple.Value = es;
                    _suppressSyncBack = false;
                    UpdateEstimateLabel();
                    ScheduleLiveSyncIfSingleEditing();
                };
                grpSpace.Controls.Add(b);
                px += 71;
            }

            Label lblDet = new Label { Text = "大样数量:", Location = new Point(12, 156), Width = 66 };
            Label lblDetTip = new Label { Text = "(按数量拆为独立大样任务，0 表示不出该类大样)", Location = new Point(80, 156), Width = 330, ForeColor = WinColor.Gray };
            Button btnClearDet = new Button { Text = "清空大样", Location = new Point(428, 151), Width = 76, Height = 24 };
            btnClearDet.Click += delegate
            {
                _suppressSyncBack = true;
                _numCeiling.Value = 0; _numFloor.Value = 0; _numWall.Value = 0; _numCabinet.Value = 0; _numDoor.Value = 0;
                _suppressSyncBack = false;
                UpdateEstimateLabel();
                ScheduleLiveSyncIfSingleEditing();
            };

            grpSpace.Controls.Add(new Label { Text = "天花", Location = new Point(80, 186), Width = 34 });
            _numCeiling = CreateStepper(116, 182, 10, 0);
            grpSpace.Controls.Add(new Label { Text = "地面", Location = new Point(182, 186), Width = 34 });
            _numFloor = CreateStepper(218, 182, 10, 0);
            grpSpace.Controls.Add(new Label { Text = "墙身", Location = new Point(284, 186), Width = 34 });
            _numWall = CreateStepper(320, 182, 10, 0);

            grpSpace.Controls.Add(new Label { Text = "固定柜", Location = new Point(66, 220), Width = 48 });
            _numCabinet = CreateStepper(116, 216, 10, 0);
            grpSpace.Controls.Add(new Label { Text = "门套", Location = new Point(182, 220), Width = 34 });
            _numDoor = CreateStepper(218, 216, 10, 0);

            _lblEstimate = new Label
            {
                Location = new Point(276, 220),
                Width = 230,
                ForeColor = WinColor.FromArgb(29, 78, 216),
                Font = new System.Drawing.Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold)
            };

            // 标记大小调节行（支持倍比手调、预设按钮及全图统一样式大小）
            Label lblScale = new Label { Text = "标记大小:", Location = new Point(12, 248), Width = 66 };
            _numTagScale = new NumericUpDown
            {
                Location = new Point(80, 244),
                Width = 56,
                Minimum = 0.20M,
                Maximum = 10.00M,
                DecimalPlaces = 2,
                Increment = 0.10M,
                Value = (decimal)ProjectSyncService.LoadTagScale()
            };
            _numTagScale.ValueChanged += delegate
            {
                ProjectSyncService.SaveTagScale((double)_numTagScale.Value);
                if (!_suppressSyncBack) ScheduleLiveSyncIfSingleEditing();
            };

            double[] sizePresets = new double[] { 0.5, 0.8, 1.0, 1.5, 2.0 };
            int sx = 142;
            foreach (double sp in sizePresets)
            {
                double capturedScale = sp;
                Button bScale = new Button
                {
                    Text = capturedScale.ToString("0.0") + "x",
                    Location = new Point(sx, 243),
                    Width = 42,
                    Height = 24
                };
                bScale.Click += delegate
                {
                    _numTagScale.Value = (decimal)capturedScale;
                };
                grpSpace.Controls.Add(bScale);
                sx += 45;
            }

            Button btnResizeAll = new Button
            {
                Text = "全图统一大小/样式",
                Location = new Point(372, 243),
                Width = 132,
                Height = 25
            };
            btnResizeAll.Click += delegate
            {
                Document d = GetActiveDoc();
                if (d == null) return;
                double s = (double)_numTagScale.Value;
                int n = ProjectSyncService.ResizeAndUpgradeAllTagsInCurrentSpace(d, s);
                SetSyncTip(string.Format("已将全图 {0} 个空间标记统一样式并缩放为 {1:0.0#}x。", n, s));
                SyncFromDocumentState();
            };

            _lblSyncTip = new Label
            {
                Text = "提示：面板开着也能随时缩放画线；点击图面上的空间块可直接在左侧实时改名改大小。",
                Location = new Point(12, 279),
                Width = 492,
                ForeColor = WinColor.FromArgb(100, 116, 139)
            };

            grpSpace.Controls.AddRange(new Control[]
            {
                lblName, _cmbSpaceName, btnApplyName, btnReadExisting, btnResetPreset,
                lblElev, lblC, _numComplex, lblS, _numSimple, _chkAutoPreset,
                lblDet, lblDetTip, btnClearDet,
                _numCeiling, _numFloor, _numWall, _numCabinet, _numDoor, _lblEstimate,
                lblScale, _numTagScale, btnResizeAll, _lblSyncTip
            });

            // 4. 底部核心动作按钮
            Button btnPickInsert = new Button
            {
                Text = "连续点选房间插块",
                Location = new Point(14, 496),
                Width = 166,
                Height = 42,
                BackColor = WinColor.FromArgb(29, 78, 216),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnPickInsert.Click += delegate
            {
                ProjectSyncService.SaveBoundaryLayer(GetBoundaryLayer());
                ProjectSyncService.RunDocCommand(GetActiveDoc(), "XYSP_PICKROOM");
            };

            Button btnPolyInsert = new Button { Text = "选闭合线批量插块", Location = new Point(186, 496), Width = 122, Height = 42 };
            btnPolyInsert.Click += delegate
            {
                ProjectSyncService.SaveBoundaryLayer(GetBoundaryLayer());
                ProjectSyncService.RunDocCommand(GetActiveDoc(), "XYSP_PICKPOLY");
            };

            Button btnBrush = new Button { Text = "格式刷更新已有块", Location = new Point(314, 496), Width = 114, Height = 42 };
            btnBrush.Click += OnBrushButtonClick;

            Button btnPush = new Button
            {
                Text = "推送并打开工作台",
                Location = new Point(420, 496),
                Width = 108,
                Height = 42,
                BackColor = WinColor.FromArgb(5, 150, 105),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnPush.Click += delegate
            {
                ProjectSyncService.SaveBoundaryLayer(GetBoundaryLayer());
                ProjectSyncService.RunDocCommand(GetActiveDoc(), "XYSP_PUSH");
            };

            btnPickInsert.Width = 152;
            btnPolyInsert.Location = new Point(172, 496);
            btnPolyInsert.Width = 122;
            btnBrush.Location = new Point(300, 496);
            btnBrush.Width = 114;

            _pnlLeft.Controls.AddRange(new Control[]
            {
                lblProjectMode, _btnModeCommercial, _btnModeResidential,
                grpLayer, _pnlModeBanner, _btnToggleList, grpSpace,
                btnPickInsert, btnPolyInsert, btnBrush, btnPush
            });

            // 右侧：本图已标记空间实时总览与行内编辑表
            _pnlRight = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(4, 8, 12, 10),
                BackColor = WinColor.FromArgb(248, 250, 252)
            };

            Panel rightTop = new Panel { Dock = DockStyle.Top, Height = 34 };
            _lblListSummary = new Label
            {
                Text = "本图已标记空间 (0 个 | 0.0㎡)",
                Location = new Point(4, 8),
                Width = 240,
                Font = new System.Drawing.Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                ForeColor = WinColor.FromArgb(15, 23, 42)
            };

            Button btnRefreshList = new Button { Text = "刷新", Width = 54, Height = 26, Dock = DockStyle.Right };
            btnRefreshList.Click += delegate { SyncFromDocumentState(); };

            Button btnZoomRow = new Button { Text = "定位", Width = 54, Height = 26, Dock = DockStyle.Right };
            btnZoomRow.Click += delegate { ZoomSelectedGridRow(); };

            Button btnDeleteRow = new Button { Text = "删块", Width = 54, Height = 26, Dock = DockStyle.Right, ForeColor = WinColor.FromArgb(185, 28, 28) };
            btnDeleteRow.Click += delegate { DeleteSelectedGridRows(); };

            rightTop.Controls.Add(_lblListSummary);
            rightTop.Controls.Add(btnDeleteRow);
            rightTop.Controls.Add(btnZoomRow);
            rightTop.Controls.Add(btnRefreshList);

            _gridSpaces = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = WinColor.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "空间名称", FillWeight = 24 });
            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "㎡", FillWeight = 13, ReadOnly = true });
            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "复", FillWeight = 8 });
            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "简", FillWeight = 8 });
            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "天", FillWeight = 7 });
            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "地", FillWeight = 7 });
            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "墙", FillWeight = 7 });
            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "柜", FillWeight = 7 });
            _gridSpaces.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "门", FillWeight = 7 });

            _gridSpaces.SelectionChanged += OnGridSelectionChanged;
            _gridSpaces.CellDoubleClick += delegate { ZoomSelectedGridRow(); };
            _gridSpaces.CellValueChanged += OnGridCellValueChanged;
            _gridSpaces.CurrentCellDirtyStateChanged += delegate
            {
                if (_gridSpaces.IsCurrentCellDirty && !_gridSpaces.IsCurrentCellInEditMode)
                {
                    _gridSpaces.CommitEdit(DataGridViewDataErrorContexts.Commit);
                }
            };
            _gridSpaces.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete && !_gridSpaces.IsCurrentCellInEditMode)
                {
                    e.Handled = true;
                    DeleteSelectedGridRows();
                }
            };

            Label lblRightFoot = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 24,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "橙色底=重名提醒；表格直接改名改数实时写回图纸，双击行自动缩放定位。",
                ForeColor = WinColor.FromArgb(100, 116, 139)
            };

            _pnlRight.Controls.Add(_gridSpaces);
            _pnlRight.Controls.Add(rightTop);
            _pnlRight.Controls.Add(lblRightFoot);

            this.Controls.Add(_pnlRight);
            this.Controls.Add(_pnlLeft);
        }

        private NumericUpDown CreateStepper(int x, int y, int max, int initVal)
        {
            NumericUpDown num = new NumericUpDown
            {
                Location = new Point(x, y),
                Width = 48,
                Minimum = 0,
                Maximum = max,
                Value = initVal
            };
            num.ValueChanged += delegate
            {
                UpdateEstimateLabel();
                if (!_suppressSyncBack) ScheduleLiveSyncIfSingleEditing();
            };
            return num;
        }

        private void AttachGlobalAndDocEvents()
        {
            DocumentCollection dm = AcadApp.DocumentManager;
            dm.DocumentActivated += OnDocumentActivated;
            dm.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            AttachToDocument(_doc);
        }

        private void DetachAllEvents()
        {
            try
            {
                DocumentCollection dm = AcadApp.DocumentManager;
                dm.DocumentActivated -= OnDocumentActivated;
                dm.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
            }
            catch { }
            DetachFromDocument(_doc);
        }

        private void AttachToDocument(Document doc)
        {
            if (doc == null) return;
            if (_doc != null && _doc != doc)
            {
                DetachFromDocument(_doc);
            }
            _doc = doc;
            try
            {
                doc.ImpliedSelectionChanged -= OnDocSelectionChanged;
                doc.CommandEnded -= OnDocCommandEnded;
                doc.ImpliedSelectionChanged += OnDocSelectionChanged;
                doc.CommandEnded += OnDocCommandEnded;
            }
            catch { }
        }

        private void DetachFromDocument(Document doc)
        {
            if (doc == null) return;
            try
            {
                doc.ImpliedSelectionChanged -= OnDocSelectionChanged;
                doc.CommandEnded -= OnDocCommandEnded;
            }
            catch { }
        }

        private void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            if (this.IsDisposed) return;
            AttachToDocument(e.Document);
            _editingTagIds.Clear();
            SyncFromDocumentState();
        }

        private void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            if (e.Document == _doc)
            {
                DetachFromDocument(_doc);
                _doc = null;
                _editingTagIds.Clear();
                RefreshGridFromTags(new List<ExtractedSpaceTag>());
                UpdateModeBanner();
            }
        }

        private void OnDocSelectionChanged(object sender, EventArgs e)
        {
            if (this.IsDisposed || _suppressSyncBack) return;
            SyncSelectionFromCad();
        }

        private void OnDocCommandEnded(object sender, CommandEventArgs e)
        {
            if (this.IsDisposed) return;
            _cmdRefreshTimer.Stop();
            _cmdRefreshTimer.Start();
        }

        private void OnExternalDrawingChanged(Document doc)
        {
            if (doc != null && doc != _doc) AttachToDocument(doc);
            SyncFromDocumentState();
        }

        private Document GetActiveDoc()
        {
            return _doc ?? AcadApp.DocumentManager.MdiActiveDocument;
        }

        public string GetBoundaryLayer()
        {
            string lyr = (_txtBoundaryLayer.Text ?? "").Trim();
            return string.IsNullOrEmpty(lyr) ? ProjectSyncService.DEFAULT_BOUNDARY_LAYER : lyr;
        }

        public void SetBoundaryLayerText(string layer)
        {
            if (this.IsDisposed || string.IsNullOrEmpty(layer)) return;
            _txtBoundaryLayer.Text = layer;
        }

        public void SetSpaceNameFromCommand(string spaceName)
        {
            if (this.IsDisposed || string.IsNullOrEmpty(spaceName)) return;
            _suppressPresetFill = true;
            _cmbSpaceName.Text = spaceName;
            _suppressPresetFill = false;
            if (_chkAutoPreset.Checked)
            {
                ApplyPresetFromName(spaceName);
            }
        }

        public SpaceConfigData CollectConfigCopy()
        {
            return CollectConfig();
        }

        private void SetPickingVisualState(bool picking)
        {
            _isPickingLoop = picking;
            UpdateModeBanner();
            if (picking)
            {
                SetSyncTip("连续插块中：点左侧快捷空间名可立刻切下一个空间，右键或ESC结束。");
            }
        }

        public void ShowPushedStatus(int pushedCount, int draftId)
        {
            SetSyncTip(string.Format("已一键推送 {0} 个空间（草稿 #{1}）并打开 Web 工作台！", pushedCount, draftId));
        }

        private void SetSyncTip(string text)
        {
            if (_lblSyncTip != null) _lblSyncTip.Text = text;
        }

        public void SyncFromDocumentState()
        {
            Document d = GetActiveDoc();
            RefreshLayerStateButtons();
            if (d == null)
            {
                RefreshGridFromTags(new List<ExtractedSpaceTag>());
                _editingTagIds.Clear();
                UpdateModeBanner();
                return;
            }
            List<ExtractedSpaceTag> tags = ProjectSyncService.GetAllSpaceTagsInCurrentSpace(d);
            RefreshGridFromTags(tags);
            SyncSelectionFromCad();
        }

        private void RefreshLayerStateButtons()
        {
            Document d = GetActiveDoc();
            if (d == null || _btnToggleBoundaryVis == null) return;
            bool bVis, bPlot, gVis, gPlot;
            ProjectSyncService.GetLayerStates(d, GetBoundaryLayer(), out bVis, out bPlot, out gVis, out gPlot);
            _btnToggleBoundaryVis.Text = bVis ? "边界:显示中" : "边界:已隐藏";
            _btnToggleBoundaryPlot.Text = bPlot ? "边界:可打印" : "边界:禁打印";
            _btnToggleGrayVis.Text = gVis ? "灰字:显示中" : "灰字:已隐藏";
            _btnToggleGrayVis.BackColor = gVis ? WinColor.FromArgb(241, 245, 249) : WinColor.FromArgb(254, 243, 199);
            _btnToggleGrayPlot.Text = gPlot ? "灰字:可打印" : "灰字:禁打印";
            _btnToggleGrayPlot.BackColor = gPlot ? WinColor.FromArgb(254, 226, 226) : WinColor.FromArgb(236, 253, 245);
        }

        private void SyncSelectionFromCad(bool updateGridHighlight = true)
        {
            Document d = GetActiveDoc();
            if (d == null) return;
            List<ExtractedSpaceTag> sel = ProjectSyncService.ReadSelectedSpaceTags(d);
            _editingTagIds.Clear();
            foreach (ExtractedSpaceTag st in sel) _editingTagIds.Add(st.TagId);

            if (sel.Count == 1)
            {
                LoadTagIntoEditor(sel[0]);
            }
            UpdateModeBanner(sel.Count == 1 ? sel[0] : null);
            if (updateGridHighlight)
            {
                HighlightGridRowsBySelectedIds();
            }
        }

        private void LoadTagIntoEditor(ExtractedSpaceTag td)
        {
            _suppressSyncBack = true;
            _suppressPresetFill = true;
            try
            {
                _cmbSpaceName.Text = td.Name;
                _numComplex.Value = Math.Min(_numComplex.Maximum, td.ElevComplex);
                _numSimple.Value = Math.Min(_numSimple.Maximum, td.ElevSimple);
                _numCeiling.Value = Math.Min(_numCeiling.Maximum, td.DetailCeiling);
                _numFloor.Value = Math.Min(_numFloor.Maximum, td.DetailFloor);
                _numWall.Value = Math.Min(_numWall.Maximum, td.DetailWall);
                _numCabinet.Value = Math.Min(_numCabinet.Maximum, td.DetailCabinet);
                _numDoor.Value = Math.Min(_numDoor.Maximum, td.DetailDoor);
                if (td.TagScale >= 0.2 && td.TagScale <= 10.0)
                {
                    _numTagScale.Value = (decimal)td.TagScale;
                }
                if (!string.IsNullOrEmpty(td.BoundaryLayer)) _txtBoundaryLayer.Text = td.BoundaryLayer;
                UpdateEstimateLabel();
            }
            finally
            {
                _suppressPresetFill = false;
                _suppressSyncBack = false;
            }
        }

        private void UpdateModeBanner(ExtractedSpaceTag singleTag = null)
        {
            if (_isPickingLoop)
            {
                _pnlModeBanner.BackColor = WinColor.FromArgb(224, 242, 254);
                _lblModeStatus.ForeColor = WinColor.FromArgb(3, 105, 161);
                _lblModeStatus.Text = string.Format("正在连续插块：{0}（点图纸房间处放块）", (_cmbSpaceName.Text ?? "").Trim());
                _btnModeAction.Visible = false;
                return;
            }

            if (_editingTagIds.Count == 1)
            {
                string disp = singleTag != null
                    ? string.Format("{0} ({1:F1}㎡)", singleTag.Name, singleTag.Area)
                    : (_cmbSpaceName.Text ?? "");
                _pnlModeBanner.BackColor = WinColor.FromArgb(236, 253, 245);
                _lblModeStatus.ForeColor = WinColor.FromArgb(4, 120, 87);
                _lblModeStatus.Text = string.Format("正在编辑选中块：{0}（修改即同步图面）", disp);
                _btnModeAction.Text = "退出编辑";
                _btnModeAction.Visible = true;
            }
            else if (_editingTagIds.Count > 1)
            {
                _pnlModeBanner.BackColor = WinColor.FromArgb(255, 247, 237);
                _lblModeStatus.ForeColor = WinColor.FromArgb(180, 83, 9);
                _lblModeStatus.Text = string.Format("已框选 {0} 个空间块：可批量覆盖立面与大样", _editingTagIds.Count);
                _btnModeAction.Text = "批量更新";
                _btnModeAction.Visible = true;
            }
            else
            {
                _pnlModeBanner.BackColor = WinColor.FromArgb(239, 246, 255);
                _lblModeStatus.ForeColor = WinColor.FromArgb(30, 64, 175);
                _lblModeStatus.Text = "新增模式：选好空间名后点【连续点选房间插块】";
                _btnModeAction.Visible = false;
            }
        }

        private void OnModeActionClick(object sender, EventArgs e)
        {
            Document d = GetActiveDoc();
            if (d == null) return;
            if (_editingTagIds.Count > 1)
            {
                int n = ProjectSyncService.UpdateMultipleSpaceTagsKeepNames(d, _editingTagIds, CollectConfig());
                SetSyncTip(string.Format("已将当前立面与大样参数批量同步到所选 {0} 个空间块。", n));
                SyncFromDocumentState();
                return;
            }

            try
            {
                d.Editor.SetImpliedSelection(new ObjectId[0]);
            }
            catch { }
            _editingTagIds.Clear();
            UpdateModeBanner();
            HighlightGridRowsBySelectedIds();
        }

        private void OnBrushButtonClick(object sender, EventArgs e)
        {
            Document d = GetActiveDoc();
            if (d == null) return;
            if (_editingTagIds.Count >= 1)
            {
                int n = ProjectSyncService.UpdateMultipleSpaceTagsKeepNames(d, _editingTagIds, CollectConfig());
                SetSyncTip(string.Format("已将当前立面与大样批量刷新到已选 {0} 个块（保留原名称）。", n));
                d.Editor.WriteMessage("\n  ★ " + _lblSyncTip.Text);
                SyncFromDocumentState();
            }
            else
            {
                ProjectSyncService.RunDocCommand(d, "XYSP_BRUSHTAG");
            }
        }

        private void OnToggleSpaceList(object sender, EventArgs e)
        {
            _isListExpanded = !_isListExpanded;
            _pnlRight.Visible = _isListExpanded;
            _btnToggleList.Text = _isListExpanded ? "收起清单 ◀" : "展开清单 ▶";
            this.Width = _isListExpanded ? 1020 : 558;
        }

        private void OnSpaceNamePickedOrApplied(bool allowPreset)
        {
            if (allowPreset && _chkAutoPreset.Checked)
            {
                _suppressSyncBack = true;
                ApplyPresetFromName(_cmbSpaceName.Text);
                _suppressSyncBack = false;
            }
            if (_editingTagIds.Count == 1 && !_suppressSyncBack)
            {
                FlushEditToSelectedSingleTag();
            }
            else
            {
                UpdateModeBanner();
            }
        }

        private void ScheduleLiveSyncIfSingleEditing()
        {
            if (_editingTagIds.Count != 1 || _suppressSyncBack) return;
            _liveSyncTimer.Stop();
            _liveSyncTimer.Start();
        }

        private void FlushEditToSelectedSingleTag()
        {
            if (_editingTagIds.Count != 1 || _suppressSyncBack) return;
            Document d = GetActiveDoc();
            if (d == null) return;
            ObjectId tagId = _editingTagIds[0];
            SpaceConfigData cfg = CollectConfig();
            if (ProjectSyncService.UpdateSpaceTagConfigById(d, tagId, cfg))
            {
                SetSyncTip(string.Format("已实时同步图块：{0}（{1}）", cfg.Name, ProjectSyncService.BuildTagSummaryLine(0, cfg).Replace("0.0㎡ | ", "")));
                List<ExtractedSpaceTag> tags = ProjectSyncService.GetAllSpaceTagsInCurrentSpace(d);
                RefreshGridFromTags(tags);
                foreach (ExtractedSpaceTag t in tags)
                {
                    if (t.TagId == tagId)
                    {
                        UpdateModeBanner(t);
                        break;
                    }
                }
            }
        }

        private void RefreshGridFromTags(List<ExtractedSpaceTag> tags)
        {
            if (_gridSpaces == null || _gridSpaces.IsCurrentCellInEditMode) return;
            _allTags.Clear();
            if (tags != null) _allTags.AddRange(tags);

            Dictionary<string, int> nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            double totalArea = 0;
            foreach (ExtractedSpaceTag t in _allTags)
            {
                totalArea += t.Area;
                string k = (t.Name ?? "").Trim();
                nameCounts[k] = nameCounts.ContainsKey(k) ? (nameCounts[k] + 1) : 1;
            }

            _lblListSummary.Text = string.Format("本图已标记空间 ({0} 个 | {1:F1}㎡)", _allTags.Count, totalArea);

            _suppressGridEvents = true;
            try
            {
                _gridSpaces.Rows.Clear();
                foreach (ExtractedSpaceTag t in _allTags)
                {
                    int idx = _gridSpaces.Rows.Add(
                        t.Name,
                        t.Area.ToString("F1"),
                        t.ElevComplex,
                        t.ElevSimple,
                        t.DetailCeiling,
                        t.DetailFloor,
                        t.DetailWall,
                        t.DetailCabinet,
                        t.DetailDoor
                    );
                    DataGridViewRow row = _gridSpaces.Rows[idx];
                    row.Tag = t.TagId;
                    string k = (t.Name ?? "").Trim();
                    if (nameCounts.ContainsKey(k) && nameCounts[k] > 1)
                    {
                        row.Cells[0].Style.BackColor = WinColor.FromArgb(254, 243, 199);
                        row.Cells[0].ToolTipText = "存在重复空间名称，可直接双击修改或调整命名";
                    }
                }
                HighlightGridRowsBySelectedIds();
            }
            finally
            {
                _suppressGridEvents = false;
            }
        }

        private void HighlightGridRowsBySelectedIds()
        {
            if (_gridSpaces == null || _suppressGridEvents) return;
            _suppressGridEvents = true;
            try
            {
                _gridSpaces.ClearSelection();
                foreach (DataGridViewRow row in _gridSpaces.Rows)
                {
                    if (row.Tag is ObjectId)
                    {
                        ObjectId id = (ObjectId)row.Tag;
                        if (_editingTagIds.Contains(id))
                        {
                            row.Selected = true;
                        }
                    }
                }
            }
            finally
            {
                _suppressGridEvents = false;
            }
        }

        private void OnGridSelectionChanged(object sender, EventArgs e)
        {
            if (_suppressGridEvents) return;
            Document d = GetActiveDoc();
            if (d == null) return;
            List<ObjectId> selectedIds = new List<ObjectId>();
            foreach (DataGridViewRow row in _gridSpaces.SelectedRows)
            {
                if (row.Tag is ObjectId)
                {
                    ObjectId id = (ObjectId)row.Tag;
                    if (!id.IsNull && !id.IsErased) selectedIds.Add(id);
                }
            }
            if (selectedIds.Count == 0) return;

            _suppressSyncBack = true;
            try
            {
                d.Editor.SetImpliedSelection(selectedIds.ToArray());
            }
            catch { }
            finally
            {
                _suppressSyncBack = false;
            }
            SyncSelectionFromCad(false);
        }

        private void OnGridCellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_suppressGridEvents || e.RowIndex < 0 || e.RowIndex >= _gridSpaces.Rows.Count) return;
            Document d = GetActiveDoc();
            if (d == null) return;
            DataGridViewRow row = _gridSpaces.Rows[e.RowIndex];
            if (!(row.Tag is ObjectId)) return;

            ObjectId tagId = (ObjectId)row.Tag;
            string name = Convert.ToString(row.Cells[0].Value ?? "").Trim();
            if (string.IsNullOrEmpty(name)) name = "未命名空间";

            SpaceConfigData cfg = new SpaceConfigData
            {
                Name = name,
                ElevComplex = ParseGridCellInt(row.Cells[2].Value, 0),
                ElevSimple = ParseGridCellInt(row.Cells[3].Value, 0),
                DetailCeiling = ParseGridCellInt(row.Cells[4].Value, 0),
                DetailFloor = ParseGridCellInt(row.Cells[5].Value, 0),
                DetailWall = ParseGridCellInt(row.Cells[6].Value, 0),
                DetailCabinet = ParseGridCellInt(row.Cells[7].Value, 0),
                DetailDoor = ParseGridCellInt(row.Cells[8].Value, 0)
            };

            if (ProjectSyncService.UpdateSpaceTagConfigById(d, tagId, cfg))
            {
                SetSyncTip(string.Format("清单已同步更新图块：{0}", cfg.Name));
                UpdateGridDuplicateHighlights();
                if (_editingTagIds.Count == 1 && _editingTagIds[0] == tagId)
                {
                    SyncSelectionFromCad();
                }
            }
        }

        private void UpdateGridDuplicateHighlights()
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow r in _gridSpaces.Rows)
            {
                string nm = Convert.ToString(r.Cells[0].Value ?? "").Trim();
                counts[nm] = counts.ContainsKey(nm) ? (counts[nm] + 1) : 1;
            }
            foreach (DataGridViewRow r in _gridSpaces.Rows)
            {
                string nm = Convert.ToString(r.Cells[0].Value ?? "").Trim();
                bool dup = counts.ContainsKey(nm) && counts[nm] > 1;
                r.Cells[0].Style.BackColor = dup ? WinColor.FromArgb(254, 243, 199) : WinColor.White;
                r.Cells[0].ToolTipText = dup ? "存在重复空间名称，可直接双击修改" : "";
            }
        }

        private int ParseGridCellInt(object val, int fallback)
        {
            int n;
            if (val != null && int.TryParse(val.ToString().Trim(), out n))
            {
                return Math.Max(0, Math.Min(20, n));
            }
            return fallback;
        }

        private void ZoomSelectedGridRow()
        {
            Document d = GetActiveDoc();
            if (d == null || _gridSpaces.SelectedRows.Count == 0) return;
            DataGridViewRow row = _gridSpaces.SelectedRows[0];
            if (!(row.Tag is ObjectId)) return;
            ObjectId targetId = (ObjectId)row.Tag;
            foreach (ExtractedSpaceTag t in _allTags)
            {
                if (t.TagId == targetId)
                {
                    ProjectSyncService.ZoomAndSelectSpaceTag(d, targetId, t.Position, t.Area);
                    return;
                }
            }
        }

        private void DeleteSelectedGridRows()
        {
            Document d = GetActiveDoc();
            if (d == null || _gridSpaces.SelectedRows.Count == 0) return;
            List<ObjectId> ids = new List<ObjectId>();
            foreach (DataGridViewRow row in _gridSpaces.SelectedRows)
            {
                if (row.Tag is ObjectId) ids.Add((ObjectId)row.Tag);
            }
            if (ids.Count == 0) return;
            int erased = ProjectSyncService.DeleteSpaceTagsByIds(d, ids);
            SetSyncTip(string.Format("已从图面删除 {0} 个空间标记块。", erased));
            SyncFromDocumentState();
        }

        private void ApplyProjectModeUI(string mode, bool applyDefaultSpaceName)
        {
            _projectMode = string.Equals(mode, ProjectSyncService.MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase)
                ? ProjectSyncService.MODE_RESIDENTIAL
                : ProjectSyncService.MODE_COMMERCIAL;
            ProjectSyncService.SaveProjectMode(_projectMode);

            bool isRes = (_projectMode == ProjectSyncService.MODE_RESIDENTIAL);
            _btnModeCommercial.BackColor = isRes ? WinColor.FromArgb(241, 245, 249) : WinColor.FromArgb(29, 78, 216);
            _btnModeCommercial.ForeColor = isRes ? WinColor.FromArgb(51, 65, 85) : WinColor.White;
            _btnModeCommercial.FlatAppearance.BorderColor = isRes ? WinColor.FromArgb(203, 213, 225) : WinColor.FromArgb(29, 78, 216);

            _btnModeResidential.BackColor = isRes ? WinColor.FromArgb(5, 150, 105) : WinColor.FromArgb(241, 245, 249);
            _btnModeResidential.ForeColor = isRes ? WinColor.White : WinColor.FromArgb(51, 65, 85);
            _btnModeResidential.FlatAppearance.BorderColor = isRes ? WinColor.FromArgb(5, 150, 105) : WinColor.FromArgb(203, 213, 225);

            // 更新空间名称下拉列表
            string prevText = _cmbSpaceName.Text;
            SpacePresetSpec[] modePresets = ProjectSyncService.GetPresetsForMode(_projectMode);
            _suppressPresetFill = true;
            _cmbSpaceName.Items.Clear();
            foreach (SpacePresetSpec sp in modePresets)
            {
                _cmbSpaceName.Items.Add(sp.DisplayName);
            }
            if (applyDefaultSpaceName && modePresets.Length > 0)
            {
                _cmbSpaceName.Text = modePresets[0].DisplayName;
            }
            else
            {
                _cmbSpaceName.Text = prevText;
            }
            _suppressPresetFill = false;

            // 重建快捷空间名胶囊
            _pnlQuickPills.SuspendLayout();
            _pnlQuickPills.Controls.Clear();
            string[] quickSpaces = ProjectSyncService.GetQuickSpacesForMode(_projectMode);
            int qx = 2;
            foreach (string qName in quickSpaces)
            {
                string capturedName = qName;
                int bw = capturedName.Length >= 4 ? 62 : (capturedName.Length == 3 ? 50 : 40);
                if (qx + bw > 494) bw = Math.Max(34, 494 - qx);
                if (bw < 32) break;
                Button btnQuick = new Button
                {
                    Text = capturedName,
                    Location = new Point(qx, 2),
                    Width = bw,
                    Height = 24,
                    BackColor = WinColor.FromArgb(241, 245, 249),
                    FlatStyle = FlatStyle.Flat
                };
                btnQuick.FlatAppearance.BorderColor = WinColor.FromArgb(203, 213, 225);
                btnQuick.Click += delegate
                {
                    _suppressPresetFill = true;
                    _cmbSpaceName.Text = capturedName;
                    _suppressPresetFill = false;
                    OnSpaceNamePickedOrApplied(_chkAutoPreset.Checked);
                    if (_isPickingLoop)
                    {
                        Document d = GetActiveDoc();
                        if (d != null)
                        {
                            d.Editor.WriteMessage(string.Format("\n  → 已切换待插空间为：【{0}】", capturedName));
                            ProjectSyncService.FocusCadView(d);
                        }
                    }
                };
                _pnlQuickPills.Controls.Add(btnQuick);
                qx += bw + 3;
            }
            _pnlQuickPills.ResumeLayout();

            if (applyDefaultSpaceName)
            {
                ApplyPresetFromName(_cmbSpaceName.Text);
                UpdateModeBanner();
            }
            SetSyncTip(isRes
                ? "已切换【家装模式】：预设偏客厅/卧室/厨卫/衣帽间，按私宅面积分档。"
                : "已切换【工装模式】：预设偏大堂/办公/会议/水吧/公卫/门头，含吊顶门表大样。");
        }

        private void ApplyPresetFromName(string spaceName)
        {
            SpacePresetSpec p = ProjectSyncService.InferPresetByName(spaceName, _projectMode);
            _numComplex.Value = Math.Min(_numComplex.Maximum, p.ElevComplex);
            _numSimple.Value = Math.Min(_numSimple.Maximum, p.ElevSimple);
            _numCeiling.Value = Math.Min(_numCeiling.Maximum, p.Ceiling);
            _numFloor.Value = Math.Min(_numFloor.Maximum, p.Floor);
            _numWall.Value = Math.Min(_numWall.Maximum, p.Wall);
            _numCabinet.Value = Math.Min(_numCabinet.Maximum, p.Cabinet);
            _numDoor.Value = Math.Min(_numDoor.Maximum, p.Door);
            UpdateEstimateLabel();
        }

        private void UpdateEstimateLabel()
        {
            int c = (int)_numComplex.Value;
            int s = (int)_numSimple.Value;
            int dc = (int)_numCeiling.Value;
            int df = (int)_numFloor.Value;
            int dw = (int)_numWall.Value;
            int dcb = (int)_numCabinet.Value;
            int dd = (int)_numDoor.Value;

            double w = c * 2.0 + s * 0.6 + dc * 1.0 + df * 1.0 + dw * 1.5 + dcb * 2.0 + dd * 1.0;
            int elevTasks = (c + s == 0) ? 0 : ((c <= 1 && c + s <= 4) ? 1 : (c + (s > 0 ? 1 : 0)));
            int totalTasks = elevTasks + dc + df + dw + dcb + dd;
            string modeTag = _projectMode == ProjectSyncService.MODE_RESIDENTIAL ? "家装" : "工装";
            _lblEstimate.Text = string.Format("预估工作量：{0:F1} 分（{1}约 {2} 项）", w, modeTag, totalTasks);
        }

        private SpaceConfigData CollectConfig()
        {
            string sName = (_cmbSpaceName.Text ?? "").Trim();
            if (string.IsNullOrEmpty(sName)) sName = "未命名空间";
            return new SpaceConfigData
            {
                Name = sName,
                ElevComplex = (int)_numComplex.Value,
                ElevSimple = (int)_numSimple.Value,
                DetailCeiling = (int)_numCeiling.Value,
                DetailFloor = (int)_numFloor.Value,
                DetailWall = (int)_numWall.Value,
                DetailCabinet = (int)_numCabinet.Value,
                DetailDoor = (int)_numDoor.Value,
                TagScale = (double)_numTagScale.Value
            };
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            DetachAllEvents();
            if (_liveSyncTimer != null)
            {
                _liveSyncTimer.Stop();
                _liveSyncTimer.Dispose();
                _liveSyncTimer = null;
            }
            if (_cmdRefreshTimer != null)
            {
                _cmdRefreshTimer.Stop();
                _cmdRefreshTimer.Dispose();
                _cmdRefreshTimer = null;
            }
            if (_instance == this) _instance = null;
            base.OnFormClosing(e);
        }
    }

    public class ProjectSyncPreviewForm : Form
    {
        private readonly Document _doc;
        private readonly string _dwgFile;
        private readonly List<SpaceDraftItem> _spaces;
        private TextBox _txtServer;
        private TextBox _txtCadKey;
        private TextBox _txtCode;
        private TextBox _txtName;
        private ComboBox _cmbMode;
        private DataGridView _grid;
        private Label _lblStats;

        public ProjectSyncPreviewForm(Document doc, string code, string name, string dwgFile, List<SpaceDraftItem> spaces)
        {
            _doc = doc;
            _dwgFile = dwgFile;
            _spaces = spaces ?? new List<SpaceDraftItem>();
            InitializeUI(code, name);
            BindGrid();
        }

        private void InitializeUI(string code, string name)
        {
            string pendingTag = ProjectSyncService.HasPendingNextDll() ? " [检测到新版待重启CAD生效]" : "";
            this.Text = "XY工具箱 → 推送项目与空间到工作台 (工装/家装同步版)" + pendingTag;
            this.Size = new Size(980, 580);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new System.Drawing.Font("Microsoft YaHei UI", 9F);

            Panel topPanel = new Panel { Dock = DockStyle.Top, Height = 108, Padding = new Padding(12), BackColor = WinColor.FromArgb(248, 250, 252) };

            Label l1 = new Label { Text = "工作台地址:", Location = new Point(14, 15), Width = 78 };
            _txtServer = new TextBox { Location = new Point(95, 12), Width = 240, Text = ProjectSyncService.LoadServerUrl() };

            Label l2 = new Label { Text = "项目编号:", Location = new Point(350, 15), Width = 66 };
            _txtCode = new TextBox { Location = new Point(420, 12), Width = 148, Text = code };

            Label lMode = new Label { Text = "业态模式:", Location = new Point(582, 15), Width = 64 };
            _cmbMode = new ComboBox
            {
                Location = new Point(648, 12),
                Width = 152,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbMode.Items.AddRange(new object[] { "工装模式（办公/商业）", "家装模式（私宅/住宅）" });
            bool isInitRes = ProjectSyncService.LoadProjectMode() == ProjectSyncService.MODE_RESIDENTIAL;
            _cmbMode.SelectedIndex = isInitRes ? 1 : 0;
            _cmbMode.SelectedIndexChanged += delegate
            {
                string mode = GetSelectedProjectMode();
                ProjectSyncService.SaveProjectMode(mode);
            };

            Button btnReapplyMode = new Button
            {
                Text = "按模式重算推荐值",
                Location = new Point(808, 11),
                Width = 128,
                Height = 25
            };
            btnReapplyMode.Click += OnReapplyModeToDraft;

            Label l3 = new Label { Text = "项目名称:", Location = new Point(14, 48), Width = 78 };
            _txtName = new TextBox { Location = new Point(95, 45), Width = 335, Text = name };

            Label lKey = new Label { Text = "推送密钥(选填):", Location = new Point(445, 48), Width = 96 };
            _txtCadKey = new TextBox { Location = new Point(544, 45), Width = 148, Text = ProjectSyncService.LoadCadKey() };

            Label lModeHint = new Label
            {
                Text = "公网穿透如配了密钥请在此填入",
                Location = new Point(702, 48),
                Width = 240,
                ForeColor = WinColor.FromArgb(71, 85, 105)
            };

            Label lTip = new Label
            {
                Text = "提示：可直接行内修改复杂面/简单面及各大样数量（天/地/墙/柜/门）；未打块空间已按当前模式自动预填推荐值。",
                Location = new Point(14, 78),
                Width = 930,
                ForeColor = WinColor.FromArgb(71, 85, 105)
            };

            topPanel.Controls.AddRange(new Control[] { l1, _txtServer, l2, _txtCode, lMode, _cmbMode, btnReapplyMode, l3, _txtName, lKey, _txtCadKey, lModeHint, lTip });

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = true,
                AllowUserToDeleteRows = true,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = WinColor.White
            };

            DataGridViewCheckBoxColumn colSel = new DataGridViewCheckBoxColumn { HeaderText = "纳入", FillWeight = 7 };
            DataGridViewTextBoxColumn colName = new DataGridViewTextBoxColumn { HeaderText = "空间名称", FillWeight = 20 };
            DataGridViewTextBoxColumn colArea = new DataGridViewTextBoxColumn { HeaderText = "面积(㎡)", FillWeight = 10 };
            DataGridViewTextBoxColumn colComplex = new DataGridViewTextBoxColumn { HeaderText = "复杂面", FillWeight = 7 };
            DataGridViewTextBoxColumn colSimple = new DataGridViewTextBoxColumn { HeaderText = "简单面", FillWeight = 7 };
            DataGridViewTextBoxColumn colCeil = new DataGridViewTextBoxColumn { HeaderText = "天", FillWeight = 5 };
            DataGridViewTextBoxColumn colFloor = new DataGridViewTextBoxColumn { HeaderText = "地", FillWeight = 5 };
            DataGridViewTextBoxColumn colWall = new DataGridViewTextBoxColumn { HeaderText = "墙", FillWeight = 5 };
            DataGridViewTextBoxColumn colCab = new DataGridViewTextBoxColumn { HeaderText = "柜", FillWeight = 5 };
            DataGridViewTextBoxColumn colDoor = new DataGridViewTextBoxColumn { HeaderText = "门", FillWeight = 5 };
            DataGridViewComboBoxColumn colScale = new DataGridViewComboBoxColumn { HeaderText = "规模", FillWeight = 10 };
            colScale.Items.AddRange(new object[] { "small", "medium", "large" });
            DataGridViewTextBoxColumn colSrc = new DataGridViewTextBoxColumn { HeaderText = "识别方式", FillWeight = 14, ReadOnly = true };

            _grid.Columns.AddRange(new DataGridViewColumn[]
            {
                colSel, colName, colArea, colComplex, colSimple,
                colCeil, colFloor, colWall, colCab, colDoor,
                colScale, colSrc
            });
            _grid.CellValueChanged += delegate { UpdateStatsLabel(); };
            _grid.CurrentCellDirtyStateChanged += delegate
            {
                if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };

            Panel bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(12, 10, 12, 10), BackColor = WinColor.FromArgb(248, 250, 252) };

            Panel rightBtnPanel = new Panel { Dock = DockStyle.Right, Width = 266 };
            Button btnSendOnly = new Button { Text = "仅推送草稿", Location = new Point(4, 2), Width = 100, Height = 32 };
            btnSendOnly.Click += delegate { SendToWorkbench(false); };

            Button btnSendOpen = new Button
            {
                Text = "发送到工作台并打开",
                Location = new Point(112, 2),
                Width = 150,
                Height = 32,
                BackColor = WinColor.FromArgb(29, 78, 216),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnSendOpen.Click += delegate { SendToWorkbench(true); };
            rightBtnPanel.Controls.AddRange(new Control[] { btnSendOnly, btnSendOpen });

            Panel leftBottomPanel = new Panel { Dock = DockStyle.Fill };
            Button btnPickMore = new Button { Text = "+ 回图点选补充房间", Location = new Point(0, 2), Width = 148, Height = 32 };
            btnPickMore.Click += OnPickMoreRooms;

            Button btnSelectAll = new Button { Text = "全选/反选", Location = new Point(156, 2), Width = 86, Height = 32 };
            btnSelectAll.Click += delegate
            {
                bool anyUnchecked = false;
                foreach (DataGridViewRow r in _grid.Rows)
                {
                    if (r.IsNewRow) continue;
                    if (!Convert.ToBoolean(r.Cells[0].Value)) { anyUnchecked = true; break; }
                }
                foreach (DataGridViewRow r in _grid.Rows)
                {
                    if (!r.IsNewRow) r.Cells[0].Value = anyUnchecked;
                }
                UpdateStatsLabel();
            };

            _lblStats = new Label
            {
                Location = new Point(252, 9),
                Width = 420,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                AutoEllipsis = true,
                ForeColor = WinColor.FromArgb(29, 78, 216)
            };

            leftBottomPanel.Controls.AddRange(new Control[] { btnPickMore, btnSelectAll, _lblStats });
            bottomPanel.Controls.Add(leftBottomPanel);
            bottomPanel.Controls.Add(rightBtnPanel);

            this.Controls.Add(_grid);
            this.Controls.Add(topPanel);
            this.Controls.Add(bottomPanel);
        }

        private void BindGrid()
        {
            _grid.Rows.Clear();
            foreach (SpaceDraftItem sp in _spaces)
            {
                _grid.Rows.Add(
                    sp.Selected,
                    sp.Name,
                    sp.Area,
                    sp.ElevComplex,
                    sp.ElevSimple,
                    sp.DetailCeiling,
                    sp.DetailFloor,
                    sp.DetailWall,
                    sp.DetailCabinet,
                    sp.DetailDoor,
                    sp.Scale ?? "medium",
                    sp.Source ?? "CAD拾取"
                );
            }
            UpdateStatsLabel();
        }

        private static int ReadCellInt(DataGridViewRow r, int idx)
        {
            int v = 0;
            int.TryParse(Convert.ToString(r.Cells[idx].Value), out v);
            return Math.Max(0, v);
        }

        private void UpdateStatsLabel()
        {
            int cnt = 0;
            double sumArea = 0;
            double estWeight = 0;
            foreach (DataGridViewRow r in _grid.Rows)
            {
                if (r.IsNewRow) continue;
                bool sel = Convert.ToBoolean(r.Cells[0].Value);
                if (sel)
                {
                    cnt++;
                    double a;
                    if (double.TryParse(Convert.ToString(r.Cells[2].Value), out a)) sumArea += a;
                    int ec = ReadCellInt(r, 3);
                    int es = ReadCellInt(r, 4);
                    int dc = ReadCellInt(r, 5);
                    int df = ReadCellInt(r, 6);
                    int dw = ReadCellInt(r, 7);
                    int dcb = ReadCellInt(r, 8);
                    int dd = ReadCellInt(r, 9);
                    estWeight += ec * 2.0 + es * 0.6 + dc * 1.0 + df * 1.0 + dw * 1.5 + dcb * 2.0 + dd * 1.0;
                }
            }
            _lblStats.Text = string.Format("已选 {0} 个空间 · {1:F1}㎡ · 深化预估 {2:F1} 分", cnt, sumArea, estWeight);
        }

        private void SyncGridToSpaces()
        {
            _grid.EndEdit();
            List<SpaceDraftItem> next = new List<SpaceDraftItem>();
            for (int idx = 0; idx < _grid.Rows.Count; idx++)
            {
                DataGridViewRow r = _grid.Rows[idx];
                if (r.IsNewRow) continue;
                string sName = Convert.ToString(r.Cells[1].Value ?? "").Trim();
                if (string.IsNullOrEmpty(sName)) continue;
                double sArea = 0;
                double.TryParse(Convert.ToString(r.Cells[2].Value), out sArea);
                string sScale = Convert.ToString(r.Cells[10].Value ?? "medium");
                string sSrc = Convert.ToString(r.Cells[11].Value ?? "手工录入");
                SpaceDraftItem prevMeta = idx < _spaces.Count ? _spaces[idx] : null;
                next.Add(new SpaceDraftItem
                {
                    Selected = Convert.ToBoolean(r.Cells[0].Value),
                    Name = sName,
                    Area = Math.Round(sArea, 2),
                    ElevComplex = ReadCellInt(r, 3),
                    ElevSimple = ReadCellInt(r, 4),
                    DetailCeiling = ReadCellInt(r, 5),
                    DetailFloor = ReadCellInt(r, 6),
                    DetailWall = ReadCellInt(r, 7),
                    DetailCabinet = ReadCellInt(r, 8),
                    DetailDoor = ReadCellInt(r, 9),
                    Scale = string.IsNullOrEmpty(sScale) ? "medium" : sScale,
                    Source = string.IsNullOrEmpty(sSrc) ? "手工录入" : sSrc,
                    TagHandle = prevMeta != null ? prevMeta.TagHandle : null,
                    BoundaryLayer = prevMeta != null ? prevMeta.BoundaryLayer : null
                });
            }
            _spaces.Clear();
            _spaces.AddRange(next);
        }

        private string GetSelectedProjectMode()
        {
            return (_cmbMode != null && _cmbMode.SelectedIndex == 1)
                ? ProjectSyncService.MODE_RESIDENTIAL
                : ProjectSyncService.MODE_COMMERCIAL;
        }

        private void OnReapplyModeToDraft(object sender, EventArgs e)
        {
            string mode = GetSelectedProjectMode();
            ProjectSyncService.SaveProjectMode(mode);
            SyncGridToSpaces();
            foreach (SpaceDraftItem sp in _spaces)
            {
                sp.Scale = ProjectSyncService.CalcScaleFromArea(sp.Area, mode);
                if (!string.Equals(sp.Source, "专属空间块", StringComparison.OrdinalIgnoreCase))
                {
                    ProjectSyncService.ApplyPresetToDraft(sp, mode);
                }
            }
            BindGrid();
        }

        private void OnPickMoreRooms(object sender, EventArgs e)
        {
            SyncGridToSpaces();
            this.Hide();
            try
            {
                List<SpaceDraftItem> extra = ProjectSyncService.PickRoomsByTraceBoundary(_doc, _doc.Editor);
                foreach (SpaceDraftItem sp in extra) _spaces.Add(sp);
                BindGrid();
            }
            finally
            {
                this.Show();
            }
        }

        private void SendToWorkbench(bool openBrowser)
        {
            SyncGridToSpaces();
            int draftId, pushedCount;
            string errMsg;
            if (ProjectSyncService.PushDraftToWorkbench(
                _txtServer.Text,
                _txtCode.Text,
                _txtName.Text,
                GetSelectedProjectMode(),
                _dwgFile,
                _spaces,
                openBrowser,
                out draftId,
                out pushedCount,
                out errMsg,
                _txtCadKey != null ? _txtCadKey.Text : null))
            {
                if (!openBrowser)
                {
                    MessageBox.Show(string.Format("成功发送 {0} 个空间到工作台（草稿 #{1}）！", pushedCount, draftId));
                }
                this.DialogResult = DialogResult.OK;
                this.Close();
            }
            else
            {
                MessageBox.Show("发送失败：\n" + errMsg, "联动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
