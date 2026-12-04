using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using DrawingCompareWorkbench.Models;
using DrawingCompareWorkbench.Services;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using WinColor = System.Drawing.Color;
using WinFont = System.Drawing.Font;

namespace DrawingCompareWorkbench.Views
{
    /// <summary>
    /// CAD 画布级非模态可视化对比工作台：
    /// 融合 CAD快速看图操作体验 + AutoCAD 原生无损 Overrule/Transient 渲染 + 布局与视口显隐区分
    /// </summary>
    public class DrawingCompareForm : Form
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private class TargetDocItem
        {
            public string DisplayText;
            public Document OpenDoc;
            public string DiskPath;
            public bool IsBrowseAction;

            public override string ToString()
            {
                return DisplayText ?? "";
            }
        }

        private Document _doc;
        private CompareOptions _opts;
        private CompareResult _result;
        private VisualOverlaySession _session;

        private BackgroundDimMode _bgDimMode = BackgroundDimMode.DimGray;
        private CompareColorScheme _colorScheme = CompareColorScheme.RedOldGreenNew;

        private int _currentClusterIdx = -1;
        private int _activeKindFilter = -1; // -1=全部, -2=工程量汇总
        private bool _isClosingCleanly;
        private bool _suppressUiEvents;
        private bool _settingsExpanded;
        private bool _drawerExpanded;
        private bool _gridNeedsRefresh;

        private Panel pnlTopRow;
        private Panel pnlVisualRow;
        private Panel pnlInfoBanner;
        private Panel pnlSettingsRow;
        private Panel pnlDrawer;

        // 第1行控件
        private ComboBox cmbScope;
        private ComboBox cmbTargetSource;
        private Button btnPickTarget;
        private ComboBox cmbLayoutSelect;
        private Button btnLocalRegion;
        private Button btnAlign;
        private Button btnSwapRole;
        private Button btnRunCompare;
        private Button btnToggleSettings;
        private Button btnExitRestore;

        // 第2行视觉与通道控制
        private CheckBox chkShowOld;
        private CheckBox chkShowNew;
        private CheckBox chkShowCross;
        private CheckBox chkShowRefUnderlay;
        private Button btnPickCopyRef;
        private Button btnBlinkOld;
        private Button btnBgMode;
        private Button btnColorScheme;
        private Button btnPrevCluster;
        private Label lblClusterNav;
        private Button btnNextCluster;
        private CheckBox chkShowClouds;
        private Button btnToggleDrawer;

        // 信息提示条
        private Label lblStatusInfo;
        private Label lblBomQuickTip;

        // 第3行高级设置
        private NumericUpDown numTol;
        private NumericUpDown numClusterDist;
        private CheckBox chkIncludeXrefs;
        private CheckBox chkDetectCrossLayer;
        private CheckBox chkOnlyVisible;
        private CheckBox chkAutoAlign;
        private CheckBox chkClipOverlap;
        private CheckBox chkIgnoreHatch;
        private CheckBox chkExplodeBlocks;
        private CheckBox chkWithCloudTags;
        private Button btnResetAlign;

        // 底部抽屉
        private Panel pnlDrawerFilter;
        private Button[] _filterBtns;
        private TextBox txtSearch;
        private Label lblDrawerStats;
        private DataGridView dgvDiffs;
        private DataGridView dgvQuantity;
        private Panel pnlDrawerFooter;
        private List<CompareDiffItem> _visibleRows = new List<CompareDiffItem>();

        public DrawingCompareForm(Document doc)
        {
            _doc = doc;
            _opts = new CompareOptions();
            BuildFloatingUI();
            PopulateOpenTargetCombo();
            DetectInitialScopeFromActiveTab();
            PopulateLayoutSelector();
            PositionTopCenterOverCad();
            SyncControlsFromOptions();
            UpdateVisualControlState();
            UpdatePreCompareStatusText();
            LayoutSections();
        }

        public void FocusAndBringToFront()
        {
            if (this.WindowState == FormWindowState.Minimized)
            {
                this.WindowState = FormWindowState.Normal;
            }
            this.Visible = true;
            PopulateOpenTargetCombo();
            UpdatePreCompareStatusText();
            this.Activate();
        }

        private void DetectInitialScopeFromActiveTab()
        {
            if (_doc == null) return;
            try
            {
                if (!_doc.Database.TileMode)
                {
                    int cvport = Convert.ToInt32(AcadApp.GetSystemVariable("CVPORT"));
                    string ly = DrawingCompareEngine.GetActiveLayoutName(_doc.Database);
                    bool targetHasSame = _opts.OpenTargetDoc != null && !_opts.OpenTargetDoc.IsDisposed
                        && DrawingCompareEngine.HasLayoutNamed(_opts.OpenTargetDoc.Database, ly);

                    if (cvport == 1 && !string.Equals(ly, "Model", StringComparison.OrdinalIgnoreCase) && targetHasSame)
                    {
                        _opts.ScopeMode = CompareScopeMode.LayoutMergedWithViewports;
                        _opts.TargetLayoutName = ly;
                        return;
                    }
                }
            }
            catch { }

            _opts.ScopeMode = CompareScopeMode.ModelSpace;
        }

        private void UpdatePreCompareStatusText()
        {
            if (_doc == null || _result != null) return;
            string curName = Path.GetFileName(_doc.Name ?? "当前窗口");
            string tgtName = _opts.OpenTargetDoc != null && !_opts.OpenTargetDoc.IsDisposed
                ? ("[已开]" + Path.GetFileName(_opts.OpenTargetDoc.Name ?? "未命名"))
                : (!string.IsNullOrEmpty(_opts.ExternalDwgPath) ? Path.GetFileName(_opts.ExternalDwgPath) : "未选对比图");
            string modeLabel = _opts.ScopeMode == CompareScopeMode.ModelSpace ? "模型" :
                (_opts.ScopeMode == CompareScopeMode.SameDrawingRegion ? "同图框选" : "布局");
            lblStatusInfo.Text = string.Format("就绪：当前[{0}: {1}] ⇄ 目标[{2}]（点▶开始对比）", modeLabel, curName, tgtName);
        }

        private void PositionTopCenterOverCad()
        {
            try
            {
                RECT r;
                if (AcadApp.MainWindow != null && GetWindowRect(AcadApp.MainWindow.Handle, out r))
                {
                    int acadW = r.Right - r.Left;
                    int x = r.Left + Math.Max(16, (acadW - this.Width) / 2);
                    int y = r.Top + 106;
                    this.StartPosition = FormStartPosition.Manual;
                    this.Location = new Point(x, y);
                    return;
                }
            }
            catch { }

            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            this.StartPosition = FormStartPosition.Manual;
            this.Location = new Point(wa.Left + Math.Max(20, (wa.Width - this.Width) / 2), wa.Top + 80);
        }

