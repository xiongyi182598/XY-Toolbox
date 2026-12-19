using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using XY_Deepening_Toolbox;
using Font = System.Drawing.Font;

namespace XY_Toolbox
{
    /// <summary>
    /// 图块与文字转正纠偏配置持久化 & 旋转/镜像实时自动守卫
    /// </summary>
    public static class BlockTextUprightConfig
    {
        public static int Mode = 0;          // 0=成组协同, 1=单字原地, 2=仅防倒置, 3=整块回正
        public static int AngleMode = 0;     // 0=随UCS水平(0度), 1=自定义角度
        public static double CustomDeg = 0;  // 自定义角度(度)
        public static bool AutoGuard = false;// 是否开启旋转/镜像自动守卫
        public static bool AutoMatchTypes = true; // 是否自动匹配全部文字类型
        public static bool TargetAttrText = true; // 块属性文字
        public static bool TargetBlockText = true;// 块内普通文字
        public static bool TargetLooseText = true;// 散落独立文字
        public static bool TargetMLeader = true;  // 多重引线文字
        public static bool TargetNestedBlock = true;// 递归嵌套块
        private static bool _loaded = false;

        public static bool EffectiveAttr { get { return AutoMatchTypes || TargetAttrText; } }
        public static bool EffectiveBlockText { get { return AutoMatchTypes || TargetBlockText; } }
        public static bool EffectiveLooseText { get { return AutoMatchTypes || TargetLooseText; } }
        public static bool EffectiveMLeader { get { return AutoMatchTypes || TargetMLeader; } }
        public static bool EffectiveNestedBlock { get { return AutoMatchTypes || TargetNestedBlock; } }

        private static string GetIniPath()
        {
            string dir = Commands.GetApplicationDirectory();
            if (string.IsNullOrEmpty(dir)) return null;
            return Path.Combine(dir, "cmd_config.ini");
        }

        public static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string ini = GetIniPath();
                if (string.IsNullOrEmpty(ini) || !File.Exists(ini)) return;
                string[] lines = File.ReadAllLines(ini);
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (line.StartsWith("BlockAttrUprightMode="))
                    {
                        int v;
                        if (int.TryParse(line.Substring(21).Trim(), out v)) Mode = Math.Max(0, Math.Min(3, v));
                    }
                    else if (line.StartsWith("BlockAttrUprightAngleMode="))
                    {
                        int v;
                        if (int.TryParse(line.Substring(26).Trim(), out v)) AngleMode = (v == 1) ? 1 : 0;
                    }
                    else if (line.StartsWith("BlockAttrUprightCustomDeg="))
                    {
                        double d;
                        if (double.TryParse(line.Substring(26).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                            CustomDeg = d;
                    }
                    else if (line.StartsWith("BlockAttrAutoGuard="))
                    {
                        AutoGuard = (line.Substring(19).Trim() == "1");
                    }
                    else if (line.StartsWith("BlockTextAutoMatch="))
                    {
                        AutoMatchTypes = (line.Substring(19).Trim() != "0");
                    }
                    else if (line.StartsWith("BlockTextTargetAttr="))
                    {
                        TargetAttrText = (line.Substring(20).Trim() != "0");
                    }
                    else if (line.StartsWith("BlockTextTargetBlock="))
                    {
                        TargetBlockText = (line.Substring(21).Trim() != "0");
                    }
                    else if (line.StartsWith("BlockTextTargetLoose="))
                    {
                        TargetLooseText = (line.Substring(21).Trim() != "0");
                    }
                    else if (line.StartsWith("BlockTextTargetMLeader="))
                    {
                        TargetMLeader = (line.Substring(23).Trim() != "0");
                    }
                    else if (line.StartsWith("BlockTextTargetNested="))
                    {
                        TargetNestedBlock = (line.Substring(22).Trim() != "0");
                    }
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                string ini = GetIniPath();
                if (string.IsNullOrEmpty(ini)) return;
                List<string> lines = File.Exists(ini)
                    ? new List<string>(File.ReadAllLines(ini))
                    : new List<string>();

                UpsertKey(lines, "BlockAttrUprightMode", Mode.ToString());
                UpsertKey(lines, "BlockAttrUprightAngleMode", AngleMode.ToString());
                UpsertKey(lines, "BlockAttrUprightCustomDeg", CustomDeg.ToString("0.####", CultureInfo.InvariantCulture));
                UpsertKey(lines, "BlockAttrAutoGuard", AutoGuard ? "1" : "0");
                UpsertKey(lines, "BlockTextAutoMatch", AutoMatchTypes ? "1" : "0");
                UpsertKey(lines, "BlockTextTargetAttr", TargetAttrText ? "1" : "0");
                UpsertKey(lines, "BlockTextTargetBlock", TargetBlockText ? "1" : "0");
                UpsertKey(lines, "BlockTextTargetLoose", TargetLooseText ? "1" : "0");
                UpsertKey(lines, "BlockTextTargetMLeader", TargetMLeader ? "1" : "0");
                UpsertKey(lines, "BlockTextTargetNested", TargetNestedBlock ? "1" : "0");

                File.WriteAllLines(ini, lines.ToArray());
            }
            catch { }
        }

