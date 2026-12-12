using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;

namespace XY_Toolbox.XrefQuickEditWorkbench
{
    /// <summary>
    /// 外部参照（XREF）无感编辑与同步极简悬浮工具条
    /// </summary>
    public class XrefQuickEditFloatingBar : Form
    {
        [DllImport("user32.dll")]
        private static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;

        private static XrefQuickEditFloatingBar _instance = null;

        private Panel pnlHeader;
        private Panel pnlHeaderLine;
        private Panel pnlFooterLine;
        private Label lblTitle;
        private Button btnClose;
        private Button btnUnpackProxy;
        private Button btnCommitProxy;
        private Button btnDiscardProxy;
        private Button btnPushToXref;
        private Button btnDelFromXref;
        private Button btnUndoBackup;
        private Button btnBrightness;
        private Button btnHostBrightness;
        private Button btnBoxDelNestedBlocks;
        private Button btnRelativePath;
        private Button btnBindXrefs;
        private ContextMenuStrip _brightnessMenu;
        private ContextMenuStrip _hostBrightnessMenu;
        private ContextMenuStrip _bindMenu;
        private CheckBox chkAutoSyncOnSave;
        private Label lblStatus;
        private ToolTip _toolTip;
        private Timer _stateTimer;

        // 工业级克制暗色配色（中性炭灰底 + 唯一钢蓝主强调色）
        private static readonly System.Drawing.Color BgWindow = System.Drawing.Color.FromArgb(30, 32, 37);
        private static readonly System.Drawing.Color BgHeader = System.Drawing.Color.FromArgb(24, 25, 29);
        private static readonly System.Drawing.Color LineColor = System.Drawing.Color.FromArgb(45, 48, 56);
        private static readonly System.Drawing.Color BgNeutral = System.Drawing.Color.FromArgb(42, 45, 53);
        private static readonly System.Drawing.Color BgNeutralHover = System.Drawing.Color.FromArgb(53, 57, 68);
        private static readonly System.Drawing.Color BorderNeutral = System.Drawing.Color.FromArgb(62, 66, 77);
        private static readonly System.Drawing.Color TextNeutral = System.Drawing.Color.FromArgb(222, 226, 232);
        private static readonly System.Drawing.Color TextMuted = System.Drawing.Color.FromArgb(142, 148, 160);
        private static readonly System.Drawing.Color BgPrimary = System.Drawing.Color.FromArgb(43, 91, 132);
        private static readonly System.Drawing.Color BgPrimaryHover = System.Drawing.Color.FromArgb(52, 108, 156);
        private static readonly System.Drawing.Color BorderPrimary = System.Drawing.Color.FromArgb(68, 128, 180);