        private void BuildFloatingUI()
        {
            this.Text = "XY 图纸可视化对比工作台 (XYDB / CAD快速看图逻辑+视口全真)";
            this.FormBorderStyle = FormBorderStyle.SizableToolWindow;
            this.MinimizeBox = true;
            this.MaximizeBox = false;
            this.ShowInTaskbar = false;
            this.BackColor = WinColor.FromArgb(22, 26, 34);
            this.ForeColor = WinColor.FromArgb(236, 240, 246);
            this.Font = new WinFont("Microsoft YaHei UI", 8.8F);
            this.MinimumSize = new Size(1060, 146);
            this.ClientSize = new Size(1046, 112);

            // =================================================================
            // 第 1 行：范围 / 已打开图纸或文件 / 布局页 / 范围框选 / 对齐 / 执行
            // =================================================================
            pnlTopRow = new Panel { BackColor = WinColor.FromArgb(30, 36, 48), Height = 42 };

            cmbScope = MakeCombo(116, 8, 8);
            cmbScope.Items.AddRange(new object[]
            {
                "模型空间对比",
                "布局·图纸空间",
                "布局+视口全真",
                "同图框选对比"
            });
            cmbScope.SelectedIndexChanged += OnScopeChanged;

            cmbTargetSource = MakeCombo(210, 128, 8);
            cmbTargetSource.SelectedIndexChanged += OnTargetSourceComboChanged;

            btnPickTarget = MakeBarButton("浏览DWG", WinColor.FromArgb(51, 65, 85), 72, 26);
            btnPickTarget.Location = new Point(342, 8);
            btnPickTarget.Click += OnPickTargetClick;

            cmbLayoutSelect = MakeCombo(118, 418, 8);
            cmbLayoutSelect.SelectedIndexChanged += OnLayoutSelectChanged;

            btnLocalRegion = MakeBarButton("⬚ 选范围", WinColor.FromArgb(42, 52, 68), 74, 26);
            btnLocalRegion.Location = new Point(540, 8);
            btnLocalRegion.Click += OnLocalRegionClick;

            btnAlign = MakeBarButton("🎯 对齐", WinColor.FromArgb(42, 52, 68), 62, 26);
            btnAlign.Location = new Point(618, 8);
            btnAlign.Click += OnTwoPointAlignClick;

            btnSwapRole = MakeBarButton("外=旧/当=新", WinColor.FromArgb(45, 55, 72), 92, 26);
            btnSwapRole.Location = new Point(684, 8);
            btnSwapRole.Click += OnSwapRoleClick;

            btnRunCompare = MakeBarButton("▶ 开始对比", WinColor.FromArgb(22, 163, 74), 90, 26);
            btnRunCompare.Font = new WinFont("Microsoft YaHei UI", 8.8F, FontStyle.Bold);
            btnRunCompare.Location = new Point(780, 8);
            btnRunCompare.Click += delegate { ExecuteAndApplyVisualOverlay(); };

            btnToggleSettings = MakeBarButton("⚙ 参数", WinColor.FromArgb(46, 54, 68), 60, 26);
            btnToggleSettings.Location = new Point(874, 8);
            btnToggleSettings.Click += delegate
            {
                _settingsExpanded = !_settingsExpanded;
                btnToggleSettings.BackColor = _settingsExpanded
                    ? WinColor.FromArgb(59, 130, 246)
                    : WinColor.FromArgb(46, 54, 68);
                LayoutSections();
            };

            btnExitRestore = MakeBarButton("✖ 退出还原", WinColor.FromArgb(165, 42, 42), 94, 26);
            btnExitRestore.Font = new WinFont("Microsoft YaHei UI", 8.8F, FontStyle.Bold);
            btnExitRestore.Location = new Point(938, 8);
            btnExitRestore.Click += delegate { CloseWithRestoreConfirm(); };

            pnlTopRow.Controls.AddRange(new Control[]
            {
                cmbScope, cmbTargetSource, btnPickTarget, cmbLayoutSelect,
                btnLocalRegion, btnAlign, btnSwapRole, btnRunCompare, btnToggleSettings, btnExitRestore
            });

            // =================================================================
            // 第 2 行：红/绿/异层开关 + Xref参照底图开关 + 拾取参照拷贝 + 闪烁/灰底/配色 + 巡航
            // =================================================================
            pnlVisualRow = new Panel { BackColor = WinColor.FromArgb(22, 27, 36), Height = 44 };

            chkShowOld = MakeTogglePill("● 旧(0)", WinColor.FromArgb(248, 113, 113), 82, true);
            chkShowOld.Location = new Point(8, 8);
            chkShowOld.CheckedChanged += OnChannelToggleChanged;

            chkShowNew = MakeTogglePill("● 新(0)", WinColor.FromArgb(74, 222, 128), 82, true);
            chkShowNew.Location = new Point(94, 8);
            chkShowNew.CheckedChanged += OnChannelToggleChanged;

            chkShowCross = MakeTogglePill("● 异层(0)", WinColor.FromArgb(250, 204, 21), 84, true);
            chkShowCross.Location = new Point(180, 8);
            chkShowCross.CheckedChanged += OnChannelToggleChanged;

            chkShowRefUnderlay = MakeTogglePill("● 参照捕捉", WinColor.FromArgb(56, 189, 248), 92, true);
            chkShowRefUnderlay.Location = new Point(268, 8);
            chkShowRefUnderlay.CheckedChanged += OnChannelToggleChanged;

            btnPickCopyRef = MakeBarButton("📥 拾取参照拷贝", WinColor.FromArgb(2, 132, 199), 110, 28);
            btnPickCopyRef.Font = new WinFont("Microsoft YaHei UI", 8.2F, FontStyle.Bold);
            btnPickCopyRef.Location = new Point(364, 8);
            btnPickCopyRef.Click += OnPickCopyFromRefClick;

            btnBlinkOld = MakeBarButton("⚡ 看旧图", WinColor.FromArgb(62, 54, 34), 72, 28);
            btnBlinkOld.Location = new Point(478, 8);
            btnBlinkOld.MouseDown += delegate { CompareVisualOverruleService.Instance.ApplyBlinkPreview(_doc, true); };
            btnBlinkOld.MouseUp += delegate
            {
                if (_session != null) CompareVisualOverruleService.Instance.UpdateDisplayStates(_doc, _session);
            };
            btnBlinkOld.MouseLeave += delegate
            {
                if (_session != null && MouseButtons == MouseButtons.None) CompareVisualOverruleService.Instance.UpdateDisplayStates(_doc, _session);
            };

            btnBgMode = MakeBarButton("◐ 暗灰底", WinColor.FromArgb(45, 56, 74), 76, 28);
            btnBgMode.Location = new Point(554, 8);
            btnBgMode.Click += OnCycleBgModeClick;

            btnColorScheme = MakeBarButton("🎨 红/绿", WinColor.FromArgb(45, 56, 74), 68, 28);
            btnColorScheme.Location = new Point(634, 8);
            btnColorScheme.Click += OnCycleColorSchemeClick;

            btnPrevCluster = MakeBarButton("◀", WinColor.FromArgb(45, 56, 74), 28, 28);
            btnPrevCluster.Location = new Point(708, 8);
            btnPrevCluster.Click += delegate { NavigateCluster(-1); };

            lblClusterNav = new Label
            {
                Location = new Point(738, 8),
                Size = new Size(64, 28),
                Text = "0/0",
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = WinColor.FromArgb(30, 38, 52),
                ForeColor = WinColor.FromArgb(226, 232, 240),
                Font = new WinFont("Microsoft YaHei UI", 8.5F, FontStyle.Bold)
            };

            btnNextCluster = MakeBarButton("▶", WinColor.FromArgb(45, 56, 74), 28, 28);
            btnNextCluster.Location = new Point(804, 8);
            btnNextCluster.Click += delegate { NavigateCluster(1); };

            chkShowClouds = MakeTogglePill("☁ 云线(0)", WinColor.FromArgb(56, 189, 248), 84, false);
            chkShowClouds.Location = new Point(838, 8);
            chkShowClouds.CheckedChanged += OnCloudsToggleChanged;

            btnToggleDrawer = MakeBarButton("📋 明细&量", WinColor.FromArgb(45, 62, 90), 106, 28);
            btnToggleDrawer.Location = new Point(926, 8);
            btnToggleDrawer.Click += delegate
            {
                _drawerExpanded = !_drawerExpanded;
                btnToggleDrawer.BackColor = _drawerExpanded
                    ? WinColor.FromArgb(37, 99, 235)
                    : WinColor.FromArgb(45, 62, 90);
                if (_drawerExpanded && _gridNeedsRefresh)
                {
                    RefreshDrawerGrids();
                }
                LayoutSections();
            };

            pnlVisualRow.Controls.AddRange(new Control[]
            {
                chkShowOld, chkShowNew, chkShowCross, chkShowRefUnderlay,
                btnPickCopyRef, btnBlinkOld, btnBgMode, btnColorScheme,
                btnPrevCluster, lblClusterNav, btnNextCluster,
                chkShowClouds, btnToggleDrawer
            });

            // =================================================================
            // 信息状态窄条（展示匹配率、自动对齐矢量、工程量变化快览）
            // =================================================================
            pnlInfoBanner = new Panel { BackColor = WinColor.FromArgb(18, 22, 29), Height = 24 };
            lblStatusInfo = new Label
            {
                Location = new Point(10, 3),
                Size = new Size(560, 18),
                Text = "提示：选择已打开图纸或 DWG 后点「▶ 开始对比」，默认自动无损灰化底图与Xref。",
                ForeColor = WinColor.FromArgb(148, 163, 184),
                Font = new WinFont("Microsoft YaHei UI", 8.2F)
            };
            lblBomQuickTip = new Label
            {
                Location = new Point(576, 3),
                Size = new Size(456, 18),
                TextAlign = ContentAlignment.MiddleRight,
                Text = "",
                ForeColor = WinColor.FromArgb(125, 211, 252),
                Font = new WinFont("Microsoft YaHei UI", 8.2F)
            };
            pnlInfoBanner.Controls.AddRange(new Control[] { lblStatusInfo, lblBomQuickTip });

            // =================================================================
            // 第 3 行（可折叠高级参数条）
            // =================================================================
            pnlSettingsRow = new Panel { BackColor = WinColor.FromArgb(27, 33, 44), Height = 36, Visible = false };

            pnlSettingsRow.Controls.Add(new Label { Text = "容差:", Location = new Point(8, 9), AutoSize = true, ForeColor = WinColor.FromArgb(180, 192, 210) });
            numTol = new NumericUpDown
            {
                Location = new Point(44, 6),
                Size = new Size(56, 23),
                DecimalPlaces = 2,
                Increment = 0.5M,
                Minimum = 0.01M,
                Maximum = 500M,
                Value = 0.5M,
                BackColor = WinColor.FromArgb(19, 23, 30),
                ForeColor = WinColor.White
            };
            pnlSettingsRow.Controls.Add(numTol);

            pnlSettingsRow.Controls.Add(new Label { Text = "聚簇:", Location = new Point(108, 9), AutoSize = true, ForeColor = WinColor.FromArgb(180, 192, 210) });
            numClusterDist = new NumericUpDown
            {
                Location = new Point(144, 6),
                Size = new Size(62, 23),
                DecimalPlaces = 0,
                Increment = 100M,
                Minimum = 50M,
                Maximum = 50000M,
                Value = 600M,
                BackColor = WinColor.FromArgb(19, 23, 30),
                ForeColor = WinColor.White
            };
            pnlSettingsRow.Controls.Add(numClusterDist);

            chkIncludeXrefs = MakeCheckBox("穿透Xref", 210, true);
            chkDetectCrossLayer = MakeCheckBox("区分异层", 282, true);
            chkOnlyVisible = MakeCheckBox("仅比可见层", 358, true);
            chkAutoAlign = MakeCheckBox("自动对齐", 446, true);
            chkClipOverlap = MakeCheckBox("收敛重叠区", 522, true);
            chkIgnoreHatch = MakeCheckBox("忽略填充", 610, true);
            chkExplodeBlocks = MakeCheckBox("穿透块/天正", 684, true);
            chkWithCloudTags = MakeCheckBox("云线带△注", 774, true);

            btnResetAlign = MakeBarButton("重置偏移/区域", WinColor.FromArgb(51, 65, 85), 96, 24);
            btnResetAlign.Location = new Point(936, 6);
            btnResetAlign.Click += delegate
            {
                _opts.HasCustomAlignment = false;
                _opts.AlignOldToNew = Matrix3d.Identity;
                _opts.UseLocalRegion = false;
                btnAlign.BackColor = WinColor.FromArgb(42, 52, 68);
                btnLocalRegion.BackColor = WinColor.FromArgb(42, 52, 68);
                btnLocalRegion.Text = "⬚ 选范围";
                lblStatusInfo.Text = "已重置坐标偏移和局部范围限制。";
            };

            pnlSettingsRow.Controls.AddRange(new Control[]
            {
                chkIncludeXrefs, chkDetectCrossLayer, chkOnlyVisible,
                chkAutoAlign, chkClipOverlap, chkIgnoreHatch, chkExplodeBlocks, chkWithCloudTags, btnResetAlign
            });

            // =================================================================
            // 底部可折叠抽屉（差异明细 + 工程量增减统计）
            // =================================================================
            pnlDrawer = new Panel { BackColor = WinColor.FromArgb(20, 24, 32), Height = 360, Visible = false };

            pnlDrawerFilter = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = WinColor.FromArgb(28, 34, 46)
            };