        private static void UpsertKey(List<string> lines, string key, string val)
        {
            string prefix = key + "=";
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Trim().StartsWith(prefix))
                {
                    lines[i] = prefix + val;
                    return;
                }
            }
            lines.Add(prefix + val);
        }
    }

    /// <summary>
    /// 后台监听原生 ROTATE / MIRROR 命令，完成后自动对被修改的图块执行纠偏
    /// </summary>
    public static class BlockTextAutoGuardService
    {
        private static bool _hooked = false;
        private static bool _isWatching = false;
        private static bool _isMirrorCmd = false;
        private static bool _isFixing = false;
        private static readonly HashSet<ObjectId> _modifiedBlocks = new HashSet<ObjectId>();
        private static readonly HashSet<Database> _hookedDbs = new HashSet<Database>();

        public static void EnsureHooked()
        {
            BlockTextUprightConfig.Load();
            if (_hooked) return;
            _hooked = true;
            try
            {
                DocumentCollection dm = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager;
                dm.DocumentActivated += OnDocChanged;
                dm.DocumentCreated += OnDocChanged;
                if (dm.MdiActiveDocument != null)
                {
                    HookDocument(dm.MdiActiveDocument);
                }
            }
            catch { }
        }

        private static void OnDocChanged(object sender, DocumentCollectionEventArgs e)
        {
            if (e != null && e.Document != null)
            {
                HookDocument(e.Document);
            }
        }

        private static void HookDocument(Document doc)
        {
            if (doc == null) return;
            try
            {
                Database db = doc.Database;
                if (_hookedDbs.Contains(db)) return;
                _hookedDbs.Add(db);

                doc.CommandWillStart += OnCommandWillStart;
                doc.CommandEnded += OnCommandEnded;
                doc.CommandCancelled += OnCommandCancelled;
                doc.CommandFailed += OnCommandCancelled;
                db.ObjectModified += OnObjectModified;
            }
            catch { }
        }

        private static void OnCommandWillStart(object sender, CommandEventArgs e)
        {
            if (_isFixing || !BlockTextUprightConfig.AutoGuard) return;
            string cmd = (e.GlobalCommandName ?? "").ToUpperInvariant();
            if (cmd == "ROTATE" || cmd == "GRIP_ROTATE" ||
                cmd == "MIRROR" || cmd == "GRIP_MIRROR")
            {
                _isWatching = true;
                _isMirrorCmd = (cmd == "MIRROR" || cmd == "GRIP_MIRROR");
                _modifiedBlocks.Clear();
            }
        }

        private static void OnObjectModified(object sender, ObjectEventArgs e)
        {
            if (!_isWatching || _isFixing || !BlockTextUprightConfig.AutoGuard) return;
            if (e.DBObject is BlockReference ||
                (!(e.DBObject is AttributeReference) && (e.DBObject is DBText || e.DBObject is MText || e.DBObject is MLeader)))
            {
                _modifiedBlocks.Add(e.DBObject.ObjectId);
            }
        }

        private static void OnCommandCancelled(object sender, CommandEventArgs e)
        {
            _isWatching = false;
            _isMirrorCmd = false;
            _modifiedBlocks.Clear();
        }

        private static void OnCommandEnded(object sender, CommandEventArgs e)
        {
            if (!_isWatching) return;
            bool wasMirror = _isMirrorCmd;
            List<ObjectId> ids = new List<ObjectId>(_modifiedBlocks);
            _isWatching = false;
            _isMirrorCmd = false;
            _modifiedBlocks.Clear();

            if (!BlockTextUprightConfig.AutoGuard || ids.Count == 0) return;

            Document doc = sender as Document;
            if (doc == null) doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            _isFixing = true;
            try
            {
                Commands.EnsureLspLoaded();
                BlockTextUprightConfig.Load();
                double targetRad = BlockTextUprightEngine.GetTargetAngleRadForGuard(doc);

                // 收集有效图块句柄（模式 0 下带框属性块优先用设计偏移精准重映射；其余走 LISP 或散落文字引擎）
                List<string> attrHandles = new List<string>();
                List<ObjectId> extraIds = new List<ObjectId>();
                List<ObjectId> mirrorFallbackIds = new List<ObjectId>();
                List<ObjectId> nestedBlockIds = new List<ObjectId>();
                int alignedCount = 0;
                bool doNested = BlockTextUprightConfig.EffectiveNestedBlock && BlockTextUprightConfig.Mode != 3;

                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in ids)
                    {
                        if (id.IsNull || id.IsErased) continue;
                        DBObject obj = tr.GetObject(id, OpenMode.ForRead);
                        BlockReference br = obj as BlockReference;
                        if (br != null)
                        {
                            if (doNested && BlockTextUprightEngine.HasNestedBlockReferences(tr, br))
                            {
                                nestedBlockIds.Add(id);
                            }

                            if (br.AttributeCollection != null && br.AttributeCollection.Count > 0)
                            {
                                if (BlockTextUprightConfig.Mode == 0 &&
                                    BlockTextUprightEngine.TryAlignBlockByFrameDesign(doc.Database, tr, br, targetRad))
                                {
                                    alignedCount++;
                                }
                                else
                                {
                                    mirrorFallbackIds.Add(id);
                                    attrHandles.Add(br.Handle.ToString());
                                }
                            }
                            else if (BlockTextUprightConfig.Mode != 3)
                            {
                                mirrorFallbackIds.Add(id);
                                extraIds.Add(id);
                            }
                            else
                            {
                                mirrorFallbackIds.Add(id);
                                attrHandles.Add(br.Handle.ToString());
                            }
                        }
                        else if (!(obj is AttributeReference) && (obj is DBText || obj is MText || obj is MLeader))
                        {
                            mirrorFallbackIds.Add(id);
                            extraIds.Add(id);
                        }
                    }
                    tr.Commit();
                }

                if (wasMirror && mirrorFallbackIds.Count > 0)
                {
                    // 对未走框重映射的图元执行原生镜像翻正反字
                    Commands.CorrectMirroredObjectIds(doc, mirrorFallbackIds);
                }

                if (extraIds.Count > 0)
                {
                    BlockTextUprightEngine.CorrectUprightObjectIds(doc, extraIds);
                }

                if (nestedBlockIds.Count > 0)
                {
                    alignedCount += BlockTextUprightEngine.CorrectNestedBlocksUpright(doc, nestedBlockIds, targetRad);
                }

                if (alignedCount > 0)
                {
                    try { doc.Editor.UpdateScreen(); } catch { }
                }

                if (attrHandles.Count > 0)
                {
                    string lspPath = Path.Combine(Commands.GetApplicationDirectory(), "xy_block_attr_upright.lsp").Replace("\\", "/");
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    sb.Append("(progn ");
                    sb.Append("(if (not xy:bau-run-on-handles) (if (findfile \"").Append(lspPath).Append("\") (load \"").Append(lspPath).Append("\" nil))) ");
                    sb.Append("(if xy:bau-run-on-handles (xy:bau-run-on-handles '(");
                    foreach (string h in attrHandles)
                    {
                        sb.Append("\"").Append(h).Append("\" ");
                    }
                    sb.Append("))) (princ))\n");
                    doc.SendStringToExecute(sb.ToString(), false, false, false);
                }
            }
            catch { }
            finally
            {
                _isFixing = false;
            }
        }
    }

    /// <summary>
    /// 图块与文字转正纠偏置顶悬浮面板 (命令: XZZ)
    /// </summary>
    public class BlockTextUprightPanel : Form
    {
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private static BlockTextUprightPanel _instance;

        private RadioButton rbGroup;
        private RadioButton rbSingle;
        private RadioButton rbReadable;
        private RadioButton rbWhole;

        private RadioButton rbAngleUcs;
        private RadioButton rbAngleCustom;
        private TextBox txtCustomDeg;
        private Button btnPickAngle;
        private CheckBox chkAutoGuard;
        private CheckBox chkAutoMatchTypes;
        private CheckBox chkTargetAttr;
        private CheckBox chkTargetBlockText;
        private CheckBox chkTargetLoose;
        private CheckBox chkTargetMLeader;
        private CheckBox chkTargetNested;

        private Button btnRunUpright;
        private Button btnRunFlip;
        private bool _initializing = true;

        public static void ShowPanel()
        {
            BlockTextUprightConfig.Load();
            BlockTextAutoGuardService.EnsureHooked();

            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new BlockTextUprightPanel();
            }
            _instance.SyncFromConfig();
            if (!_instance.Visible)
            {
                _instance.Show();
            }
            _instance.BringToFront();
        }

        public BlockTextUprightPanel()
        {
            InitializeUI();
            SyncFromConfig();
            _initializing = false;
        }

        private void InitializeUI()
        {
            this.Text = "XY · 图块文字纠偏 (XZZ)";
            this.Size = new Size(310, 528);
            this.FormBorderStyle = FormBorderStyle.FixedToolWindow;
            this.StartPosition = FormStartPosition.Manual;
            this.TopMost = true;
            this.ShowInTaskbar = false;
            this.BackColor = Color.FromArgb(32, 34, 38);
            this.ForeColor = Color.FromArgb(230, 232, 236);
            this.Font = new Font("Microsoft YaHei UI", 9F);

            Rectangle workArea = Screen.PrimaryScreen.WorkingArea;
            this.Location = new Point(workArea.Right - this.Width - 36, workArea.Top + 120);

            int y = 12;

            // 1. 转正模式选择
            Label lblSec1 = new Label
            {
                Text = "1. 块字转正模式 (XKZZ / XKZ)",
                Location = new Point(14, y),
                Size = new Size(270, 20),
                ForeColor = Color.FromArgb(110, 195, 255),
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold)
            };
            this.Controls.Add(lblSec1);
            y += 24;

            rbGroup = CreateRadio("成组协同转正 (保持圆内/组内相对位置)", 18, y);
            y += 24;
            rbSingle = CreateRadio("单字各自原地转正 (仅文字回正)", 18, y);
            y += 24;
            rbReadable = CreateRadio("仅防倒置 (保留90°竖排，倒字翻180°)", 18, y);
            y += 24;
            rbWhole = CreateRadio("整块标签回正 (连框带字回正，如MT-11)", 18, y);
            y += 30;

            // 2. 目标角度设置
            Label lblSec2 = new Label
            {
                Text = "2. 目标方向 / 自定义角度",
                Location = new Point(14, y),
                Size = new Size(270, 20),
                ForeColor = Color.FromArgb(110, 195, 255),
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold)
            };
            this.Controls.Add(lblSec2);
            y += 24;

            rbAngleUcs = CreateRadio("随当前 UCS 水平 (0°)", 18, y);
            y += 24;

            rbAngleCustom = new RadioButton
            {
                Text = "自定义角度:",
                Location = new Point(18, y + 2),
                Size = new Size(92, 22),
                ForeColor = this.ForeColor,
                BackColor = Color.Transparent
            };
            rbAngleCustom.CheckedChanged += OnOptionChanged;
            this.Controls.Add(rbAngleCustom);

            txtCustomDeg = new TextBox
            {
                Location = new Point(112, y),
                Size = new Size(56, 23),
                BackColor = Color.FromArgb(48, 52, 58),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                TextAlign = HorizontalAlignment.Center
            };
            txtCustomDeg.TextChanged += OnAngleTextChanged;
            this.Controls.Add(txtCustomDeg);

            Label lblDeg = new Label
            {
                Text = "°",
                Location = new Point(170, y + 3),
                Size = new Size(16, 20),
                ForeColor = Color.Silver
            };
            this.Controls.Add(lblDeg);

            btnPickAngle = CreateMiniButton("拾取角度", 190, y, 86, 23);
            btnPickAngle.Click += OnPickAngleClick;
            this.Controls.Add(btnPickAngle);
            y += 29;

            // 角度快捷按钮
            Button b0 = CreateMiniButton("0°", 18, y, 48, 22);
            b0.Click += delegate { SetCustomDegree(0); };
            Button b90 = CreateMiniButton("90°", 72, y, 48, 22);
            b90.Click += delegate { SetCustomDegree(90); };
            Button b180 = CreateMiniButton("180°", 126, y, 52, 22);
            b180.Click += delegate { SetCustomDegree(180); };
            Button b270 = CreateMiniButton("-90°", 184, y, 52, 22);
            b270.Click += delegate { SetCustomDegree(-90); };
            this.Controls.Add(b0);
            this.Controls.Add(b90);
            this.Controls.Add(b180);
            this.Controls.Add(b270);
            y += 32;

            // 3. 兼容文字类型（自动匹配 / 可选过滤）
            Panel sepTypes = new Panel
            {
                Location = new Point(14, y),
                Size = new Size(266, 1),
                BackColor = Color.FromArgb(62, 66, 74)
            };
            this.Controls.Add(sepTypes);
            y += 8;

            Label lblSec3 = new Label
            {
                Text = "3. 兼容文字类型 (XFZ / XZZ 通用)",
                Location = new Point(14, y),
                Size = new Size(270, 20),
                ForeColor = Color.FromArgb(110, 195, 255),
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold)
            };
            this.Controls.Add(lblSec3);
            y += 22;

            chkAutoMatchTypes = new CheckBox
            {
                Text = "自动匹配全部文字类型 (推荐)",
                Location = new Point(18, y),
                Size = new Size(260, 22),
                ForeColor = Color.FromArgb(230, 232, 236),
                BackColor = Color.Transparent
            };
            chkAutoMatchTypes.CheckedChanged += OnOptionChanged;
            this.Controls.Add(chkAutoMatchTypes);
            y += 23;

            chkTargetAttr = CreateTypeCheck("块属性文字", 26, y, 118);
            chkTargetBlockText = CreateTypeCheck("块内普通文字", 150, y, 126);
            y += 22;
            chkTargetLoose = CreateTypeCheck("散落独立文字", 26, y, 118);
            chkTargetMLeader = CreateTypeCheck("引线文字", 150, y, 126);
            y += 22;
            chkTargetNested = CreateTypeCheck("递归嵌套块", 26, y, 118);
            y += 26;

            // 4. 旋转/镜像实时自动守卫
            Panel sep = new Panel
            {
                Location = new Point(14, y),
                Size = new Size(266, 1),
                BackColor = Color.FromArgb(62, 66, 74)
            };
            this.Controls.Add(sep);
            y += 8;

            chkAutoGuard = new CheckBox
            {
                Text = "旋转(RO) / 镜像(MI) 时自动修正文字",
                Location = new Point(16, y),
                Size = new Size(268, 24),
                ForeColor = Color.FromArgb(135, 235, 165),
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold)
            };
            chkAutoGuard.CheckedChanged += OnOptionChanged;
            this.Controls.Add(chkAutoGuard);
            y += 30;

            // 5. 一键执行按钮
            btnRunUpright = new Button
            {
                Text = "🧭 执行块字转正 (XKZZ)",
                Location = new Point(16, y),
                Size = new Size(262, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 118, 210),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnRunUpright.FlatAppearance.BorderSize = 0;
            btnRunUpright.Click += OnRunUprightClick;
            this.Controls.Add(btnRunUpright);
            y += 42;

            btnRunFlip = new Button
            {
                Text = "🔤 翻正反字 / 块内转正 (XFZ)",
                Location = new Point(16, y),
                Size = new Size(262, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(58, 64, 74),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnRunFlip.FlatAppearance.BorderColor = Color.FromArgb(88, 96, 110);
            btnRunFlip.FlatAppearance.BorderSize = 1;
            btnRunFlip.Click += OnRunFlipClick;
            this.Controls.Add(btnRunFlip);
        }

        private CheckBox CreateTypeCheck(string text, int x, int y, int w)
        {
            CheckBox chk = new CheckBox
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, 20),
                ForeColor = Color.FromArgb(205, 210, 218),
                BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 8.5F)
            };
            chk.CheckedChanged += OnOptionChanged;
            this.Controls.Add(chk);
            return chk;
        }

        private RadioButton CreateRadio(string text, int x, int y)
        {
            RadioButton rb = new RadioButton
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(268, 22),
                ForeColor = this.ForeColor,
                BackColor = Color.Transparent
            };
            rb.CheckedChanged += OnOptionChanged;
            this.Controls.Add(rb);
            return rb;
        }

        private Button CreateMiniButton(string text, int x, int y, int w, int h)
        {
            Button btn = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(52, 56, 64),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 8.5F),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(75, 80, 90);
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }

        private void SyncFromConfig()
        {
            _initializing = true;
            rbGroup.Checked = (BlockTextUprightConfig.Mode == 0);
            rbSingle.Checked = (BlockTextUprightConfig.Mode == 1);
            rbReadable.Checked = (BlockTextUprightConfig.Mode == 2);
            rbWhole.Checked = (BlockTextUprightConfig.Mode == 3);

            rbAngleUcs.Checked = (BlockTextUprightConfig.AngleMode == 0);
            rbAngleCustom.Checked = (BlockTextUprightConfig.AngleMode == 1);
            txtCustomDeg.Text = BlockTextUprightConfig.CustomDeg.ToString("0.##", CultureInfo.InvariantCulture);
            txtCustomDeg.Enabled = rbAngleCustom.Checked;

            chkAutoGuard.Checked = BlockTextUprightConfig.AutoGuard;
            chkAutoMatchTypes.Checked = BlockTextUprightConfig.AutoMatchTypes;
            chkTargetAttr.Checked = BlockTextUprightConfig.TargetAttrText;
            chkTargetBlockText.Checked = BlockTextUprightConfig.TargetBlockText;
            chkTargetLoose.Checked = BlockTextUprightConfig.TargetLooseText;
            chkTargetMLeader.Checked = BlockTextUprightConfig.TargetMLeader;
            chkTargetNested.Checked = BlockTextUprightConfig.TargetNestedBlock;
            UpdateTypeCheckEnabledState();
            _initializing = false;
        }

        private void UpdateTypeCheckEnabledState()
        {
            bool custom = !chkAutoMatchTypes.Checked;
            chkTargetAttr.Enabled = custom;
            chkTargetBlockText.Enabled = custom;
            chkTargetLoose.Enabled = custom;
            chkTargetMLeader.Enabled = custom;
            chkTargetNested.Enabled = custom;
        }

        private void OnOptionChanged(object sender, EventArgs e)
        {
            if (_initializing) return;
            if (rbGroup.Checked) BlockTextUprightConfig.Mode = 0;
            else if (rbSingle.Checked) BlockTextUprightConfig.Mode = 1;
            else if (rbReadable.Checked) BlockTextUprightConfig.Mode = 2;
            else if (rbWhole.Checked) BlockTextUprightConfig.Mode = 3;

            BlockTextUprightConfig.AngleMode = rbAngleCustom.Checked ? 1 : 0;
            txtCustomDeg.Enabled = rbAngleCustom.Checked;
            BlockTextUprightConfig.AutoGuard = chkAutoGuard.Checked;
            BlockTextUprightConfig.AutoMatchTypes = chkAutoMatchTypes.Checked;
            BlockTextUprightConfig.TargetAttrText = chkTargetAttr.Checked;
            BlockTextUprightConfig.TargetBlockText = chkTargetBlockText.Checked;
            BlockTextUprightConfig.TargetLooseText = chkTargetLoose.Checked;
            BlockTextUprightConfig.TargetMLeader = chkTargetMLeader.Checked;
            BlockTextUprightConfig.TargetNestedBlock = chkTargetNested.Checked;
            UpdateTypeCheckEnabledState();

            BlockTextUprightConfig.Save();
            if (BlockTextUprightConfig.AutoGuard)
            {
                BlockTextAutoGuardService.EnsureHooked();
            }
        }

        private void OnAngleTextChanged(object sender, EventArgs e)
        {
            if (_initializing) return;
            double d;
            if (double.TryParse(txtCustomDeg.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            {
                BlockTextUprightConfig.CustomDeg = d;
                BlockTextUprightConfig.Save();
            }
        }

        private void SetCustomDegree(double deg)
        {
            _initializing = true;
            rbAngleCustom.Checked = true;
            txtCustomDeg.Enabled = true;
            txtCustomDeg.Text = deg.ToString("0.##", CultureInfo.InvariantCulture);
            _initializing = false;

            BlockTextUprightConfig.AngleMode = 1;
            BlockTextUprightConfig.CustomDeg = deg;
            BlockTextUprightConfig.Save();
        }

        private void FocusCad()
        {
            try
            {
                SetForegroundWindow(Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle);
            }
            catch { }
        }

        private void OnPickAngleClick(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            FocusCad();
            Editor ed = doc.Editor;
            PromptPointResult p1 = ed.GetPoint("\n[拾取角度] 请指定基准方向第一点: ");
            if (p1.Status != PromptStatus.OK) return;
            PromptPointOptions ppo = new PromptPointOptions("\n[拾取角度] 请指定目标方向第二点: ");
            ppo.BasePoint = p1.Value;
            ppo.UseBasePoint = true;
            PromptPointResult p2 = ed.GetPoint(ppo);
            if (p2.Status != PromptStatus.OK) return;

            Vector3d vec = p2.Value - p1.Value;
            if (vec.Length < 1e-6) return;
            double deg = Math.Atan2(vec.Y, vec.X) * 180.0 / Math.PI;
            deg = Math.Round(deg, 2);
            SetCustomDegree(deg);
            ed.WriteMessage(string.Format("\n>> 已拾取目标角度: {0} 度\n", deg));
        }

        private void OnRunUprightClick(object sender, EventArgs e)
        {
            BlockTextUprightConfig.Save();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            FocusCad();
            Commands.EnsureLspLoaded();
            string lspPath = Path.Combine(Commands.GetApplicationDirectory(), "xy_block_attr_upright.lsp").Replace("\\", "/");
            string cmd = string.Format("(progn (if (not c:XY_BLOCK_ATTR_UPRIGHT) (if (findfile \"{0}\") (load \"{0}\" nil))) (if xy:bau-load-config (xy:bau-load-config)) (c:XKZZ)) ", lspPath);
            doc.SendStringToExecute(cmd, true, false, false);
        }

        private void OnRunFlipClick(object sender, EventArgs e)
        {
            BlockTextUprightConfig.Save();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            FocusCad();
            doc.SendStringToExecute("_.XFZ ", true, false, false);
        }
    }

    /// <summary>
    /// 普通文字（DBText/MText）与无属性唯一块（如海龙引线匿名块）的成组协同转正引擎
    /// </summary>
    public static class BlockTextUprightEngine
    {
        private class TextItem
        {
            public ObjectId Id;
            public Point3d Center;
            public Point3d MinPt;
            public Point3d MaxPt;
            public double Height;
            public double Rotation;
            public ObjectId OwnerId;
        }

        [LispFunction("xy:upright-extra-handles")]
        public static TypedValue LispUprightExtraHandles(ResultBuffer args)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null || args == null) return new TypedValue((int)LispDataType.Int32, 0);
            TypedValue[] arr = args.AsArray();
            if (arr == null || arr.Length == 0 || arr[0].Value == null)
            {
                return new TypedValue((int)LispDataType.Int32, 0);
            }
            int fixedCount = ExecuteHandlesString(doc, arr[0].Value.ToString());
            return new TypedValue((int)LispDataType.Int32, fixedCount);
        }

        [CommandMethod("XY_UPRIGHT_EXTRA_HANDLES")]
        public static void CmdUprightExtraHandles()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            PromptStringOptions pso = new PromptStringOptions("\nHandles: ");
            pso.AllowSpaces = false;
            PromptResult pr = doc.Editor.GetString(pso);
            if (pr.Status != PromptStatus.OK || string.IsNullOrEmpty(pr.StringResult)) return;

            int fixedCount = ExecuteHandlesString(doc, pr.StringResult);
            doc.Editor.WriteMessage(string.Format("\n[XY工具箱] 已协同转正 {0} 项文字/标签。\n", fixedCount));
        }

        private static int ExecuteHandlesString(Document doc, string handlesStr)
        {
            if (doc == null || string.IsNullOrEmpty(handlesStr)) return 0;
            BlockTextUprightConfig.Load();
            string[] parts = handlesStr.Split(new char[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            List<ObjectId> ids = new List<ObjectId>();
            for (int i = 0; i < parts.Length; i++)
            {
                try
                {
                    long val = Convert.ToInt64(parts[i].Trim(), 16);
                    ObjectId id;
                    if (doc.Database.TryGetObjectId(new Handle(val), out id) && !id.IsNull && !id.IsErased)
                    {
                        ids.Add(id);
                    }
                }
                catch { }
            }

            if (ids.Count > 0)
            {
                return CorrectUprightObjectIds(doc, ids);
            }
            return 0;
        }

        private static double NormalizeAngle(double rad)
        {
            double twoPi = Math.PI * 2.0;
            double r = rad % twoPi;
            if (r < 0) r += twoPi;
            return r;
        }

        private static double CalcDelta(double curRad, double targetRad, int mode)
        {
            double diff = NormalizeAngle(targetRad - curRad);
            if (mode == 2)
            {
                // 仅防倒置：夹角在 (90°, 270°) 之间才翻正 180°
                if (diff > Math.PI * 0.5 + 1e-4 && diff < Math.PI * 1.5 - 1e-4)
                {
                    return Math.PI;
                }
                return 0.0;
            }

            // 模式 0 / 1 / 3：向目标方向对齐
            if (diff > Math.PI) diff -= Math.PI * 2.0;
            return diff;
        }

        private static double GetTargetAngleRad(Document doc)
        {
            double baseRad = 0.0;
            try
            {
                Matrix3d ucs = doc.Editor.CurrentUserCoordinateSystem;
                Vector3d xAxis = ucs.CoordinateSystem3d.Xaxis;
                baseRad = Math.Atan2(xAxis.Y, xAxis.X);
            }
            catch { }

            if (BlockTextUprightConfig.AngleMode == 1)
            {
                return NormalizeAngle(baseRad + BlockTextUprightConfig.CustomDeg * Math.PI / 180.0);
            }
            return NormalizeAngle(baseRad);
        }

        public static int CorrectUprightObjectIds(Document doc, List<ObjectId> ids)
        {
            if (doc == null || ids == null || ids.Count == 0) return 0;
            BlockTextUprightConfig.Load();
            int mode = BlockTextUprightConfig.Mode;
            double targetRad = GetTargetAngleRad(doc);
            int totalFixed = 0;

            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                List<TextItem> looseTexts = new List<TextItem>();
                HashSet<ObjectId> seenIds = new HashSet<ObjectId>();
                List<ObjectId> uniqueBlockIds = new List<ObjectId>();
                List<ObjectId> nestedParentIds = new List<ObjectId>();
                List<ObjectId> mleaderIds = new List<ObjectId>();
                bool doNested = BlockTextUprightConfig.EffectiveNestedBlock && mode != 3;

                foreach (ObjectId id in ids)
                {
                    if (id.IsNull || id.IsErased || !seenIds.Add(id)) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null || ent.IsErased) continue;

                    if (ent is DBText || ent is MText)
                    {
                        TextItem item = CreateTextItem(ent);
                        if (item != null) looseTexts.Add(item);
                    }
                    else if (ent is MLeader)
                    {
                        mleaderIds.Add(id);
                    }
                    else if (ent is BlockReference)
                    {
                        BlockReference br = (BlockReference)ent;
                        if (br.AttributeCollection == null || br.AttributeCollection.Count == 0)
                        {
                            uniqueBlockIds.Add(id);
                        }
                        if (doNested && HasNestedBlockReferences(tr, br))
                        {
                            nestedParentIds.Add(id);
                        }
                    }
                }

                // 1. 处理散落普通文字（含关联小闭合矩形框跟随翻转）
                if (looseTexts.Count > 0)
                {
                    totalFixed += ProcessTextItemList(tr, looseTexts, mode, targetRad, Matrix3d.Identity);
                }

                // 1.5 处理多重引线 MLeader 内的文字
                foreach (ObjectId mlId in mleaderIds)
                {
                    MLeader ml = tr.GetObject(mlId, OpenMode.ForRead) as MLeader;
                    if (ml == null || ml.ContentType != ContentType.MTextContent) continue;
                    MText mt = ml.MText;
                    if (mt == null) continue;
                    double delta = CalcDelta(mt.Rotation, targetRad, mode);
                    if (Math.Abs(delta) > 1e-4)
                    {
                        UnlockLayerIfNeeded(tr, ml);
                        ml.UpgradeOpen();
                        mt.Rotation = NormalizeAngle(mt.Rotation + delta);
                        ml.MText = mt;
                        totalFixed++;
                    }
                }

                // 2. 处理无属性唯一引用普通块/匿名块（如海龙 *U 引线块）
                foreach (ObjectId brId in uniqueBlockIds)
                {
                    BlockReference br = tr.GetObject(brId, OpenMode.ForRead) as BlockReference;
                    if (br == null) continue;
                    BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (btr == null || btr.IsFromExternalReference || btr.IsLayout) continue;

                    // 安全保护：仅当该块定义在图纸中只有当前 1 个引用实例时才直接修改块内文字，避免影响其他同名块
                    ObjectIdCollection refIds = btr.GetBlockReferenceIds(true, false);
                    if (refIds == null || refIds.Count != 1) continue;

                    List<TextItem> blkTexts = new List<TextItem>();
                    foreach (ObjectId subId in btr)
                    {
                        Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                        if (subEnt is DBText || subEnt is MText)
                        {
                            TextItem item = CreateTextItem(subEnt);
                            if (item != null) blkTexts.Add(item);
                        }
                    }

                    if (blkTexts.Count > 0)
                    {
                        Matrix3d blkMat = br.BlockTransform;
                        Vector3d xVec = Vector3d.XAxis.TransformBy(blkMat);
                        double blkRot = Math.Atan2(xVec.Y, xVec.X);
                        double localTargetRad = NormalizeAngle(targetRad - blkRot);
                        bool preserveMirrorFlags = IsMatrixMirrored(blkMat);
                        int cnt = ProcessTextItemList(tr, blkTexts, mode, localTargetRad, Matrix3d.Identity, preserveMirrorFlags);
                        if (cnt > 0)
                        {
                            br.UpgradeOpen();
                            br.RecordGraphicsModified(true);
                            totalFixed += cnt;
                        }
                    }
                }

                // 3. 多层嵌套子块穿透转正（仅在含嵌套 BlockReference 时触发，不影响单层块）
                if (nestedParentIds.Count > 0)
                {
                    BlockTable bt = tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead) as BlockTable;
                    if (bt != null)
                    {
                        Dictionary<string, ObjectId> clonedBtrCache = new Dictionary<string, ObjectId>();
                        foreach (ObjectId nbrId in nestedParentIds)
                        {
                            BlockReference br = tr.GetObject(nbrId, OpenMode.ForRead) as BlockReference;
                            if (br != null)
                            {
                                totalFixed += CorrectNestedBlockUprightRecursive(
                                    doc.Database, bt, tr, br, Matrix3d.Identity, mode, targetRad, clonedBtrCache, 0);
                            }
                        }
                    }
                }

                tr.Commit();
            }

            if (totalFixed > 0)
            {
                try { doc.Editor.UpdateScreen(); } catch { }
            }
            return totalFixed;
        }

        private static TextItem CreateTextItem(Entity ent)
        {
            try
            {
                if (ent is MText)
                {
                    MText mt = (MText)ent;
                    double h = mt.TextHeight > 1e-4 ? mt.TextHeight : 3.0;
                    double rot = mt.Rotation;
                    double aw = mt.ActualWidth;
                    double ah = mt.ActualHeight;

                    if (aw > 1e-4 && ah > 1e-4)
                    {
                        Vector3d xAxis = mt.Direction.Length > 1e-6 ? mt.Direction.GetNormal() : new Vector3d(Math.Cos(rot), Math.Sin(rot), 0.0);
                        Vector3d norm = mt.Normal.Length > 1e-6 ? mt.Normal.GetNormal() : Vector3d.ZAxis;
                        Vector3d yAxis = norm.CrossProduct(xAxis).GetNormal();

                        double cx = 0.0;
                        double cy = 0.0;
                        switch (mt.Attachment)
                        {
                            case AttachmentPoint.TopLeft:
                                cx = aw * 0.5; cy = -ah * 0.5; break;
                            case AttachmentPoint.TopCenter:
                                cx = 0.0; cy = -ah * 0.5; break;
                            case AttachmentPoint.TopRight:
                                cx = -aw * 0.5; cy = -ah * 0.5; break;
                            case AttachmentPoint.MiddleLeft:
                                cx = aw * 0.5; cy = 0.0; break;
                            case AttachmentPoint.MiddleCenter:
                                cx = 0.0; cy = 0.0; break;
                            case AttachmentPoint.MiddleRight:
                                cx = -aw * 0.5; cy = 0.0; break;
                            case AttachmentPoint.BottomLeft:
                                cx = aw * 0.5; cy = ah * 0.5; break;
                            case AttachmentPoint.BottomCenter:
                                cx = 0.0; cy = ah * 0.5; break;
                            case AttachmentPoint.BottomRight:
                                cx = -aw * 0.5; cy = ah * 0.5; break;
                        }

                        Point3d realCenter = mt.Location + xAxis * cx + yAxis * cy;
                        Point3d[] corners = new Point3d[]
                        {
                            realCenter - xAxis * (aw * 0.5) - yAxis * (ah * 0.5),
                            realCenter + xAxis * (aw * 0.5) - yAxis * (ah * 0.5),
                            realCenter + xAxis * (aw * 0.5) + yAxis * (ah * 0.5),
                            realCenter - xAxis * (aw * 0.5) + yAxis * (ah * 0.5)
                        };
                        double minX = double.MaxValue, maxX = double.MinValue;
                        double minY = double.MaxValue, maxY = double.MinValue;
                        for (int i = 0; i < corners.Length; i++)
                        {
                            if (corners[i].X < minX) minX = corners[i].X;
                            if (corners[i].X > maxX) maxX = corners[i].X;
                            if (corners[i].Y < minY) minY = corners[i].Y;
                            if (corners[i].Y > maxY) maxY = corners[i].Y;
                        }

                        return new TextItem
                        {
                            Id = ent.ObjectId,
                            Center = new Point3d(realCenter.X, realCenter.Y, 0.0),
                            MinPt = new Point3d(minX, minY, 0.0),
                            MaxPt = new Point3d(maxX, maxY, 0.0),
                            Height = h,
                            Rotation = rot,
                            OwnerId = ent.OwnerId
                        };
                    }
                }

                Extents3d ext = ent.GeometricExtents;
                Point3d center = new Point3d(
                    (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                    (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                    0.0);
                double th = 3.0;
                double trot = 0.0;
                if (ent is DBText)
                {
                    DBText t = (DBText)ent;
                    th = t.Height > 1e-4 ? t.Height : 3.0;
                    trot = t.Rotation;
                }
                else if (ent is MText)
                {
                    MText mt = (MText)ent;
                    th = mt.TextHeight > 1e-4 ? mt.TextHeight : 3.0;
                    trot = mt.Rotation;
                }
                return new TextItem
                {
                    Id = ent.ObjectId,
                    Center = center,
                    MinPt = ext.MinPoint,
                    MaxPt = ext.MaxPoint,
                    Height = th,
                    Rotation = trot,
                    OwnerId = ent.OwnerId
                };
            }
            catch
            {
                return null;
            }
        }

        private static int ProcessTextItemList(Transaction tr, List<TextItem> items, int mode, double targetRad, Matrix3d wcsHint, bool preserveMirrorFlags = false)
        {
            int fixedCount = 0;
            if (items == null || items.Count == 0) return 0;

            if (mode == 1)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    List<TextItem> single = new List<TextItem> { items[i] };
                    fixedCount += RotateTextGroup(tr, single, items[i].Center, targetRad, mode, false, preserveMirrorFlags);
                }
                return fixedCount;
            }

            // 模式 0 / 2 / 3：空间聚集成组
            int n = items.Count;
            bool[] visited = new bool[n];
            for (int i = 0; i < n; i++)
            {
                if (visited[i]) continue;
                visited[i] = true;
                List<int> queue = new List<int> { i };
                List<TextItem> grp = new List<TextItem>();

                int q = 0;
                while (q < queue.Count)
                {
                    TextItem cur = items[queue[q++]];
                    grp.Add(cur);

                    for (int j = 0; j < n; j++)
                    {
                        if (visited[j] || items[j].OwnerId != cur.OwnerId) continue;
                        TextItem cand = items[j];
                        double maxH = Math.Max(cur.Height, cand.Height);
                        double dist = cur.Center.DistanceTo(cand.Center);
                        bool xOverlap = (cur.MinPt.X <= cand.MaxPt.X + maxH * 0.5) && (cand.MinPt.X <= cur.MaxPt.X + maxH * 0.5);
                        double gapY = Math.Max(0.0, Math.Max(cand.MinPt.Y - cur.MaxPt.Y, cur.MinPt.Y - cand.MaxPt.Y));

                        if (dist <= maxH * 2.0 || (xOverlap && gapY <= maxH * 2.5))
                        {
                            visited[j] = true;
                            queue.Add(j);
                        }
                    }
                }

                // 计算组内几何中心
                double minX = double.MaxValue, maxX = double.MinValue;
                double minY = double.MaxValue, maxY = double.MinValue;
                for (int k = 0; k < grp.Count; k++)
                {
                    if (grp[k].MinPt.X < minX) minX = grp[k].MinPt.X;
                    if (grp[k].MaxPt.X > maxX) maxX = grp[k].MaxPt.X;
                    if (grp[k].MinPt.Y < minY) minY = grp[k].MinPt.Y;
                    if (grp[k].MaxPt.Y > maxY) maxY = grp[k].MaxPt.Y;
                }
                Point3d grpCenter = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0.0);
                fixedCount += RotateTextGroup(tr, grp, grpCenter, targetRad, mode, mode != 2, preserveMirrorFlags);
            }
            return fixedCount;
        }

        private static int RotateTextGroup(Transaction tr, List<TextItem> grp, Point3d center, double targetRad, int mode, bool includeTightBoxes, bool preserveMirrorFlags = false)
        {
            if (grp == null || grp.Count == 0) return 0;

            Entity firstEnt = tr.GetObject(grp[0].Id, OpenMode.ForRead) as Entity;
            if (firstEnt == null) return 0;

            double delta = CalcDelta(grp[0].Rotation, targetRad, mode);
            bool anyMirroredCleared = false;
            List<ObjectId> extraBoxIds = new List<ObjectId>();

            if (includeTightBoxes && Math.Abs(delta) > 1e-4)
            {
                extraBoxIds = FindTightEnclosingBoxes(tr, grp);
            }

            // 若存在包裹组内文字的小闭合框，则以该框中心作为整个文字组的旋转中心（框本身不动，防止脱离引线）
            if (extraBoxIds.Count > 0)
            {
                Entity boxEnt = tr.GetObject(extraBoxIds[0], OpenMode.ForRead) as Entity;
                if (boxEnt != null)
                {
                    try
                    {
                        Extents3d ext = boxEnt.GeometricExtents;
                        center = new Point3d(
                            (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                            (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                            0.0);
                    }
                    catch { }
                }
            }

            int changed = 0;
            Matrix3d rotMat = Matrix3d.Rotation(delta, Vector3d.ZAxis, center);

            for (int i = 0; i < grp.Count; i++)
            {
                Entity ent = tr.GetObject(grp[i].Id, OpenMode.ForRead) as Entity;
                if (ent == null) continue;

                UnlockLayerIfNeeded(tr, ent);
                ent.UpgradeOpen();
                if (ent is DBText && !preserveMirrorFlags)
                {
                    DBText t = (DBText)ent;
                    if (t.IsMirroredInX) { t.IsMirroredInX = false; anyMirroredCleared = true; }
                    if (t.IsMirroredInY) { t.IsMirroredInY = false; anyMirroredCleared = true; }
                }
                if (Math.Abs(delta) > 1e-4)
                {
                    ent.TransformBy(rotMat);
                    changed++;
                }
                else if (anyMirroredCleared)
                {
                    changed++;
                }
            }

            return changed;
        }

        private static List<ObjectId> FindTightEnclosingBoxes(Transaction tr, List<TextItem> grp)
        {
            List<ObjectId> boxes = new List<ObjectId>();
            if (grp.Count == 0) return boxes;

            BlockTableRecord space = tr.GetObject(grp[0].OwnerId, OpenMode.ForRead) as BlockTableRecord;
            if (space == null) return boxes;

            foreach (ObjectId eid in space)
            {
                Polyline pl = tr.GetObject(eid, OpenMode.ForRead) as Polyline;
                if (pl == null || pl.IsErased || !pl.Closed || pl.NumberOfVertices < 4 || pl.NumberOfVertices > 6) continue;

                try
                {
                    Extents3d ext = pl.GeometricExtents;
                    double bw = ext.MaxPoint.X - ext.MinPoint.X;
                    double bh = ext.MaxPoint.Y - ext.MinPoint.Y;
                    if (bw < 1e-3 || bh < 1e-3) continue;

                    for (int i = 0; i < grp.Count; i++)
                    {
                        TextItem ti = grp[i];
                        double tw = Math.Max(ti.MaxPt.X - ti.MinPt.X, ti.Height);
                        double th = Math.Max(ti.MaxPt.Y - ti.MinPt.Y, ti.Height);

                        if (ti.Center.X >= ext.MinPoint.X && ti.Center.X <= ext.MaxPoint.X &&
                            ti.Center.Y >= ext.MinPoint.Y && ti.Center.Y <= ext.MaxPoint.Y &&
                            bw <= tw * 3.0 && bh <= th * 3.0)
                        {
                            boxes.Add(eid);
                            break;
                        }
                    }
                }
                catch { }
            }
            return boxes;
        }

        private static void UnlockLayerIfNeeded(Transaction tr, Entity ent)
        {
            try
            {
                LayerTableRecord ltr = tr.GetObject(ent.LayerId, OpenMode.ForRead) as LayerTableRecord;
                if (ltr != null && ltr.IsLocked)
                {
                    ltr.UpgradeOpen();
                    ltr.IsLocked = false;
                }
            }
            catch { }
        }

        public static double GetTargetAngleRadForGuard(Document doc)
        {
            return GetTargetAngleRad(doc);
        }

        public static bool HasNestedBlockReferences(Transaction tr, BlockReference br)
        {
            if (tr == null || br == null || br.IsErased) return false;
            BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsFromExternalReference || btr.IsLayout) return false;
            foreach (ObjectId subId in btr)
            {
                Entity ent = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                if (ent is BlockReference && !ent.IsErased) return true;
            }
            return false;
        }

        public static int CorrectNestedBlocksUpright(Document doc, List<ObjectId> ids, double targetRad)
        {
            if (doc == null || ids == null || ids.Count == 0) return 0;
            BlockTextUprightConfig.Load();
            int mode = BlockTextUprightConfig.Mode;
            if (mode == 3 || !BlockTextUprightConfig.EffectiveNestedBlock) return 0;

            int totalFixed = 0;
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                BlockTable bt = tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (bt != null)
                {
                    Dictionary<string, ObjectId> clonedBtrCache = new Dictionary<string, ObjectId>();
                    HashSet<ObjectId> seen = new HashSet<ObjectId>();
                    foreach (ObjectId id in ids)
                    {
                        if (id.IsNull || id.IsErased || !seen.Add(id)) continue;
                        BlockReference br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (br != null && !br.IsErased)
                        {
                            totalFixed += CorrectNestedBlockUprightRecursive(
                                doc.Database, bt, tr, br, Matrix3d.Identity, mode, targetRad, clonedBtrCache, 0);
                        }
                    }
                }
                tr.Commit();
            }
            return totalFixed;
        }

        private static int CorrectNestedBlockUprightRecursive(
            Database db,
            BlockTable bt,
            Transaction tr,
            BlockReference br,
            Matrix3d parentM,
            int mode,
            double targetRad,
            Dictionary<string, ObjectId> clonedBtrCache,
            int depth)
        {
            if (br == null || br.IsErased || depth > 8) return 0;

            Matrix3d curM = parentM * br.BlockTransform;
            int totalFixed = 0;

            // depth > 0 时处理嵌套子块自身携带的属性文字（位于父块局部空间）
            if (depth > 0 && br.AttributeCollection != null && br.AttributeCollection.Count > 0)
            {
                totalFixed += FixNestedAttributesInParentSpace(db, tr, br, parentM, mode, targetRad);
            }

            BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsFromExternalReference || btr.IsLayout) return totalFixed;

            bool hasChildBlocks = false;
            bool hasDirectTexts = false;
            foreach (ObjectId subId in btr)
            {
                Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                if (subEnt == null || subEnt.IsErased) continue;
                if (subEnt is BlockReference) hasChildBlocks = true;
                else if (subEnt is DBText || subEnt is MText) hasDirectTexts = true;
            }

            if (!hasChildBlocks && (depth == 0 || !hasDirectTexts)) return totalFixed;

            // 若块定义被多个实例共用，写时克隆为独立块定义，避免影响图纸中其他同名块
            ObjectIdCollection refIds = btr.GetBlockReferenceIds(true, false);
            bool needClone = (refIds != null && refIds.Count > 1);
            if (needClone)
            {
                string cacheKey = btr.ObjectId.Handle.ToString() + "|N|" + FormatMatrixSignature(curM);
                ObjectId cachedBtrId;
                if (clonedBtrCache.TryGetValue(cacheKey, out cachedBtrId) && !cachedBtrId.IsNull)
                {
                    UnlockLayerIfNeeded(tr, br);
                    br.UpgradeOpen();
                    br.BlockTableRecord = cachedBtrId;
                    br.RecordGraphicsModified(true);
                    return totalFixed + 1;
                }

                string newName = GetUniqueBlockNameSafe(bt, CleanBlockBaseName(btr.Name) + "_FZ");
                BlockTableRecord newBtr = new BlockTableRecord();
                newBtr.Name = newName;
                newBtr.Origin = btr.Origin;

                bt.UpgradeOpen();
                ObjectId newBtrId = bt.Add(newBtr);
                tr.AddNewlyCreatedDBObject(newBtr, true);

                // 使用 DeepCloneObjects 克隆，完整保留嵌套 BlockReference 的属性集合
                ObjectIdCollection subIds = new ObjectIdCollection();
                foreach (ObjectId subId in btr) subIds.Add(subId);
                IdMapping idMap = new IdMapping();
                if (subIds.Count > 0)
                {
                    db.DeepCloneObjects(subIds, newBtrId, idMap, false);
                }

                int innerFixed = FixNestedBtrContent(db, bt, tr, newBtr, curM, mode, targetRad, clonedBtrCache, depth);
                if (innerFixed > 0)
                {
                    clonedBtrCache[cacheKey] = newBtrId;
                    UnlockLayerIfNeeded(tr, br);
                    br.UpgradeOpen();
                    br.BlockTableRecord = newBtrId;
                    br.RecordGraphicsModified(true);
                    return totalFixed + innerFixed;
                }
                else
                {
                    newBtr.UpgradeOpen();
                    newBtr.Erase(true);
                    return totalFixed;
                }
            }
            else
            {
                int innerFixed = FixNestedBtrContent(db, bt, tr, btr, curM, mode, targetRad, clonedBtrCache, depth);
                if (innerFixed > 0)
                {
                    br.UpgradeOpen();
                    br.RecordGraphicsModified(true);
                }
                return totalFixed + innerFixed;
            }
        }

        private static int FixNestedBtrContent(
            Database db,
            BlockTable bt,
            Transaction tr,
            BlockTableRecord btr,
            Matrix3d curM,
            int mode,
            double targetRad,
            Dictionary<string, ObjectId> clonedBtrCache,
            int depth)
        {
            int fixedCount = 0;

            // depth > 0 时，处理子块内部的普通文字（支持按圆/框中心成组协同旋转）
            if (depth > 0)
            {
                bool isMirrored = IsMatrixMirrored(curM);
                Vector3d desiredWorldDir = new Vector3d(Math.Cos(targetRad), Math.Sin(targetRad), 0.0);
                Vector3d localDir = desiredWorldDir;
                try
                {
                    Vector3d d = desiredWorldDir.TransformBy(curM.Inverse());
                    if (d.Length > 1e-6) localDir = d.GetNormal();
                }
                catch { }
                double localTargetRad = NormalizeAngle(Math.Atan2(localDir.Y, localDir.X));

                List<KeyValuePair<Point3d, double>> circleFrames = new List<KeyValuePair<Point3d, double>>();
                List<TextItem> directTexts = new List<TextItem>();

                foreach (ObjectId subId in btr)
                {
                    Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                    if (subEnt == null || subEnt.IsErased) continue;
                    if (subEnt is Circle)
                    {
                        Circle c = (Circle)subEnt;
                        circleFrames.Add(new KeyValuePair<Point3d, double>(c.Center, c.Radius));
                    }
                    else if (subEnt is Polyline)
                    {
                        Polyline pl = (Polyline)subEnt;
                        if (pl.Closed)
                        {
                            try
                            {
                                Extents3d ext = pl.GeometricExtents;
                                double pw = ext.MaxPoint.X - ext.MinPoint.X;
                                double ph = ext.MaxPoint.Y - ext.MinPoint.Y;
                                if (pw > 1e-3 && ph > 1e-3 && Math.Max(pw, ph) / Math.Min(pw, ph) < 1.6)
                                {
                                    Point3d pc = new Point3d((ext.MinPoint.X + ext.MaxPoint.X) * 0.5, (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5, 0.0);
                                    circleFrames.Add(new KeyValuePair<Point3d, double>(pc, Math.Max(pw, ph) * 0.5));
                                }
                            }
                            catch { }
                        }
                    }
                    else if (subEnt is DBText || subEnt is MText)
                    {
                        TextItem item = CreateTextItem(subEnt);
                        if (item != null) directTexts.Add(item);
                    }
                }

                if (directTexts.Count > 0)
                {
                    if (mode != 1 && circleFrames.Count > 0)
                    {
                        Dictionary<int, List<TextItem>> circleGroups = new Dictionary<int, List<TextItem>>();
                        List<TextItem> freeTexts = new List<TextItem>();
                        for (int i = 0; i < directTexts.Count; i++)
                        {
                            TextItem ti = directTexts[i];
                            int bestIdx = -1;
                            double bestDist = double.MaxValue;
                            for (int cIdx = 0; cIdx < circleFrames.Count; cIdx++)
                            {
                                double d = ti.Center.DistanceTo(circleFrames[cIdx].Key);
                                if (d <= circleFrames[cIdx].Value * 1.15 && d < bestDist)
                                {
                                    bestDist = d;
                                    bestIdx = cIdx;
                                }
                            }
                            if (bestIdx >= 0)
                            {
                                List<TextItem> grp;
                                if (!circleGroups.TryGetValue(bestIdx, out grp))
                                {
                                    grp = new List<TextItem>();
                                    circleGroups[bestIdx] = grp;
                                }
                                grp.Add(ti);
                            }
                            else
                            {
                                freeTexts.Add(ti);
                            }
                        }

                        foreach (KeyValuePair<int, List<TextItem>> kv in circleGroups)
                        {
                            fixedCount += RotateTextGroup(tr, kv.Value, circleFrames[kv.Key].Key, localTargetRad, mode, false, isMirrored);
                        }
                        if (freeTexts.Count > 0)
                        {
                            fixedCount += ProcessTextItemList(tr, freeTexts, mode, localTargetRad, Matrix3d.Identity, isMirrored);
                        }
                    }
                    else
                    {
                        fixedCount += ProcessTextItemList(tr, directTexts, mode, localTargetRad, Matrix3d.Identity, isMirrored);
                    }
                }
            }

            // 继续向下递归穿透子块
            List<ObjectId> childIds = new List<ObjectId>();
            foreach (ObjectId subId in btr)
            {
                Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                if (subEnt is BlockReference && !subEnt.IsErased)
                {
                    childIds.Add(subId);
                }
            }
            for (int i = 0; i < childIds.Count; i++)
            {
                BlockReference childBr = tr.GetObject(childIds[i], OpenMode.ForRead) as BlockReference;
                if (childBr != null)
                {
                    fixedCount += CorrectNestedBlockUprightRecursive(
                        db, bt, tr, childBr, curM, mode, targetRad, clonedBtrCache, depth + 1);
                }
            }

            return fixedCount;
        }

        private static int FixNestedAttributesInParentSpace(
            Database db,
            Transaction tr,
            BlockReference br,
            Matrix3d parentM,
            int mode,
            double targetRad)
        {
            bool parentMirrored = IsMatrixMirrored(parentM);
            Vector3d desiredWorldDir = new Vector3d(Math.Cos(targetRad), Math.Sin(targetRad), 0.0);
            Vector3d desiredWorldUp = new Vector3d(-Math.Sin(targetRad), Math.Cos(targetRad), 0.0);
            Vector3d localDir = desiredWorldDir;
            Vector3d localUp = desiredWorldUp;
            try
            {
                Matrix3d invParent = parentM.Inverse();
                Vector3d d = desiredWorldDir.TransformBy(invParent);
                if (d.Length > 1e-6) localDir = d.GetNormal();
                Vector3d u = desiredWorldUp.TransformBy(invParent);
                if (u.Length > 1e-6) localUp = u.GetNormal();
            }
            catch { }
            double localTargetRad = NormalizeAngle(Math.Atan2(localDir.Y, localDir.X));

            int fixedCount = 0;

            // 1. 先消除/对齐属性自身镜像标志（保持包围盒中心不变）
            List<TextItem> attItems = new List<TextItem>();
            foreach (ObjectId attId in br.AttributeCollection)
            {
                AttributeReference att = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                if (att == null || att.IsErased || att.Invisible) continue;

                bool needMirrorFix = (att.IsMirroredInX != false) || (att.IsMirroredInY != parentMirrored) || (att.Normal.Z < 0);
                if (needMirrorFix)
                {
                    Point3d c0 = GetVisualCenterLocal(att);
                    UnlockLayerIfNeeded(tr, att);
                    att.UpgradeOpen();
                    if (att.Normal.Z < 0) att.Normal = Vector3d.ZAxis;
                    att.IsMirroredInX = false;
                    att.IsMirroredInY = parentMirrored;
                    try { att.AdjustAlignment(db); } catch { }
                    Point3d c1 = GetVisualCenterLocal(att);
                    Vector3d shift = c0 - c1;
                    if (shift.Length > 1e-4)
                    {
                        att.TransformBy(Matrix3d.Displacement(shift));
                    }
                    fixedCount++;
                }

                TextItem item = CreateTextItem(att);
                if (item != null) attItems.Add(item);
            }

            if (attItems.Count == 0) return fixedCount;

            // 2. 提取嵌套块定义中的圆框（变换到父块局部空间）与 ATTDEF 局部 Y
            BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsFromExternalReference || btr.IsLayout)
            {
                return fixedCount + ProcessTextItemList(tr, attItems, mode, localTargetRad, Matrix3d.Identity, true);
            }

            Matrix3d brTf = br.BlockTransform;
            double scaleMax = Math.Max(Math.Abs(br.ScaleFactors.X), Math.Abs(br.ScaleFactors.Y));
            if (scaleMax < 1e-6) scaleMax = 1.0;

            List<KeyValuePair<Point3d, double>> parentCircles = new List<KeyValuePair<Point3d, double>>();
            List<KeyValuePair<Point3d, double>> localCircles = new List<KeyValuePair<Point3d, double>>();
            List<KeyValuePair<string, Point3d>> attDefs = new List<KeyValuePair<string, Point3d>>();

            foreach (ObjectId subId in btr)
            {
                Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                if (subEnt == null || subEnt.IsErased) continue;
                if (subEnt is Circle)
                {
                    Circle c = (Circle)subEnt;
                    localCircles.Add(new KeyValuePair<Point3d, double>(c.Center, c.Radius));
                    parentCircles.Add(new KeyValuePair<Point3d, double>(c.Center.TransformBy(brTf), c.Radius * scaleMax));
                }
                else if (subEnt is Polyline)
                {
                    Polyline pl = (Polyline)subEnt;
                    if (pl.Closed)
                    {
                        try
                        {
                            Extents3d ext = pl.GeometricExtents;
                            double pw = ext.MaxPoint.X - ext.MinPoint.X;
                            double ph = ext.MaxPoint.Y - ext.MinPoint.Y;
                            if (pw > 1e-3 && ph > 1e-3 && Math.Max(pw, ph) / Math.Min(pw, ph) < 1.6)
                            {
                                Point3d lc = new Point3d((ext.MinPoint.X + ext.MaxPoint.X) * 0.5, (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5, 0.0);
                                double lr = Math.Max(pw, ph) * 0.5;
                                localCircles.Add(new KeyValuePair<Point3d, double>(lc, lr));
                                parentCircles.Add(new KeyValuePair<Point3d, double>(lc.TransformBy(brTf), lr * scaleMax));
                            }
                        }
                        catch { }
                    }
                }
                else if (subEnt is AttributeDefinition)
                {
                    AttributeDefinition ad = (AttributeDefinition)subEnt;
                    Point3d adPt = (ad.Justify != AttachmentPoint.BaseLeft) ? ad.AlignmentPoint : ad.Position;
                    attDefs.Add(new KeyValuePair<string, Point3d>(ad.Tag.ToUpperInvariant(), adPt));
                }
            }

            if (mode == 1 || parentCircles.Count == 0)
            {
                return fixedCount + ProcessTextItemList(tr, attItems, mode, localTargetRad, Matrix3d.Identity, true);
            }

            // 3. 按所属圆框分组协同旋转，并校验圆内上下顺序
            Dictionary<int, List<TextItem>> circleGroups = new Dictionary<int, List<TextItem>>();
            List<TextItem> freeItems = new List<TextItem>();
            for (int i = 0; i < attItems.Count; i++)
            {
                TextItem ti = attItems[i];
                int bestIdx = -1;
                double bestDist = double.MaxValue;
                for (int cIdx = 0; cIdx < parentCircles.Count; cIdx++)
                {
                    double d = ti.Center.DistanceTo(parentCircles[cIdx].Key);
                    if (d <= parentCircles[cIdx].Value * 1.15 && d < bestDist)
                    {
                        bestDist = d;
                        bestIdx = cIdx;
                    }
                }
                if (bestIdx >= 0)
                {
                    List<TextItem> grp;
                    if (!circleGroups.TryGetValue(bestIdx, out grp))
                    {
                        grp = new List<TextItem>();
                        circleGroups[bestIdx] = grp;
                    }
                    grp.Add(ti);
                }
                else
                {
                    freeItems.Add(ti);
                }
            }

            foreach (KeyValuePair<int, List<TextItem>> kv in circleGroups)
            {
                Point3d pCircleCenter = parentCircles[kv.Key].Key;
                Point3d lCircleCenter = localCircles[kv.Key].Key;
                double lCircleR = localCircles[kv.Key].Value;
                List<TextItem> grp = kv.Value;

                fixedCount += RotateTextGroup(tr, grp, pCircleCenter, localTargetRad, mode, false, true);

                // 校验旋转后圆内属性上下顺序是否与设计态倒置
                if (attDefs.Count > 0)
                {
                    Dictionary<string, double> defYs = new Dictionary<string, double>();
                    for (int k = 0; k < attDefs.Count; k++)
                    {
                        if (attDefs[k].Value.DistanceTo(lCircleCenter) <= lCircleR * 1.15 && !defYs.ContainsKey(attDefs[k].Key))
                        {
                            defYs[attDefs[k].Key] = attDefs[k].Value.Y;
                        }
                    }

                    bool inverted = false;
                    if (grp.Count >= 2)
                    {
                        for (int i = 0; i < grp.Count && !inverted; i++)
                        {
                            AttributeReference a1 = tr.GetObject(grp[i].Id, OpenMode.ForRead) as AttributeReference;
                            double dy1;
                            if (a1 == null || !defYs.TryGetValue(a1.Tag.ToUpperInvariant(), out dy1)) continue;
                            double wy1 = (GetVisualCenterLocal(a1) - pCircleCenter).DotProduct(localUp);
                            for (int j = 0; j < grp.Count; j++)
                            {
                                if (i == j) continue;
                                AttributeReference a2 = tr.GetObject(grp[j].Id, OpenMode.ForRead) as AttributeReference;
                                double dy2;
                                if (a2 == null || !defYs.TryGetValue(a2.Tag.ToUpperInvariant(), out dy2)) continue;
                                if (dy1 - dy2 > 0.1)
                                {
                                    double wy2 = (GetVisualCenterLocal(a2) - pCircleCenter).DotProduct(localUp);
                                    if (wy1 - wy2 < -0.1)
                                    {
                                        inverted = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    else if (grp.Count == 1)
                    {
                        AttributeReference a1 = tr.GetObject(grp[0].Id, OpenMode.ForRead) as AttributeReference;
                        double dy1;
                        if (a1 != null && defYs.TryGetValue(a1.Tag.ToUpperInvariant(), out dy1))
                        {
                            double wy1 = (GetVisualCenterLocal(a1) - pCircleCenter).DotProduct(localUp);
                            if ((dy1 - lCircleCenter.Y > 0.1 && wy1 < -0.1) || (dy1 - lCircleCenter.Y < -0.1 && wy1 > 0.1))
                            {
                                inverted = true;
                            }
                        }
                    }

                    if (inverted)
                    {
                        for (int i = 0; i < grp.Count; i++)
                        {
                            AttributeReference a = tr.GetObject(grp[i].Id, OpenMode.ForRead) as AttributeReference;
                            if (a == null) continue;
                            Point3d c = GetVisualCenterLocal(a);
                            double proj = (c - pCircleCenter).DotProduct(localUp);
                            Vector3d mv = -localUp * (2.0 * proj);
                            if (mv.Length > 1e-4)
                            {
                                UnlockLayerIfNeeded(tr, a);
                                a.UpgradeOpen();
                                a.TransformBy(Matrix3d.Displacement(mv));
                                fixedCount++;
                            }
                        }
                    }
                }
            }

            if (freeItems.Count > 0)
            {
                fixedCount += ProcessTextItemList(tr, freeItems, mode, localTargetRad, Matrix3d.Identity, true);
            }

            return fixedCount;
        }

        [LispFunction("xy:rotate-whole-block-by-frame")]
        public static TypedValue LispRotateWholeBlockByFrame(ResultBuffer args)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null || args == null) return new TypedValue((int)LispDataType.Int32, 0);
            TypedValue[] arr = args.AsArray();
            if (arr == null || arr.Length < 2 || arr[0].Value == null || arr[1].Value == null)
            {
                return new TypedValue((int)LispDataType.Int32, 0);
            }

            try
            {
                long val = Convert.ToInt64(arr[0].Value.ToString().Trim(), 16);
                double targetRad = Convert.ToDouble(arr[1].Value);
                ObjectId id;
                if (!doc.Database.TryGetObjectId(new Handle(val), out id) || id.IsNull || id.IsErased)
                {
                    return new TypedValue((int)LispDataType.Int32, 0);
                }

                bool rotated = false;
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    BlockReference br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (br != null)
                    {
                        BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                        if (btr != null && !btr.IsFromExternalReference && !btr.IsLayout)
                        {
                            Dictionary<string, AttributeDefinition> attDefs = new Dictionary<string, AttributeDefinition>(StringComparer.OrdinalIgnoreCase);
                            foreach (ObjectId subId in btr)
                            {
                                AttributeDefinition ad = tr.GetObject(subId, OpenMode.ForRead) as AttributeDefinition;
                                if (ad != null && !ad.Constant && !attDefs.ContainsKey(ad.Tag))
                                {
                                    attDefs[ad.Tag] = ad;
                                }
                            }
                            Point3d localCenter;
                            Extents3d bounds;
                            if (TryFindBlockFrameCenterMcs(btr, tr, attDefs.Count > 0 ? attDefs : null, out localCenter, out bounds))
                            {
                                double delta = NormalizeAngle(targetRad - br.Rotation);
                                if (Math.Abs(delta) > 1e-5)
                                {
                                    Point3d wcsCenter = localCenter.TransformBy(br.BlockTransform);
                                    UnlockLayerIfNeeded(tr, br);
                                    br.UpgradeOpen();
                                    br.TransformBy(Matrix3d.Rotation(delta, Vector3d.ZAxis, wcsCenter));
                                }
                                rotated = true;
                            }
                        }
                    }
                    tr.Commit();
                }

                if (rotated)
                {
                    try { doc.Editor.UpdateScreen(); } catch { }
                    return new TypedValue((int)LispDataType.Int32, 1);
                }
            }
            catch { }
            return new TypedValue((int)LispDataType.Int32, 0);
        }

        [LispFunction("xy:get-block-frame-center")]
        public static TypedValue LispGetBlockFrameCenter(ResultBuffer args)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null || args == null) return new TypedValue((int)LispDataType.Nil);
            TypedValue[] arr = args.AsArray();
            if (arr == null || arr.Length == 0 || arr[0].Value == null)
            {
                return new TypedValue((int)LispDataType.Nil);
            }

            try
            {
                long val = Convert.ToInt64(arr[0].Value.ToString().Trim(), 16);
                ObjectId id;
                if (!doc.Database.TryGetObjectId(new Handle(val), out id) || id.IsNull || id.IsErased)
                {
                    return new TypedValue((int)LispDataType.Nil);
                }

                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    BlockReference br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (br != null)
                    {
                        BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                        if (btr != null && !btr.IsFromExternalReference && !btr.IsLayout)
                        {
                            Dictionary<string, AttributeDefinition> attDefs = new Dictionary<string, AttributeDefinition>(StringComparer.OrdinalIgnoreCase);
                            foreach (ObjectId subId in btr)
                            {
                                AttributeDefinition ad = tr.GetObject(subId, OpenMode.ForRead) as AttributeDefinition;
                                if (ad != null && !ad.Constant && !attDefs.ContainsKey(ad.Tag))
                                {
                                    attDefs[ad.Tag] = ad;
                                }
                            }
                            Point3d localCenter;
                            Extents3d bounds;
                            if (TryFindBlockFrameCenterMcs(btr, tr, attDefs.Count > 0 ? attDefs : null, out localCenter, out bounds))
                            {
                                Point3d wcsCenter = localCenter.TransformBy(br.BlockTransform);
                                tr.Commit();
                                return new TypedValue((int)LispDataType.Point3d, wcsCenter);
                            }
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
            return new TypedValue((int)LispDataType.Nil);
        }

        [LispFunction("xy:align-block-by-frame")]
        public static TypedValue LispAlignBlockByFrame(ResultBuffer args)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null || args == null) return new TypedValue((int)LispDataType.Int32, 0);
            TypedValue[] arr = args.AsArray();
            if (arr == null || arr.Length == 0 || arr[0].Value == null)
            {
                return new TypedValue((int)LispDataType.Int32, 0);
            }

            try
            {
                BlockTextUprightConfig.Load();
                if (BlockTextUprightConfig.Mode != 0)
                {
                    return new TypedValue((int)LispDataType.Int32, 0);
                }

                long val = Convert.ToInt64(arr[0].Value.ToString().Trim(), 16);
                ObjectId id;
                if (!doc.Database.TryGetObjectId(new Handle(val), out id) || id.IsNull || id.IsErased)
                {
                    return new TypedValue((int)LispDataType.Int32, 0);
                }

                double targetRad = GetTargetAngleRad(doc);
                bool ok = false;
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    BlockReference br = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (br != null)
                    {
                        ok = TryAlignBlockByFrameDesign(doc.Database, tr, br, targetRad);
                    }
                    tr.Commit();
                }

                if (ok)
                {
                    try { doc.Editor.UpdateScreen(); } catch { }
                    return new TypedValue((int)LispDataType.Int32, 1);
                }
            }
            catch { }
            return new TypedValue((int)LispDataType.Int32, 0);
        }

        /// <summary>
        /// 基于块定义内框（圆/闭合矩形/成对LINE田字格）中心，将属性按正向设计偏移贴回当前变换后的新框中心：
        /// 无论旋转 180° 还是左右/上下镜像，均保留引线与外框的新位置与朝向，同时保证格内文字顺序与框外说明完全正向不反序。
        /// </summary>
        public static bool TryAlignBlockByFrameDesign(Database db, Transaction tr, BlockReference br, double targetRad)
        {
            if (db == null || tr == null || br == null || br.AttributeCollection == null || br.AttributeCollection.Count == 0)
            {
                return false;
            }

            BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsFromExternalReference || btr.IsLayout) return false;

            // 若是动态块匿名块，属性定义可能位于 DynamicBlockTableRecord 中，但框几何在当前 btr 中
            BlockTableRecord defBtr = btr;
            if (br.IsDynamicBlock)
            {
                BlockTableRecord dynBtr = tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (dynBtr != null) defBtr = dynBtr;
            }

            // 收集当前块定义中的 ATTDEF 与是否包含圆框：
            // 1) 圆框索引块本身对称，交给原 LISP 绕圆心协同旋转更稳妥；
            // 2) 若当前匿名块自身不含 ATTDEF（说明是动态参数变换后的匿名块），不能混用母块局部坐标，同样交回原 LISP 处理
            Dictionary<string, AttributeDefinition> attDefs = new Dictionary<string, AttributeDefinition>(StringComparer.OrdinalIgnoreCase);
            bool hasCircleFrame = false;
            foreach (ObjectId subId in btr)
            {
                DBObject subObj = tr.GetObject(subId, OpenMode.ForRead);
                if (subObj is Circle)
                {
                    hasCircleFrame = true;
                }
                else if (subObj is Polyline)
                {
                    Polyline pl = (Polyline)subObj;
                    if (pl.HasBulges && pl.NumberOfVertices >= 2)
                    {
                        bool isClosed = pl.Closed || (pl.GetPoint2dAt(0).GetDistanceTo(pl.GetPoint2dAt(pl.NumberOfVertices - 1)) < 1e-2);
                        if (isClosed)
                        {
                            try
                            {
                                Extents3d pe = pl.GeometricExtents;
                                double pw = pe.MaxPoint.X - pe.MinPoint.X;
                                double ph = pe.MaxPoint.Y - pe.MinPoint.Y;
                                if (pw > 1e-3 && ph > 1e-3 && Math.Abs(pw - ph) <= Math.Max(pw, ph) * 0.15)
                                {
                                    hasCircleFrame = true;
                                }
                            }
                            catch { }
                        }
                    }
                }
                else
                {
                    AttributeDefinition ad = subObj as AttributeDefinition;
                    if (ad != null && !ad.Constant && !attDefs.ContainsKey(ad.Tag))
                    {
                        attDefs[ad.Tag] = ad;
                    }
                }
            }
            if (hasCircleFrame || attDefs.Count == 0)
            {
                return false;
            }

            // 若有可见属性未在当前块定义中匹配到 ATTDEF，避免只重映射部分属性导致重叠
            foreach (ObjectId attId in br.AttributeCollection)
            {
                AttributeReference att = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                if (att == null || att.IsErased || att.Invisible) continue;
                if (!attDefs.ContainsKey(att.Tag))
                {
                    return false;
                }
            }

            Point3d localFrameCenter;
            Extents3d frameBoundsMcs;
            if (!TryFindBlockFrameCenterMcs(btr, tr, attDefs, out localFrameCenter, out frameBoundsMcs))
            {
                return false;
            }

            // 当前图块外框在 WCS 中的真实中心（精确随旋转/镜像变换）
            Point3d wcsFrameCenter = localFrameCenter.TransformBy(br.BlockTransform);

            // 若存在偏心竖分隔线（如左窄右宽田字格），且变换后竖分隔线在 WCS 中翻到了对侧，则将其对称翻回原侧
            AlignAsymmetricFrameDividers(db, tr, br, ref btr, defBtr, localFrameCenter, frameBoundsMcs, wcsFrameCenter, targetRad);

            double absSx = Math.Abs(br.ScaleFactors.X);
            if (absSx < 1e-6) absSx = 1.0;
            double absSy = Math.Abs(br.ScaleFactors.Y);
            if (absSy < 1e-6) absSy = 1.0;

            int updated = 0;
            foreach (ObjectId attId in br.AttributeCollection)
            {
                AttributeReference att = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                if (att == null || att.IsErased || att.Invisible) continue;

                AttributeDefinition ad;
                if (!attDefs.TryGetValue(att.Tag, out ad) || ad == null) continue;

                // 计算属性定义锚点相对设计态框中心的正向偏移
                bool useAlign = (ad.Justify != AttachmentPoint.BaseLeft);
                Point3d defAnchor = useAlign ? ad.AlignmentPoint : ad.Position;
                Vector3d relOffset = defAnchor - localFrameCenter;

                Vector3d scaledOffset = new Vector3d(relOffset.X * absSx, relOffset.Y * absSy, 0.0);
                Vector3d wcsOffset = scaledOffset.RotateBy(targetRad, Vector3d.ZAxis);
                Point3d targetAnchor = wcsFrameCenter + wcsOffset;

                double targetAttrRot = NormalizeAngle(targetRad + ad.Rotation);

                UnlockLayerIfNeeded(tr, att);
                att.UpgradeOpen();
                att.IsMirroredInX = false;
                att.IsMirroredInY = false;
                att.Rotation = targetAttrRot;

                if (useAlign)
                {
                    att.AlignmentPoint = targetAnchor;
                    try { att.AdjustAlignment(db); } catch { }
                }
                else
                {
                    att.Position = targetAnchor;
                    try { att.AdjustAlignment(db); } catch { }
                }
                updated++;
            }

            if (updated > 0)
            {
                br.UpgradeOpen();
                br.RecordGraphicsModified(true);
                return true;
            }
            return false;
        }

        private static void AlignAsymmetricFrameDividers(
            Database db,
            Transaction tr,
            BlockReference br,
            ref BlockTableRecord btr,
            BlockTableRecord defBtr,
            Point3d localFrameCenter,
            Extents3d frameBoundsMcs,
            Point3d wcsFrameCenter,
            double targetRad)
        {
            double frameW = frameBoundsMcs.MaxPoint.X - frameBoundsMcs.MinPoint.X;
            double frameH = frameBoundsMcs.MaxPoint.Y - frameBoundsMcs.MinPoint.Y;
            if (frameW < 1e-3 || frameH < 1e-3) return;

            Vector3d targetXAxis = new Vector3d(Math.Cos(targetRad), Math.Sin(targetRad), 0.0);

            // 通过左右两格宽度对比确定设计态窄格方向（通常左窄右宽，窄格放 CH/PT，宽格放 裸顶/02）
            // 直接基于当前 btr 的竖分隔线：令窄格在 WCS 中始终位于框中心左侧（或宽格始终在右侧），天然幂等！
            List<ObjectId> dividersToFlip = new List<ObjectId>();
            foreach (ObjectId subId in btr)
            {
                Line ln = tr.GetObject(subId, OpenMode.ForRead) as Line;
                if (ln == null || ln.IsErased) continue;
                double dx = Math.Abs(ln.StartPoint.X - ln.EndPoint.X);
                double dy = Math.Abs(ln.StartPoint.Y - ln.EndPoint.Y);
                if (dx <= 1e-3 && dy >= frameH * 0.7)
                {
                    double lx = (ln.StartPoint.X + ln.EndPoint.X) * 0.5;
                    double ly = (ln.StartPoint.Y + ln.EndPoint.Y) * 0.5;
                    if (lx > frameBoundsMcs.MinPoint.X + frameW * 0.05 &&
                        lx < frameBoundsMcs.MaxPoint.X - frameW * 0.05 &&
                        Math.Abs(ly - localFrameCenter.Y) <= frameH * 0.3 &&
                        Math.Abs(lx - localFrameCenter.X) > frameW * 0.05)
                    {
                        Point3d midWcs = new Point3d(lx, ly, 0.0).TransformBy(br.BlockTransform);
                        bool curInLeftInWcs = ((midWcs - wcsFrameCenter).DotProduct(targetXAxis) < 0.0);

                        // 只要偏心竖分隔线在当前 WCS 中落在了右侧（导致右格变窄压住宽文字），就将其对称翻回左侧
                        if (!curInLeftInWcs)
                        {
                            dividersToFlip.Add(subId);
                        }
                    }
                }
            }

            if (dividersToFlip.Count == 0) return;

            // 若块定义被多个实例共用，仅针对此非对称块克隆为独立匿名块 *U，避免影响其他未旋转的块
            ObjectIdCollection refIds = btr.GetBlockReferenceIds(true, false);
            if (refIds != null && refIds.Count > 1)
            {
                BlockTable bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (bt == null) return;

                BlockTableRecord clonedBtr = new BlockTableRecord();
                clonedBtr.Name = "*U";
                clonedBtr.Origin = btr.Origin;
                bt.UpgradeOpen();
                ObjectId clonedBtrId = bt.Add(clonedBtr);
                tr.AddNewlyCreatedDBObject(clonedBtr, true);

                ObjectIdCollection subIds = new ObjectIdCollection();
                foreach (ObjectId subId in btr) subIds.Add(subId);
                IdMapping idMap = new IdMapping();
                if (subIds.Count > 0)
                {
                    db.DeepCloneObjects(subIds, clonedBtrId, idMap, false);
                }

                List<ObjectId> mappedDividers = new List<ObjectId>();
                for (int i = 0; i < dividersToFlip.Count; i++)
                {
                    if (idMap.Contains(dividersToFlip[i]) && idMap[dividersToFlip[i]].IsCloned)
                    {
                        mappedDividers.Add(idMap[dividersToFlip[i]].Value);
                    }
                }
                dividersToFlip = mappedDividers;

                UnlockLayerIfNeeded(tr, br);
                br.UpgradeOpen();
                br.BlockTableRecord = clonedBtrId;
                btr = clonedBtr;
            }

            for (int i = 0; i < dividersToFlip.Count; i++)
            {
                Line ln = tr.GetObject(dividersToFlip[i], OpenMode.ForRead) as Line;
                if (ln == null) continue;
                UnlockLayerIfNeeded(tr, ln);
                ln.UpgradeOpen();
                double newSx = 2.0 * localFrameCenter.X - ln.StartPoint.X;
                double newEx = 2.0 * localFrameCenter.X - ln.EndPoint.X;
                ln.StartPoint = new Point3d(newSx, ln.StartPoint.Y, ln.StartPoint.Z);
                ln.EndPoint = new Point3d(newEx, ln.EndPoint.Y, ln.EndPoint.Z);
            }
        }

        private static bool TryFindBlockFrameCenterMcs(BlockTableRecord btr, Transaction tr, Dictionary<string, AttributeDefinition> attDefs, out Point3d centerMcs, out Extents3d boundsMcs)
        {
            centerMcs = Point3d.Origin;
            boundsMcs = new Extents3d();
            if (btr == null) return false;

            List<Extents3d> frameBoxes = new List<Extents3d>();
            List<double[]> hLines = new List<double[]>(); // minX, maxX, y, len
            List<double[]> vLines = new List<double[]>(); // minY, maxY, x, len

            foreach (ObjectId subId in btr)
            {
                Entity ent = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                if (ent == null || ent.IsErased) continue;

                Circle cir = ent as Circle;
                if (cir != null && cir.Radius > 1e-4)
                {
                    Extents3d ce = new Extents3d(
                        new Point3d(cir.Center.X - cir.Radius, cir.Center.Y - cir.Radius, 0.0),
                        new Point3d(cir.Center.X + cir.Radius, cir.Center.Y + cir.Radius, 0.0));
                    frameBoxes.Add(ce);
                    continue;
                }

                Polyline pl = ent as Polyline;
                if (pl != null && pl.NumberOfVertices >= 3)
                {
                    bool isClosed = pl.Closed || (pl.GetPoint2dAt(0).GetDistanceTo(pl.GetPoint2dAt(pl.NumberOfVertices - 1)) < 1e-2);
                    if (isClosed)
                    {
                        try
                        {
                            Extents3d pe = pl.GeometricExtents;
                            double w = pe.MaxPoint.X - pe.MinPoint.X;
                            double h = pe.MaxPoint.Y - pe.MinPoint.Y;
                            if (w > 1e-3 && h > 1e-3 && (Math.Max(w, h) / Math.Min(w, h)) < 10.0)
                            {
                                frameBoxes.Add(pe);
                            }
                        }
                        catch { }
                    }
                    continue;
                }

                Line ln = ent as Line;
                if (ln != null)
                {
                    double dx = Math.Abs(ln.StartPoint.X - ln.EndPoint.X);
                    double dy = Math.Abs(ln.StartPoint.Y - ln.EndPoint.Y);
                    if (dy <= 1e-3 && dx > 1e-3)
                    {
                        hLines.Add(new double[] { Math.Min(ln.StartPoint.X, ln.EndPoint.X), Math.Max(ln.StartPoint.X, ln.EndPoint.X), (ln.StartPoint.Y + ln.EndPoint.Y) * 0.5, dx });
                    }
                    else if (dx <= 1e-3 && dy > 1e-3)
                    {
                        vLines.Add(new double[] { Math.Min(ln.StartPoint.Y, ln.EndPoint.Y), Math.Max(ln.StartPoint.Y, ln.EndPoint.Y), (ln.StartPoint.X + ln.EndPoint.X) * 0.5, dy });
                    }
                }
            }

            if (frameBoxes.Count > 0)
            {
                List<Extents3d> validBoxes = frameBoxes;
                if (attDefs != null && attDefs.Count > 0 && frameBoxes.Count > 1)
                {
                    List<Extents3d> withAttrs = new List<Extents3d>();
                    for (int i = 0; i < frameBoxes.Count; i++)
                    {
                        Extents3d bx = frameBoxes[i];
                        bool hasAd = false;
                        foreach (AttributeDefinition ad in attDefs.Values)
                        {
                            Point3d pt = (ad.Justify != AttachmentPoint.BaseLeft) ? ad.AlignmentPoint : ad.Position;
                            if (pt.X >= bx.MinPoint.X - 1e-2 && pt.X <= bx.MaxPoint.X + 1e-2 &&
                                pt.Y >= bx.MinPoint.Y - 1e-2 && pt.Y <= bx.MaxPoint.Y + 1e-2)
                            {
                                hasAd = true;
                                break;
                            }
                        }
                        if (hasAd) withAttrs.Add(bx);
                    }
                    if (withAttrs.Count > 0) validBoxes = withAttrs;
                }

                // 合并含属性的框（例如田字格内多格或内外框）
                double minX = double.MaxValue, maxX = double.MinValue;
                double minY = double.MaxValue, maxY = double.MinValue;
                for (int i = 0; i < validBoxes.Count; i++)
                {
                    if (validBoxes[i].MinPoint.X < minX) minX = validBoxes[i].MinPoint.X;
                    if (validBoxes[i].MaxPoint.X > maxX) maxX = validBoxes[i].MaxPoint.X;
                    if (validBoxes[i].MinPoint.Y < minY) minY = validBoxes[i].MinPoint.Y;
                    if (validBoxes[i].MaxPoint.Y > maxY) maxY = validBoxes[i].MaxPoint.Y;
                }
                centerMcs = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0.0);
                boundsMcs = new Extents3d(new Point3d(minX, minY, 0.0), new Point3d(maxX, maxY, 0.0));
                return true;
            }

            // 兜底：从成对平行等长框线中识别矩形/田字格框中心（自动排除孤立引线）
            if (hLines.Count >= 2 && vLines.Count >= 2)
            {
                List<double[]> pairedH = new List<double[]>();
                for (int i = 0; i < hLines.Count; i++)
                {
                    for (int j = 0; j < hLines.Count; j++)
                    {
                        if (i == j) continue;
                        if (Math.Abs(hLines[i][3] - hLines[j][3]) <= 0.05 * Math.Max(hLines[i][3], 1.0) &&
                            Math.Abs(hLines[i][0] - hLines[j][0]) <= 0.05 * Math.Max(hLines[i][3], 1.0) &&
                            Math.Abs(hLines[i][2] - hLines[j][2]) > 1e-3)
                        {
                            pairedH.Add(hLines[i]);
                            break;
                        }
                    }
                }

                List<double[]> pairedV = new List<double[]>();
                for (int i = 0; i < vLines.Count; i++)
                {
                    for (int j = 0; j < vLines.Count; j++)
                    {
                        if (i == j) continue;
                        if (Math.Abs(vLines[i][3] - vLines[j][3]) <= 0.05 * Math.Max(vLines[i][3], 1.0) &&
                            Math.Abs(vLines[i][0] - vLines[j][0]) <= 0.05 * Math.Max(vLines[i][3], 1.0) &&
                            Math.Abs(vLines[i][2] - vLines[j][2]) > 1e-3)
                        {
                            pairedV.Add(vLines[i]);
                            break;
                        }
                    }
                }

                if (pairedH.Count > 0 && pairedV.Count > 0)
                {
                    double minX = double.MaxValue, maxX = double.MinValue;
                    double minY = double.MaxValue, maxY = double.MinValue;
                    for (int i = 0; i < pairedH.Count; i++)
                    {
                        if (pairedH[i][0] < minX) minX = pairedH[i][0];
                        if (pairedH[i][1] > maxX) maxX = pairedH[i][1];
                        if (pairedH[i][2] < minY) minY = pairedH[i][2];
                        if (pairedH[i][2] > maxY) maxY = pairedH[i][2];
                    }
                    for (int i = 0; i < pairedV.Count; i++)
                    {
                        if (pairedV[i][2] < minX) minX = pairedV[i][2];
                        if (pairedV[i][2] > maxX) maxX = pairedV[i][2];
                        if (pairedV[i][0] < minY) minY = pairedV[i][0];
                        if (pairedV[i][1] > maxY) maxY = pairedV[i][1];
                    }
                    if (maxX - minX > 1e-3 && maxY - minY > 1e-3)
                    {
                        centerMcs = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0.0);
                        boundsMcs = new Extents3d(new Point3d(minX, minY, 0.0), new Point3d(maxX, maxY, 0.0));
                        return true;
                    }
                }
            }

            return false;
        }

        // ========================================================
        // 统一全类型文字镜像与旋转转正引擎（供 XFZ / 自动守卫调用）
        // ========================================================

        public class UprightSummary
        {
            public int ScannedCount;
            public int AttrFixed;
            public int BlockTextFixed;
            public int LooseFixed;
            public int MLeaderFixed;
            public int TotalFixed { get { return AttrFixed + BlockTextFixed + LooseFixed + MLeaderFixed; } }
        }

        public static UprightSummary CorrectAllTextAndBlocks(Document doc, Transaction tr, IEnumerable<ObjectId> ids, bool forceReadableOnlyWhenNotAuto)
        {
            UprightSummary summary = new UprightSummary();
            if (doc == null || tr == null || ids == null) return summary;

            BlockTextUprightConfig.Load();
            Database db = doc.Database;
            BlockTable bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
            if (bt == null) return summary;

            int mode = BlockTextUprightConfig.Mode;
            double targetRad = GetTargetAngleRad(doc);
            bool doAttr = BlockTextUprightConfig.EffectiveAttr;
            bool doBlockText = BlockTextUprightConfig.EffectiveBlockText;
            bool doLoose = BlockTextUprightConfig.EffectiveLooseText;
            bool doMLeader = BlockTextUprightConfig.EffectiveMLeader;
            bool doNested = BlockTextUprightConfig.EffectiveNestedBlock;

            Dictionary<string, ObjectId> clonedBtrCache = new Dictionary<string, ObjectId>();
            HashSet<ObjectId> seenIds = new HashSet<ObjectId>();

            foreach (ObjectId id in ids)
            {
                if (id.IsNull || id.IsErased || !seenIds.Add(id)) continue;
                DBObject obj = tr.GetObject(id, OpenMode.ForRead);
                Entity ent = obj as Entity;
                if (ent == null || ent.IsErased) continue;
                summary.ScannedCount++;

                BlockReference br = ent as BlockReference;
                if (br != null)
                {
                    ProcessBlockReferenceRecursive(
                        db, bt, tr, br, Matrix3d.Identity,
                        mode, targetRad, doAttr, doBlockText, doNested,
                        clonedBtrCache, summary, 0);
                }
                else if (doLoose && (ent is DBText || ent is MText))
                {
                    if (FixTextEntityInSpace(db, tr, ent, Matrix3d.Identity, mode, targetRad))
                    {
                        summary.LooseFixed++;
                    }
                }
                else if (doMLeader && ent is MLeader)
                {
                    MLeader ml = (MLeader)ent;
                    if (FixMLeaderText(db, bt, tr, ml, mode, targetRad, doBlockText, clonedBtrCache))
                    {
                        summary.MLeaderFixed++;
                    }
                }
            }

            return summary;
        }

        private static bool IsMatrixMirrored(Matrix3d mat)
        {
            CoordinateSystem3d cs = mat.CoordinateSystem3d;
            return cs.Xaxis.CrossProduct(cs.Yaxis).DotProduct(cs.Zaxis) < -1e-6;
        }

        private static Point3d GetVisualCenterLocal(Entity ent)
        {
            try
            {
                if (ent is MText)
                {
                    MText mt = (MText)ent;
                    double aw = mt.ActualWidth;
                    double ah = mt.ActualHeight;
                    if (aw > 1e-4 && ah > 1e-4)
                    {
                        double rot = mt.Rotation;
                        Vector3d xAxis = mt.Direction.Length > 1e-6
                            ? mt.Direction.GetNormal()
                            : new Vector3d(Math.Cos(rot), Math.Sin(rot), 0.0);
                        Vector3d norm = mt.Normal.Length > 1e-6 ? mt.Normal.GetNormal() : Vector3d.ZAxis;
                        Vector3d yAxis = norm.CrossProduct(xAxis).GetNormal();

                        double cx = 0.0, cy = 0.0;
                        switch (mt.Attachment)
                        {
                            case AttachmentPoint.TopLeft: cx = aw * 0.5; cy = -ah * 0.5; break;
                            case AttachmentPoint.TopCenter: cx = 0.0; cy = -ah * 0.5; break;
                            case AttachmentPoint.TopRight: cx = -aw * 0.5; cy = -ah * 0.5; break;
                            case AttachmentPoint.MiddleLeft: cx = aw * 0.5; cy = 0.0; break;
                            case AttachmentPoint.MiddleCenter: cx = 0.0; cy = 0.0; break;
                            case AttachmentPoint.MiddleRight: cx = -aw * 0.5; cy = 0.0; break;
                            case AttachmentPoint.BottomLeft: cx = aw * 0.5; cy = ah * 0.5; break;
                            case AttachmentPoint.BottomCenter: cx = 0.0; cy = ah * 0.5; break;
                            case AttachmentPoint.BottomRight: cx = -aw * 0.5; cy = ah * 0.5; break;
                        }
                        return mt.Location + xAxis * cx + yAxis * cy;
                    }
                }

                Extents3d ext = ent.GeometricExtents;
                return new Point3d(
                    (ext.MinPoint.X + ext.MaxPoint.X) * 0.5,
                    (ext.MinPoint.Y + ext.MaxPoint.Y) * 0.5,
                    (ext.MinPoint.Z + ext.MaxPoint.Z) * 0.5);
            }
            catch
            {
                if (ent is DBText)
                {
                    DBText t = (DBText)ent;
                    return (t.Justify != AttachmentPoint.BaseLeft) ? t.AlignmentPoint : t.Position;
                }
                if (ent is MText)
                {
                    return ((MText)ent).Location;
                }
                return Point3d.Origin;
            }
        }

        private static bool NeedsTextFix(Entity ent, Matrix3d totalMat, int mode, double targetRad, out double curWorldRad, out double deltaRad)
        {
            curWorldRad = 0.0;
            deltaRad = 0.0;
            bool blockMirrored = IsMatrixMirrored(totalMat);

            if (ent is DBText)
            {
                DBText t = (DBText)ent;
                bool selfMirrored = t.IsMirroredInX ^ t.IsMirroredInY;
                bool isVisuallyMirrored = blockMirrored ^ selfMirrored;

                Vector3d localDir = new Vector3d(Math.Cos(t.Rotation), Math.Sin(t.Rotation), 0.0);
                if (t.Normal.Length > 1e-6 && t.Normal.Z < 0)
                {
                    localDir = localDir.TransformBy(Matrix3d.PlaneToWorld(t.Normal));
                }
                Vector3d worldDir = localDir.TransformBy(totalMat);
                if (worldDir.Length > 1e-6)
                {
                    curWorldRad = NormalizeAngle(Math.Atan2(worldDir.Y, worldDir.X));
                }

                deltaRad = CalcDelta(curWorldRad, targetRad, mode);
                return isVisuallyMirrored || Math.Abs(deltaRad) > 1e-3;
            }
            else if (ent is MText)
            {
                MText mt = (MText)ent;
                bool selfMirrored = (mt.Normal.Length > 1e-6 && mt.Normal.DotProduct(Vector3d.ZAxis) < 0);
                bool isVisuallyMirrored = blockMirrored ^ selfMirrored;

                Vector3d localDir = mt.Direction.Length > 1e-6
                    ? mt.Direction.GetNormal()
                    : new Vector3d(Math.Cos(mt.Rotation), Math.Sin(mt.Rotation), 0.0);
                Vector3d worldDir = localDir.TransformBy(totalMat);
                if (worldDir.Length > 1e-6)
                {
                    curWorldRad = NormalizeAngle(Math.Atan2(worldDir.Y, worldDir.X));
                }

                deltaRad = CalcDelta(curWorldRad, targetRad, mode);
                return isVisuallyMirrored || Math.Abs(deltaRad) > 1e-3;
            }

            return false;
        }

        private static bool FixTextEntityInSpace(Database db, Transaction tr, Entity ent, Matrix3d totalMat, int mode, double targetRad)
        {
            double curWorldRad, deltaRad;
            if (!NeedsTextFix(ent, totalMat, mode, targetRad, out curWorldRad, out deltaRad))
            {
                return false;
            }

            bool blockMirrored = IsMatrixMirrored(totalMat);
            double desiredWorldRad = NormalizeAngle(curWorldRad + deltaRad);
            Vector3d desiredWorldDir = new Vector3d(Math.Cos(desiredWorldRad), Math.Sin(desiredWorldRad), 0.0);
            Vector3d desiredLocalDir = desiredWorldDir;
            try
            {
                Matrix3d inv = totalMat.Inverse();
                Vector3d d = desiredWorldDir.TransformBy(inv);
                if (d.Length > 1e-6) desiredLocalDir = d.GetNormal();
            }
            catch { }

            Point3d c0 = GetVisualCenterLocal(ent);

            UnlockLayerIfNeeded(tr, ent);
            ent.UpgradeOpen();

            if (ent is DBText)
            {
                DBText t = (DBText)ent;
                bool targetMirrorX = false;
                bool targetMirrorY = blockMirrored;
                bool needMirrorFix = (t.IsMirroredInX != targetMirrorX) || (t.IsMirroredInY != targetMirrorY) || (t.Normal.Z < 0);
                if (needMirrorFix)
                {
                    if (t.Normal.Z < 0) t.Normal = Vector3d.ZAxis;
                    t.IsMirroredInX = targetMirrorX;
                    t.IsMirroredInY = targetMirrorY;
                    try { t.AdjustAlignment(db); } catch { }

                    Point3d cMid = GetVisualCenterLocal(ent);
                    Vector3d midShift = c0 - cMid;
                    if (midShift.Length > 1e-4)
                    {
                        ent.TransformBy(Matrix3d.Displacement(midShift));
                    }
                }

                double targetLocalRot = NormalizeAngle(Math.Atan2(desiredLocalDir.Y, desiredLocalDir.X));
                double localDelta = NormalizeAngle(targetLocalRot - t.Rotation);
                if (localDelta > Math.PI) localDelta -= Math.PI * 2.0;
                if (Math.Abs(localDelta) > 1e-3)
                {
                    Point3d rotCenter = GetVisualCenterLocal(ent);
                    ent.TransformBy(Matrix3d.Rotation(localDelta, Vector3d.ZAxis, rotCenter));
                }

                AttributeReference att = t as AttributeReference;
                if (att != null && att.IsMTextAttribute)
                {
                    try
                    {
                        MText amt = att.MTextAttribute;
                        if (amt != null)
                        {
                            amt.Normal = Vector3d.ZAxis;
                            amt.Direction = desiredLocalDir;
                            att.MTextAttribute = amt;
                            att.UpdateMTextAttribute();
                        }
                    }
                    catch { }
                }
            }
            else if (ent is MText)
            {
                MText mt = (MText)ent;
                mt.Normal = blockMirrored ? -Vector3d.ZAxis : Vector3d.ZAxis;
                mt.Direction = desiredLocalDir;

                Point3d c1 = GetVisualCenterLocal(ent);
                Vector3d shift = c0 - c1;
                if (shift.Length > 1e-4)
                {
                    ent.TransformBy(Matrix3d.Displacement(shift));
                }
            }
            return true;
        }

        private static string FormatMatrixSignature(Matrix3d mat)
        {
            CoordinateSystem3d cs = mat.CoordinateSystem3d;
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:F3},{1:F3}|{2:F3},{3:F3}|{4:F3}",
                cs.Xaxis.X, cs.Xaxis.Y, cs.Yaxis.X, cs.Yaxis.Y, cs.Zaxis.Z);
        }

        private static string CleanBlockBaseName(string rawName)
        {
            if (string.IsNullOrEmpty(rawName) || rawName.StartsWith("*"))
            {
                return "XY_BLK";
            }
            return rawName;
        }

        private static string GetUniqueBlockNameSafe(BlockTable bt, string baseName)
        {
            if (!bt.Has(baseName)) return baseName;
            int idx = 1;
            while (bt.Has(baseName + "_" + idx))
            {
                idx++;
            }
            return baseName + "_" + idx;
        }

        private static bool BlockContainsFixableContent(
            BlockTableRecord btr,
            Transaction tr,
            Matrix3d curM,
            int mode,
            double targetRad,
            bool doNested,
            int depth)
        {
            if (btr == null || btr.IsLayout || btr.IsFromExternalReference || depth > 8) return false;

            foreach (ObjectId subId in btr)
            {
                Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                if (subEnt == null || subEnt.IsErased) continue;

                if (subEnt is DBText || subEnt is MText)
                {
                    double cw, d;
                    if (NeedsTextFix(subEnt, curM, mode, targetRad, out cw, out d))
                    {
                        return true;
                    }
                }
                else if (doNested && subEnt is BlockReference)
                {
                    BlockReference subBr = (BlockReference)subEnt;
                    BlockTableRecord subBtr = tr.GetObject(subBr.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (BlockContainsFixableContent(subBtr, tr, curM * subBr.BlockTransform, mode, targetRad, doNested, depth + 1))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void ProcessBlockReferenceRecursive(
            Database db,
            BlockTable bt,
            Transaction tr,
            BlockReference br,
            Matrix3d parentM,
            int mode,
            double targetRad,
            bool doAttr,
            bool doBlockText,
            bool doNested,
            Dictionary<string, ObjectId> clonedBtrCache,
            UprightSummary summary,
            int depth)
        {
            if (br == null || br.IsErased || depth > 8) return;

            // 1. 块属性文字（AttributeReference 在 WCS 下独立存储，仅当顶层或有属性时处理）
            if (doAttr && br.AttributeCollection != null && br.AttributeCollection.Count > 0)
            {
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    AttributeReference attRef = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                    if (attRef != null && !attRef.IsErased)
                    {
                        if (FixTextEntityInSpace(db, tr, attRef, Matrix3d.Identity, mode, targetRad))
                        {
                            summary.AttrFixed++;
                        }
                    }
                }
            }

            // 2. 块内普通文字（DBText / MText）及嵌套块
            if (!doBlockText) return;

            BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (btr == null || btr.IsLayout || btr.IsFromExternalReference) return;

            Matrix3d curM = parentM * br.BlockTransform;
            if (!BlockContainsFixableContent(btr, tr, curM, mode, targetRad, doNested, depth))
            {
                return;
            }

            ObjectIdCollection refIds = btr.GetBlockReferenceIds(true, false);
            bool needClone = (refIds != null && refIds.Count > 1);

            if (needClone)
            {
                string cacheKey = btr.ObjectId.Handle.ToString() + "|" + FormatMatrixSignature(curM);
                ObjectId cachedBtrId;
                if (clonedBtrCache.TryGetValue(cacheKey, out cachedBtrId) && !cachedBtrId.IsNull)
                {
                    UnlockLayerIfNeeded(tr, br);
                    br.UpgradeOpen();
                    br.BlockTableRecord = cachedBtrId;
                    br.RecordGraphicsModified(true);
                    summary.BlockTextFixed++;
                    return;
                }

                string newName = GetUniqueBlockNameSafe(bt, CleanBlockBaseName(btr.Name) + "_FZ");
                BlockTableRecord newBtr = new BlockTableRecord();
                newBtr.Name = newName;
                newBtr.Origin = btr.Origin;

                bt.UpgradeOpen();
                ObjectId newBtrId = bt.Add(newBtr);
                tr.AddNewlyCreatedDBObject(newBtr, true);

                // 使用 DeepCloneObjects 克隆，完整保留嵌套 BlockReference 的属性集合
                ObjectIdCollection subIds = new ObjectIdCollection();
                foreach (ObjectId subId in btr) subIds.Add(subId);
                IdMapping idMap = new IdMapping();
                if (subIds.Count > 0)
                {
                    db.DeepCloneObjects(subIds, newBtrId, idMap, false);
                }

                // 在新块定义内部修正文字与嵌套块
                int innerFixed = FixEntitiesInsideBlockDef(
                    db, bt, tr, newBtr, curM, mode, targetRad, doNested, clonedBtrCache, summary, depth);

                clonedBtrCache[cacheKey] = newBtrId;
                UnlockLayerIfNeeded(tr, br);
                br.UpgradeOpen();
                br.BlockTableRecord = newBtrId;
                br.RecordGraphicsModified(true);
                if (innerFixed == 0) summary.BlockTextFixed++;
            }
            else
            {
                int innerFixed = FixEntitiesInsideBlockDef(
                    db, bt, tr, btr, curM, mode, targetRad, doNested, clonedBtrCache, summary, depth);
                if (innerFixed > 0)
                {
                    UnlockLayerIfNeeded(tr, br);
                    br.UpgradeOpen();
                    br.RecordGraphicsModified(true);
                }
            }
        }

        private static int FixEntitiesInsideBlockDef(
            Database db,
            BlockTable bt,
            Transaction tr,
            BlockTableRecord btr,
            Matrix3d curM,
            int mode,
            double targetRad,
            bool doNested,
            Dictionary<string, ObjectId> clonedBtrCache,
            UprightSummary summary,
            int depth)
        {
            int count = 0;
            List<ObjectId> subIds = new List<ObjectId>();
            foreach (ObjectId id in btr) subIds.Add(id);

            foreach (ObjectId subId in subIds)
            {
                Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;
                if (subEnt == null || subEnt.IsErased) continue;

                if (subEnt is DBText || subEnt is MText)
                {
                    if (FixTextEntityInSpace(db, tr, subEnt, curM, mode, targetRad))
                    {
                        summary.BlockTextFixed++;
                        count++;
                    }
                }
                else if (doNested && subEnt is BlockReference)
                {
                    int before = summary.BlockTextFixed;
                    ProcessBlockReferenceRecursive(
                        db, bt, tr, (BlockReference)subEnt, curM,
                        mode, targetRad, false, true, doNested,
                        clonedBtrCache, summary, depth + 1);
                    count += (summary.BlockTextFixed - before);
                }
            }
            return count;
        }

        private static bool FixMLeaderText(
            Database db,
            BlockTable bt,
            Transaction tr,
            MLeader ml,
            int mode,
            double targetRad,
            bool doBlockText,
            Dictionary<string, ObjectId> clonedBtrCache)
        {
            if (ml == null || ml.IsErased) return false;
            if (ml.ContentType == ContentType.MTextContent)
            {
                MText mt = ml.MText;
                if (mt == null) return false;
                Vector3d dir = mt.Direction.Length > 1e-6
                    ? mt.Direction.GetNormal()
                    : new Vector3d(Math.Cos(mt.Rotation), Math.Sin(mt.Rotation), 0.0);
                double curRad = NormalizeAngle(Math.Atan2(dir.Y, dir.X));
                double delta = CalcDelta(curRad, targetRad, mode);
                if (Math.Abs(delta) > 1e-3)
                {
                    UnlockLayerIfNeeded(tr, ml);
                    ml.UpgradeOpen();
                    mt.Rotation = NormalizeAngle(mt.Rotation + delta);
                    ml.MText = mt;
                    return true;
                }
            }
            else if (doBlockText && ml.ContentType == ContentType.BlockContent && !ml.BlockContentId.IsNull)
            {
                BlockTableRecord btr = tr.GetObject(ml.BlockContentId, OpenMode.ForRead) as BlockTableRecord;
                if (btr != null && !btr.IsLayout && !btr.IsFromExternalReference)
                {
                    ObjectIdCollection refs = btr.GetBlockReferenceIds(true, false);
                    if (refs == null || refs.Count <= 1)
                    {
                        UprightSummary dummy = new UprightSummary();
                        int fixedCnt = FixEntitiesInsideBlockDef(
                            db, bt, tr, btr, Matrix3d.Identity, mode, targetRad, true, clonedBtrCache, dummy, 0);
                        return fixedCnt > 0;
                    }
                }
            }
            return false;
        }
    }
}