        public static void ShowBar()
        {
            try
            {
                XrefProxyEditEngine.EnsureSaveHookAttached();

                if (_instance == null || _instance.IsDisposed)
                {
                    _instance = new XrefQuickEditFloatingBar();
                }

                if (!_instance.Visible)
                {
                    Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessDialog(_instance);
                }
                else
                {
                    _instance.BringToFront();
                }

                _instance.RefreshState();
            }
            catch (System.Exception ex)
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    doc.Editor.WriteMessage("\n[XY工具箱] 打开参照快修条失败: " + ex.Message);
                }
            }
        }

        public XrefQuickEditFloatingBar()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            this.AutoScaleMode = AutoScaleMode.None;
            this.Text = "外参快改";
            this.Size = new Size(422, 268);
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.TopMost = true;
            this.BackColor = BgWindow;
            this.ForeColor = TextNeutral;
            this.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
            this.ShowInTaskbar = false;

            _toolTip = new ToolTip();
            _toolTip.InitialDelay = 200;
            _toolTip.ReshowDelay = 100;

            // 顶部拖拽标题栏
            pnlHeader = new Panel();
            pnlHeader.Dock = DockStyle.Top;
            pnlHeader.Height = 32;
            pnlHeader.BackColor = BgHeader;
            pnlHeader.MouseDown += OnHeaderMouseDown;

            lblTitle = new Label();
            lblTitle.Text = "外参快改";
            lblTitle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            lblTitle.ForeColor = TextNeutral;
            lblTitle.Location = new Point(14, 7);
            lblTitle.AutoSize = true;
            lblTitle.MouseDown += OnHeaderMouseDown;
            pnlHeader.Controls.Add(lblTitle);

            btnClose = new Button();
            btnClose.Text = "✕";
            btnClose.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
            btnClose.Dock = DockStyle.Right;
            btnClose.Width = 34;
            btnClose.BackColor = BgHeader;
            btnClose.ForeColor = TextMuted;
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.FlatAppearance.MouseOverBackColor = System.Drawing.Color.FromArgb(180, 48, 42);
            btnClose.Cursor = Cursors.Hand;
            btnClose.Click += (s, e) => this.Close();
            _toolTip.SetToolTip(btnClose, "关闭");
            pnlHeader.Controls.Add(btnClose);
            this.Controls.Add(pnlHeader);

            pnlHeaderLine = new Panel();
            pnlHeaderLine.Location = new Point(0, 32);
            pnlHeaderLine.Size = new Size(422, 1);
            pnlHeaderLine.BackColor = LineColor;
            this.Controls.Add(pnlHeaderLine);

            // 严格 3 列等宽网格（每列 126px，列距 8px，左右边距 14px）
            int col1 = 14;
            int col2 = 148;
            int col3 = 282;
            int btnW = 126;
            int btnH = 32;

            // 第一排：主流程
            btnUnpackProxy = CreateActionButton("解开参照 (XZK)", new Point(col1, 44), new Size(btnW, btnH), BgPrimary, System.Drawing.Color.White, BorderPrimary, BgPrimaryHover);
            btnUnpackProxy.Click += BtnUnpackProxy_Click;
            _toolTip.SetToolTip(btnUnpackProxy, "把外部参照展开为普通图元直接编辑，修剪/拉伸/删除全支持。");
            this.Controls.Add(btnUnpackProxy);

            btnCommitProxy = CreateActionButton("保存参照 (XTB)", new Point(col2, 44), new Size(btnW, btnH), BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnCommitProxy.Click += BtnCommitProxy_Click;
            _toolTip.SetToolTip(btnCommitProxy, "将改动写回原底图 DWG，还原参照并自动同步视口设置。");
            this.Controls.Add(btnCommitProxy);

            btnDiscardProxy = CreateActionButton("还原参照 (XFQ)", new Point(col3, 44), new Size(btnW, btnH), BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnDiscardProxy.Click += BtnDiscardProxy_Click;
            _toolTip.SetToolTip(btnDiscardProxy, "放弃本次改动，清理临时图元并恢复外部参照。");
            this.Controls.Add(btnDiscardProxy);

            // 第二排：快捷微调
            btnPushToXref = CreateActionButton("塞进参照 (XTR)", new Point(col1, 84), new Size(btnW, btnH), BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnPushToXref.Click += BtnPushToXref_Click;
            _toolTip.SetToolTip(btnPushToXref, "选中当前图刚画好的图元，直接写入底图并重载。");
            this.Controls.Add(btnPushToXref);

            btnDelFromXref = CreateActionButton("删除参照 (XWS)", new Point(col2, 84), new Size(btnW, btnH), BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnDelFromXref.Click += BtnDelFromXref_Click;
            _toolTip.SetToolTip(btnDelFromXref, "直接点选底图中多余的图元，从源 DWG 删除并重载。");
            this.Controls.Add(btnDelFromXref);

            btnUndoBackup = CreateActionButton("撤回上次 (XCH)", new Point(col3, 84), new Size(btnW, btnH), BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnUndoBackup.Click += BtnUndoBackup_Click;
            _toolTip.SetToolTip(btnUndoBackup, "从最近一次备份恢复源底图 DWG 并重载。");
            this.Controls.Add(btnUndoBackup);

            // 第三排：参照亮度、相对路径、一键解绑（与上方保持 3 列等宽 126px 对齐）
            btnBrightness = CreateActionButton(
                string.Format("亮度: {0}% (XLD)", XrefQuickEditService.GetXrefBrightnessPercent()),
                new Point(col1, 124), new Size(btnW, btnH),
                BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnBrightness.Click += BtnBrightness_Click;
            _toolTip.SetToolTip(btnBrightness, "左键点击循环切换参照亮度（100%/70%/50%/30%/15%），右键可直选档位。");
            _brightnessMenu = BuildBrightnessContextMenu();
            btnBrightness.ContextMenuStrip = _brightnessMenu;
            this.Controls.Add(btnBrightness);

            btnRelativePath = CreateActionButton("相对路径 (XXD)", new Point(col2, 124), new Size(btnW, btnH), BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnRelativePath.Click += BtnRelativePath_Click;
            _toolTip.SetToolTip(btnRelativePath, "一键将当前图纸中的所有外部参照路径转换为相对路径。");
            this.Controls.Add(btnRelativePath);

            btnBindXrefs = CreateActionButton("解绑参照 (XJB)", new Point(col3, 124), new Size(btnW, btnH), BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnBindXrefs.Click += BtnBindXrefs_Click;
            _toolTip.SetToolTip(btnBindXrefs, "左键一键解绑（插入绑定为内部块，无前缀）；右键可选保留前缀绑定。");
            _bindMenu = BuildBindContextMenu();
            btnBindXrefs.ContextMenuStrip = _bindMenu;
            this.Controls.Add(btnBindXrefs);

            // 第四排：解开底图时的外部主图亮度调节
            btnHostBrightness = CreateActionButton(
                string.Format("外图: {0}% (XWB)", XrefHostFadeService.GetHostBrightnessPercent()),
                new Point(col1, 164), new Size(btnW, btnH),
                BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnHostBrightness.Click += BtnHostBrightness_Click;
            _toolTip.SetToolTip(btnHostBrightness, "解开底图时调节参照以外主图图形的亮度（左键循环 100%/70%/50%/30%/15%，右键直选，默认 50%）。");
            _hostBrightnessMenu = BuildHostBrightnessContextMenu();
            btnHostBrightness.ContextMenuStrip = _hostBrightnessMenu;
            this.Controls.Add(btnHostBrightness);

            btnBoxDelNestedBlocks = CreateActionButton("框删二级块 (XEJ)", new Point(col2, 164), new Size(btnW, btnH), BgNeutral, TextNeutral, BorderNeutral, BgNeutralHover);
            btnBoxDelNestedBlocks.Click += BtnBoxDelNestedBlocks_Click;
            _toolTip.SetToolTip(btnBoxDelNestedBlocks, "拉框删除外部参照底图内的二级普通块（左→右窗选包容，右→左交叉碰撞），免疫墙线与文字，支持撤回。");
            this.Controls.Add(btnBoxDelNestedBlocks);

            pnlFooterLine = new Panel();
            pnlFooterLine.Location = new Point(14, 206);
            pnlFooterLine.Size = new Size(394, 1);
            pnlFooterLine.BackColor = LineColor;
            this.Controls.Add(pnlFooterLine);

            // 第五排：Ctrl+S 自动同步开关
            chkAutoSyncOnSave = new CheckBox();
            chkAutoSyncOnSave.Text = "Ctrl+S 保存时自动写回并还原底图";
            chkAutoSyncOnSave.Checked = XrefProxyEditEngine.AutoSyncOnSave;
            chkAutoSyncOnSave.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            chkAutoSyncOnSave.ForeColor = TextNeutral;
            chkAutoSyncOnSave.Location = new Point(14, 215);
            chkAutoSyncOnSave.AutoSize = true;
            chkAutoSyncOnSave.CheckedChanged += delegate
            {
                XrefProxyEditEngine.AutoSyncOnSave = chkAutoSyncOnSave.Checked;
            };
            this.Controls.Add(chkAutoSyncOnSave);

            // 底部状态栏
            lblStatus = new Label();
            lblStatus.Text = "未解开 · 点「解开底图」即可直接修改";
            lblStatus.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular);
            lblStatus.ForeColor = TextMuted;
            lblStatus.Location = new Point(14, 241);
            lblStatus.Size = new Size(394, 18);
            this.Controls.Add(lblStatus);

            _stateTimer = new Timer();
            _stateTimer.Interval = 700;
            _stateTimer.Tick += (s, e) => RefreshState();
            _stateTimer.Start();
        }

        private Button CreateActionButton(string text, Point loc, Size size, System.Drawing.Color back, System.Drawing.Color fore, System.Drawing.Color border, System.Drawing.Color hoverBack)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Location = loc;
            btn.Size = size;
            btn.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular);
            btn.BackColor = back;
            btn.ForeColor = fore;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderColor = border;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.MouseOverBackColor = hoverBack;
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private void OnHeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(this.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
            }
        }

        public void RefreshState()
        {
            if (this.IsDisposed) return;

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            XrefHostFadeService.SyncStateQuiet(doc);
            bool hasProxy = (doc != null && XrefProxyEditEngine.HasActiveProxySession(doc.Database));

            if (btnBrightness != null)
            {
                string brightText = string.Format("亮度: {0}% (XLD)", XrefQuickEditService.GetXrefBrightnessPercent());
                if (btnBrightness.Text != brightText)
                {
                    btnBrightness.Text = brightText;
                }
            }

            if (btnHostBrightness != null)
            {
                int hostPct = XrefHostFadeService.GetHostBrightnessPercent();
                string hostBrightText = string.Format("外图: {0}% (XWB)", hostPct);
                if (btnHostBrightness.Text != hostBrightText)
                {
                    btnHostBrightness.Text = hostBrightText;
                }

                if (hasProxy && hostPct < 100)
                {
                    btnHostBrightness.ForeColor = System.Drawing.Color.FromArgb(130, 195, 240);
                    btnHostBrightness.FlatAppearance.BorderColor = BorderPrimary;
                }
                else
                {
                    btnHostBrightness.ForeColor = TextNeutral;
                    btnHostBrightness.FlatAppearance.BorderColor = BorderNeutral;
                }
            }

            if (hasProxy)
            {
                btnUnpackProxy.BackColor = BgNeutral;
                btnUnpackProxy.ForeColor = TextMuted;
                btnUnpackProxy.FlatAppearance.BorderColor = BorderNeutral;
                btnUnpackProxy.FlatAppearance.MouseOverBackColor = BgNeutralHover;

                btnCommitProxy.BackColor = BgPrimary;
                btnCommitProxy.ForeColor = System.Drawing.Color.White;
                btnCommitProxy.FlatAppearance.BorderColor = BorderPrimary;
                btnCommitProxy.FlatAppearance.MouseOverBackColor = BgPrimaryHover;

                btnDiscardProxy.Enabled = true;
                lblStatus.Text = "底图已解开 · 改完点「保存还原」或按 Ctrl+S 自动写回";
                lblStatus.ForeColor = System.Drawing.Color.FromArgb(130, 195, 240);
            }
            else
            {
                btnUnpackProxy.BackColor = BgPrimary;
                btnUnpackProxy.ForeColor = System.Drawing.Color.White;
                btnUnpackProxy.FlatAppearance.BorderColor = BorderPrimary;
                btnUnpackProxy.FlatAppearance.MouseOverBackColor = BgPrimaryHover;

                btnCommitProxy.BackColor = BgNeutral;
                btnCommitProxy.ForeColor = TextNeutral;
                btnCommitProxy.FlatAppearance.BorderColor = BorderNeutral;
                btnCommitProxy.FlatAppearance.MouseOverBackColor = BgNeutralHover;

                btnDiscardProxy.Enabled = true;
                lblStatus.Text = !string.IsNullOrEmpty(XrefProxyEditEngine.LastSyncSummary)
                    ? XrefProxyEditEngine.LastSyncSummary
                    : (XrefQuickEditService.BackupCount > 0
                        ? string.Format("未解开 · 已有 {0} 个底图备份可撤回", XrefQuickEditService.BackupCount)
                        : "未解开 · 点「解开底图」即可直接修改");
                lblStatus.ForeColor = TextMuted;
            }
        }

        private void BtnUnpackProxy_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            this.Hide();
            try
            {
                string msg;
                bool ok = XrefProxyEditEngine.UnpackXrefForTransparentEdit(doc, out msg);
                if (!ok && !string.IsNullOrEmpty(msg) && msg != "已取消展开。")
                {
                    MessageBox.Show(this, msg, "解开底图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                this.Show();
                this.BringToFront();
                RefreshState();
            }
        }

        private void BtnCommitProxy_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            this.Hide();
            try
            {
                string msg;
                bool ok = XrefProxyEditEngine.CommitAndCollapseAll(doc, out msg);
                if (!string.IsNullOrEmpty(msg))
                {
                    MessageBox.Show(this, msg, ok ? "保存还原完成" : "保存还原", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
            }
            finally
            {
                this.Show();
                this.BringToFront();
                RefreshState();
            }
        }

        private void BtnDiscardProxy_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            string msg;
            bool ok = XrefProxyEditEngine.DiscardAllProxyEdits(doc, out msg);
            if (!string.IsNullOrEmpty(msg))
            {
                MessageBox.Show(this, msg, "放弃展开", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            RefreshState();
        }

        private void BtnPushToXref_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            this.Hide();
            try
            {
                string msg;
                bool ok = XrefQuickEditService.PushHostEntitiesToXref(doc, out msg);
                if (!ok && !string.IsNullOrEmpty(msg) && msg != "已取消操作。")
                {
                    MessageBox.Show(this, msg, "推入底图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                this.Show();
                this.BringToFront();
                RefreshState();
            }
        }

        private void BtnDelFromXref_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            this.Hide();
            try
            {
                string msg;
                bool ok = XrefQuickEditService.DeleteEntitiesFromXref(doc, out msg);
                if (!ok && !string.IsNullOrEmpty(msg) && msg != "未标记任何待删除的底图图元。")
                {
                    MessageBox.Show(this, msg, "穿透删底图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                this.Show();
                this.BringToFront();
                RefreshState();
            }
        }

        private void BtnBoxDelNestedBlocks_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            this.Hide();
            try
            {
                string msg;
                bool ok = XrefQuickEditService.DeleteNestedBlocksInBoxFromXref(doc, out msg);
                if (!string.IsNullOrEmpty(msg) && msg != "已取消操作。")
                {
                    MessageBox.Show(this, msg, ok ? "框删二级块完成" : "框删二级块", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
            }
            finally
            {
                this.Show();
                this.BringToFront();
                RefreshState();
            }
        }

        private void BtnUndoBackup_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            string msg;
            bool ok = XrefQuickEditService.RestoreLastXrefBackup(doc, out msg);
            MessageBox.Show(this, msg, ok ? "撤回同步成功" : "撤回同步", MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshState();
        }

        private ContextMenuStrip BuildBrightnessContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            int[] fades = new int[] { 0, 30, 50, 70, 85 };
            string[] labels = new string[]
            {
                "100% 原色（最亮，无淡显）",
                "70% 微淡（较亮）",
                "50% 适中（推荐）",
                "30% 较暗（标准淡显）",
                "15% 极暗（背景弱化）"
            };
            for (int i = 0; i < fades.Length; i++)
            {
                int fadeVal = fades[i];
                ToolStripMenuItem item = new ToolStripMenuItem(labels[i]);
                item.Click += delegate
                {
                    Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                    string msg;
                    XrefQuickEditService.SetXrefFadeControl(doc, fadeVal, out msg);
                    RefreshState();
                };
                menu.Items.Add(item);
            }
            return menu;
        }

        private ContextMenuStrip BuildBindContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem insertItem = new ToolStripMenuItem("一键插入绑定（无前缀，推荐）");
            insertItem.Click += delegate { ExecuteBindXrefs(true); };
            menu.Items.Add(insertItem);

            ToolStripMenuItem bindItem = new ToolStripMenuItem("一键传统绑定（保留 $0$ 前缀）");
            bindItem.Click += delegate { ExecuteBindXrefs(false); };
            menu.Items.Add(bindItem);
            return menu;
        }

        private void BtnBrightness_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            string msg;
            XrefQuickEditService.CycleXrefBrightness(doc, out msg);
            RefreshState();
            if (doc != null && !string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XLD] " + msg);
            }
        }

        private ContextMenuStrip BuildHostBrightnessContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            int[] percents = new int[] { 100, 70, 50, 30, 15 };
            string[] labels = new string[]
            {
                "100% 原色（关闭外图淡显）",
                "70% 微淡（较亮）",
                "50% 适中（默认推荐）",
                "30% 较暗（标准淡显）",
                "15% 极暗（最大程度突出底图）"
            };
            for (int i = 0; i < percents.Length; i++)
            {
                int pct = percents[i];
                ToolStripMenuItem item = new ToolStripMenuItem(labels[i]);
                item.Click += delegate
                {
                    Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                    string msg;
                    XrefHostFadeService.SetHostBrightnessPercent(doc, pct, out msg);
                    RefreshState();
                    if (doc != null && !string.IsNullOrEmpty(msg))
                    {
                        doc.Editor.WriteMessage("\n[XWB] " + msg);
                    }
                };
                menu.Items.Add(item);
            }
            return menu;
        }

        private void BtnHostBrightness_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            string msg;
            XrefHostFadeService.CycleHostBrightness(doc, out msg);
            RefreshState();
            if (doc != null && !string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XWB] " + msg);
            }
        }

        private void BtnRelativePath_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            string msg;
            bool ok = XrefQuickEditService.ConvertAllXrefsToRelativePath(doc, out msg);
            MessageBox.Show(this, msg, ok ? "相对路径设置完成" : "设置相对路径", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RefreshState();
        }

        private void BtnBindXrefs_Click(object sender, EventArgs e)
        {
            ExecuteBindXrefs(true);
        }

        private void ExecuteBindXrefs(bool insertMode)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            int resolvedCount, unresolvedCount;
            XrefQuickEditService.GetXrefSummary(doc.Database, out resolvedCount, out unresolvedCount);
            if (resolvedCount == 0 && unresolvedCount == 0)
            {
                MessageBox.Show(this, "当前图纸中没有外部参照。", "一键解绑", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string modeDesc = insertMode ? "插入模式（合并图层，无前缀）" : "传统绑定模式（保留 $0$ 前缀）";
            string confirmMsg = string.Format("确认将当前图纸中的 {0} 个已加载外部参照全部解绑为内部块？\n\n方式：{1}\n（右键按钮可切换绑定方式，解绑后可按 Ctrl+Z 撤销）",
                resolvedCount, modeDesc);
            if (unresolvedCount > 0)
            {
                confirmMsg += string.Format("\n\n注意：另有 {0} 个未加载/路径丢失的参照将自动跳过。", unresolvedCount);
            }

            if (MessageBox.Show(this, confirmMsg, "一键解绑参照", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            string msg;
            bool ok = XrefQuickEditService.BindAllXrefs(doc, insertMode, out msg);
            MessageBox.Show(this, msg, ok ? "一键解绑成功" : "一键解绑", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RefreshState();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_stateTimer != null)
            {
                _stateTimer.Stop();
                _stateTimer.Dispose();
                _stateTimer = null;
            }
            base.OnFormClosed(e);
        }
    }

    /// <summary>
    /// 注册 XREF 无感代理编辑与同步快捷命令（全中文首字母缩写 + 前缀 X）
    /// </summary>
    public class XrefQuickEditCommands
    {
        [CommandMethod("XGW")]
        public static void CmdShowXrefQuickEditBar()
        {
            XrefQuickEditFloatingBar.ShowBar();
        }

        [CommandMethod("XZK")]
        public static void CmdUnpackXrefProxy()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            XrefProxyEditEngine.UnpackXrefForTransparentEdit(doc, out msg);
            if (!string.IsNullOrEmpty(msg)) doc.Editor.WriteMessage("\n[XZK] " + msg);
        }

        [CommandMethod("XTB")]
        public static void CmdCommitXrefProxy()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            XrefProxyEditEngine.CommitAndCollapseAll(doc, out msg);
            if (!string.IsNullOrEmpty(msg)) doc.Editor.WriteMessage("\n[XTB] " + msg);
        }

        [CommandMethod("XFQ")]
        public static void CmdDiscardXrefProxy()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            XrefProxyEditEngine.DiscardAllProxyEdits(doc, out msg);
            if (!string.IsNullOrEmpty(msg)) doc.Editor.WriteMessage("\n[XFQ] " + msg);
        }

        [CommandMethod("XBJ")]
        public static void CmdToggleSilentRefEdit()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            if (!XrefQuickEditService.ToggleSilentRefEdit(doc, out msg) && !string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XBJ] " + msg);
            }
        }

        [CommandMethod("XTR")]
        public static void CmdPushToXref()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            if (!XrefQuickEditService.PushHostEntitiesToXref(doc, out msg) && !string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XTR] " + msg);
            }
        }

        [CommandMethod("XWS")]
        public static void CmdDeleteFromXref()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            if (!XrefQuickEditService.DeleteEntitiesFromXref(doc, out msg) && !string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XWS] " + msg);
            }
        }

        [CommandMethod("XCH")]
        public static void CmdUndoXrefBackup()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            XrefQuickEditService.RestoreLastXrefBackup(doc, out msg);
            if (!string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XCH] " + msg);
            }
        }

        [CommandMethod("XLD")]
        public static void CmdCycleXrefBrightness()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            XrefQuickEditService.CycleXrefBrightness(doc, out msg);
            if (!string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XLD] " + msg);
            }
        }

        [CommandMethod("XJB")]
        public static void CmdBindAllXrefs()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            XrefQuickEditService.BindAllXrefs(doc, true, out msg);
            if (!string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XJB] " + msg);
            }
        }

        [CommandMethod("XXD")]
        public static void CmdConvertXrefsToRelativePath()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            XrefQuickEditService.ConvertAllXrefsToRelativePath(doc, out msg);
            if (!string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XXD] " + msg);
            }
        }

        [CommandMethod("XWB")]
        public static void CmdCycleHostBrightness()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            XrefHostFadeService.CycleHostBrightness(doc, out msg);
            if (!string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XWB] " + msg);
            }
        }

        [CommandMethod("XEJ")]
        public static void CmdBoxDeleteNestedBlocksInXref()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            if (!XrefQuickEditService.DeleteNestedBlocksInBoxFromXref(doc, out msg) && !string.IsNullOrEmpty(msg))
            {
                doc.Editor.WriteMessage("\n[XEJ] " + msg);
            }
        }
    }
}