            string[] fLabels = new string[] { "全部", "新增", "删除", "文字", "同物异层", "视口显隐", "属性", "工程量增减" };
            int[] fKinds = new int[]
            {
                -1, (int)DiffKind.Added, (int)DiffKind.Removed, (int)DiffKind.TextChanged,
                (int)DiffKind.CrossLayerSameGeom, (int)DiffKind.ViewportVisibilityChanged, (int)DiffKind.AttrChanged, -2
            };
            _filterBtns = new Button[fLabels.Length];
            int fx = 8;
            for (int i = 0; i < fLabels.Length; i++)
            {
                int kVal = fKinds[i];
                int bw = fLabels[i].Length >= 5 ? 82 : (fLabels[i].Length >= 4 ? 70 : 54);
                Button fb = MakeBarButton(fLabels[i], kVal == -1 ? WinColor.FromArgb(37, 99, 235) : WinColor.FromArgb(45, 54, 68), bw, 24);
                fb.Location = new Point(fx, 6);
                fb.Tag = kVal;
                fb.Click += OnFilterBtnClick;
                _filterBtns[i] = fb;
                pnlDrawerFilter.Controls.Add(fb);
                fx += bw + 4;
            }

            pnlDrawerFilter.Controls.Add(new Label { Text = "搜:", Location = new Point(fx + 4, 9), AutoSize = true, ForeColor = WinColor.FromArgb(148, 163, 184) });
            txtSearch = new TextBox
            {
                Location = new Point(fx + 28, 6),
                Size = new Size(140, 23),
                BackColor = WinColor.FromArgb(17, 21, 28),
                ForeColor = WinColor.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            txtSearch.TextChanged += delegate { RefreshDrawerGrids(); };
            pnlDrawerFilter.Controls.Add(txtSearch);

            lblDrawerStats = new Label
            {
                Location = new Point(fx + 174, 9),
                Size = new Size(300, 20),
                ForeColor = WinColor.FromArgb(165, 210, 255)
            };
            pnlDrawerFilter.Controls.Add(lblDrawerStats);

            dgvDiffs = CreateStyledGrid();
            dgvDiffs.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "选", Width = 34 });
            dgvDiffs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "序", Width = 44, ReadOnly = true });
            dgvDiffs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "区", Width = 48, ReadOnly = true });
            dgvDiffs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "变更类型", Width = 74, ReadOnly = true });
            dgvDiffs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "图元", Width = 64, ReadOnly = true });
            dgvDiffs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "旧/新图层", Width = 160, ReadOnly = true });
            dgvDiffs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "变更内容详情 (点击高亮定位 / 双击放大居中)", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });
            dgvDiffs.CellDoubleClick += OnGridCellDoubleClick;
            dgvDiffs.CellClick += OnGridCellClick;
            dgvDiffs.CellValueChanged += OnGridCellValueChanged;
            dgvDiffs.CurrentCellDirtyStateChanged += delegate
            {
                if (dgvDiffs.IsCurrentCellDirty) dgvDiffs.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };

            dgvQuantity = CreateStyledGrid();
            dgvQuantity.Visible = false;
            dgvQuantity.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "统计类别", Width = 110, ReadOnly = true });
            dgvQuantity.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "块名 / 图层名", Width = 280, ReadOnly = true });
            dgvQuantity.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "旧版值", Width = 140, ReadOnly = true });
            dgvQuantity.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "新版值", Width = 140, ReadOnly = true });
            dgvQuantity.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "净增减变化 (数量 / 米)", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });

            pnlDrawerFooter = new Panel { Dock = DockStyle.Bottom, Height = 40, BackColor = WinColor.FromArgb(26, 31, 42) };
            Button btnSelAll = MakeBarButton("全选", WinColor.FromArgb(46, 56, 72), 62, 26);
            btnSelAll.Location = new Point(10, 7);
            btnSelAll.Click += delegate { SetAllVisibleSelection(true); };

            Button btnSelNone = MakeBarButton("全不选", WinColor.FromArgb(46, 56, 72), 68, 26);
            btnSelNone.Location = new Point(76, 7);
            btnSelNone.Click += delegate { SetAllVisibleSelection(false); };

            Button btnSyncNew = MakeBarButton("⚡ 以新替旧同步", WinColor.FromArgb(217, 119, 6), 118, 26);
            btnSyncNew.Location = new Point(544, 7);
            btnSyncNew.Click += OnSyncNewToOldClick;

            Button btnInsertTbl = MakeBarButton("📋 插CAD表", WinColor.FromArgb(71, 85, 105), 94, 26);
            btnInsertTbl.Location = new Point(666, 7);
            btnInsertTbl.Click += OnInsertCadTableClick;

            Button btnExportCsv = MakeBarButton("📄 导出CSV", WinColor.FromArgb(51, 65, 85), 88, 26);
            btnExportCsv.Location = new Point(764, 7);
            btnExportCsv.Click += OnExportCsvClick;

            Button btnClearLayer = MakeBarButton("🧹 清对比图层", WinColor.FromArgb(127, 29, 29), 100, 26);
            btnClearLayer.Location = new Point(856, 7);
            btnClearLayer.Click += delegate
            {
                DrawingCompareEngine.RestoreAndClearActive(_doc, false);
                ResetSessionUiAfterRestore();
            };

            pnlDrawerFooter.Controls.AddRange(new Control[]
            {
                btnSelAll, btnSelNone, btnSyncNew, btnInsertTbl, btnExportCsv, btnClearLayer
            });

            pnlDrawer.Controls.Add(dgvDiffs);
            pnlDrawer.Controls.Add(dgvQuantity);
            pnlDrawer.Controls.Add(pnlDrawerFilter);
            pnlDrawer.Controls.Add(pnlDrawerFooter);

            this.Controls.AddRange(new Control[] { pnlTopRow, pnlVisualRow, pnlInfoBanner, pnlSettingsRow, pnlDrawer });
            this.Resize += delegate { LayoutSections(); };
            this.FormClosing += OnFormClosingHandler;
        }

        private DataGridView CreateStyledGrid()
        {
            DataGridView g = new DataGridView
            {
                Dock = DockStyle.Fill,
                BackgroundColor = WinColor.FromArgb(17, 21, 28),
                GridColor = WinColor.FromArgb(40, 48, 62),
                BorderStyle = BorderStyle.None,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                EnableHeadersVisualStyles = false,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None
            };
            g.RowTemplate.Height = 23;
            g.ColumnHeadersHeight = 26;
            g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = WinColor.FromArgb(31, 41, 55),
                ForeColor = WinColor.FromArgb(226, 232, 240),
                Font = new WinFont("Microsoft YaHei UI", 8.4F, FontStyle.Bold),
                Alignment = DataGridViewContentAlignment.MiddleLeft
            };
            g.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = WinColor.FromArgb(21, 26, 35),
                ForeColor = WinColor.FromArgb(226, 232, 240),
                SelectionBackColor = WinColor.FromArgb(30, 58, 138),
                SelectionForeColor = WinColor.White
            };
            return g;
        }

        private void LayoutSections()
        {
            int w = Math.Max(1040, this.ClientSize.Width);
            int y = 0;

            pnlTopRow.SetBounds(0, y, w, 42);
            y += 42;

            pnlVisualRow.SetBounds(0, y, w, 44);
            y += 44;

            pnlInfoBanner.SetBounds(0, y, w, 24);
            y += 24;

            if (_settingsExpanded)
            {
                pnlSettingsRow.Visible = true;
                pnlSettingsRow.SetBounds(0, y, w, 36);
                y += 36;
            }
            else
            {
                pnlSettingsRow.Visible = false;
            }

            if (_drawerExpanded)
            {
                pnlDrawer.Visible = true;
                int drawerH = 360;
                pnlDrawer.SetBounds(0, y, w, drawerH);
                y += drawerH;
            }
            else
            {
                pnlDrawer.Visible = false;
            }

            if (this.ClientSize.Height != y)
            {
                this.ClientSize = new Size(w, y);
            }
        }

        private ComboBox MakeCombo(int width, int x, int y)
        {
            return new ComboBox
            {
                Location = new Point(x, y),
                Size = new Size(width, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = WinColor.FromArgb(19, 23, 30),
                ForeColor = WinColor.FromArgb(220, 232, 248)
            };
        }

        private Button MakeBarButton(string text, WinColor bg, int w, int h)
        {
            Button btn = new Button
            {
                Text = text,
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = WinColor.White,
                Cursor = Cursors.Hand,
                Font = new WinFont("Microsoft YaHei UI", 8.3F)
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = WinColor.FromArgb(62, 74, 94);
            return btn;
        }

        private CheckBox MakeTogglePill(string text, WinColor accentColor, int w, bool isChecked)
        {
            CheckBox cb = new CheckBox
            {
                Text = text,
                Appearance = Appearance.Button,
                Checked = isChecked,
                Size = new Size(w, 28),
                FlatStyle = FlatStyle.Flat,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = accentColor,
                BackColor = isChecked ? WinColor.FromArgb(40, 48, 64) : WinColor.FromArgb(24, 28, 36),
                Cursor = Cursors.Hand,
                Font = new WinFont("Microsoft YaHei UI", 8.2F, FontStyle.Bold)
            };
            cb.FlatAppearance.BorderSize = 1;
            cb.FlatAppearance.BorderColor = isChecked ? accentColor : WinColor.FromArgb(55, 65, 81);
            cb.FlatAppearance.CheckedBackColor = WinColor.FromArgb(44, 54, 72);
            return cb;
        }

        private CheckBox MakeCheckBox(string text, int x, bool isChecked)
        {
            return new CheckBox
            {
                Text = text,
                Location = new Point(x, 8),
                AutoSize = true,
                Checked = isChecked,
                ForeColor = WinColor.FromArgb(203, 213, 225)
            };
        }

        // =====================================================================
        // 已打开图纸列表 & 布局列表自动填充
        // =====================================================================
        private void PopulateOpenTargetCombo()
        {
            _suppressUiEvents = true;
            try
            {
                cmbTargetSource.Items.Clear();
                int preselect = -1;

                foreach (Document openDoc in AcadApp.DocumentManager)
                {
                    if (openDoc == _doc || openDoc.IsDisposed) continue;
                    string fn = Path.GetFileName(openDoc.Name ?? "未命名图纸");
                    TargetDocItem item = new TargetDocItem
                    {
                        DisplayText = "[已开] " + fn,
                        OpenDoc = openDoc
                    };
                    int idx = cmbTargetSource.Items.Add(item);
                    if (_opts.OpenTargetDoc == openDoc) preselect = idx;
                }

                if (!string.IsNullOrEmpty(_opts.ExternalDwgPath) && File.Exists(_opts.ExternalDwgPath))
                {
                    int idx = cmbTargetSource.Items.Add(new TargetDocItem
                    {
                        DisplayText = "[文件] " + Path.GetFileName(_opts.ExternalDwgPath),
                        DiskPath = _opts.ExternalDwgPath
                    });
                    if (preselect < 0 && _opts.OpenTargetDoc == null) preselect = idx;
                }

                cmbTargetSource.Items.Add(new TargetDocItem
                {
                    DisplayText = "📂 浏览选择磁盘 DWG...",
                    IsBrowseAction = true
                });

                if (preselect >= 0) cmbTargetSource.SelectedIndex = preselect;
                else if (cmbTargetSource.Items.Count > 1)
                {
                    // 默认优先选中第1个已打开的其他图纸标签
                    TargetDocItem first = cmbTargetSource.Items[0] as TargetDocItem;
                    if (first != null && first.OpenDoc != null)
                    {
                        cmbTargetSource.SelectedIndex = 0;
                        _opts.OpenTargetDoc = first.OpenDoc;
                    }
                    else
                    {
                        cmbTargetSource.SelectedIndex = cmbTargetSource.Items.Count - 1;
                    }
                }
                else
                {
                    cmbTargetSource.SelectedIndex = 0;
                }
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private void PopulateLayoutSelector()
        {
            _suppressUiEvents = true;
            try
            {
                cmbLayoutSelect.Items.Clear();
                cmbLayoutSelect.Items.Add("<自动同名布局>");
                if (_doc != null)
                {
                    List<string> curLayouts = DrawingCompareEngine.ListLayoutNames(_doc.Database);
                    foreach (string ly in curLayouts) cmbLayoutSelect.Items.Add(ly);
                }

                if (!string.IsNullOrEmpty(_opts.TargetLayoutName))
                {
                    int idx = cmbLayoutSelect.FindStringExact(_opts.TargetLayoutName);
                    cmbLayoutSelect.SelectedIndex = idx >= 0 ? idx : 0;
                }
                else
                {
                    cmbLayoutSelect.SelectedIndex = 0;
                }
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private void SyncControlsFromOptions()
        {
            _suppressUiEvents = true;
            try
            {
                cmbScope.SelectedIndex = (int)_opts.ScopeMode;
                bool isSame = _opts.ScopeMode == CompareScopeMode.SameDrawingRegion;
                bool isLayout = _opts.ScopeMode == CompareScopeMode.LayoutPaperSpace ||
                                _opts.ScopeMode == CompareScopeMode.LayoutMergedWithViewports;

                cmbTargetSource.Enabled = !isSame;
                btnPickTarget.Text = isSame ? "框选两区" : "浏览DWG";
                cmbLayoutSelect.Visible = isLayout;
                btnLocalRegion.Visible = _opts.ScopeMode == CompareScopeMode.ModelSpace;

                if (isSame)
                {
                    btnSwapRole.Text = _opts.ExternalOrFirstIsOld ? "区1=旧/区2=新" : "区2=旧/区1=新";
                }
                else
                {
                    btnSwapRole.Text = _opts.ExternalOrFirstIsOld ? "外=旧/当=新" : "当=旧/外=新";
                }
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private void UpdateVisualControlState()
        {
            _suppressUiEvents = true;
            try
            {
                WinColor cOld, cNew, cCross, cVp;
                GetWinColorsForScheme(_colorScheme, out cOld, out cNew, out cCross, out cVp);

                if (_result == null)
                {
                    chkShowOld.Text = "● 旧(0)";
                    chkShowNew.Text = "● 新(0)";
                    chkShowCross.Text = "● 异层(0)";
                    chkShowRefUnderlay.Text = "● 参照捕捉";
                    chkShowClouds.Text = "☁ 云线(0)";
                    lblClusterNav.Text = "0/0";
                }
                else
                {
                    int clCnt = _result.Clusters != null ? _result.Clusters.Count : 0;

                    chkShowOld.Text = string.Format("● 旧({0})", FormatCompactCount(_result.OldDiffDisplayCount));
                    chkShowNew.Text = string.Format("● 新({0})", FormatCompactCount(_result.NewDiffDisplayCount));
                    chkShowCross.Text = string.Format("● 异层({0})", FormatCompactCount(_result.CrossDiffDisplayCount));
                    chkShowRefUnderlay.Text = !string.IsNullOrEmpty(_result.RefUnderlayPath) ? "● 参照可捕" : "● 局部参照";
                    chkShowClouds.Text = string.Format("☁ 云线({0})", clCnt);

                    if (clCnt > 0)
                    {
                        if (_currentClusterIdx < 0 || _currentClusterIdx >= clCnt) _currentClusterIdx = 0;
                        lblClusterNav.Text = string.Format("{0}/{1}", _currentClusterIdx + 1, clCnt);
                    }
                    else
                    {
                        _currentClusterIdx = -1;
                        lblClusterNav.Text = "0/0";
                    }

                    int pct = (int)Math.Round(_result.MatchRate * 100.0);
                    string alignTag = _result.AutoAlignedApplied
                        ? (" | " + _result.AlignmentNote)
                        : (_opts.HasCustomAlignment ? " | 已手动对齐" : "");
                    string clipTag = _result.ClippedToOverlapApplied ? " | 已收敛单层重叠区" : "";
                    string srcHead = !string.IsNullOrEmpty(_result.SourceSummaryText)
                        ? _result.SourceSummaryText
                        : (_result.ExecutedScope == CompareScopeMode.LayoutMergedWithViewports
                            ? "布局+视口(" + _result.ExecutedLayoutName + ")"
                            : (_result.ExecutedScope == CompareScopeMode.LayoutPaperSpace ? "布局纸面(" + _result.ExecutedLayoutName + ")" : "模型"));

                    lblStatusInfo.Text = string.Format("{0} | 匹配{1}% · 差异{2}处{3}{4}",
                        srcHead, pct, _result.Items.Count, alignTag, clipTag);
                    lblStatusInfo.ForeColor = pct < 12 && _result.Items.Count > 0
                        ? WinColor.FromArgb(251, 191, 36)
                        : WinColor.FromArgb(148, 163, 184);

                    if (_result.QuantitySummaries != null && _result.QuantitySummaries.Count > 0)
                    {
                        List<string> snippets = new List<string>();
                        for (int i = 0; i < Math.Min(3, _result.QuantitySummaries.Count); i++)
                        {
                            BlockQuantitySummary q = _result.QuantitySummaries[i];
                            if (q.Category == "图块数量")
                            {
                                snippets.Add(string.Format("{0}:{1}{2}", q.Name, q.DeltaCount >= 0 ? "+" : "", q.DeltaCount));
                            }
                            else
                            {
                                snippets.Add(string.Format("{0}:{1}{2:0.#}m", q.Name, q.DeltaLengthM >= 0 ? "+" : "", q.DeltaLengthM));
                            }
                        }
                        lblBomQuickTip.Text = "📦 " + string.Join(" | ", snippets.ToArray());
                    }
                    else
                    {
                        lblBomQuickTip.Text = "";
                    }
                }

                UpdateTogglePillVisual(chkShowOld, cOld);
                UpdateTogglePillVisual(chkShowNew, cNew);
                UpdateTogglePillVisual(chkShowCross, cCross);
                UpdateTogglePillVisual(chkShowRefUnderlay, cVp);
                UpdateTogglePillVisual(chkShowClouds, WinColor.FromArgb(56, 189, 248));
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private static string FormatCompactCount(int n)
        {
            if (n >= 10000) return (n / 1000.0).ToString("0.0") + "k";
            return n.ToString();
        }

        private static void GetWinColorsForScheme(
            CompareColorScheme scheme, out WinColor cOld, out WinColor cNew, out WinColor cCross, out WinColor cVp)
        {
            if (scheme == CompareColorScheme.YellowOldBlueNew)
            {
                cOld = WinColor.FromArgb(250, 204, 21);
                cNew = WinColor.FromArgb(96, 165, 250);
                cCross = WinColor.FromArgb(232, 121, 249);
                cVp = WinColor.FromArgb(74, 222, 128);
            }
            else if (scheme == CompareColorScheme.RedOldCyanNew)
            {
                cOld = WinColor.FromArgb(248, 113, 113);
                cNew = WinColor.FromArgb(34, 211, 238);
                cCross = WinColor.FromArgb(250, 204, 21);
                cVp = WinColor.FromArgb(232, 121, 249);
            }
            else
            {
                cOld = WinColor.FromArgb(248, 113, 113);
                cNew = WinColor.FromArgb(74, 222, 128);
                cCross = WinColor.FromArgb(250, 204, 21);
                cVp = WinColor.FromArgb(56, 189, 248);
            }
        }

        private void ResetSessionUiAfterRestore()
        {
            _session = null;
            _result = null;
            _currentClusterIdx = -1;
            _visibleRows.Clear();
            dgvDiffs.Rows.Clear();
            dgvQuantity.Rows.Clear();
            _suppressUiEvents = true;
            chkShowClouds.Checked = false;
            _suppressUiEvents = false;
            lblStatusInfo.Text = "已退出对比模式，原图显示 100% 恢复。";
            lblBomQuickTip.Text = "";
            UpdateVisualControlState();
        }

        // =====================================================================
        // CAD 交互安全封装
        // =====================================================================
        private T RunCadInteraction<T>(Func<Editor, T> action)
        {
            this.Visible = false;
            try
            {
                if (AcadApp.MainWindow != null) SetForegroundWindow(AcadApp.MainWindow.Handle);
                Autodesk.AutoCAD.Internal.Utils.SetFocusToDwgView();
                return action(_doc.Editor);
            }
            finally
            {
                this.Visible = true;
                this.Activate();
            }
        }

        private Extents3d? PickWindowBoxOnCanvas(Editor ed, string p1Text, string p2Text)
        {
            PromptPointResult p1 = ed.GetPoint("\n" + p1Text);
            if (p1.Status != PromptStatus.OK) return null;
            PromptCornerOptions co = new PromptCornerOptions("\n" + p2Text, p1.Value);
            PromptPointResult p2 = ed.GetCorner(co);
            if (p2.Status != PromptStatus.OK) return null;
            return new Extents3d(
                new Point3d(Math.Min(p1.Value.X, p2.Value.X), Math.Min(p1.Value.Y, p2.Value.Y), 0),
                new Point3d(Math.Max(p1.Value.X, p2.Value.X), Math.Max(p1.Value.Y, p2.Value.Y), 0));
        }

        // =====================================================================
        // 主事件处理
        // =====================================================================
        private void OnScopeChanged(object sender, EventArgs e)
        {
            if (_suppressUiEvents) return;
            _opts.ScopeMode = (CompareScopeMode)cmbScope.SelectedIndex;
            _opts.SourceMode = _opts.ScopeMode == CompareScopeMode.SameDrawingRegion
                ? CompareSourceMode.SameDrawingRegion
                : CompareSourceMode.CrossDrawing;
            SyncControlsFromOptions();
            if (_result != null && _opts.ScopeMode != CompareScopeMode.SameDrawingRegion)
            {
                ExecuteAndApplyVisualOverlay();
            }
        }

        private void OnTargetSourceComboChanged(object sender, EventArgs e)
        {
            if (_suppressUiEvents) return;
            TargetDocItem item = cmbTargetSource.SelectedItem as TargetDocItem;
            if (item == null) return;
            if (item.IsBrowseAction)
            {
                BrowseExternalDwgFile();
                return;
            }
            _opts.OpenTargetDoc = item.OpenDoc;
            if (!string.IsNullOrEmpty(item.DiskPath)) _opts.ExternalDwgPath = item.DiskPath;
            ExecuteAndApplyVisualOverlay();
        }

        private void OnLayoutSelectChanged(object sender, EventArgs e)
        {
            if (_suppressUiEvents) return;
            string sel = cmbLayoutSelect.SelectedItem as string;
            _opts.TargetLayoutName = (string.IsNullOrEmpty(sel) || sel.StartsWith("<")) ? "" : sel;
            if (_result != null) ExecuteAndApplyVisualOverlay();
        }

        private void OnPickTargetClick(object sender, EventArgs e)
        {
            if (_opts.ScopeMode == CompareScopeMode.SameDrawingRegion)
            {
                bool ok = RunCadInteraction(delegate(Editor ed)
                {
                    Extents3d? r1 = PickWindowBoxOnCanvas(ed, "请框选「区域 1 (旧版)」第 1 角点:", "请点选「区域 1」对角点:");
                    if (!r1.HasValue) return false;
                    Extents3d? r2 = PickWindowBoxOnCanvas(ed, "请框选「区域 2 (新版)」第 1 角点:", "请点选「区域 2」对角点:");
                    if (!r2.HasValue) return false;
                    _opts.RegionBoundsA = r1;
                    _opts.RegionBoundsB = r2;
                    return true;
                });
                if (ok) ExecuteAndApplyVisualOverlay();
            }
            else
            {
                BrowseExternalDwgFile();
            }
        }

        private void BrowseExternalDwgFile()
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "选择对比的 DWG 图纸";
                ofd.Filter = "AutoCAD 图纸 (*.dwg)|*.dwg";
                if (!string.IsNullOrEmpty(_opts.ExternalDwgPath))
                {
                    try { ofd.InitialDirectory = Path.GetDirectoryName(_opts.ExternalDwgPath); } catch { }
                }
                else if (_doc != null && !string.IsNullOrEmpty(_doc.Name))
                {
                    try { ofd.InitialDirectory = Path.GetDirectoryName(_doc.Name); } catch { }
                }
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    _opts.OpenTargetDoc = null;
                    _opts.ExternalDwgPath = ofd.FileName;
                    PopulateOpenTargetCombo();
                    ExecuteAndApplyVisualOverlay();
                }
            }
        }

        private void OnLocalRegionClick(object sender, EventArgs e)
        {
            if (_opts.UseLocalRegion)
            {
                _opts.UseLocalRegion = false;
                _opts.RegionBoundsA = null;
                btnLocalRegion.BackColor = WinColor.FromArgb(42, 52, 68);
                btnLocalRegion.Text = "⬚ 选范围";
                if (_result != null) ExecuteAndApplyVisualOverlay();
                return;
            }

            Extents3d? box = RunCadInteraction(delegate(Editor ed)
            {
                return PickWindowBoxOnCanvas(ed, "请框选要单独对比的平面图/区域第 1 角点:", "请点选对角点:");
            });

            if (box.HasValue)
            {
                _opts.UseLocalRegion = true;
                _opts.RegionBoundsA = box;
                btnLocalRegion.BackColor = WinColor.FromArgb(37, 99, 235);
                btnLocalRegion.Text = "⬚ 局部中✖";
                if (_opts.OpenTargetDoc != null || !string.IsNullOrEmpty(_opts.ExternalDwgPath))
                {
                    ExecuteAndApplyVisualOverlay();
                }
            }
        }

        private void OnTwoPointAlignClick(object sender, EventArgs e)
        {
            bool aligned = RunCadInteraction(delegate(Editor ed)
            {
                PromptPointResult o1 = ed.GetPoint("\n[手动对齐 1/2] 请在旧图/原位置点选参照基准点:");
                if (o1.Status != PromptStatus.OK) return false;
                PromptPointOptions n1Opt = new PromptPointOptions("\n[手动对齐 2/2] 请在当前图对应目标点点击确认:");
                n1Opt.UseBasePoint = true;
                n1Opt.BasePoint = o1.Value;
                PromptPointResult n1 = ed.GetPoint(n1Opt);
                if (n1.Status != PromptStatus.OK) return false;

                _opts.AlignOldToNew = Matrix3d.Displacement(n1.Value - o1.Value);
                _opts.HasCustomAlignment = true;
                return true;
            });

            if (aligned)
            {
                btnAlign.BackColor = WinColor.FromArgb(37, 99, 235);
                if (_opts.OpenTargetDoc != null || !string.IsNullOrEmpty(_opts.ExternalDwgPath))
                {
                    ExecuteAndApplyVisualOverlay();
                }
            }
        }

        private void OnSwapRoleClick(object sender, EventArgs e)
        {
            _opts.ExternalOrFirstIsOld = !_opts.ExternalOrFirstIsOld;
            SyncControlsFromOptions();
            if (_result != null) ExecuteAndApplyVisualOverlay();
        }

        private void ExecuteAndApplyVisualOverlay()
        {
            Document curActive = AcadApp.DocumentManager.MdiActiveDocument;
            if (curActive != null && curActive != _doc)
            {
                if (_session != null && _session.IsActive)
                {
                    DrawingCompareEngine.RestoreVisualOverlay(_session, false);
                }
                _doc = curActive;
                PopulateOpenTargetCombo();
                PopulateLayoutSelector();
            }
            if (_doc == null) return;

            _opts.Tolerance = (double)numTol.Value;
            _opts.ClusterDistance = (double)numClusterDist.Value;
            _opts.IncludeXrefs = chkIncludeXrefs.Checked;
            _opts.DetectCrossLayerDiff = chkDetectCrossLayer.Checked;
            _opts.OnlyCompareVisibleLayers = chkOnlyVisible.Checked;
            _opts.AutoAlignIfLowMatch = chkAutoAlign.Checked;
            _opts.ClipLargerToOverlap = chkClipOverlap.Checked;
            _opts.IgnoreHatch = chkIgnoreHatch.Checked;
            _opts.ExplodeBlocksAndTArch = chkExplodeBlocks.Checked;

            lblStatusInfo.Text = "正在挂载锁定Xref参照、同步各自视口冻结状态并比对可见图元...";
            lblStatusInfo.ForeColor = WinColor.FromArgb(251, 191, 36);
            lblStatusInfo.Refresh();

            Cursor prev = this.Cursor;
            this.Cursor = Cursors.WaitCursor;
            try
            {
                _result = DrawingCompareEngine.ExecuteCompare(_doc, _opts);
                if (!string.IsNullOrEmpty(_result.ErrorMessage))
                {
                    MessageBox.Show(this, _result.ErrorMessage, "XY 图纸对比", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    lblStatusInfo.Text = _result.ErrorMessage;
                    return;
                }

                _session = DrawingCompareEngine.ApplyVisualOverlay(
                    _doc, _result, _bgDimMode, _colorScheme,
                    chkShowOld.Checked, chkShowNew.Checked, chkShowCross.Checked, chkShowRefUnderlay.Checked);

                if (chkShowClouds.Checked && _result.Clusters.Count > 0)
                {
                    DrawingCompareEngine.GenerateOverlayClouds(_doc, _session, _result.Clusters, chkWithCloudTags.Checked);
                }
                else if (_session != null)
                {
                    DrawingCompareEngine.ClearSessionClouds(_doc, _session);
                }

                _currentClusterIdx = _result.Clusters.Count > 0 ? 0 : -1;
                UpdateVisualControlState();
                _gridNeedsRefresh = true;
                if (_drawerExpanded) RefreshDrawerGrids();

                if (_opts.UseLocalRegion && _opts.RegionBoundsA.HasValue)
                {
                    DrawingCompareEngine.ZoomToBounds(_doc, _opts.RegionBoundsA.Value);
                }
                else if (_opts.ScopeMode == CompareScopeMode.SameDrawingRegion && _result.Clusters.Count > 0)
                {
                    DrawingCompareEngine.ZoomToBounds(_doc, _result.Clusters[0].Bounds);
                }
            }
            finally
            {
                this.Cursor = prev;
            }
        }

        // =====================================================================
        // 可视化开关 / 配色 / 拾取参照拷贝
        // =====================================================================
        private void OnChannelToggleChanged(object sender, EventArgs e)
        {
            UpdateVisualControlState();
            if (_suppressUiEvents || _session == null) return;

            _session.ShowOld = chkShowOld.Checked;
            _session.ShowNew = chkShowNew.Checked;
            _session.ShowCrossLayer = chkShowCross.Checked;
            _session.ShowReferenceUnderlay = chkShowRefUnderlay.Checked;
            CompareVisualOverruleService.Instance.UpdateDisplayStates(_doc, _session);
        }

        private void OnCycleBgModeClick(object sender, EventArgs e)
        {
            int next = ((int)_bgDimMode + 1) % 4;
            _bgDimMode = (BackgroundDimMode)next;
            switch (_bgDimMode)
            {
                case BackgroundDimMode.DimGray: btnBgMode.Text = "◐ 暗灰底"; break;
                case BackgroundDimMode.DeepGray: btnBgMode.Text = "🌑 极暗底"; break;
                case BackgroundDimMode.HiddenBg: btnBgMode.Text = "⬛ 隐底图"; break;
                default: btnBgMode.Text = "🎨 原彩底"; break;
            }
            if (_session != null)
            {
                _session.BgDimMode = _bgDimMode;
                CompareVisualOverruleService.Instance.UpdateDisplayStates(_doc, _session);
            }
        }

        private void OnCycleColorSchemeClick(object sender, EventArgs e)
        {
            int next = ((int)_colorScheme + 1) % 3;
            _colorScheme = (CompareColorScheme)next;
            switch (_colorScheme)
            {
                case CompareColorScheme.YellowOldBlueNew: btnColorScheme.Text = "🎨 黄/蓝"; break;
                case CompareColorScheme.RedOldCyanNew: btnColorScheme.Text = "🎨 红/青"; break;
                default: btnColorScheme.Text = "🎨 红/绿"; break;
            }
            UpdateVisualControlState();
            if (_session != null)
            {
                _session.ColorScheme = _colorScheme;
                CompareVisualOverruleService.Instance.UpdateDisplayStates(_doc, _session);
            }
        }

        private void OnPickCopyFromRefClick(object sender, EventArgs e)
        {
            if (_session == null || !_session.IsActive || _session.MountedXrefRefId.IsNull)
            {
                MessageBox.Show(this, "请先执行跨图对比（挂载对比图参照）后再使用「拾取参照拷贝」。", "XY 图纸对比", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int copied = RunCadInteraction(delegate(Editor ed)
            {
                return DrawingCompareEngine.PickAndCopyFromReferenceLoop(_doc, _session);
            });

            if (copied > 0)
            {
                lblStatusInfo.Text = string.Format("✔ 已从对比图参照直接拷贝 {0} 项对象到当前图纸真实图层（可直接编辑，或点▶刷新对比）。", copied);
                lblStatusInfo.ForeColor = WinColor.FromArgb(74, 222, 128);
            }
        }

        private void OnCloudsToggleChanged(object sender, EventArgs e)
        {
            UpdateTogglePillVisual(chkShowClouds, WinColor.FromArgb(56, 189, 248));
            if (_suppressUiEvents || _doc == null || _result == null) return;
            if (chkShowClouds.Checked)
            {
                DrawingCompareEngine.GenerateOverlayClouds(_doc, _session, _result.Clusters, chkWithCloudTags.Checked);
            }
            else
            {
                DrawingCompareEngine.ClearSessionClouds(_doc, _session);
            }
        }

        private void UpdateTogglePillVisual(CheckBox cb, WinColor accent)
        {
            cb.BackColor = cb.Checked ? WinColor.FromArgb(40, 48, 64) : WinColor.FromArgb(24, 28, 36);
            cb.FlatAppearance.BorderColor = cb.Checked ? accent : WinColor.FromArgb(55, 65, 81);
            cb.ForeColor = cb.Checked ? accent : WinColor.FromArgb(100, 116, 139);
        }

        private void NavigateCluster(int step)
        {
            if (_result == null || _result.Clusters == null || _result.Clusters.Count == 0 || _doc == null) return;
            int cnt = _result.Clusters.Count;
            _currentClusterIdx = _currentClusterIdx < 0 ? 0 : (_currentClusterIdx + step + cnt) % cnt;

            DiffCluster cl = _result.Clusters[_currentClusterIdx];
            lblClusterNav.Text = string.Format("{0}/{1}", _currentClusterIdx + 1, cnt);
            lblStatusInfo.Text = cl.SummaryText ?? "";
            DrawingCompareEngine.ZoomToBounds(_doc, cl.Bounds);
        }

        // =====================================================================
        // 底部抽屉明细 & 工程量净增减统计
        // =====================================================================
        private void OnFilterBtnClick(object sender, EventArgs e)
        {
            Button clicked = (Button)sender;
            _activeKindFilter = (int)clicked.Tag;
            foreach (Button b in _filterBtns)
            {
                b.BackColor = (b == clicked) ? WinColor.FromArgb(37, 99, 235) : WinColor.FromArgb(45, 54, 68);
            }
            RefreshDrawerGrids();
        }

        private void RefreshDrawerGrids()
        {
            _gridNeedsRefresh = false;

            if (_activeKindFilter == -2)
            {
                dgvDiffs.Visible = false;
                dgvQuantity.Visible = true;
                PopulateQuantityGrid();
                return;
            }

            dgvQuantity.Visible = false;
            dgvDiffs.Visible = true;
            _visibleRows.Clear();
            dgvDiffs.Rows.Clear();

            if (_result == null || _result.Items == null)
            {
                lblDrawerStats.Text = "暂无差异明细";
                return;
            }

            string kw = (txtSearch.Text ?? "").Trim();
            const int MAX_ROWS = 2000;
            int matchedTotal = 0;

            dgvDiffs.SuspendLayout();
            try
            {
                foreach (CompareDiffItem it in _result.Items)
                {
                    if (_activeKindFilter >= 0 && (int)it.Kind != _activeKindFilter) continue;
                    if (!string.IsNullOrEmpty(kw))
                    {
                        bool hit = (it.Summary != null && it.Summary.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                   (it.Layer != null && it.Layer.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                   (it.OldLayer != null && it.OldLayer.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                   (it.OldContent != null && it.OldContent.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                   (it.NewContent != null && it.NewContent.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (!hit) continue;
                    }

                    matchedTotal++;
                    if (_visibleRows.Count >= MAX_ROWS) continue;

                    _visibleRows.Add(it);
                    string layerPair = string.IsNullOrEmpty(it.OldLayer)
                        ? (it.NewLayer ?? it.Layer)
                        : (string.IsNullOrEmpty(it.NewLayer) || string.Equals(it.OldLayer, it.NewLayer, StringComparison.OrdinalIgnoreCase)
                            ? it.OldLayer
                            : it.OldLayer + " → " + it.NewLayer);

                    int rowIdx = dgvDiffs.Rows.Add(
                        it.Selected,
                        it.Index,
                        "△" + it.ClusterId,
                        it.GetKindDisplayName(),
                        it.EntityType,
                        layerPair,
                        it.Summary);

                    WinColor kc = WinColor.FromArgb(250, 204, 21);
                    if (it.Kind == DiffKind.Added) kc = WinColor.FromArgb(74, 222, 128);
                    else if (it.Kind == DiffKind.Removed) kc = WinColor.FromArgb(248, 113, 113);
                    else if (it.Kind == DiffKind.TextChanged) kc = WinColor.FromArgb(147, 197, 253);
                    else if (it.Kind == DiffKind.ViewportVisibilityChanged) kc = WinColor.FromArgb(56, 189, 248);
                    dgvDiffs.Rows[rowIdx].Cells[3].Style.ForeColor = kc;
                }
            }
            finally
            {
                dgvDiffs.ResumeLayout();
            }

            lblDrawerStats.Text = matchedTotal > MAX_ROWS
                ? string.Format("前 {0}/{1} 项 (可用上方类型过滤/搜索)", MAX_ROWS, matchedTotal)
                : string.Format("共 {0} 项差异 · 聚为 {1} 个云线区", matchedTotal, _result.Clusters.Count);
        }

        private void PopulateQuantityGrid()
        {
            dgvQuantity.Rows.Clear();
            if (_result == null || _result.QuantitySummaries == null)
            {
                lblDrawerStats.Text = "暂无工程量统计";
                return;
            }

            string kw = (txtSearch.Text ?? "").Trim();
            int shown = 0;
            foreach (BlockQuantitySummary q in _result.QuantitySummaries)
            {
                if (!string.IsNullOrEmpty(kw) && q.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown++;
                string oldS = q.Category == "图块数量" ? q.OldCount.ToString() : q.OldLengthM.ToString("0.00") + " m";
                string newS = q.Category == "图块数量" ? q.NewCount.ToString() : q.NewLengthM.ToString("0.00") + " m";
                string deltaS = q.Category == "图块数量"
                    ? string.Format("{0}{1} 个", q.DeltaCount >= 0 ? "+" : "", q.DeltaCount)
                    : string.Format("{0}{1:0.00} m", q.DeltaLengthM >= 0 ? "+" : "", q.DeltaLengthM);

                int r = dgvQuantity.Rows.Add(q.Category, q.Name, oldS, newS, deltaS);
                bool pos = q.Category == "图块数量" ? q.DeltaCount >= 0 : q.DeltaLengthM >= 0;
                dgvQuantity.Rows[r].Cells[4].Style.ForeColor = pos
                    ? WinColor.FromArgb(74, 222, 128)
                    : WinColor.FromArgb(248, 113, 113);
            }
            lblDrawerStats.Text = string.Format("工程量增减变动 {0} 项 (按变化幅度排序)", shown);
        }

        private void OnGridCellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visibleRows.Count) return;
            CompareDiffItem item = _visibleRows[e.RowIndex];
            lblStatusInfo.Text = string.Format("📍 #{0} [{1}] {2}", item.Index, item.GetKindDisplayName(), item.Summary);
        }

        private void OnGridCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visibleRows.Count || _doc == null) return;
            CompareDiffItem item = _visibleRows[e.RowIndex];
            DrawingCompareEngine.ZoomToBounds(_doc, item.Bounds);
        }

        private void OnGridCellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (e.ColumnIndex == 0 && e.RowIndex >= 0 && e.RowIndex < _visibleRows.Count)
            {
                object val = dgvDiffs.Rows[e.RowIndex].Cells[0].Value;
                _visibleRows[e.RowIndex].Selected = val is bool && (bool)val;
            }
        }

        private void SetAllVisibleSelection(bool selected)
        {
            for (int i = 0; i < _visibleRows.Count; i++)
            {
                _visibleRows[i].Selected = selected;
                if (i < dgvDiffs.Rows.Count) dgvDiffs.Rows[i].Cells[0].Value = selected;
            }
        }

        private void OnSyncNewToOldClick(object sender, EventArgs e)
        {
            if (_result == null || _doc == null) return;
            DialogResult dr = MessageBox.Show(this,
                "是否将当前勾选的新版差异增量同步至当前图纸？\n\n" +
                "[是] = 同步新版新增并删除已移除旧图元\n" +
                "[否] = 同步新版并将旧图元归档至「XY_对比_旧图归档」图层\n" +
                "[取消] = 不修改图纸",
                "以新替旧增量同步",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (dr == DialogResult.Cancel) return;

            int synced = DrawingCompareEngine.SyncSelectedDiffsToCurrentDrawing(_doc, _opts, _result.Items, dr == DialogResult.No);
            MessageBox.Show(this, string.Format("已完成 {0} 处图元同步。", synced), "XY 图纸对比", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnInsertCadTableClick(object sender, EventArgs e)
        {
            if (_result == null || _doc == null) return;
            PromptPointResult ptRes = RunCadInteraction(delegate(Editor ed)
            {
                return ed.GetPoint("\n请点选图纸变更对照表左上角插入点:");
            });
            if (ptRes.Status != PromptStatus.OK) return;

            int inserted = DrawingCompareEngine.InsertCadDiffTable(_doc, ptRes.Value, _result, 250.0);
            MessageBox.Show(this, string.Format("已插入 {0} 行变更对照表。", inserted), "XY 图纸对比", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnExportCsvClick(object sender, EventArgs e)
        {
            if (_result == null) return;
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "导出差异报告";
                sfd.Filter = "CSV 表格 (*.csv)|*.csv";
                sfd.FileName = "XY图纸差异报告_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv";
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    DrawingCompareEngine.ExportCsvReport(sfd.FileName, _result);
                    MessageBox.Show(this, "已导出报告:\n" + sfd.FileName, "XY 图纸对比", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        // =====================================================================
        // 无损退出对比
        // =====================================================================
        private void CloseWithRestoreConfirm()
        {
            bool keepClouds = false;
            if (_session != null && _session.IsActive && _session.PersistedCloudIds.Count > 0)
            {
                DialogResult dr = MessageBox.Show(this,
                    "是否保留已生成的「XY_对比_云线」？\n\n[是] = 恢复正常视效并保留正式云线\n[否] = 恢复原图并清除所有云线\n[取消] = 继续对比",
                    "退出图纸对比模式",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);
                if (dr == DialogResult.Cancel) return;
                keepClouds = (dr == DialogResult.Yes);
            }

            _isClosingCleanly = true;
            if (_session != null && _session.IsActive)
            {
                DrawingCompareEngine.RestoreVisualOverlay(_session, keepClouds);
            }
            this.Close();
        }

        private void OnFormClosingHandler(object sender, FormClosingEventArgs e)
        {
            if (!_isClosingCleanly && _session != null && _session.IsActive)
            {
                bool keepClouds = false;
                if (_session.PersistedCloudIds.Count > 0 && e.CloseReason == CloseReason.UserClosing)
                {
                    DialogResult dr = MessageBox.Show(this,
                        "是否保留已生成的「XY_对比_云线」？\n[是] 恢复正常并保留云线  /  [否] 全部清除恢复",
                        "退出图纸对比",
                        MessageBoxButtons.YesNoCancel,
                        MessageBoxIcon.Question);
                    if (dr == DialogResult.Cancel)
                    {
                        e.Cancel = true;
                        return;
                    }
                    keepClouds = (dr == DialogResult.Yes);
                }
                DrawingCompareEngine.RestoreVisualOverlay(_session, keepClouds);
            }
            else
            {
                CompareVisualOverruleService.Instance.DeactivateSession(true);
            }
        }
    }
}
