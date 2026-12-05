using System;

using System.Collections.Generic;

using System.Drawing;

using System.Runtime.InteropServices;

using System.Windows.Forms;

using Autodesk.AutoCAD.ApplicationServices;

using Autodesk.AutoCAD.Colors;

using Autodesk.AutoCAD.DatabaseServices;

using Autodesk.AutoCAD.EditorInput;

using Autodesk.AutoCAD.Runtime;

using Font = System.Drawing.Font;

namespace XY_Toolbox

{

    /// <summary>

    /// 视口图层样式悬浮修改器 (当前视口颜色与线型覆盖 + 自动追溯宿主图块图层 + 极速批量置灰模式)

    /// </summary>

    public class ViewportLayerForm : Form

    {

        private static ViewportLayerForm _instance;

        // 界面控件

        private Panel pnlHeader;

        private Label lblHeaderTitle;

        
        
        private Button btnPickLayer;

        private CheckBox chkIgnoreZero;

        private Panel pnlInfoCard;

        private Label lblLayerName;

        private Label lblStatusColor;

        private Label lblStatusLinetype;

        private Panel pnlColorPreview;

        private Button btnSetColor;

        private Button btnSetLinetype;

        private Panel pnlQuickGrayBar;

        private Button btnResetOverride;

        private Button btnQuickBatchMode;

        // 折叠/最小化状态支持

        private Button btnSyncXrefLayers;

        private Button btnMiniToggle;

        private Button btnCloseForm;

        private bool _isMiniMode = false;

        private Size _normalSize = new Size(460, 456);

        private Size _miniSize = new Size(460, 36);

        private ToolTip _toolTip;

        // 当前选中的图层与视口状态

        private string _currentLayer = "";

        private ObjectId _currentVpId = ObjectId.Null;

        // 支持拖拽窗口 Windows API

        [DllImport("user32.dll")]

        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]

        public static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        private const int WM_NCLBUTTONDOWN = 0xA1;

        private const int HT_CAPTION = 0x2;

        public static void ShowFloatingPalette()

        {

            try

            {

                if (_instance != null && !_instance.IsDisposed)

                {

                    if (_instance.WindowState == FormWindowState.Minimized)

                        _instance.WindowState = FormWindowState.Normal;

                    if (_instance._isMiniMode)

                        _instance.ToggleMiniMode();

                    _instance.Show();

                    _instance.BringToFront();

                    _instance.Activate();

                    _instance.CheckAndRefreshViewport(false);

                    return;

                }

                _instance = new ViewportLayerForm();

                Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessDialog(null, _instance, false);

            }

            catch (System.Exception ex)

            {

                try

                {

                    Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

                    if (doc != null) doc.Editor.WriteMessage("\n[XY工具箱] 打开视口面板失败: " + ex.Message);

                }

                catch { }

            }

        }

        public ViewportLayerForm()

        {

            InitializeComponent();

            CheckAndRefreshViewport(false);

        }

        private void InitializeComponent()

        {

            // 关键：彻底禁用 WinForms 非等比字体缩放，杜绝高DPI下控件叠压文字打架！

            this.AutoScaleMode = AutoScaleMode.None;

            this.Text = "视口图层样式覆盖";

            this.Size = _normalSize;

            this.FormBorderStyle = FormBorderStyle.None;

            this.StartPosition = FormStartPosition.CenterScreen;

            this.TopMost = true;

            this.BackColor = System.Drawing.Color.FromArgb(24, 27, 34);

            this.ForeColor = System.Drawing.Color.White;

            this.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            this.ShowInTaskbar = false;

            // 1. 顶部 Header 拖拽条 (带最小化和关闭按钮，支持双击折叠/还原)

            pnlHeader = new Panel();

            pnlHeader.Dock = DockStyle.Top;

            pnlHeader.Height = 36;

            pnlHeader.BackColor = System.Drawing.Color.FromArgb(18, 20, 26);

            pnlHeader.MouseDown += OnHeaderMouseDown;

            pnlHeader.DoubleClick += (s, e) => ToggleMiniMode();

            lblHeaderTitle = new Label();

            lblHeaderTitle.Text = "❖ 视口图层样式覆盖 (当前视口)";

            lblHeaderTitle.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);

            lblHeaderTitle.ForeColor = System.Drawing.Color.FromArgb(255, 215, 0); // 金色

            lblHeaderTitle.Location = new Point(12, 8);

            lblHeaderTitle.AutoSize = true;

            lblHeaderTitle.MaximumSize = new Size(368, 22);

            lblHeaderTitle.AutoEllipsis = true;

            lblHeaderTitle.MouseDown += OnHeaderMouseDown;

            lblHeaderTitle.DoubleClick += (s, e) => ToggleMiniMode();

            pnlHeader.Controls.Add(lblHeaderTitle);

            _toolTip = new ToolTip();

            _toolTip.InitialDelay = 200;

            _toolTip.ReshowDelay = 100;

