using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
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

[assembly: AssemblyTitle("XY ProjectSync CAD 协同模块")]
[assembly: AssemblyDescription("项目管理工作台 AutoCAD 协同同步插件（受版权保护，禁止反编译）")]
[assembly: AssemblyConfiguration("Release")]
[assembly: AssemblyCompany("XY Studio")]
[assembly: AssemblyProduct("项目管理工作台 & XY工具箱")]
[assembly: AssemblyCopyright("Copyright (c) 2026 XY Studio. All Rights Reserved. 禁止反编译与逆向工程")]
[assembly: AssemblyTrademark("XY Studio")]
[assembly: AssemblyVersion("1.3.2.0")]
[assembly: AssemblyFileVersion("1.3.2.0")]
[assembly: SuppressIldasm()]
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
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                TryHookSidebar();
                _hookTimer = new Timer();
                _hookTimer.Interval = 2000;
                _hookTimer.Tick += delegate { TryHookSidebar(); };
                _hookTimer.Start();
                try
                {
                    Document doc = AcadApp.DocumentManager != null ? AcadApp.DocumentManager.MdiActiveDocument : null;
                    if (doc != null && doc.Editor != null)
                    {
                        doc.Editor.WriteMessage("\n[XY ProjectSync v1.3.2] Copyright (c) 2026 XY Studio. 已启用版权与防反编译保护。\n");
                    }
                }
                catch { }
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

                    object secPm = mCreate.Invoke(ctrl, new object[] { "项目协同", 5, true });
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

                    Action actExtract = delegate
                    {
                        if (mSend != null) mSend.Invoke(ctrl, new object[] { "XYTQ " });
                        else ProjectSyncService.CmdOpenExtractWorkbench();
                    };

                    Action actSync = delegate
                    {
                        if (mSend != null) mSend.Invoke(ctrl, new object[] { "XYSYNC " });
                        else ProjectSyncService.CmdSyncDrawingProgress();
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
                        secPm, "📥", "提取目录概况", "XYTQ",
                        "从当前CAD提取图号、图名与工程概况并分专业推送 (XYTQ)\n扫描图签属性块、布局页签、图纸目录与设计说明，分专业增量推入工作台草稿箱",
                        actExtract
                    });
                    mAdd.Invoke(ctrl, new object[] {
                        secPm, "📤", "推送立项", "XYPM",
                        "推送立项 (XYPM / PM / TOWB)\n优先读取专属空间块与边界层面积，同时兼容传统图纸提取，一键发送至项目管理工作台",
                        actPm
                    });
                    mAdd.Invoke(ctrl, new object[] {
                        secPm, "📐", "同步进度", "XYSYNC",
                        "图面实体扫描同步进度 (XYSYNC)\n扫描当前图纸/布局中的图元、块、尺寸标注与材料引注数量，回传项目管理工作台作为客观进度校准依据",
                        actSync
                    });
                    mAdd.Invoke(ctrl, new object[] {
                        secPm, "🌐", "打开工作台", "XYWB",
                        "打开工作台 (XYWB)\n在浏览器中打开项目管理工作台",
                        actWb
                    });

                    mReg.Invoke(ctrl, new object[] { secPm });

                    // 确保「系统设置」栏永远处于侧边栏最后一栏
                    try
                    {
                        FieldInfo fSections = ctrlType.GetField("_sections", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        System.Collections.IList secList = fSections != null ? fSections.GetValue(ctrl) as System.Collections.IList : null;
                        if (secList != null && secList.Count > 1)
                        {
                            List<object> sysSecs = new List<object>();
                            for (int si = secList.Count - 1; si >= 0; si--)
                            {
                                object item = secList[si];
                                if (item == null) continue;
                                string tVal = "";
                                FieldInfo ft = item.GetType().GetField("Title", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                PropertyInfo pt = item.GetType().GetProperty("Title", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                if (ft != null) tVal = Convert.ToString(ft.GetValue(item));
                                else if (pt != null) tVal = Convert.ToString(pt.GetValue(item, null));
                                if (string.Equals((tVal ?? "").Trim(), "系统设置", StringComparison.Ordinal))
                                {
                                    sysSecs.Insert(0, item);
                                    secList.RemoveAt(si);
                                }
                            }
                            foreach (object sysItem in sysSecs) secList.Add(sysItem);
                        }
                    }
                    catch { }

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

    public class DrawingDraftItem
    {
        public bool Selected { get; set; }
        public string DrawingNo { get; set; }
        public string Title { get; set; }
        public string SheetSize { get; set; }
        public string DrawingScale { get; set; }
        public string Discipline { get; set; } // concept | interior | electrical | plumbing | hvac
        public string FloorName { get; set; }
        public string Source { get; set; }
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
            "楼梯", "爬梯", "电梯井", "管井", "水井", "水暖井", "管道井", "强电井", "强电间",
            "弱电井", "弱电间", "电井", "风井", "排烟井", "排风井", "新风井",
            "加压送风", "消防前室", "合用前室", "防烟前室", "消火栓", "配电间", "配电室", "配电房", "变配电",
            "表间", "燃气", "报警阀", "阀组间", "水箱间", "水泵房", "空调机房", "新风机房", "排风机房",
            "冷冻机房", "制冷机房", "热水机房", "弱电机房", "强电机房", "余热回收", "空压机房", "锅炉房",
            "设备间", "排风", "核心筒", "空调板", "雨棚", "设备平台", "垃圾", "隔油池", "化粪池", "露台",
            "防火分区", "分界"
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

        [CommandMethod("XYTQ")]
        public static void CmdOpenExtractWorkbench()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            OpenPreviewForCurrentSpace(doc);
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

        [CommandMethod("XYSYNC")]
        public static void CmdSyncDrawingProgress()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            try
            {
                string dwgFile = Path.GetFileName(doc.Name ?? "");
                string layoutName = "";
                try { layoutName = LayoutManager.Current.CurrentLayout ?? ""; } catch { }

                string guessedCode = "";
                string guessedName = "";
                ParseProjectInfoFromDwgName(dwgFile, out guessedCode, out guessedName);

                string guessedDrawingNo = "";
                Match dnMatch = Regex.Match((layoutName + " " + dwgFile), @"\b((?:IN|EL|DT|PL|SP|FA|E|W|H)-\d{2,4})\b", RegexOptions.IgnoreCase);
                if (dnMatch.Success) guessedDrawingNo = dnMatch.Groups[1].Value.ToUpperInvariant();

                PromptStringOptions pCodeOpt = new PromptStringOptions(
                    string.IsNullOrEmpty(guessedCode)
                        ? "\n[图面同步] 请输入目标项目编号(或名称关键词，留空匹配最新在建项目): "
                        : string.Format("\n[图面同步] 目标项目编号(或关键词) <{0}>: ", guessedCode)
                );
                pCodeOpt.AllowSpaces = true;
                PromptResult prCode = ed.GetString(pCodeOpt);
                if (prCode.Status == PromptStatus.Cancel) return;
                string targetCode = string.IsNullOrEmpty(prCode.StringResult.Trim()) ? guessedCode : prCode.StringResult.Trim();

                PromptStringOptions pDnOpt = new PromptStringOptions(
                    string.IsNullOrEmpty(guessedDrawingNo)
                        ? "\n[图面同步] 请输入对应子项图号（如 IN-101 / EL-301）: "
                        : string.Format("\n[图面同步] 请输入对应子项图号 <{0}>: ", guessedDrawingNo)
                );
                pDnOpt.AllowSpaces = false;
                PromptResult prDn = ed.GetString(pDnOpt);
                if (prDn.Status == PromptStatus.Cancel) return;
                string drawingNo = string.IsNullOrEmpty(prDn.StringResult.Trim()) ? guessedDrawingNo : prDn.StringResult.Trim();
                if (string.IsNullOrEmpty(drawingNo))
                {
                    ed.WriteMessage("\n[图面同步取消] 未指定有效图号。");
                    return;
                }

                PromptKeywordOptions pApply = new PromptKeywordOptions(
                    "\n[图面同步] 处理方式 [同时推进子项进度(A)/仅上报客观扫描指标(R)] <A>:"
                );
                pApply.Keywords.Add("A");
                pApply.Keywords.Add("R");
                pApply.Keywords.Default = "A";
                PromptResult prApply = ed.GetKeywords(pApply);
                if (prApply.Status == PromptStatus.Cancel) return;
                bool applyProgress = prApply.StringResult != "R";

                int entityCount = 0;
                int blockCount = 0;
                int dimCount = 0;
                int leaderCount = 0;
                int hatchCount = 0;
                bool hasViewportOrLayout = !string.Equals(layoutName, "Model", StringComparison.OrdinalIgnoreCase);

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord curBtr = tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                    if (curBtr != null)
                    {
                        foreach (ObjectId oid in curBtr)
                        {
                            Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                            if (ent == null) continue;
                            entityCount++;
                            if (ent is BlockReference) blockCount++;
                            else if (ent is Dimension) dimCount++;
                            else if (ent is Leader || ent is MLeader) leaderCount++;
                            else if (ent is Hatch) hatchCount++;
                            else if (ent is Viewport) hasViewportOrLayout = true;
                        }
                    }

                    // 若在图纸空间布局仅有图框与视口，则叠加模型空间主体实体的参考数量
                    ObjectId modelSpaceId = SymbolUtilityServices.GetBlockModelSpaceId(db);
                    if (hasViewportOrLayout && db.CurrentSpaceId != modelSpaceId && entityCount < 35)
                    {
                        BlockTableRecord msBtr = tr.GetObject(modelSpaceId, OpenMode.ForRead) as BlockTableRecord;
                        if (msBtr != null)
                        {
                            foreach (ObjectId oid in msBtr)
                            {
                                Entity ent = tr.GetObject(oid, OpenMode.ForRead, false) as Entity;
                                if (ent == null) continue;
                                entityCount++;
                                if (ent is BlockReference) blockCount++;
                                else if (ent is Dimension) dimCount++;
                                else if (ent is Leader || ent is MLeader) leaderCount++;
                                else if (ent is Hatch) hatchCount++;
                            }
                        }
                    }
                    tr.Commit();
                }

                string server = LoadServerUrl().Trim().TrimEnd('/');
                string cadKey = LoadCadKey();
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["projectCode"] = targetCode;
                payload["dwgFile"] = dwgFile;
                payload["drawingNo"] = drawingNo;
                payload["layoutName"] = layoutName;
                payload["entityCount"] = entityCount;
                payload["blockCount"] = blockCount;
                payload["dimCount"] = dimCount;
                payload["leaderCount"] = leaderCount;
                payload["hatchCount"] = hatchCount;
                payload["hasViewportOrLayout"] = hasViewportOrLayout;
                payload["applyProgress"] = applyProgress;

                JavaScriptSerializer jss = new JavaScriptSerializer();
                string json = jss.Serialize(payload);
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(server + "/api/cad/sync-progress");
                req.Method = "POST";
                req.ContentType = "application/json; charset=utf-8";
                req.Timeout = 10000;
                if (!string.IsNullOrEmpty(cadKey)) req.Headers["X-Cad-Key"] = cadKey;

                byte[] bytes = Encoding.UTF8.GetBytes(json);
                req.ContentLength = bytes.Length;
                using (Stream reqStream = req.GetRequestStream()) reqStream.Write(bytes, 0, bytes.Length);

                string respText = "";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    respText = sr.ReadToEnd();
                }

                Dictionary<string, object> resObj = jss.Deserialize<Dictionary<string, object>>(respText);
                ed.WriteMessage(string.Format(
                    "\n[XYSYNC 同步完成] 项目:{0} | 图号:{1} ({2}) | CAD客观推算:{3}% | 任务当前进度:{4}% | 依据:{5}",
                    resObj.ContainsKey("projectCode") ? resObj["projectCode"] : targetCode,
                    resObj.ContainsKey("drawingNo") ? resObj["drawingNo"] : drawingNo,
                    resObj.ContainsKey("taskTitle") ? resObj["taskTitle"] : "",
                    resObj.ContainsKey("recommendedProgress") ? resObj["recommendedProgress"] : 0,
                    resObj.ContainsKey("appliedProgress") ? resObj["appliedProgress"] : 0,
                    resObj.ContainsKey("summaryReason") ? resObj["summaryReason"] : ""
                ));
            }
            catch (WebException wex)
            {
                string errBody = wex.Message;
                try
                {
                    if (wex.Response != null)
                    {
                        using (StreamReader sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                        {
                            errBody = sr.ReadToEnd();
                        }
                    }
                }
                catch { }
                ed.WriteMessage("\n[XYSYNC 同步失败] " + errBody);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\n[XYSYNC 异常] " + ex.Message);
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

                ProjectSyncPreviewForm.ShowModeless(doc, projCode, projName, dwgFile, spaces);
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

        public static string InferDisciplineFromDrawingNo(string drawingNo, string fallbackDiscipline = "interior", string drawingTitle = "")
        {
            string dn = (drawingNo ?? "").Trim().ToUpperInvariant();
            string tt = (drawingTitle ?? "").Trim();
            if (!string.IsNullOrEmpty(tt))
            {
                if (Regex.IsMatch(tt, @"(强电|弱电|电气|配电|照明系统|插座|桥架|防雷|消防联动|安防监控)")) return "electrical";
                if (Regex.IsMatch(tt, @"(给排水|给水|排水|卫生洁具点位|消火栓|喷淋)")) return "plumbing";
                if (Regex.IsMatch(tt, @"(暖通|空调风口|新风|排风|风管|风机盘管)")) return "hvac";
                // EL-01 宿舍立面图 等室内立面编号避免被误判成 electrical
                if (Regex.IsMatch(tt, @"(立面|平面|天花|吊顶|地坪|铺装|墙体|隔墙|拆改|门表|门窗|大样|节点|材料|装修|精装|索引|厨房|卫生间|宿舍|展厅|餐厅|大堂|电梯厅|走道|走廊|包间|茶水|活动|接待|ECC)"))
                    return string.IsNullOrEmpty(fallbackDiscipline) ? "interior" : fallbackDiscipline;
            }
            if (dn.StartsWith("FA") || dn.StartsWith("AD")) return "concept";
            if (dn.StartsWith("EL") || dn.StartsWith("DQ") || dn.StartsWith("E-")) return "electrical";
            if (dn.StartsWith("PS") || dn.StartsWith("GP") || dn.StartsWith("P-")) return "plumbing";
            if (dn.StartsWith("HV") || dn.StartsWith("KT") || dn.StartsWith("M-")) return "hvac";
            if (dn.StartsWith("IN") || dn.StartsWith("PL") || dn.StartsWith("ID") || dn.StartsWith("ZS") || dn.StartsWith("ML") || dn.StartsWith("DD") || dn.StartsWith("CL"))
                return "interior";
            return string.IsNullOrEmpty(fallbackDiscipline) ? "interior" : fallbackDiscipline;
        }

        private static bool IsCatalogNoiseRow(string rNo, string rTitle)
        {
            string no = (rNo ?? "").Trim();
            string title = (rTitle ?? "").Trim();
            if (string.IsNullOrEmpty(no) && string.IsNullOrEmpty(title)) return true;
            if (Regex.IsMatch(title, @"^(?:REVISION\s*DATES?|修正日期|DRAWING\s*LIST|SHEET\s*LIST|图纸目录表?|PROJECT\s*NAME|版次|日期)$", RegexOptions.IgnoreCase))
                return true;
            if (string.IsNullOrEmpty(no) && Regex.IsMatch(title, @"(?:部分|分册)$"))
                return true;
            return false;
        }

        private static string StripMTextFormatting(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Replace("\\P", "\n").Replace("\\p", "\n").Replace("\\~", " ");
            s = Regex.Replace(s, @"\\[fFhHwWcCqQaAtT][^;]*;", "");
            s = Regex.Replace(s, @"\\S([^;^]*)\^([^;]*);", "$1/$2");
            s = Regex.Replace(s, @"\\[LlOoKk]", "");
            s = s.Replace("{", "").Replace("}", "");
            return s.Trim();
        }

        private class ArchSpecTextNode
        {
            public string Text;
            public double MinX;
            public double MaxX;
            public double MinY;
            public double CenterY;
            public double MaxY;
            public double Height;
            public bool IsMText;
        }

        private static bool BoxIntersects(CadRectBounds box, double minX, double minY, double maxX, double maxY, double pad)
        {
            if (box == null) return true;
            return maxX >= box.MinX - pad && minX <= box.MaxX + pad &&
                   maxY >= box.MinY - pad && minY <= box.MaxY + pad;
        }

        private static List<CadRectBounds> MapPaperBoxToModelBoxes(Transaction tr, BlockTableRecord paperBtr, CadRectBounds psBox)
        {
            List<CadRectBounds> mapped = new List<CadRectBounds>();
            if (paperBtr == null || psBox == null) return mapped;
            try
            {
                foreach (ObjectId oid in paperBtr)
                {
                    Viewport vp = tr.GetObject(oid, OpenMode.ForRead) as Viewport;
                    if (vp == null || vp.Number <= 1 || vp.CustomScale <= 1e-6) continue;
                    double vpMinX = vp.CenterPoint.X - vp.Width * 0.5;
                    double vpMaxX = vp.CenterPoint.X + vp.Width * 0.5;
                    double vpMinY = vp.CenterPoint.Y - vp.Height * 0.5;
                    double vpMaxY = vp.CenterPoint.Y + vp.Height * 0.5;
                    if (!BoxIntersects(psBox, vpMinX, vpMinY, vpMaxX, vpMaxY, 1.0)) continue;

                    double iMinX = Math.Max(psBox.MinX, vpMinX);
                    double iMaxX = Math.Min(psBox.MaxX, vpMaxX);
                    double iMinY = Math.Max(psBox.MinY, vpMinY);
                    double iMaxY = Math.Min(psBox.MaxY, vpMaxY);
                    if (iMaxX <= iMinX || iMaxY <= iMinY) continue;

                    double cosA = Math.Cos(-vp.TwistAngle);
                    double sinA = Math.Sin(-vp.TwistAngle);
                    Point2d[] psCorners = new Point2d[]
                    {
                        new Point2d(iMinX, iMinY),
                        new Point2d(iMaxX, iMinY),
                        new Point2d(iMaxX, iMaxY),
                        new Point2d(iMinX, iMaxY)
                    };
                    double mMinX = double.MaxValue, mMinY = double.MaxValue;
                    double mMaxX = double.MinValue, mMaxY = double.MinValue;
                    foreach (Point2d pc in psCorners)
                    {
                        double dx = (pc.X - vp.CenterPoint.X) / vp.CustomScale + vp.ViewCenter.X;
                        double dy = (pc.Y - vp.CenterPoint.Y) / vp.CustomScale + vp.ViewCenter.Y;
                        double wx = dx * cosA - dy * sinA + vp.ViewTarget.X;
                        double wy = dx * sinA + dy * cosA + vp.ViewTarget.Y;
                        if (wx < mMinX) mMinX = wx;
                        if (wx > mMaxX) mMaxX = wx;
                        if (wy < mMinY) mMinY = wy;
                        if (wy > mMaxY) mMaxY = wy;
                    }
                    mapped.Add(new CadRectBounds { MinX = mMinX, MinY = mMinY, MaxX = mMaxX, MaxY = mMaxY });
                }
            }
            catch { }
            return mapped;
        }

        private static void CollectArchSpecNodesRecursive(
            Transaction tr,
            BlockTableRecord btr,
            Matrix3d xform,
            int depth,
            List<ArchSpecTextNode> nodes)
        {
            if (btr == null || depth > 5) return;
            foreach (ObjectId entId in btr)
            {
                Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                if (ent == null || !ent.Visible) continue;
                if (ent is MText)
                {
                    MText mt = (MText)ent;
                    string text = StripMTextFormatting(mt.Text);
                    if (string.IsNullOrEmpty(text)) continue;
                    double h = Math.Max(1.0, mt.TextHeight * Math.Abs(xform.CoordinateSystem3d.Yaxis.Length));
                    Extents3d ext;
                    if (TryGetEntityBounds(mt, xform, out ext))
                    {
                        nodes.Add(new ArchSpecTextNode
                        {
                            Text = text,
                            MinX = ext.MinPoint.X,
                            MaxX = ext.MaxPoint.X,
                            MinY = ext.MinPoint.Y,
                            CenterY = (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                            MaxY = ext.MaxPoint.Y,
                            Height = h,
                            IsMText = true
                        });
                    }
                    else
                    {
                        Point3d p = mt.Location.TransformBy(xform);
                        nodes.Add(new ArchSpecTextNode
                        {
                            Text = text,
                            MinX = p.X,
                            MaxX = p.X + h * 10,
                            MinY = p.Y - h,
                            CenterY = p.Y,
                            MaxY = p.Y + h,
                            Height = h,
                            IsMText = true
                        });
                    }
                }
                else if (ent is DBText)
                {
                    DBText dt = (DBText)ent;
                    string text = (dt.TextString ?? "").Trim();
                    if (string.IsNullOrEmpty(text)) continue;
                    double h = Math.Max(1.0, dt.Height * Math.Abs(xform.CoordinateSystem3d.Yaxis.Length));
                    Extents3d ext;
                    if (TryGetEntityBounds(dt, xform, out ext))
                    {
                        nodes.Add(new ArchSpecTextNode
                        {
                            Text = text,
                            MinX = ext.MinPoint.X,
                            MaxX = ext.MaxPoint.X,
                            MinY = ext.MinPoint.Y,
                            CenterY = (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                            MaxY = ext.MaxPoint.Y,
                            Height = Math.Max(1.0, Math.Min(h * 1.5, ext.MaxPoint.Y - ext.MinPoint.Y > 0.5 ? ext.MaxPoint.Y - ext.MinPoint.Y : h)),
                            IsMText = false
                        });
                    }
                    else
                    {
                        Point3d p = dt.Position.TransformBy(xform);
                        nodes.Add(new ArchSpecTextNode
                        {
                            Text = text,
                            MinX = p.X,
                            MaxX = p.X + h * 10,
                            MinY = p.Y,
                            CenterY = p.Y,
                            MaxY = p.Y + h,
                            Height = h,
                            IsMText = false
                        });
                    }
                }
                else if (ent is MLeader)
                {
                    MLeader ml = (MLeader)ent;
                    if (ml.ContentType == ContentType.MTextContent && ml.MText != null)
                    {
                        string text = StripMTextFormatting(ml.MText.Text);
                        if (!string.IsNullOrEmpty(text))
                        {
                            double h = Math.Max(1.0, ml.MText.TextHeight * Math.Abs(xform.CoordinateSystem3d.Yaxis.Length));
                            Extents3d ext;
                            if (TryGetEntityBounds(ml, xform, out ext))
                            {
                                nodes.Add(new ArchSpecTextNode
                                {
                                    Text = text,
                                    MinX = ext.MinPoint.X,
                                    MaxX = ext.MaxPoint.X,
                                    MinY = ext.MinPoint.Y,
                                    CenterY = (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                                    MaxY = ext.MaxPoint.Y,
                                    Height = h,
                                    IsMText = true
                                });
                            }
                        }
                    }
                }
                else if (ent is BlockReference && depth < 5)
                {
                    BlockReference br = (BlockReference)ent;
                    BlockTableRecord childBtr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (childBtr != null && !childBtr.IsLayout)
                    {
                        // 同时穿透普通嵌套块与外部参照(Xref)，确保绑定/参照说明图纸中的文字完整识别
                        CollectArchSpecNodesRecursive(tr, childBtr, xform * br.BlockTransform, depth + 1, nodes);
                    }
                }
            }
        }

        public class CadRectBounds
        {
            public double MinX;
            public double MinY;
            public double MaxX;
            public double MaxY;

            public bool Contains(double x, double y, double pad = 0)
            {
                return x >= MinX - pad && x <= MaxX + pad && y >= MinY - pad && y <= MaxY + pad;
            }

            public List<Point2d> ToPolygon()
            {
                return new List<Point2d>
                {
                    new Point2d(MinX, MinY),
                    new Point2d(MaxX, MinY),
                    new Point2d(MaxX, MaxY),
                    new Point2d(MinX, MaxY)
                };
            }
        }

        public static bool PromptCadRectBox(Document doc, string targetName, out CadRectBounds rect)
        {
            rect = null;
            if (doc == null) return false;
            Editor ed = doc.Editor;
            FocusCadView(doc);
            PromptPointOptions ppo1 = new PromptPointOptions(string.Format("\n[XY工具箱] 请框选【{0}】区域第一个角点（按ESC取消）: ", targetName));
            PromptPointResult ppr1 = ed.GetPoint(ppo1);
            if (ppr1.Status != PromptStatus.OK) return false;

            PromptCornerOptions pco = new PromptCornerOptions(string.Format("\n[XY工具箱] 请点选【{0}】区域对角点: ", targetName), ppr1.Value);
            pco.UseDashedLine = true;
            PromptPointResult ppr2 = ed.GetCorner(pco);
            if (ppr2.Status != PromptStatus.OK) return false;

            Matrix3d ucs = ed.CurrentUserCoordinateSystem;
            Point3d w1 = ppr1.Value.TransformBy(ucs);
            Point3d w2 = ppr2.Value.TransformBy(ucs);
            double minX = Math.Min(w1.X, w2.X);
            double maxX = Math.Max(w1.X, w2.X);
            double minY = Math.Min(w1.Y, w2.Y);
            double maxY = Math.Max(w1.Y, w2.Y);
            if (maxX - minX < 1.0 || maxY - minY < 1.0) return false;

            rect = new CadRectBounds { MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY };
            return true;
        }

        public static List<SpaceDraftItem> ExtractSpacesFromBox(Document doc, CadRectBounds filterBox, bool filterNonDesign = true)
        {
            List<SpaceDraftItem> spaces = new List<SpaceDraftItem>();
            if (doc == null || filterBox == null) return spaces;
            List<ObjectId> ids = new List<ObjectId>();
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                BlockTableRecord curSpace = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                if (curSpace != null)
                {
                    foreach (ObjectId id in curSpace) ids.Add(id);
                }
                tr.Commit();
            }
            string pCode, pName;
            ExtractFromSelection(doc, ids.ToArray(), false, new List<List<Point2d>> { filterBox.ToPolygon() }, out pCode, out pName, out spaces, false);
            if (filterNonDesign)
            {
                spaces.RemoveAll(s => IsLikelyNonDesignSpace(s.Name ?? ""));
            }
            else
            {
                foreach (SpaceDraftItem s in spaces) s.Selected = true;
            }
            return spaces;
        }

        public static List<SpaceDraftItem> PickRoomTextsFromCad(Document doc, bool filterNonDesign = true, string mode = null)
        {
            List<SpaceDraftItem> picked = new List<SpaceDraftItem>();
            if (doc == null) return picked;
            Editor ed = doc.Editor;
            FocusCadView(doc);

            SelectionFilter textOnlyFilter = new SelectionFilter(new TypedValue[]
            {
                new TypedValue((int)DxfCode.Start, "TEXT,MTEXT,MULTILEADER")
            });
            PromptSelectionOptions pso = new PromptSelectionOptions
            {
                MessageForAdding = "\n[XY工具箱] 请框选/点选房间文字【只选文字，忽略墙体】或输入 B 框选外参/块内文字 (右键确认): ",
                AllowDuplicates = false
            };
            pso.Keywords.Add("B", "B", "框选外参块内文字(B)");
            string kwInput = "";
            pso.KeywordInput += delegate(object s, SelectionTextInputEventArgs ke)
            {
                kwInput = ke.Input ?? "";
            };
            PromptSelectionResult psr = ed.GetSelection(pso, textOnlyFilter);

            string activeMode = string.IsNullOrEmpty(mode) ? LoadProjectMode() : mode;
            List<ExtractedTextItem> rawNodes = new List<ExtractedTextItem>();

            if (psr.Status == PromptStatus.Keyword && string.Equals(kwInput, "B", StringComparison.OrdinalIgnoreCase))
            {
                CadRectBounds box;
                if (!PromptCadRectBox(doc, "房间文字区域（含外部参照/块内文字）", out box)) return picked;
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(doc.Database);
                    BlockTableRecord curSpace = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                    List<ArchSpecTextNode> allNodes = new List<ArchSpecTextNode>();
                    if (curSpace != null) CollectArchSpecNodesRecursive(tr, curSpace, Matrix3d.Identity, 0, allNodes);
                    List<ArchSpecTextNode> matchedNodes = allNodes.FindAll(n => BoxIntersects(box, n.MinX, n.MinY, n.MaxX, n.MaxY, Math.Max(2.0, n.Height * 0.5)));

                    if (matchedNodes.Count == 0 && curSpace != null && doc.Database.CurrentSpaceId != msId)
                    {
                        List<CadRectBounds> msBoxes = MapPaperBoxToModelBoxes(tr, curSpace, box);
                        BlockTableRecord msBtr = tr.GetObject(msId, OpenMode.ForRead) as BlockTableRecord;
                        if (msBtr != null && msBoxes.Count > 0)
                        {
                            List<ArchSpecTextNode> msNodes = new List<ArchSpecTextNode>();
                            CollectArchSpecNodesRecursive(tr, msBtr, Matrix3d.Identity, 0, msNodes);
                            foreach (CadRectBounds mb in msBoxes)
                            {
                                matchedNodes.AddRange(msNodes.FindAll(n => BoxIntersects(mb, n.MinX, n.MinY, n.MaxX, n.MaxY, Math.Max(2.0, n.Height * 0.5))));
                            }
                        }
                    }
                    tr.Commit();

                    foreach (ArchSpecTextNode an in matchedNodes)
                    {
                        string clean = NormalizeCellText(an.Text);
                        if (!string.IsNullOrEmpty(clean))
                        {
                            rawNodes.Add(new ExtractedTextItem
                            {
                                Text = clean,
                                Layer = "",
                                Position = new Point2d(an.MinX, an.CenterY),
                                Height = an.Height,
                                SourceType = "框选外参文字"
                            });
                        }
                    }
                }
            }
            else if (psr.Status == PromptStatus.OK && psr.Value != null)
            {
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (SelectedObject so in psr.Value)
                    {
                        if (so == null || so.ObjectId.IsNull) continue;
                        Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                        if (ent is DBText)
                        {
                            DBText dt = (DBText)ent;
                            string txt = NormalizeCellText(dt.TextString);
                            if (!string.IsNullOrEmpty(txt))
                            {
                                rawNodes.Add(new ExtractedTextItem
                                {
                                    Text = txt,
                                    Layer = dt.Layer,
                                    Position = new Point2d(dt.Position.X, dt.Position.Y),
                                    Height = dt.Height,
                                    SourceType = "框选/点选文字"
                                });
                            }
                        }
                        else if (ent is MText)
                        {
                            MText mt = (MText)ent;
                            string txt = NormalizeCellText(mt.Text);
                            if (!string.IsNullOrEmpty(txt))
                            {
                                rawNodes.Add(new ExtractedTextItem
                                {
                                    Text = txt,
                                    Layer = mt.Layer,
                                    Position = new Point2d(mt.Location.X, mt.Location.Y),
                                    Height = mt.TextHeight,
                                    SourceType = "框选/点选文字"
                                });
                            }
                        }
                        else if (ent is MLeader)
                        {
                            MLeader ml = (MLeader)ent;
                            if (ml.ContentType == ContentType.MTextContent && ml.MText != null)
                            {
                                string txt = NormalizeCellText(ml.MText.Text);
                                if (!string.IsNullOrEmpty(txt))
                                {
                                    rawNodes.Add(new ExtractedTextItem
                                    {
                                        Text = txt,
                                        Layer = ml.Layer,
                                        Position = new Point2d(ml.MText.Location.X, ml.MText.Location.Y),
                                        Height = ml.MText.TextHeight,
                                        SourceType = "框选/点选文字"
                                    });
                                }
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            else
            {
                return picked;
            }

            if (rawNodes.Count == 0) return picked;

            Regex pureAreaRe = new Regex(@"^(?:约|S\s*=|A\s*=)?\s*(\d+(?:\.\d+)?)\s*(?:㎡|m2|m²|平米|平方米)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex pureNumOrCodeRe = new Regex(@"^(?:[±+\-]?\d+(?:\.\d+)?|[A-Za-z]|\d+\s*[xX×*]\s*\d+|1\s*[:：]\s*\d+)$", RegexOptions.Compiled);
            HashSet<int> usedAreaIndices = new HashSet<int>();
            List<Tuple<int, double>> areaNodes = new List<Tuple<int, double>>();
            for (int i = 0; i < rawNodes.Count; i++)
            {
                Match am = pureAreaRe.Match(rawNodes[i].Text);
                double av;
                if (am.Success && double.TryParse(am.Groups[1].Value, out av) && av > 0.5 && av < 50000)
                {
                    areaNodes.Add(Tuple.Create(i, av));
                    usedAreaIndices.Add(i);
                }
            }

            int filteredCount = 0;
            HashSet<string> dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rawNodes.Count; i++)
            {
                if (usedAreaIndices.Contains(i)) continue;
                string raw = rawNodes[i].Text.Trim();
                if (string.IsNullOrEmpty(raw) || raw.Length > 36 || pureNumOrCodeRe.IsMatch(raw)) continue;

                double inlineArea = 0;
                string spName = ParseSpaceTextAndArea(raw, out inlineArea);
                if (string.IsNullOrEmpty(spName))
                {
                    // 框选/点选是用户显式挑出的房间文字，兼容自定义房间名（如 VIP室、数据大厅），同时剔除标高/尺寸/说明杂字
                    if (Regex.IsMatch(raw, @"^(?:[A-Z]{1,3}[-_]?\d{2,}|H\s*=|FL|EL|CL|≤|≥)", RegexOptions.IgnoreCase)) continue;
                    spName = raw;
                }
                if (spName.Length < 2 || pureNumOrCodeRe.IsMatch(spName)) continue;

                if (filterNonDesign && IsLikelyNonDesignSpace(spName))
                {
                    filteredCount++;
                    continue;
                }

                if (inlineArea <= 0 && areaNodes.Count > 0)
                {
                    double bestDist = Math.Max(600.0, rawNodes[i].Height * 12.0);
                    int bestIdx = -1;
                    double bestArea = 0;
                    foreach (Tuple<int, double> an in areaNodes)
                    {
                        double dist = rawNodes[i].Position.GetDistanceTo(rawNodes[an.Item1].Position);
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            bestIdx = an.Item1;
                            bestArea = an.Item2;
                        }
                    }
                    if (bestIdx >= 0) inlineArea = bestArea;
                }

                if (!dedup.Add(spName)) continue;
                SpaceDraftItem item = new SpaceDraftItem
                {
                    Selected = true,
                    Name = spName,
                    Area = Math.Round(inlineArea, 2),
                    Scale = CalcScaleFromArea(inlineArea, activeMode),
                    Source = "框选/点选文字"
                };
                ApplyPresetToDraft(item, activeMode);
                picked.Add(item);
            }

            ed.WriteMessage(string.Format("\n[XY工具箱] 文字拾取完成：纳入 {0} 个空间{1}。",
                picked.Count,
                filteredCount > 0 ? string.Format("，已自动屏蔽 {0} 个非精装空间", filteredCount) : ""));
            return picked;
        }

        public static string ExtractArchSpecFromDwg(Document doc, CadRectBounds filterBox = null)
        {
            if (doc == null) return "";
            Regex overviewHeadingRe = new Regex(@"^(?:[一1][\s、.．)]*)?(?:工程概况|项目概况|工程项目概况)\s*[:：]?$", RegexOptions.Compiled);
            Regex nextSectionRe = new Regex(@"^(?:[二三四五六七八九十]+[\s、.．)]+|[2-9][\s、.．)]+\s*(?:设计依据|设计范围|防火|环保|施工|材料|图例)|设计依据|规范标准|施工说明|材料做法|装修材料|防火设计)", RegexOptions.Compiled);
            Regex normNoiseRe = new Regex(@"(《[^》]*(?:规范|标准|规程)》|GB\s*/?\s*T?\s*\d{4,}|^\d+[、.]\s*为了预防|耐火极限|膨胀螺栓)", RegexOptions.Compiled);
            Regex fallbackKwRe = new Regex(@"(工程项目名称|项目名称|工程名称|建设地点|建设单位|总建筑面积|建筑层数|结构类型|抗震设防)", RegexOptions.Compiled);

            try
            {
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    // 若用户手动框选了工程概况区域，直接按框内文字从上到下、从左到右还原成行（支持跨栏MText裁剪、外部参照及布局视口穿透）
                    if (filterBox != null)
                    {
                        BlockTableRecord curSpace = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                        List<ArchSpecTextNode> boxNodes = new List<ArchSpecTextNode>();
                        if (curSpace != null)
                        {
                            CollectArchSpecNodesRecursive(tr, curSpace, Matrix3d.Identity, 0, boxNodes);
                        }

                        Func<List<ArchSpecTextNode>, CadRectBounds, List<ArchSpecTextNode>> filterAndClipNodes = (srcNodes, box) =>
                        {
                            List<ArchSpecTextNode> matched = new List<ArchSpecTextNode>();
                            foreach (ArchSpecTextNode n in srcNodes)
                            {
                                double pad = Math.Max(2.0, n.Height * 0.8);
                                if (!BoxIntersects(box, n.MinX, n.MinY, n.MaxX, n.MaxY, pad)) continue;

                                // 若单个大 MText 段落纵向远超用户红框，按行均摊 Y 坐标精准裁出框内部分行
                                double nodeSpanY = n.MaxY - n.MinY;
                                double boxSpanY = box.MaxY - box.MinY;
                                if (n.IsMText && n.Text.Contains("\n") && nodeSpanY > boxSpanY * 1.25 && (n.MaxY > box.MaxY + pad || n.MinY < box.MinY - pad))
                                {
                                    string[] subLines = n.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                                    int lineCnt = subLines.Length;
                                    for (int li = 0; li < lineCnt; li++)
                                    {
                                        string sl = (subLines[li] ?? "").Trim();
                                        if (string.IsNullOrEmpty(sl)) continue;
                                        double estY = n.MaxY - ((li + 0.5) / lineCnt) * nodeSpanY;
                                        if (estY <= box.MaxY + pad && estY >= box.MinY - pad)
                                        {
                                            matched.Add(new ArchSpecTextNode
                                            {
                                                Text = sl,
                                                MinX = n.MinX,
                                                MaxX = n.MaxX,
                                                MinY = estY - n.Height * 0.5,
                                                CenterY = estY,
                                                MaxY = estY + n.Height * 0.5,
                                                Height = n.Height,
                                                IsMText = false
                                            });
                                        }
                                    }
                                }
                                else
                                {
                                    matched.Add(n);
                                }
                            }
                            return matched;
                        };

                        List<ArchSpecTextNode> inside = filterAndClipNodes(boxNodes, filterBox);

                        // 若在布局空间(PaperSpace)框选视口内的内容，自动通过 Viewport 反投影到 ModelSpace 提取
                        ObjectId msId = SymbolUtilityServices.GetBlockModelSpaceId(doc.Database);
                        if (inside.Count == 0 && curSpace != null && doc.Database.CurrentSpaceId != msId)
                        {
                            List<CadRectBounds> msBoxes = MapPaperBoxToModelBoxes(tr, curSpace, filterBox);
                            if (msBoxes.Count > 0)
                            {
                                BlockTableRecord msBtr = tr.GetObject(msId, OpenMode.ForRead) as BlockTableRecord;
                                List<ArchSpecTextNode> msNodes = new List<ArchSpecTextNode>();
                                if (msBtr != null) CollectArchSpecNodesRecursive(tr, msBtr, Matrix3d.Identity, 0, msNodes);
                                foreach (CadRectBounds mb in msBoxes)
                                {
                                    inside.AddRange(filterAndClipNodes(msNodes, mb));
                                }
                            }
                        }

                        tr.Commit();
                        if (inside.Count == 0) return "";
                        inside.Sort((a, b) =>
                        {
                            int cy = b.CenterY.CompareTo(a.CenterY);
                            return cy != 0 ? cy : a.MinX.CompareTo(b.MinX);
                        });

                        List<string> outLines = new List<string>();
                        List<ArchSpecTextNode> curRow = new List<ArchSpecTextNode>();
                        double curRowY = inside[0].CenterY;
                        double curRowH = Math.Max(1.0, inside[0].Height);
                        foreach (ArchSpecTextNode node in inside)
                        {
                            if (Math.Abs(node.CenterY - curRowY) <= Math.Max(curRowH, node.Height) * 0.65)
                            {
                                curRow.Add(node);
                            }
                            else
                            {
                                curRow.Sort((a, b) => a.MinX.CompareTo(b.MinX));
                                StringBuilder rb = new StringBuilder();
                                foreach (ArchSpecTextNode rn in curRow)
                                {
                                    if (rb.Length > 0) rb.Append(" ");
                                    rb.Append(rn.Text.Trim());
                                }
                                string rLine = rb.ToString().Trim();
                                if (!string.IsNullOrEmpty(rLine)) outLines.Add(rLine);
                                curRow.Clear();
                                curRow.Add(node);
                                curRowY = node.CenterY;
                                curRowH = Math.Max(1.0, node.Height);
                            }
                        }
                        if (curRow.Count > 0)
                        {
                            curRow.Sort((a, b) => a.MinX.CompareTo(b.MinX));
                            StringBuilder rb = new StringBuilder();
                            foreach (ArchSpecTextNode rn in curRow)
                            {
                                if (rb.Length > 0) rb.Append(" ");
                                rb.Append(rn.Text.Trim());
                            }
                            string rLine = rb.ToString().Trim();
                            if (!string.IsNullOrEmpty(rLine)) outLines.Add(rLine);
                        }
                        return string.Join("\r\n", outLines.ToArray());
                    }

                    BlockTable bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId btrId in bt)
                    {
                        BlockTableRecord btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                        if (!btr.IsLayout) continue;
                        if (filterBox != null && btrId != doc.Database.CurrentSpaceId) continue;

                        List<ArchSpecTextNode> nodes = new List<ArchSpecTextNode>();
                        CollectArchSpecNodesRecursive(tr, btr, Matrix3d.Identity, 0, nodes);
                        if (nodes.Count == 0) continue;

                        // 1) 若整段一、工程概况在同一个 MText 段落内，精确切片到“二、/设计依据”前为止
                        foreach (ArchSpecTextNode n in nodes)
                        {
                            if (!n.IsMText) continue;
                            Match hm = Regex.Match(n.Text, @"(?:^|\n)\s*(?:[一1][\s、.．)]*)?(?:工程概况|项目概况|工程项目概况)\b");
                            if (!hm.Success) continue;
                            string tail = n.Text.Substring(hm.Index).TrimStart();
                            Match stopM = Regex.Match(tail, @"\n\s*(?:[二三四五六七八九十]+[\s、.．)]+|设计依据|规范标准|装修材料|施工说明|防火设计|《[^》]*(?:规范|标准)》)");
                            string sliced = stopM.Success ? tail.Substring(0, stopM.Index).Trim() : tail;
                            if (sliced.Length >= 20)
                            {
                                tr.Commit();
                                return sliced;
                            }
                        }

                        // 2) 多行 DBText：严格锁定 “一、工程概况” 标题所在的栏位左边距，遇“二、/规范条款/超大断行”立刻停止
                        List<ArchSpecTextNode> anchors = nodes.FindAll(n => overviewHeadingRe.IsMatch(n.Text.Trim()));
                        anchors.Sort((a, b) => b.CenterY.CompareTo(a.CenterY));
                        foreach (ArchSpecTextNode anchor in anchors)
                        {
                            double th = Math.Max(1.0, anchor.Height);
                            double leftMin = anchor.MinX - th * 10.0;
                            double leftMax = anchor.MinX + th * 18.0;

                            // 找出右侧并列栏的边界，避免跨栏吸入右侧“二、设计依据”或“14、《规范》”
                            double rightColBound = double.MaxValue;
                            foreach (ArchSpecTextNode other in nodes)
                            {
                                if (other.MinX > anchor.MinX + th * 35.0 &&
                                    other.CenterY >= anchor.CenterY - th * 45.0 &&
                                    other.CenterY <= anchor.CenterY + th * 10.0 &&
                                    nextSectionRe.IsMatch(other.Text.Trim()))
                                {
                                    if (other.MinX - th * 2.0 < rightColBound) rightColBound = other.MinX - th * 2.0;
                                }
                            }

                            List<ArchSpecTextNode> colLines = nodes.FindAll(n =>
                                n.CenterY <= anchor.CenterY + th * 0.6 &&
                                n.MinX >= leftMin &&
                                n.MinX <= leftMax &&
                                n.MinX < rightColBound);
                            colLines.Sort((a, b) => b.CenterY.CompareTo(a.CenterY));

                            List<string> picked = new List<string>();
                            HashSet<string> lineSeen = new HashSet<string>();
                            double prevY = anchor.CenterY;
                            double maxObservedGap = th * 2.5;
                            bool started = false;

                            foreach (ArchSpecTextNode line in colLines)
                            {
                                string lt = line.Text.Trim();
                                if (string.IsNullOrEmpty(lt)) continue;
                                if (!started)
                                {
                                    if (object.ReferenceEquals(line, anchor) || overviewHeadingRe.IsMatch(lt))
                                    {
                                        started = true;
                                        prevY = line.CenterY;
                                        if (lineSeen.Add(lt)) picked.Add(lt);
                                    }
                                    continue;
                                }

                                double dy = prevY - line.CenterY;
                                // 相邻行间距突然放大（跳入下一独立条块/表格）或遇到新章节/规范条文时立刻终止
                                if (picked.Count >= 2 && dy > Math.Max(th * 8.0, maxObservedGap * 2.8)) break;
                                if (nextSectionRe.IsMatch(lt) || normNoiseRe.IsMatch(lt)) break;

                                if (dy > 0.5 && dy < th * 4.5 && dy > maxObservedGap) maxObservedGap = dy;
                                prevY = line.CenterY;
                                if (lineSeen.Add(lt)) picked.Add(lt);
                            }

                            if (picked.Count >= 2)
                            {
                                tr.Commit();
                                return string.Join("\r\n", picked.ToArray());
                            }
                        }
                    }

                    // 3) 兜底（图面无“一、工程概况”标题时）：仅抓核心工程参数行，严禁吸入国标规范条目
                    List<Tuple<double, string>> collected = new List<Tuple<double, string>>();
                    HashSet<string> seen = new HashSet<string>();
                    foreach (ObjectId btrId in bt)
                    {
                        BlockTableRecord btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                        if (!btr.IsLayout) continue;
                        if (filterBox != null && btrId != doc.Database.CurrentSpaceId) continue;
                        List<ArchSpecTextNode> nodes = new List<ArchSpecTextNode>();
                        CollectArchSpecNodesRecursive(tr, btr, Matrix3d.Identity, 0, nodes);
                        foreach (ArchSpecTextNode n in nodes)
                        {
                            if (n.Text.Length < 6 || !fallbackKwRe.IsMatch(n.Text) || normNoiseRe.IsMatch(n.Text)) continue;
                            if (seen.Add(n.Text)) collected.Add(Tuple.Create(n.CenterY, n.Text));
                        }
                    }
                    tr.Commit();

                    if (collected.Count == 0) return "";
                    collected.Sort((a, b) => b.Item1.CompareTo(a.Item1));
                    StringBuilder sb = new StringBuilder();
                    foreach (Tuple<double, string> item in collected)
                    {
                        if (sb.Length + item.Item2.Length > 3000) break;
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(item.Item2);
                    }
                    return sb.ToString();
                }
            }
            catch { }
            return "";
        }

        public static List<SpaceDraftItem> ExtractSpacesFromDrawingCatalog(List<DrawingDraftItem> drawings, bool filterNonDesign = true)
        {
            List<SpaceDraftItem> list = new List<SpaceDraftItem>();
            if (drawings == null || drawings.Count == 0) return list;

            HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Regex skipSheetRe = new Regex(@"封面|目录|设计说明|总说明|图例|做法表|构造做法|材料表|材料清单|五金表|灯具表|洁具表|门表|门窗表|索引图|节点总说明", RegexOptions.Compiled);
            Regex roomHintRe = new Regex(@"(ECC|大堂|前厅|门厅|展厅|接待|吧台|水吧|茶水|办公室|办公区|开放办公|会议|洽谈|餐厅|厨房|食堂|宿舍|客房|主卧|次卧|卧室|客厅|卫生间|公卫|洗手间|盥洗|浴室|健身|活动室|控制室|机房|配电|门头|走廊|走道|楼梯|电梯厅|包间|休息室|档案|财务|库房|书房|衣帽间|阳台)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex noiseWordRe = new Regex(@"^(原建筑|总平面|墙体拆改|砌体|定位尺寸|平面布置|地面铺装|地坪|综合天花|天花造型|天花|灯具|强电|弱电|给排水|暖通|立面索引|通用节点|大样|构造|材料|说明|目录|封面)$", RegexOptions.Compiled);

            foreach (DrawingDraftItem d in drawings)
            {
                if (d == null || !d.Selected) continue;
                string title = (d.Title ?? "").Trim();
                if (string.IsNullOrEmpty(title) || skipSheetRe.IsMatch(title)) continue;

                // 仅从包含实际功能空间关键词的目录图名提取空间，不把通用全楼平面/机电/说明当成空间
                if (!roomHintRe.IsMatch(title)) continue;

                string cleaned = Regex.Replace(title, @"^(?:主楼|配楼|裙房|[A-Z]\d+[栋座]?|[\-B]?\d+F|(?:地下|地上)?[一二三四五六七八九十\d]+层)[\s\-~～、]*", "", RegexOptions.IgnoreCase);
                cleaned = Regex.Replace(cleaned, @"[（(].*?[）)]", "").Trim();
                // 反复剥离末尾图纸类型词（立面/平面/大样/节点/详图等），只保留纯功能空间名称
                for (int stripPass = 0; stripPass < 4; stripPass++)
                {
                    string next = Regex.Replace(
                        cleaned,
                        @"(?:图纸?|标准间|及辅助用房|平面布置|平面放大|原建筑平面|墙体拆改|砌体拆改|定位尺寸|家具布置|地面铺装|物料材质|综合天花|天花造型|机电点位|立面索引|立面展开|平立面|立面|平面|放大|详图|详|节点|大样|做法|构造|系统|索引|布置|装修|[一二三四五六七八九十\dA-Za-z\-]+)?$",
                        ""
                    ).Trim();
                    if (next == cleaned) break;
                    cleaned = next;
                }
                cleaned = cleaned.Trim('-', ' ', '/', '、', '及');

                string[] parts = Regex.Split(cleaned, @"[、,，/]|(?:以及|及|和|与)");
                foreach (string rawPart in parts)
                {
                    string spName = (rawPart ?? "").Trim();
                    if (spName.Length < 2 || spName.Length > 16) continue;
                    if (noiseWordRe.IsMatch(spName) || !roomHintRe.IsMatch(spName)) continue;
                    if (filterNonDesign && IsLikelyNonDesignSpace(spName)) continue;

                    string floorTag = !string.IsNullOrEmpty(d.FloorName) ? d.FloorName.Trim() : "";
                    string displayName = (!string.IsNullOrEmpty(floorTag) && !spName.StartsWith(floorTag, StringComparison.OrdinalIgnoreCase))
                        ? (floorTag + "-" + spName)
                        : spName;
                    if (!added.Add(displayName)) continue;

                    SpaceDraftItem item = new SpaceDraftItem
                    {
                        Selected = true,
                        Name = displayName,
                        Area = 0,
                        Scale = "medium",
                        Source = "图纸目录提取"
                    };
                    ApplyPresetToDraft(item);
                    list.Add(item);
                }
            }
            return list;
        }

        private class CatalogTextNode
        {
            public string Text;
            public double MinX;
            public double MaxX;
            public double MinY;
            public double MaxY;
            public double CenterX;
            public double CenterY;
            public double Height;
        }

        private class CatalogVLine
        {
            public double X;
            public double MinY;
            public double MaxY;
        }

        private class CatalogPanelDef
        {
            public CatalogTextNode NoHeader;
            public CatalogTextNode TitleHeader;
            public CatalogTextNode SeqHeader;
            public CatalogTextNode RevHeader;
            public CatalogTextNode SheetHeader;
            public CatalogTextNode ScaleHeader;
            public CatalogTextNode FloorHeader;
            public CatalogTextNode RemarkHeader;
            public double PanelMinX;
            public double PanelMaxX;
            public double HeaderTopY;
            public double HeaderBottomY;
        }

        private static bool TryGetEntityBounds(Entity ent, Matrix3d xform, out Extents3d bounds)
        {
            bounds = default(Extents3d);
            try
            {
                Extents3d raw = ent.GeometricExtents;
                if (xform.IsEqualTo(Matrix3d.Identity))
                {
                    bounds = raw;
                    return true;
                }
                Point3d[] corners = new Point3d[]
                {
                    new Point3d(raw.MinPoint.X, raw.MinPoint.Y, 0),
                    new Point3d(raw.MaxPoint.X, raw.MinPoint.Y, 0),
                    new Point3d(raw.MaxPoint.X, raw.MaxPoint.Y, 0),
                    new Point3d(raw.MinPoint.X, raw.MaxPoint.Y, 0)
                };
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;
                foreach (Point3d pt in corners)
                {
                    Point3d tp = pt.TransformBy(xform);
                    if (tp.X < minX) minX = tp.X;
                    if (tp.X > maxX) maxX = tp.X;
                    if (tp.Y < minY) minY = tp.Y;
                    if (tp.Y > maxY) maxY = tp.Y;
                }
                bounds = new Extents3d(new Point3d(minX, minY, 0), new Point3d(maxX, maxY, 0));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizeCellText(string raw)
        {
            string s = StripMTextFormatting(raw);
            if (string.IsNullOrEmpty(s)) return "";
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s;
        }

        private static void CollectLayoutCatalogGeometry(
            Transaction tr,
            BlockTableRecord btr,
            Matrix3d xform,
            int depth,
            List<CatalogTextNode> texts,
            List<CatalogVLine> vLines,
            List<BlockReference> candidateTitleBlocks)
        {
            if (btr == null || depth > 2) return;
            foreach (ObjectId entId in btr)
            {
                Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                if (ent == null || !ent.Visible) continue;

                if (ent is DBText)
                {
                    DBText dt = (DBText)ent;
                    string t = NormalizeCellText(dt.TextString);
                    if (string.IsNullOrEmpty(t) || t.Length > 100) continue;
                    double h = Math.Max(1.0, dt.Height * Math.Abs(xform.CoordinateSystem3d.Yaxis.Length));
                    Extents3d ext;
                    if (TryGetEntityBounds(dt, xform, out ext))
                    {
                        texts.Add(new CatalogTextNode
                        {
                            Text = t,
                            MinX = ext.MinPoint.X,
                            MaxX = ext.MaxPoint.X,
                            MinY = ext.MinPoint.Y,
                            MaxY = ext.MaxPoint.Y,
                            CenterX = (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                            CenterY = (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                            Height = Math.Max(1.0, Math.Min(h * 1.5, ext.MaxPoint.Y - ext.MinPoint.Y > 0.5 ? ext.MaxPoint.Y - ext.MinPoint.Y : h))
                        });
                    }
                    else
                    {
                        Point3d p = dt.Position.TransformBy(xform);
                        texts.Add(new CatalogTextNode
                        {
                            Text = t,
                            MinX = p.X,
                            MaxX = p.X + t.Length * h * 0.7,
                            MinY = p.Y,
                            MaxY = p.Y + h,
                            CenterX = p.X,
                            CenterY = p.Y + h * 0.5,
                            Height = h
                        });
                    }
                }
                else if (ent is MText)
                {
                    MText mt = (MText)ent;
                    string raw = (mt.Text ?? "");
                    string t = NormalizeCellText(raw);
                    if (string.IsNullOrEmpty(t) || t.Length > 100 || raw.Split(new[] { "\n", "\\P", "\\p" }, StringSplitOptions.None).Length > 4) continue;
                    double h = Math.Max(1.0, mt.TextHeight * Math.Abs(xform.CoordinateSystem3d.Yaxis.Length));
                    Extents3d ext;
                    if (TryGetEntityBounds(mt, xform, out ext))
                    {
                        texts.Add(new CatalogTextNode
                        {
                            Text = t,
                            MinX = ext.MinPoint.X,
                            MaxX = ext.MaxPoint.X,
                            MinY = ext.MinPoint.Y,
                            MaxY = ext.MaxPoint.Y,
                            CenterX = (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                            CenterY = (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                            Height = h
                        });
                    }
                    else
                    {
                        Point3d p = mt.Location.TransformBy(xform);
                        texts.Add(new CatalogTextNode
                        {
                            Text = t,
                            MinX = p.X,
                            MaxX = p.X + t.Length * h * 0.7,
                            MinY = p.Y - h * 0.5,
                            MaxY = p.Y + h * 0.5,
                            CenterX = p.X,
                            CenterY = p.Y,
                            Height = h
                        });
                    }
                }
                else if (ent is Line)
                {
                    Line ln = (Line)ent;
                    Point3d p1 = ln.StartPoint.TransformBy(xform);
                    Point3d p2 = ln.EndPoint.TransformBy(xform);
                    double lenY = Math.Abs(p2.Y - p1.Y);
                    if (lenY > 5.0 && Math.Abs(p2.X - p1.X) <= Math.Max(0.5, lenY * 0.015))
                    {
                        vLines.Add(new CatalogVLine
                        {
                            X = (p1.X + p2.X) * 0.5,
                            MinY = Math.Min(p1.Y, p2.Y),
                            MaxY = Math.Max(p1.Y, p2.Y)
                        });
                    }
                }
                else if (ent is Polyline)
                {
                    Polyline pl = (Polyline)ent;
                    int nv = pl.NumberOfVertices;
                    if (nv >= 2 && nv <= 200)
                    {
                        for (int i = 0; i < nv - 1; i++)
                        {
                            Point3d p1 = pl.GetPoint3dAt(i).TransformBy(xform);
                            Point3d p2 = pl.GetPoint3dAt(i + 1).TransformBy(xform);
                            double lenY = Math.Abs(p2.Y - p1.Y);
                            if (lenY > 5.0 && Math.Abs(p2.X - p1.X) <= Math.Max(0.5, lenY * 0.015))
                            {
                                vLines.Add(new CatalogVLine
                                {
                                    X = (p1.X + p2.X) * 0.5,
                                    MinY = Math.Min(p1.Y, p2.Y),
                                    MaxY = Math.Max(p1.Y, p2.Y)
                                });
                            }
                        }
                        if (pl.Closed && nv > 2)
                        {
                            Point3d p1 = pl.GetPoint3dAt(nv - 1).TransformBy(xform);
                            Point3d p2 = pl.GetPoint3dAt(0).TransformBy(xform);
                            double lenY = Math.Abs(p2.Y - p1.Y);
                            if (lenY > 5.0 && Math.Abs(p2.X - p1.X) <= Math.Max(0.5, lenY * 0.015))
                            {
                                vLines.Add(new CatalogVLine
                                {
                                    X = (p1.X + p2.X) * 0.5,
                                    MinY = Math.Min(p1.Y, p2.Y),
                                    MaxY = Math.Max(p1.Y, p2.Y)
                                });
                            }
                        }
                    }
                }
                else if (ent is BlockReference)
                {
                    BlockReference br = (BlockReference)ent;
                    if (depth == 0 && br.AttributeCollection != null && br.AttributeCollection.Count > 0)
                    {
                        candidateTitleBlocks.Add(br);
                    }
                    if (depth < 4)
                    {
                        BlockTableRecord childBtr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                        if (childBtr != null && !childBtr.IsLayout)
                        {
                            // 递归扫描嵌套块及外部参照(Xref)内的表格文字与分隔线
                            CollectLayoutCatalogGeometry(tr, childBtr, xform * br.BlockTransform, depth + 1, texts, vLines, candidateTitleBlocks);
                        }
                    }
                }
            }
        }

        private static string ParseFloorSectionHint(string txt)
        {
            if (string.IsNullOrEmpty(txt)) return "";
            Match fm = Regex.Match(txt.Trim(), @"^([B\-]?\d+F|地下[一二三四五六七八九十\d]+层|[一二三四五六七八九十\d]+层|屋顶层?|天面|裙房)", RegexOptions.IgnoreCase);
            return fm.Success ? fm.Groups[1].Value.ToUpperInvariant() : "";
        }

        public static List<DrawingDraftItem> ExtractDrawingsFromDwg(Document doc, string defaultDiscipline = "interior", CadRectBounds filterBox = null)
        {
            List<DrawingDraftItem> results = new List<DrawingDraftItem>();
            if (doc == null) return results;
            HashSet<string> dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, string, string, string, string> addDrawing = (no, title, sheet, scale, floorName, src) =>
            {
                string cleanNo = (no ?? "").Trim();
                string cleanTitle = (title ?? "").Trim();
                if (string.IsNullOrEmpty(cleanNo) && string.IsNullOrEmpty(cleanTitle)) return;
                if (string.IsNullOrEmpty(cleanTitle)) cleanTitle = cleanNo;
                string key = cleanNo + "::" + cleanTitle;
                if (!dedup.Add(key)) return;
                results.Add(new DrawingDraftItem
                {
                    Selected = true,
                    DrawingNo = cleanNo,
                    Title = cleanTitle,
                    SheetSize = string.IsNullOrEmpty(sheet) ? "A2" : sheet.Trim().ToUpperInvariant(),
                    DrawingScale = string.IsNullOrEmpty(scale) ? "1:100" : scale.Trim(),
                    Discipline = InferDisciplineFromDrawingNo(cleanNo, defaultDiscipline, cleanTitle),
                    FloorName = (floorName ?? "").Trim(),
                    Source = src
                });
            };

            Regex noHdrRe = new Regex(@"^(?:图\s*号|图纸编号|(?:图\s*号\s*[/\s]*)?SHEET\s*NO\.?|(?:图\s*号\s*[/\s]*)?DWG\s*NO\.?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex titleHdrRe = new Regex(@"^(?:图\s*名|图纸名称|图纸内容|(?:图\s*名\s*[/\s]*)?DESCRIPTION)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex seqHdrRe = new Regex(@"^(?:序\s*号|NO\.?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex revHdrRe = new Regex(@"^(?:修\s*正|版\s*次|REVISION)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex sheetHdrRe = new Regex(@"^(?:图\s*幅|幅\s*面|SHEET)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex scaleHdrRe = new Regex(@"^(?:比\s*例|SCALE)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex floorHdrRe = new Regex(@"^(?:楼\s*层|区\s*域|FLOOR)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex remarkHdrRe = new Regex(@"^(?:备\s*注|说\s*明|REMARK)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

            Regex scaleValRe = new Regex(@"^(1\s*[:：]\s*\d{1,4})$", RegexOptions.Compiled);
            Regex sheetValRe = new Regex(@"^(A[0-4](?:\+\d+(?:/\d+)?)?|加长A[0-4])$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            Regex seqOnlyRe = new Regex(@"^\d{2,4}$", RegexOptions.Compiled);
            Regex dwgNoValRe = new Regex(@"^(?:[A-Z0-9]{1,5}[-_])?[A-Z]{1,4}[-_]?\d{1,4}[A-Z0-9\-.]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

            List<DrawingDraftItem> catalogDrawings = new List<DrawingDraftItem>();
            List<DrawingDraftItem> titleBlockDrawings = new List<DrawingDraftItem>();
            List<DrawingDraftItem> layoutDrawings = new List<DrawingDraftItem>();

            try
            {
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);

                    foreach (ObjectId btrId in bt)
                    {
                        BlockTableRecord btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                        if (!btr.IsLayout) continue;
                        if (filterBox != null && btrId != doc.Database.CurrentSpaceId) continue;
                        string layoutTabName = "";
                        try
                        {
                            if (btr.LayoutId != ObjectId.Null)
                            {
                                Layout lo = tr.GetObject(btr.LayoutId, OpenMode.ForRead) as Layout;
                                if (lo != null && !string.Equals(lo.LayoutName, "Model", StringComparison.OrdinalIgnoreCase))
                                {
                                    layoutTabName = lo.LayoutName;
                                }
                            }
                        }
                        catch { }

                        // 1) 原生 AutoCAD Table 表格目录
                        foreach (ObjectId entId in btr)
                        {
                            Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                            if (!(ent is Table)) continue;
                            Table tb = (Table)ent;
                            int rows = tb.Rows.Count;
                            int cols = tb.Columns.Count;
                            int noCol = -1, titleCol = -1, scaleCol = -1, sheetCol = -1, floorCol = -1;
                            int headerRow = -1;
                            for (int r = 0; r < Math.Min(4, rows); r++)
                            {
                                for (int c = 0; c < cols; c++)
                                {
                                    string cell = NormalizeCellText(tb.Cells[r, c].TextString);
                                    if (noCol < 0 && Regex.IsMatch(cell, @"图\s*号|SHEET\s*NO|DWG\s*NO|图纸编号", RegexOptions.IgnoreCase)) noCol = c;
                                    else if (titleCol < 0 && Regex.IsMatch(cell, @"图\s*名|图纸名称|DESCRIPTION|图纸内容", RegexOptions.IgnoreCase)) titleCol = c;
                                    else if (scaleCol < 0 && Regex.IsMatch(cell, @"比\s*例|SCALE", RegexOptions.IgnoreCase)) scaleCol = c;
                                    else if (sheetCol < 0 && Regex.IsMatch(cell, @"图\s*幅|幅\s*面|^SHEET$", RegexOptions.IgnoreCase)) sheetCol = c;
                                    else if (floorCol < 0 && Regex.IsMatch(cell, @"楼\s*层|区\s*域|FLOOR", RegexOptions.IgnoreCase)) floorCol = c;
                                }
                                if (noCol >= 0 && titleCol >= 0) { headerRow = r; break; }
                            }
                            if (headerRow >= 0)
                            {
                                string secFloor = "";
                                for (int r = headerRow + 1; r < rows; r++)
                                {
                                    string dNo = NormalizeCellText(tb.Cells[r, noCol].TextString);
                                    string dTitle = NormalizeCellText(tb.Cells[r, titleCol].TextString);
                                    if (string.IsNullOrEmpty(dNo) && string.IsNullOrEmpty(dTitle)) continue;
                                    if (Regex.IsMatch(dTitle, @"^图\s*名|^图纸名称|^DESCRIPTION$", RegexOptions.IgnoreCase)) continue;
                                    if (string.IsNullOrEmpty(dNo) && !string.IsNullOrEmpty(ParseFloorSectionHint(dTitle)) && dTitle.Length <= 16)
                                    {
                                        secFloor = ParseFloorSectionHint(dTitle);
                                        continue;
                                    }
                                    if (IsCatalogNoiseRow(dNo, dTitle)) continue;
                                    string dScale = scaleCol >= 0 ? NormalizeCellText(tb.Cells[r, scaleCol].TextString) : "";
                                    string dSheet = sheetCol >= 0 ? NormalizeCellText(tb.Cells[r, sheetCol].TextString) : "";
                                    string dFloor = floorCol >= 0 ? NormalizeCellText(tb.Cells[r, floorCol].TextString) : secFloor;
                                    catalogDrawings.Add(new DrawingDraftItem
                                    {
                                        Selected = true,
                                        DrawingNo = dNo,
                                        Title = string.IsNullOrEmpty(dTitle) ? dNo : dTitle,
                                        SheetSize = string.IsNullOrEmpty(dSheet) ? "A2" : dSheet.ToUpperInvariant(),
                                        DrawingScale = string.IsNullOrEmpty(dScale) ? "1:100" : dScale,
                                        Discipline = InferDisciplineFromDrawingNo(dNo, defaultDiscipline, dTitle),
                                        FloorName = dFloor,
                                        Source = "CAD目录表格"
                                    });
                                }
                            }
                        }

                        // 2) 按列头+竖线框选提取线框绘制的多栏《图纸目录》表格（支持左右多拼栏、嵌套块、左对齐/居中混合）
                        List<CatalogTextNode> texts = new List<CatalogTextNode>();
                        List<CatalogVLine> vLines = new List<CatalogVLine>();
                        List<BlockReference> attrBlocks = new List<BlockReference>();
                        CollectLayoutCatalogGeometry(tr, btr, Matrix3d.Identity, 0, texts, vLines, attrBlocks);

                        if (filterBox != null)
                        {
                            texts = texts.FindAll(t => filterBox.Contains(t.CenterX, t.CenterY, Math.Max(2.0, t.Height * 0.6)));
                            vLines = vLines.FindAll(vl => vl.X >= filterBox.MinX - 5.0 && vl.X <= filterBox.MaxX + 5.0 && vl.MaxY >= filterBox.MinY && vl.MinY <= filterBox.MaxY);
                            attrBlocks = attrBlocks.FindAll(br =>
                            {
                                Point3d p = br.Position;
                                return filterBox.Contains(p.X, p.Y, 5.0);
                            });
                        }

                        List<CatalogTextNode> noHeaders = texts.FindAll(t => noHdrRe.IsMatch(t.Text));
                        List<CatalogTextNode> titleHeaders = texts.FindAll(t => titleHdrRe.IsMatch(t.Text));
                        List<CatalogPanelDef> panels = new List<CatalogPanelDef>();

                        // 按先中文表头后英文表头优先排序，避免双语表头重复建栏
                        noHeaders.Sort((a, b) =>
                        {
                            bool ac = Regex.IsMatch(a.Text, "[\u4e00-\u9fa5]");
                            bool bc = Regex.IsMatch(b.Text, "[\u4e00-\u9fa5]");
                            if (ac != bc) return ac ? -1 : 1;
                            int cy = b.CenterY.CompareTo(a.CenterY);
                            return cy != 0 ? cy : a.CenterX.CompareTo(b.CenterX);
                        });

                        foreach (CatalogTextNode nh in noHeaders)
                        {
                            double th = Math.Max(1.0, nh.Height);
                            CatalogTextNode bestTh = null;
                            double bestDx = double.MaxValue;
                            foreach (CatalogTextNode tHdr in titleHeaders)
                            {
                                if (tHdr.CenterX <= nh.CenterX) continue;
                                if (Math.Abs(tHdr.CenterY - nh.CenterY) > Math.Max(th, tHdr.Height) * 2.5) continue;
                                double dx = tHdr.CenterX - nh.CenterX;
                                if (dx > Math.Max(th, tHdr.Height) * 180.0) continue;
                                // 优先匹配同语种（同中文或同英文）表头
                                bool nhCn = Regex.IsMatch(nh.Text, "[\u4e00-\u9fa5]");
                                bool thCn = Regex.IsMatch(tHdr.Text, "[\u4e00-\u9fa5]");
                                double effDx = dx + (nhCn == thCn ? 0 : 1000.0);
                                if (effDx < bestDx)
                                {
                                    bestDx = effDx;
                                    bestTh = tHdr;
                                }
                            }
                            if (bestTh == null) continue;

                            // 检查是否与已登记的同一表头盒重复（如上面是“图号/图名”，下面是“SHEET NO./DESCRIPTION”）
                            bool dupPanel = false;
                            double colDist = bestTh.CenterX - nh.CenterX;
                            foreach (CatalogPanelDef ep in panels)
                            {
                                if (Math.Abs(ep.NoHeader.CenterX - nh.CenterX) <= Math.Max(th * 6.0, colDist * 0.45) &&
                                    Math.Abs(ep.NoHeader.CenterY - nh.CenterY) <= th * 5.0)
                                {
                                    dupPanel = true;
                                    break;
                                }
                            }
                            if (dupPanel) continue;

                            double hdrTop = Math.Max(nh.MaxY, bestTh.MaxY);
                            double hdrBot = Math.Min(nh.MinY, bestTh.MinY);
                            panels.Add(new CatalogPanelDef
                            {
                                NoHeader = nh,
                                TitleHeader = bestTh,
                                HeaderTopY = hdrTop,
                                HeaderBottomY = hdrBot,
                                PanelMinX = nh.MinX - colDist * 1.4,
                                PanelMaxX = bestTh.MaxX + colDist * 5.0
                            });
                        }

                        // 从左到右、从上到下排序目录分栏并精确收紧左右边界
                        panels.Sort((a, b) =>
                        {
                            int cx = a.NoHeader.CenterX.CompareTo(b.NoHeader.CenterX);
                            return cx != 0 ? cx : b.HeaderTopY.CompareTo(a.HeaderTopY);
                        });

                        for (int pi = 0; pi < panels.Count; pi++)
                        {
                            CatalogPanelDef p = panels[pi];
                            double th = Math.Max(p.NoHeader.Height, p.TitleHeader.Height);
                            double colDist = Math.Max(th * 4.0, p.TitleHeader.CenterX - p.NoHeader.CenterX);
                            double hdrBandTol = th * 3.5;

                            // 寻找同行的左侧“序号”以及右侧相邻目录栏左界，收紧当前分栏的 X 范围
                            double rightStopX = p.TitleHeader.MaxX + colDist * 6.0;
                            foreach (CatalogPanelDef other in panels)
                            {
                                if (object.ReferenceEquals(other, p)) continue;
                                if (Math.Abs(other.HeaderTopY - p.HeaderTopY) <= th * 10.0 && other.NoHeader.CenterX > p.TitleHeader.CenterX)
                                {
                                    double otherLeftEst = other.NoHeader.MinX - (other.TitleHeader.CenterX - other.NoHeader.CenterX) * 0.85;
                                    if (otherLeftEst < rightStopX) rightStopX = otherLeftEst;
                                }
                            }
                            p.PanelMaxX = rightStopX;

                            foreach (CatalogTextNode t in texts)
                            {
                                if (Math.Abs(t.CenterY - p.NoHeader.CenterY) > hdrBandTol) continue;
                                if (t.CenterX >= p.PanelMinX && t.CenterX < p.NoHeader.MinX && seqHdrRe.IsMatch(t.Text))
                                {
                                    if (p.SeqHeader == null || t.CenterX > p.SeqHeader.CenterX) p.SeqHeader = t;
                                }
                                if (t.CenterX <= p.TitleHeader.MaxX || t.CenterX > p.PanelMaxX) continue;
                                if (p.RevHeader == null && revHdrRe.IsMatch(t.Text)) p.RevHeader = t;
                                else if (p.SheetHeader == null && sheetHdrRe.IsMatch(t.Text)) p.SheetHeader = t;
                                else if (p.ScaleHeader == null && scaleHdrRe.IsMatch(t.Text)) p.ScaleHeader = t;
                                else if (p.FloorHeader == null && floorHdrRe.IsMatch(t.Text)) p.FloorHeader = t;
                                else if (p.RemarkHeader == null && remarkHdrRe.IsMatch(t.Text)) p.RemarkHeader = t;
                            }

                            if (p.SeqHeader != null)
                            {
                                p.PanelMinX = p.SeqHeader.MinX - Math.Max(th * 2.5, (p.NoHeader.CenterX - p.SeqHeader.CenterX) * 0.7);
                            }
                            else
                            {
                                p.PanelMinX = p.NoHeader.MinX - colDist * 0.5;
                            }

                            double hdrLowest = p.HeaderBottomY;
                            foreach (CatalogTextNode ht in new[] { p.SeqHeader, p.RevHeader, p.SheetHeader, p.ScaleHeader, p.FloorHeader, p.RemarkHeader })
                            {
                                if (ht != null && ht.MinY < hdrLowest) hdrLowest = ht.MinY;
                            }
                            // 若有英文副表头（如图号下方紧跟 SHEET NO.），把表头底线扩展到副表头之下
                            foreach (CatalogTextNode sub in texts)
                            {
                                if (sub.CenterX >= p.PanelMinX && sub.CenterX <= p.PanelMaxX &&
                                    sub.CenterY < p.HeaderBottomY && sub.CenterY >= p.HeaderBottomY - th * 3.2 &&
                                    (noHdrRe.IsMatch(sub.Text) || titleHdrRe.IsMatch(sub.Text) || seqHdrRe.IsMatch(sub.Text) ||
                                     revHdrRe.IsMatch(sub.Text) || sheetHdrRe.IsMatch(sub.Text) || scaleHdrRe.IsMatch(sub.Text) ||
                                     remarkHdrRe.IsMatch(sub.Text)))
                                {
                                    if (sub.MinY < hdrLowest) hdrLowest = sub.MinY;
                                }
                            }
                            p.HeaderBottomY = hdrLowest;

                            // 合并同一 X 轴上的共线竖线段（兼容逐行绘制与整列绘制的表格边框线）
                            List<CatalogVLine> candidateVLines = vLines.FindAll(vl =>
                                vl.X >= p.PanelMinX - th * 2.0 &&
                                vl.X <= p.PanelMaxX + th * 2.0 &&
                                vl.MaxY <= p.HeaderTopY + th * 2.0);
                            candidateVLines.Sort((a, b) => a.X.CompareTo(b.X));

                            List<CatalogVLine> mergedVLines = new List<CatalogVLine>();
                            foreach (CatalogVLine vl in candidateVLines)
                            {
                                if (mergedVLines.Count == 0 || Math.Abs(vl.X - mergedVLines[mergedVLines.Count - 1].X) > th * 0.6)
                                {
                                    mergedVLines.Add(new CatalogVLine { X = vl.X, MinY = vl.MinY, MaxY = vl.MaxY });
                                }
                                else
                                {
                                    CatalogVLine cur = mergedVLines[mergedVLines.Count - 1];
                                    if (vl.MinY < cur.MinY) cur.MinY = vl.MinY;
                                    if (vl.MaxY > cur.MaxY) cur.MaxY = vl.MaxY;
                                }
                            }

                            // 仅保留真正穿过或紧贴表头区域且向下延伸的列分隔线
                            List<CatalogVLine> panelVLines = mergedVLines.FindAll(vl =>
                                vl.MaxY >= p.HeaderBottomY - th * 0.5 &&
                                vl.MinY <= p.HeaderBottomY - th * 2.5);

                            List<double> vBorders = new List<double>();
                            List<double> vBottoms = new List<double>();
                            foreach (CatalogVLine vl in panelVLines)
                            {
                                vBorders.Add(vl.X);
                                vBottoms.Add(vl.MinY);
                            }

                            Func<double, Tuple<double, double>> findColSpan = (cx) =>
                            {
                                for (int k = 0; k < vBorders.Count - 1; k++)
                                {
                                    if (cx >= vBorders[k] && cx <= vBorders[k + 1])
                                    {
                                        return Tuple.Create(vBorders[k], vBorders[k + 1]);
                                    }
                                }
                                return null;
                            };

                            Tuple<double, double> noSpan = findColSpan(p.NoHeader.CenterX);
                            Tuple<double, double> titleSpan = findColSpan(p.TitleHeader.CenterX);
                            bool hasExactLines = (noSpan != null && titleSpan != null && noSpan.Item2 <= titleSpan.Item1 + th * 0.5);
                            Tuple<double, double> sheetSpan = (hasExactLines && p.SheetHeader != null) ? findColSpan(p.SheetHeader.CenterX) : null;
                            Tuple<double, double> scaleSpan = (hasExactLines && p.ScaleHeader != null) ? findColSpan(p.ScaleHeader.CenterX) : null;
                            Tuple<double, double> floorSpan = (hasExactLines && p.FloorHeader != null) ? findColSpan(p.FloorHeader.CenterX) : null;

                            double panelMinY = double.MinValue;
                            if (vBorders.Count >= 3)
                            {
                                p.PanelMinX = Math.Min(p.PanelMinX, vBorders[0] - th * 0.3);
                                p.PanelMaxX = Math.Max(p.PanelMaxX, vBorders[vBorders.Count - 1] + th * 0.3);
                                double lowestLine = double.MaxValue;
                                foreach (double bY in vBottoms) if (bY < lowestLine) lowestLine = bY;
                                if (lowestLine < double.MaxValue) panelMinY = lowestLine - th * 0.5;
                            }
                            foreach (CatalogPanelDef other in panels)
                            {
                                if (object.ReferenceEquals(other, p)) continue;
                                if (other.HeaderTopY < p.HeaderBottomY &&
                                    Math.Abs(other.NoHeader.CenterX - p.NoHeader.CenterX) <= colDist &&
                                    other.HeaderTopY > panelMinY)
                                {
                                    panelMinY = other.HeaderTopY + th * 0.5;
                                }
                            }

                            // 提取本栏数据区内的全部文本并按 Y 聚类成行
                            List<CatalogTextNode> bodyTexts = texts.FindAll(t =>
                                t.CenterX >= p.PanelMinX &&
                                t.CenterX <= p.PanelMaxX &&
                                t.CenterY < p.HeaderBottomY - th * 0.3 &&
                                t.CenterY >= panelMinY);
                            bodyTexts.Sort((a, b) =>
                            {
                                int cy = b.CenterY.CompareTo(a.CenterY);
                                return cy != 0 ? cy : a.MinX.CompareTo(b.MinX);
                            });

                            List<List<CatalogTextNode>> rows = new List<List<CatalogTextNode>>();
                            double rowTol = Math.Max(0.8, th * 0.75);
                            foreach (CatalogTextNode btItem in bodyTexts)
                            {
                                if (rows.Count == 0)
                                {
                                    rows.Add(new List<CatalogTextNode> { btItem });
                                    continue;
                                }
                                List<CatalogTextNode> lastRow = rows[rows.Count - 1];
                                double rowY = lastRow[0].CenterY;
                                if (Math.Abs(btItem.CenterY - rowY) <= rowTol)
                                {
                                    lastRow.Add(btItem);
                                }
                                else
                                {
                                    // 若没有竖线底界且出现超大断层（> 45 倍字高），则停止继续向下误吸其它表格
                                    if (panelMinY == double.MinValue && (rowY - btItem.CenterY) > th * 45.0) break;
                                    rows.Add(new List<CatalogTextNode> { btItem });
                                }
                            }

                            string sectionFloor = "";
                            foreach (List<CatalogTextNode> rowCells in rows)
                            {
                                rowCells.Sort((a, b) => a.MinX.CompareTo(b.MinX));

                                if (hasExactLines)
                                {
                                    List<string> noParts = new List<string>();
                                    List<string> titleParts = new List<string>();
                                    string rSheet = "", rScale = "", rFloor = "";
                                    foreach (CatalogTextNode cell in rowCells)
                                    {
                                        double cx = cell.CenterX;
                                        if (cx >= noSpan.Item1 - th * 0.3 && cx <= noSpan.Item2 + th * 0.3)
                                        {
                                            if (!noHdrRe.IsMatch(cell.Text)) noParts.Add(cell.Text);
                                        }
                                        else if (cx >= titleSpan.Item1 - th * 0.3 && cx <= titleSpan.Item2 + th * 0.3)
                                        {
                                            if (!titleHdrRe.IsMatch(cell.Text)) titleParts.Add(cell.Text);
                                        }
                                        else if (sheetSpan != null && cx >= sheetSpan.Item1 - th * 0.3 && cx <= sheetSpan.Item2 + th * 0.3)
                                        {
                                            Match sm = sheetValRe.Match(cell.Text);
                                            if (sm.Success) rSheet = sm.Groups[1].Value;
                                        }
                                        else if (scaleSpan != null && cx >= scaleSpan.Item1 - th * 0.3 && cx <= scaleSpan.Item2 + th * 0.3)
                                        {
                                            Match scm = scaleValRe.Match(cell.Text);
                                            if (scm.Success) rScale = scm.Groups[1].Value.Replace(" ", "");
                                        }
                                        else if (floorSpan != null && cx >= floorSpan.Item1 - th * 0.3 && cx <= floorSpan.Item2 + th * 0.3)
                                        {
                                            rFloor = cell.Text;
                                        }
                                    }

                                    string rNo = string.Join(" ", noParts).Trim();
                                    string rTitle = string.Join(" ", titleParts).Trim();
                                    if (string.IsNullOrEmpty(rNo) && string.IsNullOrEmpty(rTitle)) continue;

                                    // 识别分组标题行（如 “1F平面部分” / “2F平面部分”），自动更新后续楼层归属
                                    if (string.IsNullOrEmpty(rNo) && !string.IsNullOrEmpty(rTitle))
                                    {
                                        string secHint = ParseFloorSectionHint(rTitle);
                                        if (!string.IsNullOrEmpty(secHint) && Regex.IsMatch(rTitle, "部分|图纸|分区|立面|大样|目录$"))
                                        {
                                            sectionFloor = secHint;
                                            continue;
                                        }
                                    }

                                    if (IsCatalogNoiseRow(rNo, rTitle)) continue;

                                    if (string.IsNullOrEmpty(rFloor))
                                    {
                                        rFloor = !string.IsNullOrEmpty(sectionFloor) ? sectionFloor : ParseFloorSectionHint(rTitle);
                                    }
                                    catalogDrawings.Add(new DrawingDraftItem
                                    {
                                        Selected = true,
                                        DrawingNo = rNo,
                                        Title = string.IsNullOrEmpty(rTitle) ? rNo : rTitle,
                                        SheetSize = string.IsNullOrEmpty(rSheet) ? "A2" : rSheet.ToUpperInvariant(),
                                        DrawingScale = string.IsNullOrEmpty(rScale) ? "1:100" : rScale,
                                        Discipline = InferDisciplineFromDrawingNo(rNo, defaultDiscipline, rTitle),
                                        FloorName = rFloor,
                                        Source = "CAD目录线框"
                                    });
                                }
                                else
                                {
                                    // 无明确竖线时的栏内行聚类回退：过滤左侧序号、提取图号+图名+图幅+比例
                                    string rNo = "", rSheet = "", rScale = "";
                                    List<string> titleParts = new List<string>();
                                    double seqCutoffX = p.SeqHeader != null
                                        ? (p.SeqHeader.MaxX + p.NoHeader.MinX) * 0.5
                                        : p.NoHeader.MinX - th * 1.5;
                                    double revCutoffX = p.RevHeader != null ? p.RevHeader.MinX - th * 1.5 : double.MaxValue;
                                    double rightCutoffX = p.SheetHeader != null ? p.SheetHeader.MinX - th * 1.5 : revCutoffX;

                                    foreach (CatalogTextNode cell in rowCells)
                                    {
                                        if (cell.CenterX <= seqCutoffX && seqOnlyRe.IsMatch(cell.Text)) continue;
                                        if (sheetValRe.IsMatch(cell.Text)) { if (string.IsNullOrEmpty(rSheet)) rSheet = cell.Text; continue; }
                                        if (scaleValRe.IsMatch(cell.Text)) { if (string.IsNullOrEmpty(rScale)) rScale = cell.Text.Replace(" ", ""); continue; }
                                        if (string.IsNullOrEmpty(rNo) && dwgNoValRe.IsMatch(cell.Text) && cell.CenterX < p.TitleHeader.MaxX)
                                        {
                                            rNo = cell.Text;
                                            continue;
                                        }
                                        if (cell.CenterX < Math.Min(revCutoffX, rightCutoffX))
                                        {
                                            titleParts.Add(cell.Text);
                                        }
                                    }

                                    string rTitle = string.Join(" ", titleParts).Trim();
                                    if (string.IsNullOrEmpty(rNo) && string.IsNullOrEmpty(rTitle)) continue;
                                    if (string.IsNullOrEmpty(rNo) && !string.IsNullOrEmpty(ParseFloorSectionHint(rTitle)) && Regex.IsMatch(rTitle, "部分|图纸|分区"))
                                    {
                                        sectionFloor = ParseFloorSectionHint(rTitle);
                                        continue;
                                    }
                                    if (IsCatalogNoiseRow(rNo, rTitle)) continue;
                                    catalogDrawings.Add(new DrawingDraftItem
                                    {
                                        Selected = true,
                                        DrawingNo = rNo,
                                        Title = string.IsNullOrEmpty(rTitle) ? rNo : rTitle,
                                        SheetSize = string.IsNullOrEmpty(rSheet) ? "A2" : rSheet.ToUpperInvariant(),
                                        DrawingScale = string.IsNullOrEmpty(rScale) ? "1:100" : rScale,
                                        Discipline = InferDisciplineFromDrawingNo(rNo, defaultDiscipline, rTitle),
                                        FloorName = !string.IsNullOrEmpty(sectionFloor) ? sectionFloor : ParseFloorSectionHint(rTitle),
                                        Source = "CAD目录列识别"
                                    });
                                }
                            }
                        }

                        // 3) 图框属性块提取（严格排除材料标牌/空间标签块，避免误识别成图纸）
                        foreach (BlockReference br in attrBlocks)
                        {
                            string bName = "";
                            try { bName = (br.Name ?? "").ToUpperInvariant(); } catch { }
                            if (Regex.IsMatch(bName, @"XY_SPACE_TAG|材料|门表|窗表|索引|标高|轴号|GL[-_]|FD[-_]|WD[-_]|CT[-_]", RegexOptions.IgnoreCase))
                                continue;

                            string attrNo = "", attrTitle = "", attrScale = "", attrSheet = "", attrFloor = "";
                            bool hasFrameTag = Regex.IsMatch(bName, @"图框|TK|FRAME|TITLE|A[0-4]", RegexOptions.IgnoreCase);
                            foreach (ObjectId attId in br.AttributeCollection)
                            {
                                AttributeReference ar = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                                if (ar == null) continue;
                                string tag = (ar.Tag ?? "").Trim().ToUpperInvariant();
                                string val = NormalizeCellText(ar.TextString);
                                if (string.IsNullOrEmpty(val)) continue;
                                if (Regex.IsMatch(tag, @"图号|DWG.*NO|SHEET.*NO|图纸编号")) { attrNo = val; hasFrameTag = true; }
                                else if (Regex.IsMatch(tag, @"图名|图纸名称|SHEET.*NAME|DWG.*TITLE")) { attrTitle = val; hasFrameTag = true; }
                                else if (string.IsNullOrEmpty(attrScale) && Regex.IsMatch(tag, @"比例|SCALE")) attrScale = val;
                                else if (string.IsNullOrEmpty(attrSheet) && Regex.IsMatch(tag, @"图幅|幅面|SHEET_SIZE")) attrSheet = val;
                                else if (string.IsNullOrEmpty(attrFloor) && Regex.IsMatch(tag, @"楼层|FLOOR")) attrFloor = val;
                            }
                            if (hasFrameTag && (!string.IsNullOrEmpty(attrNo) || !string.IsNullOrEmpty(attrTitle)))
                            {
                                titleBlockDrawings.Add(new DrawingDraftItem
                                {
                                    Selected = true,
                                    DrawingNo = attrNo,
                                    Title = string.IsNullOrEmpty(attrTitle) ? attrNo : attrTitle,
                                    SheetSize = string.IsNullOrEmpty(attrSheet) ? "A2" : attrSheet.ToUpperInvariant(),
                                    DrawingScale = string.IsNullOrEmpty(attrScale) ? "1:100" : attrScale,
                                    Discipline = InferDisciplineFromDrawingNo(attrNo, defaultDiscipline, attrTitle),
                                    FloorName = attrFloor,
                                    Source = "图框属性块"
                                });
                            }
                        }

                        // 4) 布局标签名称解析（如：IN-101 平面布置图）
                        if (!string.IsNullOrEmpty(layoutTabName))
                        {
                            Match lm = Regex.Match(layoutTabName.Trim(), @"^([A-Z]{1,3}[-_]?\d{2,4}[A-Z0-9-]*)[\s_-]+(.+)$", RegexOptions.IgnoreCase);
                            if (lm.Success)
                            {
                                layoutDrawings.Add(new DrawingDraftItem
                                {
                                    Selected = true,
                                    DrawingNo = lm.Groups[1].Value.Trim(),
                                    Title = lm.Groups[2].Value.Trim(),
                                    SheetSize = "A2",
                                    DrawingScale = "1:100",
                                    Discipline = InferDisciplineFromDrawingNo(lm.Groups[1].Value, defaultDiscipline),
                                    FloorName = "",
                                    Source = "CAD布局标签"
                                });
                            }
                        }
                    }

                    tr.Commit();
                }
            }
            catch { }

            // 若用户手动框选了特定区域但未命中标准表头（例如部分设计院未写“图号/图名”字样或只框选了数据行），在框选范围内部按行直接兜底识别
            if (filterBox != null && catalogDrawings.Count == 0 && titleBlockDrawings.Count == 0)
            {
                try
                {
                    using (doc.LockDocument())
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord curSpace = tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                        List<CatalogTextNode> rawTexts = new List<CatalogTextNode>();
                        List<CatalogVLine> rawVLines = new List<CatalogVLine>();
                        List<BlockReference> dummyBlocks = new List<BlockReference>();
                        if (curSpace != null) CollectLayoutCatalogGeometry(tr, curSpace, Matrix3d.Identity, 0, rawTexts, rawVLines, dummyBlocks);
                        tr.Commit();

                        List<CatalogTextNode> boxTexts = rawTexts.FindAll(t => filterBox.Contains(t.CenterX, t.CenterY, Math.Max(2.0, t.Height * 0.6)));
                        if (boxTexts.Count > 0)
                        {
                            double medTh = Math.Max(1.5, boxTexts[0].Height);
                            boxTexts.Sort((a, b) => b.CenterY.CompareTo(a.CenterY));
                            List<List<CatalogTextNode>> rows = new List<List<CatalogTextNode>>();
                            foreach (CatalogTextNode btItem in boxTexts)
                            {
                                if (rows.Count == 0 || Math.Abs(btItem.CenterY - rows[rows.Count - 1][0].CenterY) > Math.Max(1.0, Math.Max(medTh, btItem.Height) * 0.78))
                                    rows.Add(new List<CatalogTextNode> { btItem });
                                else
                                    rows[rows.Count - 1].Add(btItem);
                            }
                            string secFloor = "";
                            foreach (List<CatalogTextNode> rowCells in rows)
                            {
                                rowCells.Sort((a, b) => a.MinX.CompareTo(b.MinX));
                                string rNo = "", rSheet = "", rScale = "";
                                List<string> titleParts = new List<string>();
                                foreach (CatalogTextNode cell in rowCells)
                                {
                                    if (noHdrRe.IsMatch(cell.Text) || titleHdrRe.IsMatch(cell.Text) || seqHdrRe.IsMatch(cell.Text) ||
                                        sheetHdrRe.IsMatch(cell.Text) || scaleHdrRe.IsMatch(cell.Text) || remarkHdrRe.IsMatch(cell.Text)) continue;
                                    if (string.IsNullOrEmpty(rNo) && titleParts.Count == 0 && seqOnlyRe.IsMatch(cell.Text)) continue;
                                    if (sheetValRe.IsMatch(cell.Text)) { if (string.IsNullOrEmpty(rSheet)) rSheet = cell.Text; continue; }
                                    if (scaleValRe.IsMatch(cell.Text)) { if (string.IsNullOrEmpty(rScale)) rScale = cell.Text.Replace(" ", ""); continue; }
                                    if (string.IsNullOrEmpty(rNo) && dwgNoValRe.IsMatch(cell.Text)) { rNo = cell.Text; continue; }
                                    titleParts.Add(cell.Text);
                                }
                                string rTitle = string.Join(" ", titleParts).Trim();
                                if (string.IsNullOrEmpty(rNo) && string.IsNullOrEmpty(rTitle)) continue;
                                if (string.IsNullOrEmpty(rNo) && !string.IsNullOrEmpty(ParseFloorSectionHint(rTitle)) && Regex.IsMatch(rTitle, "部分|图纸|分区"))
                                {
                                    secFloor = ParseFloorSectionHint(rTitle);
                                    continue;
                                }
                                if (IsCatalogNoiseRow(rNo, rTitle)) continue;
                                catalogDrawings.Add(new DrawingDraftItem
                                {
                                    Selected = true,
                                    DrawingNo = rNo,
                                    Title = string.IsNullOrEmpty(rTitle) ? rNo : rTitle,
                                    SheetSize = string.IsNullOrEmpty(rSheet) ? "A2" : rSheet.ToUpperInvariant(),
                                    DrawingScale = string.IsNullOrEmpty(rScale) ? "1:100" : rScale,
                                    Discipline = InferDisciplineFromDrawingNo(rNo, defaultDiscipline, rTitle),
                                    FloorName = !string.IsNullOrEmpty(secFloor) ? secFloor : ParseFloorSectionHint(rTitle),
                                    Source = "手动框选目录"
                                });
                            }
                        }
                    }
                }
                catch { }
            }

            // 优先采用精确的图纸目录表（表格 / 线框目录）；若无目录表再依次采用图框属性块与布局标签，彻底杜绝材料表编号混入
            List<DrawingDraftItem> chosen = catalogDrawings.Count > 0
                ? catalogDrawings
                : (titleBlockDrawings.Count > 0 ? titleBlockDrawings : layoutDrawings);

            foreach (DrawingDraftItem d in chosen)
            {
                addDrawing(d.DrawingNo, d.Title, d.SheetSize, d.DrawingScale, d.FloorName, d.Source);
            }
            return results;
        }

        public static void RefineProjectMetaFromDwg(Document doc, string archSpecText, ref string projCode, ref string projName)
        {
            string curName = (projName ?? "").Trim();
            string curCode = (projCode ?? "").Trim();
            bool nameLooksGeneric = string.IsNullOrEmpty(curName) ||
                                    curName.StartsWith("-") ||
                                    Regex.IsMatch(curName, @"封面|目录|设计说明|材料表|图纸目录|图集|节点表");
            if (nameLooksGeneric && !string.IsNullOrEmpty(archSpecText))
            {
                Match pm = Regex.Match(archSpecText, @"(?:工程项目名称|工程名称|项目名称)\s*[:：]\s*([^\r\n]+)");
                if (pm.Success)
                {
                    string cand = pm.Groups[1].Value.Trim();
                    // 截断同一行后续连着的 “2.2建设地点...”
                    cand = Regex.Replace(cand, @"\s*\d+\.\d+.*$", "").Trim();
                    if (cand.Length >= 3) curName = cand;
                }
            }

            if (nameLooksGeneric && doc != null)
            {
                try
                {
                    using (doc.LockDocument())
                    using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        BlockTable bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                        Regex projTitleRe = new Regex(@"([\u4e00-\u9fa5A-Za-z0-9（）()\-]{4,40}(?:项目一期|项目二期|项目|工程|综合楼|算力中心|大厦|中心|酒店|办公楼|写字楼|广场|园区|学校|医院)(?:[\u4e00-\u9fa5A-Za-z0-9\-]*综合楼|[\u4e00-\u9fa5A-Za-z0-9\-]*办公楼)?)$");
                        foreach (ObjectId btrId in bt)
                        {
                            BlockTableRecord btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                            if (!btr.IsLayout) continue;
                            foreach (ObjectId entId in btr)
                            {
                                Entity ent = tr.GetObject(entId, OpenMode.ForRead) as Entity;
                                string t = ent is DBText ? NormalizeCellText(((DBText)ent).TextString)
                                    : ent is MText ? NormalizeCellText(((MText)ent).Text)
                                    : "";
                                if (string.IsNullOrEmpty(t) || t.Length < 6 || t.Length > 50) continue;
                                if (Regex.IsMatch(t, @"图纸目录|设计说明|施工图|材料表|平面图|有限公司|设计院|建设单位")) continue;
                                Match pm2 = Regex.Match(t, @"(?:工程项目名称|工程名称|项目名称)\s*[:：]\s*(.+)$");
                                if (pm2.Success) { curName = pm2.Groups[1].Value.Trim(); break; }
                                if (projTitleRe.IsMatch(t) && t.Length > curName.Length)
                                {
                                    curName = t;
                                }
                            }
                            if (!string.IsNullOrEmpty(curName) && !curName.StartsWith("-") && !Regex.IsMatch(curName, @"封面|目录|设计说明|材料表"))
                                break;
                        }
                        tr.Commit();
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(curCode) || Regex.IsMatch(curCode, @"^\d{1,3}$"))
            {
                curCode = "PRJ-" + DateTime.Now.ToString("yyMMdd");
            }
            projCode = curCode;
            projName = curName;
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
            int drawingCnt;
            return PushDraftToWorkbench(
                baseUrl, projCode, projName, projectMode, dwgFile,
                "interior", "", null, spaces, true, openBrowser,
                out draftId, out pushedCount, out drawingCnt, out errorMsg, cadKey);
        }

        public static bool PushDraftToWorkbench(
            string baseUrl,
            string projCode,
            string projName,
            string projectMode,
            string dwgFile,
            string discipline,
            string archSpecText,
            List<DrawingDraftItem> drawings,
            List<SpaceDraftItem> spaces,
            bool mergeByProjectCode,
            bool openBrowser,
            out int draftId,
            out int pushedSpaceCount,
            out int pushedDrawingCount,
            out string errorMsg,
            string cadKey = null)
        {
            draftId = 0;
            pushedSpaceCount = 0;
            pushedDrawingCount = 0;
            errorMsg = "";

            string server = (baseUrl ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(server))
            {
                errorMsg = "工作台后端地址为空（默认 " + DEFAULT_SERVER_URL + "）";
                return false;
            }
            SaveServerUrl(server);

            string activeDisc = string.IsNullOrEmpty(discipline) ? "interior" : discipline.Trim().ToLowerInvariant();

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
                    item["discipline"] = activeDisc;
                    item["elevComplex"] = sp.ElevComplex;
                    item["elevSimple"] = sp.ElevSimple;
                    item["details"] = details;
                    if (!string.IsNullOrEmpty(sp.TagHandle)) item["tagHandle"] = sp.TagHandle;
                    if (!string.IsNullOrEmpty(sp.BoundaryLayer)) item["boundaryLayer"] = sp.BoundaryLayer;
                    selectedSpaces.Add(item);
                }
            }

            List<Dictionary<string, object>> selectedDrawings = new List<Dictionary<string, object>>();
            if (drawings != null)
            {
                foreach (DrawingDraftItem dr in drawings)
                {
                    if (!dr.Selected) continue;
                    string dNo = (dr.DrawingNo ?? "").Trim();
                    string dTitle = (dr.Title ?? "").Trim();
                    if (string.IsNullOrEmpty(dNo) && string.IsNullOrEmpty(dTitle)) continue;
                    Dictionary<string, object> dItem = new Dictionary<string, object>();
                    dItem["drawingNo"] = dNo;
                    dItem["title"] = string.IsNullOrEmpty(dTitle) ? dNo : dTitle;
                    dItem["sheetSize"] = string.IsNullOrEmpty(dr.SheetSize) ? "A2" : dr.SheetSize.Trim();
                    dItem["drawingScale"] = string.IsNullOrEmpty(dr.DrawingScale) ? "1:100" : dr.DrawingScale.Trim();
                    dItem["discipline"] = string.IsNullOrEmpty(dr.Discipline) ? activeDisc : dr.Discipline.Trim();
                    dItem["floorName"] = (dr.FloorName ?? "").Trim();
                    dItem["source"] = string.IsNullOrEmpty(dr.Source) ? "CAD图签提取" : dr.Source.Trim();
                    selectedDrawings.Add(dItem);
                }
            }

            string cleanArch = (archSpecText ?? "").Trim();
            if (selectedSpaces.Count == 0 && selectedDrawings.Count == 0 && string.IsNullOrEmpty(cleanArch))
            {
                errorMsg = "没有可推送的数据（请至少勾选 1 张图纸、1 个空间或提取工程概况）";
                return false;
            }

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["projectCode"] = (projCode ?? "").Trim();
            payload["projectName"] = (projName ?? "").Trim();
            payload["projectMode"] = string.Equals(projectMode, MODE_RESIDENTIAL, StringComparison.OrdinalIgnoreCase)
                ? MODE_RESIDENTIAL
                : MODE_COMMERCIAL;
            payload["discipline"] = activeDisc;
            payload["dwgFile"] = dwgFile ?? "";
            payload["mergeByProjectCode"] = mergeByProjectCode;
            payload["archSpecText"] = cleanArch;
            payload["drawings"] = selectedDrawings;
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
                    pushedSpaceCount = selectedSpaces.Count;
                    pushedDrawingCount = selectedDrawings.Count;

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
            string dwgFile = Path.GetFileName(doc.Name ?? "");
            string projCode = "", projName = "";
            ParseProjectInfoFromDwgName(dwgFile, out projCode, out projName);
            string specHint = ExtractArchSpecFromDwg(doc);
            RefineProjectMetaFromDwg(doc, specHint, ref projCode, ref projName);

            // 打开工作台提取窗时不再全图乱扫，仅带入图面已手动布置的 XY_SPACE_TAG 专属空间块；由用户手动框选或点击「自动拾取」才开始提取
            List<SpaceDraftItem> initialSpaces = new List<SpaceDraftItem>();
            try
            {
                List<ExtractedSpaceTag> tags = GetAllSpaceTagsInCurrentSpace(doc);
                foreach (ExtractedSpaceTag tag in tags)
                {
                    initialSpaces.Add(new SpaceDraftItem
                    {
                        Selected = !IsLikelyNonDesignSpace(tag.Name ?? ""),
                        Name = tag.Name,
                        Area = Math.Round(tag.Area, 2),
                        Scale = CalcScaleFromArea(tag.Area),
                        Source = "专属空间块",
                        ElevComplex = tag.ElevComplex,
                        ElevSimple = tag.ElevSimple,
                        DetailCeiling = tag.DetailCeiling,
                        DetailFloor = tag.DetailFloor,
                        DetailWall = tag.DetailWall,
                        DetailCabinet = tag.DetailCabinet,
                        DetailDoor = tag.DetailDoor,
                        TagHandle = tag.HandleStr,
                        BoundaryLayer = tag.BoundaryLayer
                    });
                }
            }
            catch { }

            ProjectSyncPreviewForm.ShowModeless(doc, projCode, projName, dwgFile, initialSpaces);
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

            // 图面尚未打专属块时，弹出干净的非模态窗口，由用户先框选范围或手动点自动拾取才开始扫描
            ProjectSyncPreviewForm.ShowModeless(doc, projCode, projName, dwgFile, new List<SpaceDraftItem>());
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
                Regex specMaterialLineRe = new Regex(@"(≤|≥|<|>|间距|螺栓|做法|墙裙|裸顶|顶面|墙面|涂料|耐火极限|营业面积|执行标准|规范|GB\s*/?\s*T?\s*\d+|设计说明|材料表|工程概况)", RegexOptions.Compiled);
                for (int i = 0; i < allTexts.Count; i++)
                {
                    if (usedTextIndices.Contains(i)) continue;
                    ExtractedTextItem t = allTexts[i];
                    if (t.SourceType == "表格文字") continue;
                    if (!string.IsNullOrEmpty(t.Tag) && IsTitleBlockTag(t.Tag)) continue;
                    if (specMaterialLineRe.IsMatch(t.Text)) continue;

                    double inlineArea = 0;
                    string candidate = ParseSpaceTextAndArea(t.Text, out inlineArea);
                    if (string.IsNullOrEmpty(candidate) || specMaterialLineRe.IsMatch(candidate)) continue;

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

            if (s.Length < 2 || s.Length > 16) return "";
            if (Regex.IsMatch(s, @"^[+\-±]?\d+(\.\d+)?$")) return "";
            if (Regex.IsMatch(s, @"^[A-Za-z0-9\-_/.:×xX\*]+$")) return "";
            if (Regex.IsMatch(s, @"^1:\d+$")) return "";
            if (Regex.IsMatch(s, @"[，；：。！？]|同时|满足|用于|具体参数|内侧|外侧|防火时间|隔断时|室外|详见|见[建水电暖]施|耐火极限|小时")) return "";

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
            if (string.IsNullOrEmpty(name)) return false;
            if (!name.Contains("电梯厅") && (name.Contains("电梯") || name.Contains("客梯") || name.Contains("货梯") || name.Contains("消防梯")))
                return true;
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
        private static ProjectSyncPreviewForm _activeInstance;

        private Document _doc;
        private string _dwgFile;
        private readonly List<SpaceDraftItem> _spaces;
        private readonly List<DrawingDraftItem> _drawings;
        private string _archSpecText;

        private TextBox _txtServer;
        private TextBox _txtCadKey;
        private TextBox _txtCode;
        private TextBox _txtName;
        private ComboBox _cmbMode;
        private ComboBox _cmbDiscipline;
        private CheckBox _chkMergeByCode;
        private CheckBox _chkFilterNonDesign;
        private Label _lblActiveDwg;
        private TabControl _tabs;
        private DataGridView _drawingsGrid;
        private TextBox _txtArchSpec;
        private DataGridView _grid;
        private Label _lblStats;

        private static readonly string[] DISC_KEYS = new string[] { "interior", "concept", "electrical", "plumbing", "hvac" };
        private static readonly string[] DISC_LABELS = new string[] { "精装施工图 (IN)", "精装方案 (FA)", "电气专业 (EL)", "给排水专业 (PS)", "暖通空调 (HV)" };

        public static void ShowModeless(Document doc, string code, string name, string dwgFile, List<SpaceDraftItem> spaces)
        {
            if (_activeInstance != null && !_activeInstance.IsDisposed)
            {
                _activeInstance.AttachActiveDoc(doc ?? AcadApp.DocumentManager.MdiActiveDocument);
                if (_activeInstance.WindowState == FormWindowState.Minimized)
                {
                    _activeInstance.WindowState = FormWindowState.Normal;
                }
                _activeInstance.Show();
                _activeInstance.Activate();
                return;
            }
            _activeInstance = new ProjectSyncPreviewForm(doc, code, name, dwgFile, spaces);
            AcadApp.ShowModelessDialog(_activeInstance);
        }

        public ProjectSyncPreviewForm(Document doc, string code, string name, string dwgFile, List<SpaceDraftItem> spaces)
        {
            _doc = doc ?? AcadApp.DocumentManager.MdiActiveDocument;
            _dwgFile = dwgFile ?? "";
            _spaces = spaces ?? new List<SpaceDraftItem>();
            string defaultDisc = InferDisciplineFromDwgName(_dwgFile);
            // 打开时保持干净状态：不自动全图扫描目录、概况或散落文字，先由用户指定框选范围或手动点“自动拾取”才开始扫描
            _drawings = new List<DrawingDraftItem>();
            _archSpecText = "";

            InitializeUI(code, name, defaultDisc);
            BindDrawingsGrid();
            BindGrid();

            try
            {
                AcadApp.DocumentManager.DocumentActivated += OnCadDocumentActivated;
            }
            catch { }
        }

        private Document GetActiveDoc()
        {
            return AcadApp.DocumentManager.MdiActiveDocument ?? _doc;
        }

        private string GetActiveDwgFileName()
        {
            Document d = GetActiveDoc();
            if (d != null && !string.IsNullOrEmpty(d.Name))
            {
                _dwgFile = Path.GetFileName(d.Name);
            }
            return _dwgFile ?? "";
        }

        private void AttachActiveDoc(Document d)
        {
            if (d != null)
            {
                _doc = d;
                if (!string.IsNullOrEmpty(d.Name)) _dwgFile = Path.GetFileName(d.Name);
            }
            if (_lblActiveDwg != null && !this.IsDisposed)
            {
                _lblActiveDwg.Text = "当前CAD活动图纸: " + (string.IsNullOrEmpty(_dwgFile) ? "(未命名)" : _dwgFile) + "  （支持自由切换CAD图纸、缩放视图后再框选/追加提取）";
            }
        }

        private void OnCadDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            if (this.IsDisposed) return;
            Action upd = delegate { AttachActiveDoc(e != null ? e.Document : AcadApp.DocumentManager.MdiActiveDocument); };
            if (this.InvokeRequired)
            {
                try { this.BeginInvoke(upd); } catch { }
            }
            else upd();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try
            {
                AcadApp.DocumentManager.DocumentActivated -= OnCadDocumentActivated;
            }
            catch { }
            if (_activeInstance == this) _activeInstance = null;
            base.OnFormClosed(e);
        }

        private static string InferDisciplineFromDwgName(string dwgFile)
        {
            string s = (dwgFile ?? "").ToUpperInvariant();
            if (s.Contains("方案") || s.Contains("CONCEPT")) return "concept";
            if (s.Contains("电气") || s.Contains("强电") || s.Contains("弱电") || s.Contains("照明")) return "electrical";
            if (s.Contains("给排水") || s.Contains("水施")) return "plumbing";
            if (s.Contains("暖通") || s.Contains("空调") || s.Contains("HVAC")) return "hvac";
            return "interior";
        }

        private string GetSelectedDiscipline()
        {
            int idx = _cmbDiscipline != null ? _cmbDiscipline.SelectedIndex : 0;
            if (idx >= 0 && idx < DISC_KEYS.Length) return DISC_KEYS[idx];
            return "interior";
        }

        private void InitializeUI(string code, string name, string defaultDisc)
        {
            string pendingTag = ProjectSyncService.HasPendingNextDll() ? " [检测到新版待重启CAD生效]" : "";
            this.Text = "XY工具箱 → CAD图签目录 / 工程概况 / 空间分专业提取推送" + pendingTag;
            this.Size = new Size(1040, 650);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new System.Drawing.Font("Microsoft YaHei UI", 9F);

            Panel topPanel = new Panel { Dock = DockStyle.Top, Height = 132, Padding = new Padding(12), BackColor = WinColor.FromArgb(248, 250, 252) };

            Label l1 = new Label { Text = "工作台地址:", Location = new Point(14, 15), Width = 78 };
            _txtServer = new TextBox { Location = new Point(95, 12), Width = 235, Text = ProjectSyncService.LoadServerUrl() };

            Label l2 = new Label { Text = "项目编号:", Location = new Point(342, 15), Width = 66 };
            _txtCode = new TextBox { Location = new Point(410, 12), Width = 148, Text = code };

            Label lMode = new Label { Text = "业态模式:", Location = new Point(570, 15), Width = 64 };
            _cmbMode = new ComboBox
            {
                Location = new Point(636, 12),
                Width = 152,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbMode.Items.AddRange(new object[] { "工装模式（办公/商业）", "家装模式（私宅/住宅）" });
            bool isInitRes = ProjectSyncService.LoadProjectMode() == ProjectSyncService.MODE_RESIDENTIAL;
            _cmbMode.SelectedIndex = isInitRes ? 1 : 0;
            _cmbMode.SelectedIndexChanged += delegate
            {
                ProjectSyncService.SaveProjectMode(GetSelectedProjectMode());
            };

            Button btnReapplyMode = new Button
            {
                Text = "按模式重算空间值",
                Location = new Point(798, 11),
                Width = 128,
                Height = 25
            };
            btnReapplyMode.Click += OnReapplyModeToDraft;

            Label l3 = new Label { Text = "项目名称:", Location = new Point(14, 48), Width = 78 };
            _txtName = new TextBox { Location = new Point(95, 45), Width = 280, Text = name };

            Label lDisc = new Label { Text = "本次推送专业:", Location = new Point(386, 48), Width = 88 };
            _cmbDiscipline = new ComboBox
            {
                Location = new Point(476, 45),
                Width = 148,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbDiscipline.Items.AddRange(DISC_LABELS);
            int dIdx = Array.IndexOf(DISC_KEYS, defaultDisc);
            _cmbDiscipline.SelectedIndex = dIdx >= 0 ? dIdx : 0;

            Label lKey = new Label { Text = "推送密钥(选填):", Location = new Point(634, 48), Width = 96 };
            _txtCadKey = new TextBox { Location = new Point(732, 45), Width = 194, Text = ProjectSyncService.LoadCadKey() };

            _chkMergeByCode = new CheckBox
            {
                Text = "同一「项目编号」分专业增量合入工作台草稿（支持先推精装DWG，再切电气/水暖DWG合并推送）",
                Location = new Point(14, 82),
                Width = 710,
                Checked = true
            };

            Button btnAutoAll = new Button
            {
                Text = "全图自动拾取（目录 + 概况）",
                Location = new Point(732, 76),
                Width = 210,
                Height = 28,
                BackColor = WinColor.FromArgb(5, 150, 105),
                ForeColor = WinColor.White,
                Font = new System.Drawing.Font("Microsoft YaHei UI", 9F, System.Drawing.FontStyle.Bold),
                FlatStyle = FlatStyle.Flat
            };
            btnAutoAll.FlatAppearance.BorderSize = 0;
            btnAutoAll.Click += delegate
            {
                Document activeDoc = GetActiveDoc();
                string dDisc = GetSelectedDiscipline();
                List<DrawingDraftItem> dwgs = ProjectSyncService.ExtractDrawingsFromDwg(activeDoc, dDisc);
                string spec = ProjectSyncService.ExtractArchSpecFromDwg(activeDoc);
                _drawings.Clear();
                _drawings.AddRange(dwgs);
                BindDrawingsGrid();
                if (!string.IsNullOrEmpty(spec)) _txtArchSpec.Text = spec;
                string c = _txtCode.Text;
                string n = _txtName.Text;
                ProjectSyncService.RefineProjectMetaFromDwg(activeDoc, spec, ref c, ref n);
                _txtCode.Text = c;
                _txtName.Text = n;

                bool hasExplicitRoomTags = _spaces.Exists(s => string.Equals(s.Source, "专属空间块", StringComparison.OrdinalIgnoreCase));
                if (!hasExplicitRoomTags && _drawings.Count > 0)
                {
                    bool filterNon = _chkFilterNonDesign == null || _chkFilterNonDesign.Checked;
                    _spaces.Clear();
                    _spaces.AddRange(ProjectSyncService.ExtractSpacesFromDrawingCatalog(_drawings, filterNon));
                    BindGrid();
                }
                UpdateStatsLabel();
            };

            _lblActiveDwg = new Label
            {
                Text = "当前CAD: " + (string.IsNullOrEmpty(_dwgFile) ? "(未命名)" : _dwgFile) + "  （已开启按需提取：请点蓝色「框选范围」或绿色「自动拾取」开始扫描）",
                Location = new Point(14, 108),
                Width = 960,
                ForeColor = WinColor.FromArgb(29, 78, 216)
            };

            topPanel.Controls.AddRange(new Control[]
            {
                l1, _txtServer, l2, _txtCode, lMode, _cmbMode, btnReapplyMode,
                l3, _txtName, lDisc, _cmbDiscipline, lKey, _txtCadKey,
                _chkMergeByCode, btnAutoAll, _lblActiveDwg
            });

            _tabs = new TabControl { Dock = DockStyle.Fill };

            // --- Tab 1: 图纸目录（图号 / 图名 / 图幅 / 比例 / 专业） ---
            TabPage tabDrawings = new TabPage(string.Format("1. 图纸目录（图号/图名 · {0}张）", _drawings.Count));
            Panel dwgToolbar = new Panel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(6), BackColor = WinColor.FromArgb(241, 245, 249) };
            Button btnBoxDwgs = new Button
            {
                Text = "框选目录(覆盖)",
                Location = new Point(8, 6),
                Width = 104,
                Height = 26,
                BackColor = WinColor.FromArgb(37, 99, 235),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnBoxDwgs.FlatAppearance.BorderSize = 0;
            btnBoxDwgs.Click += delegate
            {
                Document activeDoc = GetActiveDoc();
                this.Hide();
                try
                {
                    ProjectSyncService.CadRectBounds box;
                    if (ProjectSyncService.PromptCadRectBox(activeDoc, "图纸目录（覆盖当前列表）", out box))
                    {
                        List<DrawingDraftItem> picked = ProjectSyncService.ExtractDrawingsFromDwg(activeDoc, GetSelectedDiscipline(), box);
                        _drawings.Clear();
                        _drawings.AddRange(picked);
                        BindDrawingsGrid();
                        bool hasExplicitRoomTags = _spaces.Exists(s => string.Equals(s.Source, "专属空间块", StringComparison.OrdinalIgnoreCase));
                        if (!hasExplicitRoomTags && _drawings.Count > 0)
                        {
                            _spaces.Clear();
                            _spaces.AddRange(ProjectSyncService.ExtractSpacesFromDrawingCatalog(_drawings));
                            BindGrid();
                        }
                    }
                }
                finally
                {
                    this.Show();
                    this.Activate();
                }
            };
            Button btnAppendBoxDwgs = new Button { Text = "+ 框选加选图纸", Location = new Point(116, 6), Width = 108, Height = 26 };
            btnAppendBoxDwgs.Click += delegate
            {
                SyncDrawingsGrid();
                Document activeDoc = GetActiveDoc();
                this.Hide();
                try
                {
                    ProjectSyncService.CadRectBounds box;
                    if (ProjectSyncService.PromptCadRectBox(activeDoc, "追加图纸目录", out box))
                    {
                        List<DrawingDraftItem> picked = ProjectSyncService.ExtractDrawingsFromDwg(activeDoc, GetSelectedDiscipline(), box);
                        HashSet<string> existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (DrawingDraftItem d in _drawings) existing.Add((d.DrawingNo ?? "") + "::" + (d.Title ?? ""));
                        foreach (DrawingDraftItem d in picked)
                        {
                            string k = (d.DrawingNo ?? "") + "::" + (d.Title ?? "");
                            if (existing.Add(k)) _drawings.Add(d);
                        }
                        BindDrawingsGrid();
                    }
                }
                finally
                {
                    this.Show();
                    this.Activate();
                }
            };
            Button btnRescanDwgs = new Button
            {
                Text = "自动拾取全图目录",
                Location = new Point(228, 6),
                Width = 122,
                Height = 26,
                BackColor = WinColor.FromArgb(5, 150, 105),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnRescanDwgs.FlatAppearance.BorderSize = 0;
            btnRescanDwgs.Click += delegate
            {
                Document activeDoc = GetActiveDoc();
                _drawings.Clear();
                _drawings.AddRange(ProjectSyncService.ExtractDrawingsFromDwg(activeDoc, GetSelectedDiscipline()));
                BindDrawingsGrid();
                bool hasExplicitRoomTags = _spaces.Exists(s => string.Equals(s.Source, "专属空间块", StringComparison.OrdinalIgnoreCase));
                if (!hasExplicitRoomTags && _drawings.Count > 0)
                {
                    _spaces.Clear();
                    _spaces.AddRange(ProjectSyncService.ExtractSpacesFromDrawingCatalog(_drawings));
                    BindGrid();
                }
            };
            Button btnAddDwgRow = new Button { Text = "+ 手动加行", Location = new Point(354, 6), Width = 80, Height = 26 };
            btnAddDwgRow.Click += delegate
            {
                _drawingsGrid.Rows.Add(true, "", "", GetSelectedDiscipline(), "A2", "1:100", "", "手动录入");
                UpdateStatsLabel();
            };
            Button btnSelAllDwgs = new Button { Text = "全选/反选", Location = new Point(438, 6), Width = 76, Height = 26 };
            btnSelAllDwgs.Click += delegate
            {
                bool anyOff = false;
                foreach (DataGridViewRow r in _drawingsGrid.Rows)
                {
                    if (!r.IsNewRow && !Convert.ToBoolean(r.Cells[0].Value)) { anyOff = true; break; }
                }
                foreach (DataGridViewRow r in _drawingsGrid.Rows)
                {
                    if (!r.IsNewRow) r.Cells[0].Value = anyOff;
                }
                UpdateStatsLabel();
            };
            Button btnDropUncheckedDwgs = new Button { Text = "删除未勾选项", Location = new Point(518, 6), Width = 94, Height = 26 };
            btnDropUncheckedDwgs.Click += delegate
            {
                SyncDrawingsGrid();
                _drawings.RemoveAll(d => !d.Selected);
                BindDrawingsGrid();
            };
            Button btnSyncDiscToChecked = new Button { Text = "勾选行设为上方专业", Location = new Point(616, 6), Width = 132, Height = 26 };
            btnSyncDiscToChecked.Click += delegate
            {
                string disc = GetSelectedDiscipline();
                foreach (DataGridViewRow r in _drawingsGrid.Rows)
                {
                    if (!r.IsNewRow && Convert.ToBoolean(r.Cells[0].Value))
                    {
                        r.Cells[3].Value = disc;
                    }
                }
                UpdateStatsLabel();
            };
            Label lDwgHint = new Label
            {
                Text = "可下拉改专业 / 双击改图幅比例",
                Location = new Point(754, 11),
                Width = 250,
                ForeColor = WinColor.FromArgb(71, 85, 105)
            };
            dwgToolbar.Controls.AddRange(new Control[] { btnBoxDwgs, btnAppendBoxDwgs, btnRescanDwgs, btnAddDwgRow, btnSelAllDwgs, btnDropUncheckedDwgs, btnSyncDiscToChecked, lDwgHint });

            _drawingsGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = true,
                AllowUserToDeleteRows = true,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = WinColor.White
            };
            DataGridViewComboBoxColumn colDisc = new DataGridViewComboBoxColumn
            {
                HeaderText = "专业(可下拉选择)",
                FillWeight = 14,
                FlatStyle = FlatStyle.Flat
            };
            colDisc.Items.AddRange(new object[] { "interior", "concept", "electrical", "plumbing", "hvac" });

            _drawingsGrid.Columns.AddRange(new DataGridViewColumn[]
            {
                new DataGridViewCheckBoxColumn { HeaderText = "纳入", FillWeight = 6 },
                new DataGridViewTextBoxColumn { HeaderText = "图号", FillWeight = 14 },
                new DataGridViewTextBoxColumn { HeaderText = "图纸名称", FillWeight = 32 },
                colDisc,
                new DataGridViewTextBoxColumn { HeaderText = "图幅", FillWeight = 7 },
                new DataGridViewTextBoxColumn { HeaderText = "比例", FillWeight = 9 },
                new DataGridViewTextBoxColumn { HeaderText = "楼层", FillWeight = 8 },
                new DataGridViewTextBoxColumn { HeaderText = "来源", FillWeight = 10, ReadOnly = true }
            });
            _drawingsGrid.DataError += delegate { };
            _drawingsGrid.CellValueChanged += delegate { UpdateStatsLabel(); };
            _drawingsGrid.CurrentCellDirtyStateChanged += delegate
            {
                if (_drawingsGrid.IsCurrentCellDirty) _drawingsGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            tabDrawings.Controls.Add(_drawingsGrid);
            tabDrawings.Controls.Add(dwgToolbar);

            // --- Tab 2: 工程概况与设计总说明 ---
            TabPage tabSpec = new TabPage("2. 工程概况与设计说明");
            Panel specToolbar = new Panel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(6), BackColor = WinColor.FromArgb(241, 245, 249) };
            Button btnBoxSpec = new Button
            {
                Text = "框选工程概况区",
                Location = new Point(8, 6),
                Width = 122,
                Height = 26,
                BackColor = WinColor.FromArgb(37, 99, 235),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnBoxSpec.FlatAppearance.BorderSize = 0;
            btnBoxSpec.Click += delegate
            {
                Document activeDoc = GetActiveDoc();
                this.Hide();
                try
                {
                    ProjectSyncService.CadRectBounds box;
                    if (ProjectSyncService.PromptCadRectBox(activeDoc, "工程概况", out box))
                    {
                        string boxText = ProjectSyncService.ExtractArchSpecFromDwg(activeDoc, box);
                        if (!string.IsNullOrEmpty(boxText))
                        {
                            _txtArchSpec.Text = boxText;
                            string c = _txtCode.Text;
                            string n = _txtName.Text;
                            ProjectSyncService.RefineProjectMetaFromDwg(activeDoc, boxText, ref c, ref n);
                            _txtCode.Text = c;
                            _txtName.Text = n;
                            UpdateStatsLabel();
                        }
                        else
                        {
                            MessageBox.Show("所选框选范围内未检测到文字实体，请确保框选角点包住了概况文字。", "框选提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                    }
                }
                finally
                {
                    this.Show();
                    this.Activate();
                }
            };
            Button btnRescanSpec = new Button
            {
                Text = "自动拾取概况段落",
                Location = new Point(136, 6),
                Width = 134,
                Height = 26,
                BackColor = WinColor.FromArgb(5, 150, 105),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnRescanSpec.FlatAppearance.BorderSize = 0;
            btnRescanSpec.Click += delegate
            {
                _txtArchSpec.Text = ProjectSyncService.ExtractArchSpecFromDwg(GetActiveDoc());
                UpdateStatsLabel();
            };
            Label lSpecHint = new Label
            {
                Text = "点击「框选工程概况区」可精准只提取红框范围；推送后将挂载到工作台自动拆解楼栋楼层。",
                Location = new Point(276, 11),
                Width = 700,
                ForeColor = WinColor.FromArgb(71, 85, 105)
            };
            specToolbar.Controls.AddRange(new Control[] { btnBoxSpec, btnRescanSpec, lSpecHint });
            _txtArchSpec = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new System.Drawing.Font("Microsoft YaHei UI", 9.5F),
                Text = _archSpecText ?? ""
            };
            _txtArchSpec.TextChanged += delegate { UpdateStatsLabel(); };
            tabSpec.Controls.Add(_txtArchSpec);
            tabSpec.Controls.Add(specToolbar);

            // --- Tab 3: 空间清单（XYSP / 框选点选文字 / 闭合边线 / 图纸目录） ---
            TabPage tabSpaces = new TabPage(string.Format("3. 空间工作量清单（{0}个）", _spaces.Count));
            Panel spaceToolbar = new Panel { Dock = DockStyle.Top, Height = 64, Padding = new Padding(6), BackColor = WinColor.FromArgb(241, 245, 249) };
            Button btnPickTextSpaces = new Button
            {
                Text = "+ 框选/点选文字加选",
                Location = new Point(8, 5),
                Width = 148,
                Height = 26,
                BackColor = WinColor.FromArgb(37, 99, 235),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnPickTextSpaces.FlatAppearance.BorderSize = 0;
            btnPickTextSpaces.Click += delegate
            {
                SyncGridToSpaces();
                Document activeDoc = GetActiveDoc();
                bool filterNon = _chkFilterNonDesign == null || _chkFilterNonDesign.Checked;
                this.Hide();
                try
                {
                    List<SpaceDraftItem> picked = ProjectSyncService.PickRoomTextsFromCad(activeDoc, filterNon, GetSelectedProjectMode());
                    if (picked.Count > 0)
                    {
                        HashSet<string> existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (SpaceDraftItem sp in _spaces) existingNames.Add((sp.Name ?? "").Trim());
                        foreach (SpaceDraftItem sp in picked)
                        {
                            string nm = (sp.Name ?? "").Trim();
                            if (!string.IsNullOrEmpty(nm) && existingNames.Add(nm))
                            {
                                _spaces.Add(sp);
                            }
                        }
                        BindGrid();
                    }
                }
                finally
                {
                    this.Show();
                    this.Activate();
                }
            };
            Button btnAppendBoxSpaces = new Button { Text = "+ 框选平面闭合区", Location = new Point(162, 5), Width = 124, Height = 26 };
            btnAppendBoxSpaces.Click += delegate
            {
                SyncGridToSpaces();
                Document activeDoc = GetActiveDoc();
                bool filterNon = _chkFilterNonDesign == null || _chkFilterNonDesign.Checked;
                this.Hide();
                try
                {
                    ProjectSyncService.CadRectBounds box;
                    if (ProjectSyncService.PromptCadRectBox(activeDoc, "加选空间平面区域（保留现有并追加）", out box))
                    {
                        List<SpaceDraftItem> picked = ProjectSyncService.ExtractSpacesFromBox(activeDoc, box, filterNon);
                        HashSet<string> existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (SpaceDraftItem sp in _spaces) existingNames.Add((sp.Name ?? "").Trim());
                        foreach (SpaceDraftItem sp in picked)
                        {
                            string nm = (sp.Name ?? "").Trim();
                            if (!string.IsNullOrEmpty(nm) && existingNames.Add(nm))
                            {
                                _spaces.Add(sp);
                            }
                        }
                        BindGrid();
                    }
                }
                finally
                {
                    this.Show();
                    this.Activate();
                }
            };
            Button btnCatalogSpaces = new Button { Text = "按目录提取空间", Location = new Point(292, 5), Width = 112, Height = 26 };
            btnCatalogSpaces.Click += delegate
            {
                SyncDrawingsGrid();
                bool filterNon = _chkFilterNonDesign == null || _chkFilterNonDesign.Checked;
                _spaces.Clear();
                _spaces.AddRange(ProjectSyncService.ExtractSpacesFromDrawingCatalog(_drawings, filterNon));
                BindGrid();
            };
            Button btnAutoScanAllSpaces = new Button
            {
                Text = "全图自动拾取空间",
                Location = new Point(410, 5),
                Width = 128,
                Height = 26,
                BackColor = WinColor.FromArgb(5, 150, 105),
                ForeColor = WinColor.White,
                FlatStyle = FlatStyle.Flat
            };
            btnAutoScanAllSpaces.FlatAppearance.BorderSize = 0;
            btnAutoScanAllSpaces.Click += delegate
            {
                Document activeDoc = GetActiveDoc();
                if (activeDoc == null) return;
                string tmpCode, tmpName, tmpFile;
                List<SpaceDraftItem> scanned;
                ProjectSyncService.ExtractCurrentSpaceDraft(activeDoc, out tmpCode, out tmpName, out tmpFile, out scanned);
                bool filterNon = _chkFilterNonDesign == null || _chkFilterNonDesign.Checked;
                if (filterNon)
                {
                    scanned.RemoveAll(s => ProjectSyncService.IsLikelyNonDesignSpace(s.Name ?? ""));
                }
                else
                {
                    foreach (SpaceDraftItem s in scanned) s.Selected = true;
                }
                _spaces.Clear();
                _spaces.AddRange(scanned);
                BindGrid();
            };
            Button btnAddSpaceRow = new Button { Text = "+ 手动加行", Location = new Point(544, 5), Width = 84, Height = 26 };
            btnAddSpaceRow.Click += delegate
            {
                SpaceDraftItem blank = new SpaceDraftItem
                {
                    Selected = true,
                    Name = "新增空间",
                    Area = 0,
                    Scale = "medium",
                    Source = "手动录入"
                };
                ProjectSyncService.ApplyPresetToDraft(blank, GetSelectedProjectMode());
                _spaces.Add(blank);
                BindGrid();
            };
            Button btnDropUncheckedSpaces = new Button { Text = "删除未勾选项", Location = new Point(634, 5), Width = 96, Height = 26 };
            btnDropUncheckedSpaces.Click += delegate
            {
                SyncGridToSpaces();
                _spaces.RemoveAll(s => !s.Selected);
                BindGrid();
            };
            _chkFilterNonDesign = new CheckBox
            {
                Text = "自动屏蔽非精装空间（强电井/弱电间/空调机房/排烟井/楼梯等）",
                Location = new Point(10, 36),
                Width = 395,
                Checked = true
            };
            _chkFilterNonDesign.CheckedChanged += delegate
            {
                bool on = _chkFilterNonDesign.Checked;
                foreach (DataGridViewRow r in _grid.Rows)
                {
                    if (r.IsNewRow) continue;
                    string spName = Convert.ToString(r.Cells[1].Value ?? "").Trim();
                    if (ProjectSyncService.IsLikelyNonDesignSpace(spName))
                    {
                        r.Cells[0].Value = !on;
                    }
                }
                UpdateStatsLabel();
            };
            Label lSpaceHint = new Label
            {
                Text = "框选/点选自动过滤墙体图元只选中文字；取消左侧勾选可保留机电井道。",
                Location = new Point(412, 39),
                Width = 580,
                ForeColor = WinColor.FromArgb(71, 85, 105)
            };
            spaceToolbar.Controls.AddRange(new Control[]
            {
                btnPickTextSpaces, btnAppendBoxSpaces, btnCatalogSpaces, btnAutoScanAllSpaces,
                btnAddSpaceRow, btnDropUncheckedSpaces, _chkFilterNonDesign, lSpaceHint
            });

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
            tabSpaces.Controls.Add(_grid);
            tabSpaces.Controls.Add(spaceToolbar);

            _tabs.TabPages.AddRange(new TabPage[] { tabDrawings, tabSpec, tabSpaces });

            Panel bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(12, 10, 12, 10), BackColor = WinColor.FromArgb(248, 250, 252) };
            Panel rightBtnPanel = new Panel { Dock = DockStyle.Right, Width = 266 };
            Button btnSendOnly = new Button { Text = "推送暂存草稿", Location = new Point(4, 2), Width = 104, Height = 32 };
            btnSendOnly.Click += delegate { SendToWorkbench(false); };

            Button btnSendOpen = new Button
            {
                Text = "推送并打开工作台",
                Location = new Point(114, 2),
                Width = 148,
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

            Button btnSelectAll = new Button { Text = "空间全选/反选", Location = new Point(156, 2), Width = 106, Height = 32 };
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
                Location = new Point(272, 9),
                Width = 440,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                AutoEllipsis = true,
                ForeColor = WinColor.FromArgb(29, 78, 216)
            };

            leftBottomPanel.Controls.AddRange(new Control[] { btnPickMore, btnSelectAll, _lblStats });
            bottomPanel.Controls.Add(leftBottomPanel);
            bottomPanel.Controls.Add(rightBtnPanel);

            this.Controls.Add(_tabs);
            this.Controls.Add(topPanel);
            this.Controls.Add(bottomPanel);
        }

        private void BindDrawingsGrid()
        {
            _drawingsGrid.Rows.Clear();
            foreach (DrawingDraftItem dr in _drawings)
            {
                _drawingsGrid.Rows.Add(
                    dr.Selected,
                    dr.DrawingNo ?? "",
                    dr.Title ?? "",
                    dr.Discipline ?? "interior",
                    dr.SheetSize ?? "A2",
                    dr.DrawingScale ?? "1:100",
                    dr.FloorName ?? "",
                    dr.Source ?? "CAD提取"
                );
            }
            if (_tabs != null && _tabs.TabPages.Count > 0)
            {
                _tabs.TabPages[0].Text = string.Format("1. 图纸目录（图号/图名 · {0}张）", _drawings.Count);
            }
            UpdateStatsLabel();
        }

        private void SyncDrawingsGrid()
        {
            _drawingsGrid.EndEdit();
            _drawings.Clear();
            foreach (DataGridViewRow r in _drawingsGrid.Rows)
            {
                if (r.IsNewRow) continue;
                string dNo = Convert.ToString(r.Cells[1].Value ?? "").Trim();
                string dTitle = Convert.ToString(r.Cells[2].Value ?? "").Trim();
                if (string.IsNullOrEmpty(dNo) && string.IsNullOrEmpty(dTitle)) continue;
                _drawings.Add(new DrawingDraftItem
                {
                    Selected = Convert.ToBoolean(r.Cells[0].Value),
                    DrawingNo = dNo,
                    Title = string.IsNullOrEmpty(dTitle) ? dNo : dTitle,
                    Discipline = Convert.ToString(r.Cells[3].Value ?? GetSelectedDiscipline()).Trim(),
                    SheetSize = Convert.ToString(r.Cells[4].Value ?? "A2").Trim(),
                    DrawingScale = Convert.ToString(r.Cells[5].Value ?? "1:100").Trim(),
                    FloorName = Convert.ToString(r.Cells[6].Value ?? "").Trim(),
                    Source = Convert.ToString(r.Cells[7].Value ?? "手工录入").Trim()
                });
            }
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
            if (_tabs != null && _tabs.TabPages.Count > 2)
            {
                _tabs.TabPages[2].Text = string.Format("3. 空间工作量清单（{0}个）", _spaces.Count);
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
            if (_lblStats == null) return;
            int dwgCnt = 0;
            if (_drawingsGrid != null)
            {
                foreach (DataGridViewRow r in _drawingsGrid.Rows)
                {
                    if (!r.IsNewRow && Convert.ToBoolean(r.Cells[0].Value)) dwgCnt++;
                }
            }
            int spCnt = 0;
            double sumArea = 0;
            if (_grid != null)
            {
                foreach (DataGridViewRow r in _grid.Rows)
                {
                    if (r.IsNewRow) continue;
                    if (Convert.ToBoolean(r.Cells[0].Value))
                    {
                        spCnt++;
                        double a;
                        if (double.TryParse(Convert.ToString(r.Cells[2].Value), out a)) sumArea += a;
                    }
                }
            }
            int specLen = _txtArchSpec != null ? _txtArchSpec.Text.Trim().Length : 0;
            _lblStats.Text = string.Format("已选图纸 {0} 张 · 空间 {1} 个({2:F1}㎡) · 概况说明 {3} 字", dwgCnt, spCnt, sumArea, specLen);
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
            Document activeDoc = GetActiveDoc();
            if (activeDoc == null) return;
            this.Hide();
            try
            {
                List<SpaceDraftItem> extra = ProjectSyncService.PickRoomsByTraceBoundary(activeDoc, activeDoc.Editor);
                foreach (SpaceDraftItem sp in extra) _spaces.Add(sp);
                BindGrid();
                if (_tabs != null && _tabs.TabPages.Count > 2) _tabs.SelectedIndex = 2;
            }
            finally
            {
                this.Show();
                this.Activate();
            }
        }

        private void SendToWorkbench(bool openBrowser)
        {
            SyncDrawingsGrid();
            SyncGridToSpaces();
            string specText = _txtArchSpec != null ? _txtArchSpec.Text : "";
            int draftId, pushedSpaceCnt, pushedDwgCnt;
            string errMsg;
            if (ProjectSyncService.PushDraftToWorkbench(
                _txtServer.Text,
                _txtCode.Text,
                _txtName.Text,
                GetSelectedProjectMode(),
                GetActiveDwgFileName(),
                GetSelectedDiscipline(),
                specText,
                _drawings,
                _spaces,
                _chkMergeByCode == null || _chkMergeByCode.Checked,
                openBrowser,
                out draftId,
                out pushedSpaceCnt,
                out pushedDwgCnt,
                out errMsg,
                _txtCadKey != null ? _txtCadKey.Text : null))
            {
                if (!openBrowser)
                {
                    MessageBox.Show(string.Format(
                        "已推送至工作台（草稿 #{0} · 专业：{1}）！\n本次图纸：{2} 张 · 空间：{3} 个\n\n本窗口保持打开，您可直接切换其他 CAD 图纸继续提取追加，或点击「推送并打开工作台」。",
                        draftId, GetSelectedDiscipline(), pushedDwgCnt, pushedSpaceCnt));
                }
                else
                {
                    this.Close();
                }
            }
            else
            {
                MessageBox.Show("发送失败：\n" + errMsg, "联动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