            btnCloseForm = new Button();
            btnCloseForm.Text = "✕";
            btnCloseForm.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Regular);
            btnCloseForm.Dock = DockStyle.Right;
            btnCloseForm.Width = 38;
            btnCloseForm.BackColor = System.Drawing.Color.FromArgb(18, 20, 26);
            btnCloseForm.ForeColor = System.Drawing.Color.FromArgb(190, 195, 205);
            btnCloseForm.FlatStyle = FlatStyle.Flat;
            btnCloseForm.FlatAppearance.BorderSize = 0;
            btnCloseForm.FlatAppearance.MouseOverBackColor = System.Drawing.Color.FromArgb(196, 43, 28);
            btnCloseForm.Cursor = Cursors.Hand;
            btnCloseForm.Click += (s, e) => this.Close();
            _toolTip.SetToolTip(btnCloseForm, "关闭面板");
            pnlHeader.Controls.Add(btnCloseForm);

            btnMiniToggle = new Button();
            btnMiniToggle.Text = "—";
            btnMiniToggle.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            btnMiniToggle.Dock = DockStyle.Right;
            btnMiniToggle.Width = 38;
            btnMiniToggle.BackColor = System.Drawing.Color.FromArgb(18, 20, 26);
            btnMiniToggle.ForeColor = System.Drawing.Color.FromArgb(190, 195, 205);
            btnMiniToggle.FlatStyle = FlatStyle.Flat;
            btnMiniToggle.FlatAppearance.BorderSize = 0;
            btnMiniToggle.FlatAppearance.MouseOverBackColor = System.Drawing.Color.FromArgb(45, 50, 62);
            btnMiniToggle.Cursor = Cursors.Hand;
            btnMiniToggle.Click += (s, e) => ToggleMiniMode();
            _toolTip.SetToolTip(btnMiniToggle, "最小化 / 展开面板 (也可双击标题栏)");
            pnlHeader.Controls.Add(btnMiniToggle);

            

            this.Controls.Add(pnlHeader);

            // 2. 通栏核心大按钮: 【拾取图层】

            btnPickLayer = new Button();

            btnPickLayer.Text = "🎯   拾  取  图  层   (穿 透 图 块 点 选)";

            btnPickLayer.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);

            btnPickLayer.Location = new Point(16, 46);

            btnPickLayer.Size = new Size(428, 40);

            btnPickLayer.BackColor = System.Drawing.Color.FromArgb(36, 42, 54);

            btnPickLayer.ForeColor = System.Drawing.Color.FromArgb(255, 220, 110);

            btnPickLayer.FlatStyle = FlatStyle.Flat;

            btnPickLayer.FlatAppearance.BorderColor = System.Drawing.Color.FromArgb(210, 160, 20);

            btnPickLayer.FlatAppearance.BorderSize = 1;

            btnPickLayer.Cursor = Cursors.Hand;

            btnPickLayer.Click += BtnPickLayer_Click;

            this.Controls.Add(btnPickLayer);

            // 3. 智能排除0图层开关 (默认勾选)

            chkIgnoreZero = new CheckBox();

            chkIgnoreZero.Text = "穿透遇0图层自动追溯宿主图块图层 (避免误改0层)";

            chkIgnoreZero.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);

            chkIgnoreZero.ForeColor = System.Drawing.Color.FromArgb(100, 220, 255);

            chkIgnoreZero.Location = new Point(18, 92);

            chkIgnoreZero.Size = new Size(420, 24);

            chkIgnoreZero.Checked = true;

            chkIgnoreZero.Cursor = Cursors.Hand;

            this.Controls.Add(chkIgnoreZero);

            // 4. 当前图层状态信息卡片

            pnlInfoCard = new Panel();

            pnlInfoCard.Location = new Point(16, 122);

            pnlInfoCard.Size = new Size(428, 62);

            pnlInfoCard.BackColor = System.Drawing.Color.FromArgb(30, 34, 44);

            pnlInfoCard.BorderStyle = BorderStyle.FixedSingle;

            lblLayerName = new Label();

            lblLayerName.Text = "当前图层: 请先点击上方【拾取图层】选择图元";

            lblLayerName.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);

            lblLayerName.ForeColor = System.Drawing.Color.FromArgb(100, 200, 255);

            lblLayerName.Location = new Point(10, 8);

            lblLayerName.Size = new Size(405, 20);

            pnlInfoCard.Controls.Add(lblLayerName);

            pnlColorPreview = new Panel();

            pnlColorPreview.Location = new Point(12, 34);

            pnlColorPreview.Size = new Size(16, 16);

            pnlColorPreview.BackColor = System.Drawing.Color.Gray;

            pnlColorPreview.BorderStyle = BorderStyle.FixedSingle;

            pnlInfoCard.Controls.Add(pnlColorPreview);

            lblStatusColor = new Label();

            lblStatusColor.Text = "视口颜色: 默认";

            lblStatusColor.Font = new Font("Microsoft YaHei UI", 9F);

            lblStatusColor.ForeColor = System.Drawing.Color.FromArgb(210, 215, 225);

            lblStatusColor.Location = new Point(34, 34);

            lblStatusColor.Size = new Size(180, 18);

            pnlInfoCard.Controls.Add(lblStatusColor);

            lblStatusLinetype = new Label();

            lblStatusLinetype.Text = "线型: Continuous";

            lblStatusLinetype.Font = new Font("Microsoft YaHei UI", 9F);

            lblStatusLinetype.ForeColor = System.Drawing.Color.FromArgb(210, 215, 225);

            lblStatusLinetype.Location = new Point(225, 34);

            lblStatusLinetype.Size = new Size(190, 18);

            pnlInfoCard.Controls.Add(lblStatusLinetype);

            this.Controls.Add(pnlInfoCard);

            // 5. 双核心操作大按钮: 【视口颜色】 和 【视口线型】

            btnSetColor = new Button();

            btnSetColor.Text = "🎨 视口颜色";

            btnSetColor.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);

            btnSetColor.Location = new Point(16, 192);

            btnSetColor.Size = new Size(209, 38);

            btnSetColor.BackColor = System.Drawing.Color.FromArgb(0, 120, 215);

            btnSetColor.ForeColor = System.Drawing.Color.White;

            btnSetColor.FlatStyle = FlatStyle.Flat;

            btnSetColor.FlatAppearance.BorderSize = 0;

            btnSetColor.Cursor = Cursors.Hand;

            btnSetColor.Click += BtnSetColor_Click;

            this.Controls.Add(btnSetColor);

            btnSetLinetype = new Button();

            btnSetLinetype.Text = "〰️ 视口线型";

            btnSetLinetype.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);

            btnSetLinetype.Location = new Point(235, 192);

            btnSetLinetype.Size = new Size(209, 38);

            btnSetLinetype.BackColor = System.Drawing.Color.FromArgb(105, 65, 165);

            btnSetLinetype.ForeColor = System.Drawing.Color.White;

            btnSetLinetype.FlatStyle = FlatStyle.Flat;

            btnSetLinetype.FlatAppearance.BorderSize = 0;

            btnSetLinetype.Cursor = Cursors.Hand;

            btnSetLinetype.Click += BtnSetLinetype_Click;

            this.Controls.Add(btnSetLinetype);

            // 6. 常用一键弱化置灰快捷条 (单行绝对不折行，充足呼吸感)

            pnlQuickGrayBar = new Panel();

            pnlQuickGrayBar.Location = new Point(16, 238);

            pnlQuickGrayBar.Size = new Size(428, 86);

            pnlQuickGrayBar.BackColor = System.Drawing.Color.FromArgb(20, 23, 29);

            pnlQuickGrayBar.BorderStyle = BorderStyle.FixedSingle;

            Label lblQuick = new Label();

            lblQuick.Text = "常用一键弱化置灰:";

            lblQuick.Font = new Font("Microsoft YaHei UI", 9F);

            lblQuick.ForeColor = System.Drawing.Color.FromArgb(170, 180, 195);

            lblQuick.Location = new Point(10, 8);

            lblQuick.AutoSize = true;

            pnlQuickGrayBar.Controls.Add(lblQuick);

            FlowLayoutPanel flowColors = new FlowLayoutPanel();

            flowColors.Location = new Point(8, 34);

            flowColors.Size = new Size(315, 36);

            flowColors.WrapContents = false;

            AddQuickColorBtn(flowColors, "8号暗灰", 8, System.Drawing.Color.FromArgb(128, 128, 128));

            AddQuickColorBtn(flowColors, "252灰", 252, System.Drawing.Color.FromArgb(160, 160, 160));

            AddQuickColorBtn(flowColors, "253浅灰", 253, System.Drawing.Color.FromArgb(192, 192, 192));

            AddQuickColorBtn(flowColors, "7号白", 7, System.Drawing.Color.White);

            pnlQuickGrayBar.Controls.Add(flowColors);

            btnResetOverride = new Button();

            btnResetOverride.Text = "还原默认";

            btnResetOverride.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);

            btnResetOverride.Location = new Point(328, 30);

            btnResetOverride.Size = new Size(88, 34);

            btnResetOverride.BackColor = System.Drawing.Color.FromArgb(50, 55, 68);

            btnResetOverride.ForeColor = System.Drawing.Color.FromArgb(245, 180, 90);

            btnResetOverride.FlatStyle = FlatStyle.Flat;

            btnResetOverride.FlatAppearance.BorderSize = 0;

            btnResetOverride.Cursor = Cursors.Hand;

            btnResetOverride.Click += BtnResetOverride_Click;

            pnlQuickGrayBar.Controls.Add(btnResetOverride);

            this.Controls.Add(pnlQuickGrayBar);

            // 7. 【快速模式】：连续框选批量置灰 (加高加大，居中对齐，彻底消除文字叠压)

            btnQuickBatchMode = new Button();

            btnQuickBatchMode.Text = "⚡ 快速置灰模式 (连续框选或点选秒置灰)";

            btnQuickBatchMode.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);

            btnQuickBatchMode.TextAlign = ContentAlignment.MiddleCenter;

            btnQuickBatchMode.Location = new Point(16, 336);

            btnQuickBatchMode.Size = new Size(428, 44);

            btnQuickBatchMode.BackColor = System.Drawing.Color.FromArgb(40, 75, 45); // 深绿科技底色

            btnQuickBatchMode.ForeColor = System.Drawing.Color.FromArgb(120, 255, 150);

            btnQuickBatchMode.FlatStyle = FlatStyle.Flat;

            btnQuickBatchMode.FlatAppearance.BorderColor = System.Drawing.Color.FromArgb(80, 180, 100);

            btnQuickBatchMode.FlatAppearance.BorderSize = 1;

            btnQuickBatchMode.Cursor = Cursors.Hand;

            btnQuickBatchMode.Click += BtnQuickBatchMode_Click;

            this.Controls.Add(btnQuickBatchMode);

            // 8. 【XREF / $0$ 前缀层一键同步】：全布局视口显隐/冻结与覆盖属性对齐本地原图层
            btnSyncXrefLayers = new Button();
            btnSyncXrefLayers.Text = "⇄ 一键同步 XREF / $0$ 前缀层视口设置";
            btnSyncXrefLayers.Font = new Font("Microsoft YaHei UI", 9.2F, FontStyle.Bold);
            btnSyncXrefLayers.TextAlign = ContentAlignment.MiddleCenter;
            btnSyncXrefLayers.Location = new Point(16, 390);
            btnSyncXrefLayers.Size = new Size(428, 42);
            btnSyncXrefLayers.BackColor = System.Drawing.Color.FromArgb(38, 62, 92);
            btnSyncXrefLayers.ForeColor = System.Drawing.Color.FromArgb(135, 206, 250);
            btnSyncXrefLayers.FlatStyle = FlatStyle.Flat;
            btnSyncXrefLayers.FlatAppearance.BorderColor = System.Drawing.Color.FromArgb(75, 135, 195);
            btnSyncXrefLayers.FlatAppearance.BorderSize = 1;
            btnSyncXrefLayers.Cursor = Cursors.Hand;
            btnSyncXrefLayers.Click += BtnSyncXrefLayers_Click;
            this.Controls.Add(btnSyncXrefLayers);

            if (_toolTip != null)
            {
                _toolTip.SetToolTip(btnSyncXrefLayers, "将外部参照 (参照名|层名) 及绑定前缀 ($0$层名) 图层的全布局视口冻结/解冻与颜色/线型/线宽/透明度覆盖，自动同步为对应本地原图层的设置，并开启 VISRETAIN=1。");
            }

        }

        private DateTime _lastLeftClickTime = DateTime.MinValue;

        private void OnHeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                // 单击右键：循环最小化与最大化！
                ToggleMiniMode();
                return;
            }
            else if (e.Button == MouseButtons.Left)
            {
                // 双击左键检测（双击间隔小于系统双击时间）
                TimeSpan span = DateTime.Now - _lastLeftClickTime;
                if (span.TotalMilliseconds < SystemInformation.DoubleClickTime && span.TotalMilliseconds > 30)
                {
                    _lastLeftClickTime = DateTime.MinValue;
                    ToggleMiniMode();
                    return;
                }
                _lastLeftClickTime = DateTime.Now;

                // 左键拖拽移动窗口
                ReleaseCapture();
                SendMessage(this.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
            }
        }

        public void ToggleMiniMode()
        {
            _isMiniMode = !_isMiniMode;
            if (_isMiniMode)
            {
                this.Size = _miniSize;
                this.WindowState = FormWindowState.Normal;
                lblHeaderTitle.Text = "❖ 视口图层覆盖 [已最小化 · 双击或点右侧展开]";
                if (btnMiniToggle != null) btnMiniToggle.Text = "□";
                foreach (Control c in this.Controls)
                {
                    if (c != pnlHeader) c.Visible = false;
                }
            }
            else
            {
                this.Size = _normalSize;
                this.WindowState = FormWindowState.Normal;
                if (btnMiniToggle != null) btnMiniToggle.Text = "—";
                CheckAndRefreshViewport(false);
                foreach (Control c in this.Controls)
                {
                    if (c != pnlHeader) c.Visible = true;
                }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                this.Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (this.WindowState == FormWindowState.Minimized)
            {
                this.WindowState = FormWindowState.Normal;
                if (!_isMiniMode)
                {
                    ToggleMiniMode();
                }
            }
        }

        private void AddQuickColorBtn(FlowLayoutPanel panel, string name, short colorIndex, System.Drawing.Color visualColor)

        {

            Button btn = new Button();

            btn.Text = name;

            btn.Size = new Size(72, 30);

            btn.Margin = new Padding(2, 0, 4, 0);

            btn.BackColor = System.Drawing.Color.FromArgb(40, 45, 55);

            btn.ForeColor = visualColor;

            btn.Font = new Font("Microsoft YaHei UI", 8.5F);

            btn.FlatStyle = FlatStyle.Flat;

            btn.FlatAppearance.BorderColor = visualColor;

            btn.FlatAppearance.BorderSize = 1;

            btn.Cursor = Cursors.Hand;

            btn.Click += (s, e) =>

            {

                ApplyViewportColor(Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, colorIndex));

            };

            panel.Controls.Add(btn);

        }

        /// <summary>

        /// 检查当前是否在布局中且视口已激活

        /// </summary>

        private bool CheckAndRefreshViewport(bool showAlert)

        {

            try

            {

                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

                if (doc == null) return false;

                Database db = doc.Database;

                Editor ed = doc.Editor;

                short tilemode = (short)Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("TILEMODE");

                if (tilemode == 1)

                {

                    lblHeaderTitle.Text = "❖ 视口图层覆盖 [提示: 请切换到布局视口]";

                    lblHeaderTitle.ForeColor = System.Drawing.Color.FromArgb(255, 120, 120);

                    _currentVpId = ObjectId.Null;

                    if (showAlert)

                    {

                        MessageBox.Show(this, "当前处于【模型空间】。\n本功能专用于【布局视口】中的局部图层覆盖，请切换到布局并双击进入视口后使用！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);

                    }

                    return false;

                }

                short cvport = (short)Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("CVPORT");

                if (cvport <= 1)

                {

                    lblHeaderTitle.Text = "❖ 视口图层覆盖 [提示: 请双击激活视口]";

                    lblHeaderTitle.ForeColor = System.Drawing.Color.FromArgb(255, 160, 50);

                    _currentVpId = ObjectId.Null;

                    if (showAlert)

                    {

                        MessageBox.Show(this, "当前处于布局图纸空间，尚未激活视口！\n请【双击进入视口】激活它，再进行视口样式修改。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);

                    }

                    return false;

                }

                ObjectId vpId = ViewportLayerManager.GetActiveViewportId(db, ed);

                _currentVpId = vpId;

                lblHeaderTitle.Text = "❖ 视口图层样式覆盖 (当前视口已就绪)";

                lblHeaderTitle.ForeColor = System.Drawing.Color.FromArgb(255, 215, 0);

                return true;

            }

            catch

            {

                return false;

            }

        }

        private void BtnPickLayer_Click(object sender, EventArgs e)

        {

            if (!CheckAndRefreshViewport(true)) return;

            this.Hide();

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

            if (doc == null) { this.Show(); return; }

            Editor ed = doc.Editor;

            Database db = doc.Database;

            try

            {

                PromptNestedEntityOptions opt = new PromptNestedEntityOptions("\n[XY工具箱] 请在视口中点选图元 (支持穿透图块提取图层): ");

                PromptNestedEntityResult res = ed.GetNestedEntity(opt);

                if (res.Status == PromptStatus.OK)

                {

                    using (Transaction tr = db.TransactionManager.StartTransaction())

                    {

                        Entity ent = tr.GetObject(res.ObjectId, OpenMode.ForRead) as Entity;

                        if (ent != null)

                        {

                            string targetLayer = ent.Layer;

                            // 核心特性: 如果开启了排除0图层，且点中的子图元是0图层，自动向上追溯宿主图块图层

                            if (chkIgnoreZero.Checked && (string.IsNullOrEmpty(targetLayer) || targetLayer.Equals("0", StringComparison.OrdinalIgnoreCase)))

                            {

                                ObjectId[] containers = res.GetContainers();

                                if (containers != null && containers.Length > 0)

                                {

                                    for (int i = 0; i < containers.Length; i++)

                                    {

                                        Entity parentEnt = tr.GetObject(containers[i], OpenMode.ForRead) as Entity;

                                        if (parentEnt != null && !string.IsNullOrEmpty(parentEnt.Layer) && !parentEnt.Layer.Equals("0", StringComparison.OrdinalIgnoreCase))

                                        {

                                            targetLayer = parentEnt.Layer;

                                            break;

                                        }

                                    }

                                }

                            }

                            _currentLayer = targetLayer;

                            UpdateLayerDisplayInfo(db, tr, _currentLayer);

                            string tipInfo = string.Format("\n[XY工具箱] 已成功锁定图层: 【{0}】", _currentLayer);

                            if (targetLayer != ent.Layer)

                            {

                                tipInfo += " (图块内为0层，已智能提取宿主图块图层)";

                            }

                            ed.WriteMessage(tipInfo);

                        }

                        tr.Commit();

                    }

                }

            }

            catch (System.Exception ex)

            {

                ed.WriteMessage("\n拾取图层失败: " + ex.Message);

            }

            finally

            {

                this.Show();

                this.BringToFront();

            }

        }

        private void UpdateLayerDisplayInfo(Database db, Transaction tr, string layerName)

        {

            try

            {

                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                if (lt.Has(layerName))

                {

                    LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[layerName], OpenMode.ForRead);

                    lblLayerName.Text = "当前图层: " + layerName;

                    bool hasColorOver = false;

                    Autodesk.AutoCAD.Colors.Color clr = ltr.Color;

                    bool hasLtOver = false;

                    ObjectId ltId = ltr.LinetypeObjectId;

                    if (!_currentVpId.IsNull && _currentVpId.IsValid)

                    {

                        LayerViewportProperties vpProps = ltr.GetViewportOverrides(_currentVpId);

                        if (vpProps != null)

                        {

                            hasColorOver = vpProps.IsColorOverridden;

                            if (hasColorOver) clr = vpProps.Color;

                            hasLtOver = vpProps.IsLinetypeOverridden;

                            if (hasLtOver) ltId = vpProps.LinetypeObjectId;

                        }

                    }

                    pnlColorPreview.BackColor = clr.ColorValue;

                    lblStatusColor.Text = string.Format("颜色: {0} ({1})", clr.ColorIndex, hasColorOver ? "已覆盖" : "默认");

                    lblStatusColor.ForeColor = hasColorOver ? System.Drawing.Color.FromArgb(255, 215, 0) : System.Drawing.Color.FromArgb(210, 215, 225);

                    string ltName = "Continuous";

                    try

                    {

                        LinetypeTableRecord ltrLt = (LinetypeTableRecord)tr.GetObject(ltId, OpenMode.ForRead);

                        ltName = ltrLt.Name;

                    }

                    catch { }

                    lblStatusLinetype.Text = string.Format("线型: {0} ({1})", ltName, hasLtOver ? "已覆盖" : "默认");

                    lblStatusLinetype.ForeColor = hasLtOver ? System.Drawing.Color.FromArgb(255, 215, 0) : System.Drawing.Color.FromArgb(210, 215, 225);

                }

            }

            catch { }

        }

        private void BtnSetColor_Click(object sender, EventArgs e)

        {

            if (string.IsNullOrEmpty(_currentLayer))

            {

                MessageBox.Show(this, "请先点击【拾取图层】选择图元！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);

                return;

            }

            if (!CheckAndRefreshViewport(true)) return;

            try

            {

                Autodesk.AutoCAD.Windows.ColorDialog dlg = new Autodesk.AutoCAD.Windows.ColorDialog();

                if (dlg.ShowDialog() == DialogResult.OK)

                {

                    ApplyViewportColor(dlg.Color);

                }

            }

            catch (System.Exception ex)

            {

                MessageBox.Show(this, "选色异常: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);

            }

        }

        private void ApplyViewportColor(Autodesk.AutoCAD.Colors.Color newColor)

        {

            if (string.IsNullOrEmpty(_currentLayer))

            {

                MessageBox.Show(this, "请先点击【拾取图层】选择图元！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);

                return;

            }

            if (!CheckAndRefreshViewport(true)) return;

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

            if (doc == null) return;

            Database db = doc.Database;

            try

            {

                using (DocumentLock dl = doc.LockDocument())

                using (Transaction tr = db.TransactionManager.StartTransaction())

                {

                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                    if (lt.Has(_currentLayer))

                    {

                        LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[_currentLayer], OpenMode.ForWrite);

                        LayerViewportProperties vpProps = ltr.GetViewportOverrides(_currentVpId);

                        if (vpProps != null)

                        {

                            vpProps.Color = newColor;

                        }

                        UpdateLayerDisplayInfo(db, tr, _currentLayer);

                    }

                    tr.Commit();

                }

                doc.Editor.Regen();

                doc.Editor.WriteMessage(string.Format("\n[XY工具箱] 图层【{0}】在当前视口颜色已变更为: {1}", _currentLayer, newColor.ColorIndex));

            }

            catch (System.Exception ex)

            {

                MessageBox.Show(this, "设置视口颜色失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);

            }

        }

        private void BtnSetLinetype_Click(object sender, EventArgs e)

        {

            if (string.IsNullOrEmpty(_currentLayer))

            {

                MessageBox.Show(this, "请先点击【拾取图层】选择图元！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);

                return;

            }

            if (!CheckAndRefreshViewport(true)) return;

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

            if (doc == null) return;

            Database db = doc.Database;

            ContextMenuStrip menu = new ContextMenuStrip();

            menu.BackColor = System.Drawing.Color.FromArgb(28, 32, 42);

            menu.ForeColor = System.Drawing.Color.White;

            menu.Font = new Font("SimSun", 9F);

            ViewportLayerManager.EnsureStandardLinetypesLoaded(db);

            using (Transaction tr = db.TransactionManager.StartTransaction())

            {

                LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);

                foreach (ObjectId ltId in ltt)

                {

                    LinetypeTableRecord ltRec = (LinetypeTableRecord)tr.GetObject(ltId, OpenMode.ForRead);

                    string ltName = ltRec.Name;

                    ToolStripMenuItem item = new ToolStripMenuItem(ltName);

                    ObjectId targetLtId = ltId;

                    item.Click += (s, ev) =>

                    {

                        ApplyViewportLinetype(targetLtId, ltName);

                    };

                    menu.Items.Add(item);

                }

                tr.Commit();

            }

            menu.Show(btnSetLinetype, new Point(0, btnSetLinetype.Height));

        }

        private void ApplyViewportLinetype(ObjectId newLtId, string ltName)

        {

            if (string.IsNullOrEmpty(_currentLayer)) return;

            if (!CheckAndRefreshViewport(true)) return;

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

            if (doc == null) return;

            Database db = doc.Database;

            try

            {

                using (DocumentLock dl = doc.LockDocument())

                using (Transaction tr = db.TransactionManager.StartTransaction())

                {

                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                    if (lt.Has(_currentLayer))

                    {

                        LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[_currentLayer], OpenMode.ForWrite);

                        LayerViewportProperties vpProps = ltr.GetViewportOverrides(_currentVpId);

                        if (vpProps != null)

                        {

                            vpProps.LinetypeObjectId = newLtId;

                        }

                        UpdateLayerDisplayInfo(db, tr, _currentLayer);

                    }

                    tr.Commit();

                }

                doc.Editor.Regen();

                doc.Editor.WriteMessage(string.Format("\n[XY工具箱] 图层【{0}】在当前视口线型已设置为: {1}", _currentLayer, ltName));

            }

            catch (System.Exception ex)

            {

                MessageBox.Show(this, "设置视口线型失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);

            }

        }

        private void BtnResetOverride_Click(object sender, EventArgs e)

        {

            if (string.IsNullOrEmpty(_currentLayer))

            {

                MessageBox.Show(this, "请先点击【拾取图层】选择图元！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);

                return;

            }

            if (!CheckAndRefreshViewport(true)) return;

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

            if (doc == null) return;

            Database db = doc.Database;

            try

            {

                using (DocumentLock dl = doc.LockDocument())

                using (Transaction tr = db.TransactionManager.StartTransaction())

                {

                    LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                    if (lt.Has(_currentLayer))

                    {

                        LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[_currentLayer], OpenMode.ForWrite);

                        LayerViewportProperties vpProps = ltr.GetViewportOverrides(_currentVpId);

                        if (vpProps != null)

                        {

                            vpProps.RemoveOverrides();

                        }

                        UpdateLayerDisplayInfo(db, tr, _currentLayer);

                    }

                    tr.Commit();

                }

                doc.Editor.Regen();

                doc.Editor.WriteMessage(string.Format("\n[XY工具箱] 已清除图层【{0}】在当前视口的覆盖，还原为模型全局默认值！", _currentLayer));

            }

            catch (System.Exception ex)

            {

                MessageBox.Show(this, "还原覆盖失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);

            }

        }

        /// <summary>

        /// ⚡ 快速模式：连续大面积框选或点选图元，批量自动置灰所属图层 (遇0层自动取宿主图块图层)

        /// </summary>

        private void BtnQuickBatchMode_Click(object sender, EventArgs e)

        {

            if (!CheckAndRefreshViewport(true)) return;

            this.Hide();

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;

            if (doc == null) { this.Show(); return; }

            Editor ed = doc.Editor;

            Database db = doc.Database;

            try

            {

                PromptSelectionOptions opt = new PromptSelectionOptions();

                opt.MessageForAdding = "\n[XY工具箱] 【快速置灰模式】请在视口中连续框选或点选需要置灰的图元 (回车完成): ";

                

                PromptSelectionResult selRes = ed.GetSelection(opt);

                if (selRes.Status == PromptStatus.OK && selRes.Value != null && selRes.Value.Count > 0)

                {

                    HashSet<string> affectedLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    using (Transaction tr = db.TransactionManager.StartTransaction())

                    {

                        foreach (SelectedObject so in selRes.Value)

                        {

                            if (so == null) continue;

                            Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;

                            if (ent == null) continue;

                            // 优先判断图块引用本身所属的图层

                            BlockReference blk = ent as BlockReference;

                            if (blk != null)

                            {

                                // 若图块宿主图层不是0层，直接加入宿主层

                                if (!string.IsNullOrEmpty(blk.Layer) && !blk.Layer.Equals("0", StringComparison.OrdinalIgnoreCase))

                                {

                                    affectedLayers.Add(blk.Layer);

                                }

                                else

                                {

                                    // 若图块宿主在0层，深入扫描母块内部非0层的图层

                                    ObjectId btrId = blk.IsDynamicBlock ? blk.DynamicBlockTableRecord : blk.BlockTableRecord;

                                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;

                                    if (btr != null)

                                    {

                                        foreach (ObjectId subId in btr)

                                        {

                                            Entity subEnt = tr.GetObject(subId, OpenMode.ForRead) as Entity;

                                            if (subEnt != null && !string.IsNullOrEmpty(subEnt.Layer) && !subEnt.Layer.Equals("0", StringComparison.OrdinalIgnoreCase))

                                            {

                                                affectedLayers.Add(subEnt.Layer);

                                            }

                                        }

                                    }

                                }

                            }

                            else

                            {

                                // 普通实体

                                if (!string.IsNullOrEmpty(ent.Layer) && (!chkIgnoreZero.Checked || !ent.Layer.Equals("0", StringComparison.OrdinalIgnoreCase)))

                                {

                                    affectedLayers.Add(ent.Layer);

                                }

                            }

                        }

                        // 将所有提取到的图层在当前视口设为 8 号暗灰 (施工图标准灰)

                        Autodesk.AutoCAD.Colors.Color grayColor = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, 8);

                        LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                        int changedCount = 0;

                        foreach (string lay in affectedLayers)

                        {

                            if (lt.Has(lay))

                            {

                                LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(lt[lay], OpenMode.ForWrite);

                                LayerViewportProperties vpProps = ltr.GetViewportOverrides(_currentVpId);

                                if (vpProps != null)

                                {

                                    vpProps.Color = grayColor;

                                    changedCount++;

                                }

                            }

                        }

                        tr.Commit();

                        ed.Regen();

                        ed.WriteMessage(string.Format("\n★ [XY工具箱] 快速置灰完成！已成功将 {0} 个业务图层在当前视口设为 8号灰！", changedCount));

                    }

                }

            }

            catch (System.Exception ex)

            {

                ed.WriteMessage("\n快速置灰执行异常: " + ex.Message);

            }

            finally

            {

                this.Show();

                this.BringToFront();

            }

        }

        /// <summary>
        /// 🔄 一键同步 XREF (参照名|层名) 及绑定 ($0$层名) 前缀图层的全布局视口显隐/冻结与覆盖属性
        /// </summary>
        private void BtnSyncXrefLayers_Click(object sender, EventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            Database db = doc.Database;
            Editor ed = doc.Editor;

            try
            {
                int pairedCount = 0;
                int vpFreezeSyncCount = 0;
                int vpOverrideSyncCount = 0;
                int globalSyncCount = 0;

                using (DocumentLock dl = doc.LockDocument())
                {
                    ViewportLayerManager.SyncXrefPrefixedLayers(
                        db,
                        ed,
                        out pairedCount,
                        out vpFreezeSyncCount,
                        out vpOverrideSyncCount,
                        out globalSyncCount);
                }

                ed.Regen();

                string summary = string.Format(
                    "同步完成！已开启 VISRETAIN=1 持久化。\n\n" +
                    "• 匹配前缀图层数: {0} 个\n" +
                    "• 同步视口冻结/解冻: {1} 处\n" +
                    "• 同步视口样式覆盖: {2} 处\n" +
                    "• 同步全局开关状态: {3} 个",
                    pairedCount, vpFreezeSyncCount, vpOverrideSyncCount, globalSyncCount);

                ed.WriteMessage(string.Format(
                    "\n★ [XY工具箱] XREF/$0$ 前缀层视口同步完成：匹配 {0} 对图层，视口冻结/解冻 {1} 处，样式覆盖 {2} 处，全局状态 {3} 个 (VISRETAIN=1)。",
                    pairedCount, vpFreezeSyncCount, vpOverrideSyncCount, globalSyncCount));

                if (pairedCount == 0)
                {
                    MessageBox.Show(
                        this,
                        "未找到可配对的 XREF（参照名|层名）或绑定前缀（$0$层名）图层。\n\n请确认图中同时存在带前缀图层及其去掉前缀后的本地原图层。",
                        "XREF / $0$ 图层同步",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(this, summary, "XREF / $0$ 图层同步完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nXREF 前缀层同步异常: " + ex.Message);
                MessageBox.Show(this, "同步失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

    }

    /// <summary>

    /// 视口底层支持与命令入口

    /// </summary>

    public static class ViewportLayerManager

    {

        public static ObjectId GetActiveViewportId(Database db, Editor ed)

        {

            try

            {

                ObjectId vpId = ed.CurrentViewportObjectId;

                if (!vpId.IsNull && vpId.IsValid) return vpId;

                short cvport = (short)Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("CVPORT");

                if (cvport <= 1) return ObjectId.Null;

                using (Transaction tr = db.TransactionManager.StartTransaction())

                {

                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);

                    BlockTableRecord paperSpace = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.PaperSpace], OpenMode.ForRead);

                    foreach (ObjectId id in paperSpace)

                    {

                        if (id.ObjectClass.DxfName.Equals("VIEWPORT", StringComparison.OrdinalIgnoreCase))

                        {

                            Viewport vp = tr.GetObject(id, OpenMode.ForRead) as Viewport;

                            if (vp != null && vp.Number == cvport)

                            {

                                return vp.ObjectId;

                            }

                        }

                    }

                    tr.Commit();

                }

            }

            catch { }

            return ObjectId.Null;

        }

        public static void EnsureStandardLinetypesLoaded(Database db)

        {

            string[] standardLts = new string[] { "DASHED", "HIDDEN", "CENTER", "PHANTOM", "DOT" };

            using (Transaction tr = db.TransactionManager.StartTransaction())

            {

                LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);

                foreach (string lt in standardLts)

                {

                    if (!ltt.Has(lt))

                    {

                        try

                        {

                            db.LoadLineTypeFile(lt, "acad.lin");

                        }

                        catch { }

                    }

                }

                tr.Commit();

            }

        }

        /// <summary>
        /// 剥离外部参照前缀 (参照名|层名) 与绑定前缀 ($0$层名 / 前缀$0$层名)，返回基础图层名
        /// </summary>
        public static string ExtractBaseLayerName(string layerName)
        {
            if (string.IsNullOrEmpty(layerName)) return layerName;

            string candidate = layerName;
            int pipeIdx = candidate.LastIndexOf('|');
            if (pipeIdx >= 0 && pipeIdx < candidate.Length - 1)
            {
                candidate = candidate.Substring(pipeIdx + 1);
            }

            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(candidate, @"^.*?\$\d+\$(.+)$");
            if (m.Success && m.Groups.Count > 1)
            {
                candidate = m.Groups[1].Value;
            }

            return candidate;
        }

        private class LayerPairInfo
        {
            public ObjectId PrefixLayerId;
            public ObjectId BaseLayerId;
            public string PrefixLayerName;
            public string BaseLayerName;
        }

        /// <summary>
        /// 将图中所有 XREF / $0$ 前缀图层的全布局视口冻结与覆盖属性同步为对应本地原图层的设置
        /// </summary>
        public static void SyncXrefPrefixedLayers(
            Database db,
            Editor ed,
            out int pairedCount,
            out int vpFreezeSyncCount,
            out int vpOverrideSyncCount,
            out int globalSyncCount)
        {
            pairedCount = 0;
            vpFreezeSyncCount = 0;
            vpOverrideSyncCount = 0;
            globalSyncCount = 0;

            if (db == null) return;

            // 强制开启 VISRETAIN=1，确保 XREF 图层的视口设置保存后不丢失
            try
            {
                Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("VISRETAIN", (short)1);
            }
            catch { }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                // 1. 收集受保护图层（0层及所有外部参照块参照所在的宿主图层，避免误冻结导致整张底图消失）
                HashSet<string> protectedLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                protectedLayers.Add("0");

                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = tr.GetObject(btrId, OpenMode.ForRead) as BlockTableRecord;
                    if (btr != null && btr.IsFromExternalReference)
                    {
                        ObjectIdCollection refIds = btr.GetBlockReferenceIds(true, false);
                        if (refIds != null)
                        {
                            foreach (ObjectId refId in refIds)
                            {
                                BlockReference br = tr.GetObject(refId, OpenMode.ForRead) as BlockReference;
                                if (br != null && !string.IsNullOrEmpty(br.Layer))
                                {
                                    protectedLayers.Add(br.Layer);
                                }
                            }
                        }
                    }
                }

                // 2. 建立图层名索引并匹配前缀图层 -> 本地原图层
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                Dictionary<string, ObjectId> layerMap = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId lid in lt)
                {
                    LayerTableRecord ltr = tr.GetObject(lid, OpenMode.ForRead) as LayerTableRecord;
                    if (ltr != null && !string.IsNullOrEmpty(ltr.Name) && !layerMap.ContainsKey(ltr.Name))
                    {
                        layerMap.Add(ltr.Name, lid);
                    }
                }

                List<LayerPairInfo> pairs = new List<LayerPairInfo>();
                foreach (KeyValuePair<string, ObjectId> kv in layerMap)
                {
                    string prefName = kv.Key;
                    string baseName = ExtractBaseLayerName(prefName);
                    if (!string.IsNullOrEmpty(baseName)
                        && !baseName.Equals(prefName, StringComparison.OrdinalIgnoreCase)
                        && layerMap.ContainsKey(baseName))
                    {
                        LayerPairInfo info = new LayerPairInfo();
                        info.PrefixLayerName = prefName;
                        info.BaseLayerName = baseName;
                        info.PrefixLayerId = kv.Value;
                        info.BaseLayerId = layerMap[baseName];
                        pairs.Add(info);
                    }
                }

                pairedCount = pairs.Count;
                if (pairedCount == 0)
                {
                    tr.Commit();
                    return;
                }

                // 3. 同步全局开关状态 (IsOff / IsFrozen)，跳过受保护的宿主图层与当前层
                for (int i = 0; i < pairs.Count; i++)
                {
                    LayerPairInfo pair = pairs[i];
                    if (protectedLayers.Contains(pair.PrefixLayerName)) continue;

                    LayerTableRecord baseLtr = tr.GetObject(pair.BaseLayerId, OpenMode.ForRead) as LayerTableRecord;
                    LayerTableRecord prefLtr = tr.GetObject(pair.PrefixLayerId, OpenMode.ForRead) as LayerTableRecord;
                    if (baseLtr == null || prefLtr == null) continue;

                    bool needOff = prefLtr.IsOff != baseLtr.IsOff;
                    bool needFreeze = (prefLtr.IsFrozen != baseLtr.IsFrozen) && (db.Clayer != pair.PrefixLayerId);
                    if (needOff || needFreeze)
                    {
                        prefLtr.UpgradeOpen();
                        if (needOff) prefLtr.IsOff = baseLtr.IsOff;
                        if (needFreeze) prefLtr.IsFrozen = baseLtr.IsFrozen;
                        globalSyncCount++;
                    }
                }

                // 4. 遍历所有图纸空间布局及其全部视口，同步视口冻结与视口样式覆盖
                DBDictionary layoutDict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in layoutDict)
                {
                    Layout layout = tr.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                    if (layout == null || layout.ModelType) continue;

                    BlockTableRecord layoutBtr = tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead) as BlockTableRecord;
                    if (layoutBtr == null) continue;

                    foreach (ObjectId entId in layoutBtr)
                    {
                        if (!entId.ObjectClass.DxfName.Equals("VIEWPORT", StringComparison.OrdinalIgnoreCase)) continue;

                        Viewport vp = tr.GetObject(entId, OpenMode.ForRead) as Viewport;
                        if (vp == null || vp.Number <= 1) continue;

                        bool wasLocked = vp.Locked;
                        vp.UpgradeOpen();
                        if (wasLocked) vp.Locked = false;

                        try
                        {
                            ObjectIdCollection toFreeze = new ObjectIdCollection();
                            ObjectIdCollection toThaw = new ObjectIdCollection();

                            for (int i = 0; i < pairs.Count; i++)
                            {
                                LayerPairInfo pair = pairs[i];

                                bool baseFrozen = vp.IsLayerFrozenInViewport(pair.BaseLayerId);
                                bool prefFrozen = vp.IsLayerFrozenInViewport(pair.PrefixLayerId);
                                if (baseFrozen != prefFrozen)
                                {
                                    if (baseFrozen)
                                    {
                                        if (!protectedLayers.Contains(pair.PrefixLayerName))
                                        {
                                            toFreeze.Add(pair.PrefixLayerId);
                                        }
                                    }
                                    else
                                    {
                                        toThaw.Add(pair.PrefixLayerId);
                                    }
                                }

                                // 同步视口属性覆盖（颜色、线型、线宽、透明度）
                                LayerTableRecord baseLtr = tr.GetObject(pair.BaseLayerId, OpenMode.ForRead) as LayerTableRecord;
                                LayerTableRecord prefLtr = tr.GetObject(pair.PrefixLayerId, OpenMode.ForRead) as LayerTableRecord;
                                if (baseLtr == null || prefLtr == null) continue;

                                bool baseHasOv = baseLtr.HasViewportOverrides(vp.ObjectId);
                                bool prefHasOv = prefLtr.HasViewportOverrides(vp.ObjectId);

                                if (baseHasOv)
                                {
                                    LayerViewportProperties baseOv = baseLtr.GetViewportOverrides(vp.ObjectId);
                                    if (baseOv != null)
                                    {
                                        prefLtr.UpgradeOpen();
                                        if (prefHasOv)
                                        {
                                            LayerViewportProperties oldPrefOv = prefLtr.GetViewportOverrides(vp.ObjectId);
                                            if (oldPrefOv != null) oldPrefOv.RemoveOverrides();
                                        }

                                        LayerViewportProperties newPrefOv = prefLtr.GetViewportOverrides(vp.ObjectId);
                                        if (newPrefOv != null)
                                        {
                                            if (baseOv.Color != baseLtr.Color) newPrefOv.Color = baseOv.Color;
                                            if (baseOv.LinetypeObjectId != baseLtr.LinetypeObjectId) newPrefOv.LinetypeObjectId = baseOv.LinetypeObjectId;
                                            if (baseOv.LineWeight != baseLtr.LineWeight) newPrefOv.LineWeight = baseOv.LineWeight;
                                            if (!baseOv.Transparency.Equals(baseLtr.Transparency)) newPrefOv.Transparency = baseOv.Transparency;
                                            vpOverrideSyncCount++;
                                        }
                                    }
                                }
                                else if (prefHasOv)
                                {
                                    prefLtr.UpgradeOpen();
                                    LayerViewportProperties oldPrefOv = prefLtr.GetViewportOverrides(vp.ObjectId);
                                    if (oldPrefOv != null)
                                    {
                                        oldPrefOv.RemoveOverrides();
                                        vpOverrideSyncCount++;
                                    }
                                }
                            }

                            if (toFreeze.Count > 0)
                            {
                                vp.FreezeLayersInViewport(toFreeze.GetEnumerator());
                                vpFreezeSyncCount += toFreeze.Count;
                            }
                            if (toThaw.Count > 0)
                            {
                                vp.ThawLayersInViewport(toThaw.GetEnumerator());
                                vpFreezeSyncCount += toThaw.Count;
                            }
                        }
                        finally
                        {
                            if (wasLocked) vp.Locked = true;
                        }
                    }
                }

                tr.Commit();
            }
        }

    }

    /// <summary>

    /// 注册快捷键命令

    /// </summary>

    public class ViewportCommands

    {

        [CommandMethod("SK")]

        [CommandMethod("SKYS")]

        [CommandMethod("SKTC")]

        [CommandMethod("XY_VPOVERRIDE")]

        public static void CmdViewportLayerOverride()

        {

            ViewportLayerForm.ShowFloatingPalette();

        }

    }

}

