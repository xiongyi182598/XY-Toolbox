using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using XYToolbox.LinetypeScaleWorkbench.Models;
using XYToolbox.LinetypeScaleWorkbench.Services;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Font = System.Drawing.Font;

namespace XYToolbox.LinetypeScaleWorkbench.Views
{
    /// <summary>
    /// 虚线比例智能调节面板：
    /// 上半区：拾取样板线 -> 实时微调 -> 一键同步（全图同线型 / 框选同线型 / 框选全部虚线视觉折算）
    /// 下半区：当前空间虚线类型列表 -> 一键自适应（极密/适中/稀疏）或分别手动调比例
    /// </summary>
    public class LinetypeScaleDialog : Form
    {
        private readonly LinetypeScaleSettings _settings = new LinetypeScaleSettings();
        private SampleEntityInfo _sample;
        private List<LinetypeGroupInfo> _groups = new List<LinetypeGroupInfo>();
        private static Point? _lastLocation;
        private bool _syncingUi;

        // 顶部环境区
        private Label _lblEnvLtscale;
        private Button _btnTogglePslt;
        private Button _btnToggleMslt;
        private Button _btnRefreshAll;

        // 样板线区
        private Button _btnPickSample;
        private Label _lblSampleInfo;
        private TextBox _txtSampleScale;
        private Button _btnApplySampleScale;
        private Button _btnHalf2;
        private Button _btnDiv15;
        private Button _btnMul15;
        private Button _btnMul2;

        // 同步按钮区
        private Button _btnSyncAllSame;
        private Button _btnSyncBoxSame;
        private Button _btnSyncBoxAll;
        private CheckBox _chkVisualConvert;
        private CheckBox _chkPlinegen;
        private CheckBox _chkIncludeBlocks;

        // 列表与一键适配区
        private Button _btnFitDense;
        private Button _btnFitMedium;
        private Button _btnFitSparse;
        private Button _btnApplyGrid;
        private DataGridView _grid;
        private Label _lblStatus;

        private readonly ToolTip _toolTip = new ToolTip();

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        public LinetypeScaleDialog()
        {
            InitializeUi();
            RefreshAllFromActiveDoc();
        }

        private void InitializeUi()
        {
            Text = "虚线比例智能调节 (XXBL / 极速格式刷: XXGS)";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            StartPosition = _lastLocation.HasValue ? FormStartPosition.Manual : FormStartPosition.CenterScreen;
            if (_lastLocation.HasValue) Location = _lastLocation.Value;
            Size = new Size(560, 560);
            MinimumSize = new Size(520, 480);
            BackColor = Color.FromArgb(24, 28, 36);
            ForeColor = Color.FromArgb(228, 234, 244);
            Font = new Font("Microsoft YaHei UI", 8.8F);
            ShowInTaskbar = false;
            TopMost = true;

            FormClosing += delegate
            {
                _lastLocation = Location;
            };

            // 1. 顶部环境变量栏
            Panel pnlEnv = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Color.FromArgb(30, 36, 46),
                Padding = new Padding(10, 6, 10, 6)
            };

            _lblEnvLtscale = new Label
            {
                Text = "LTSCALE: 1.0",
                AutoSize = true,
                Location = new Point(10, 10),
                ForeColor = Color.FromArgb(165, 195, 230)
            };

            _btnTogglePslt = CreateMiniButton("PSLTSCALE: 1", new Point(145, 5), new Size(105, 25), Color.FromArgb(44, 62, 86));
            _btnTogglePslt.Click += delegate
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                LinetypeScaleService.ToggleEnvFlag(doc, true, false);
                RefreshEnvOnly();
                SetStatus("已切换 PSLTSCALE（图纸空间视口线型缩放）。", Color.FromArgb(145, 215, 255));
            };

            _btnToggleMslt = CreateMiniButton("MSLTSCALE: 1", new Point(256, 5), new Size(105, 25), Color.FromArgb(44, 62, 86));
            _btnToggleMslt.Click += delegate
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                LinetypeScaleService.ToggleEnvFlag(doc, false, true);
                RefreshEnvOnly();
                SetStatus("已切换 MSLTSCALE（模型空间注释比例缩放）。", Color.FromArgb(145, 215, 255));
            };

            _btnRefreshAll = CreateMiniButton("刷新图纸", new Point(445, 5), new Size(84, 25), Color.FromArgb(48, 76, 110));
            _btnRefreshAll.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnRefreshAll.Click += delegate { RefreshAllFromActiveDoc(); };

            pnlEnv.Controls.AddRange(new Control[] { _lblEnvLtscale, _btnTogglePslt, _btnToggleMslt, _btnRefreshAll });

            // 2. 样板线拾取与微调区
            GroupBox grpSample = new GroupBox
            {
                Text = "  ① 样板线拾取与实时微调（所见即所得）",
                Dock = DockStyle.Top,
                Height = 166,
                ForeColor = Color.FromArgb(135, 205, 250),
                Padding = new Padding(10)
            };

            _btnPickSample = CreateMiniButton("拾取样板线", new Point(12, 24), new Size(104, 28), Color.FromArgb(36, 108, 138));
            _btnPickSample.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Bold);
            _btnPickSample.Click += OnPickSampleClicked;

            _lblSampleInfo = new Label
            {
                Text = "尚未拾取样板线 — 请点击左侧按钮点选一根虚线",
                Location = new Point(124, 29),
                Size = new Size(400, 20),
                ForeColor = Color.FromArgb(200, 210, 224)
            };

            Label lblScaleTitle = new Label
            {
                Text = "当前比例:",
                Location = new Point(12, 64),
                AutoSize = true,
                ForeColor = Color.FromArgb(200, 210, 224)
            };

            _txtSampleScale = new TextBox
            {
                Location = new Point(78, 60),
                Size = new Size(88, 24),
                BackColor = Color.FromArgb(18, 22, 28),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            _txtSampleScale.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    ApplySampleInputScale();
                }
            };

            _btnApplySampleScale = CreateMiniButton("应用", new Point(172, 59), new Size(54, 25), Color.FromArgb(52, 82, 118));
            _btnApplySampleScale.Click += delegate { ApplySampleInputScale(); };

            _btnHalf2 = CreateMiniButton("÷2", new Point(238, 59), new Size(46, 25), Color.FromArgb(58, 66, 82));
            _btnDiv15 = CreateMiniButton("÷1.5", new Point(288, 59), new Size(50, 25), Color.FromArgb(58, 66, 82));
            _btnMul15 = CreateMiniButton("×1.5", new Point(342, 59), new Size(50, 25), Color.FromArgb(58, 66, 82));
            _btnMul2 = CreateMiniButton("×2", new Point(396, 59), new Size(46, 25), Color.FromArgb(58, 66, 82));

            _btnHalf2.Click += delegate { MultiplySampleScale(0.5); };
            _btnDiv15.Click += delegate { MultiplySampleScale(1.0 / 1.5); };
            _btnMul15.Click += delegate { MultiplySampleScale(1.5); };
            _btnMul2.Click += delegate { MultiplySampleScale(2.0); };

            _btnSyncAllSame = CreateMiniButton("同步全图同线型", new Point(12, 95), new Size(156, 30), Color.FromArgb(42, 96, 78));
            _btnSyncBoxSame = CreateMiniButton("框选同步(同线型)", new Point(176, 95), new Size(162, 30), Color.FromArgb(48, 86, 122));
            _btnSyncBoxAll = CreateMiniButton("框选同步(所有虚线)", new Point(346, 95), new Size(176, 30), Color.FromArgb(88, 72, 124));

            _btnSyncAllSame.Click += delegate { ExecuteSyncFromSample(LinetypeSyncMode.AllSameLinetypeInSpace); };
            _btnSyncBoxSame.Click += delegate { ExecuteSyncFromSample(LinetypeSyncMode.SelectionSameLinetype); };
            _btnSyncBoxAll.Click += delegate { ExecuteSyncFromSample(LinetypeSyncMode.SelectionAllDashed); };

            _chkVisualConvert = new CheckBox
            {
                Text = "跨线型按视觉疏密自动折算",
                Checked = _settings.VisualConvertCrossLinetype,
                Location = new Point(14, 134),
                AutoSize = true,
                ForeColor = Color.FromArgb(190, 210, 232)
            };
            _chkVisualConvert.CheckedChanged += delegate
            {
                if (!_syncingUi) _settings.VisualConvertCrossLinetype = _chkVisualConvert.Checked;
            };

            _chkPlinegen = new CheckBox
            {
                Text = "开启多段线连续生成 (Plinegen)",
                Checked = _settings.EnablePlinegen,
                Location = new Point(214, 134),
                AutoSize = true,
                ForeColor = Color.FromArgb(190, 210, 232)
            };
            _chkPlinegen.CheckedChanged += delegate
            {
                if (!_syncingUi) _settings.EnablePlinegen = _chkPlinegen.Checked;
            };

            _chkIncludeBlocks = new CheckBox
            {
                Text = "穿透块内",
                Checked = _settings.IncludeBlockDefinitions,
                Location = new Point(430, 134),
                AutoSize = true,
                ForeColor = Color.FromArgb(224, 195, 145)
            };
            _chkIncludeBlocks.CheckedChanged += delegate
            {
                if (!_syncingUi) _settings.IncludeBlockDefinitions = _chkIncludeBlocks.Checked;
            };

            _toolTip.SetToolTip(_btnSyncBoxAll, "框选范围内所有非实线虚线都会同步；开启“视觉折算”后，不同节距的线型（如英制0.5和公制12.7）也会统一到相同的视觉疏密。");
            _toolTip.SetToolTip(_chkPlinegen, "防止顶点密集的多段线因未开启线型生成而显示成实线。");

            grpSample.Controls.AddRange(new Control[]
            {
                _btnPickSample, _lblSampleInfo,
                lblScaleTitle, _txtSampleScale, _btnApplySampleScale,
                _btnHalf2, _btnDiv15, _btnMul15, _btnMul2,
                _btnSyncAllSame, _btnSyncBoxSame, _btnSyncBoxAll,
                _chkVisualConvert, _chkPlinegen, _chkIncludeBlocks
            });

            // 3. 列表与一键适配区
            Panel pnlGridHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 42,
                BackColor = Color.FromArgb(28, 33, 42),
                Padding = new Padding(10, 7, 10, 7)
            };

            Label lblListTitle = new Label
            {
                Text = "② 当前空间虚线清单（双击行高亮图元）：",
                Location = new Point(10, 12),
                AutoSize = true,
                ForeColor = Color.FromArgb(135, 205, 250)
            };

            _btnFitDense = CreateMiniButton("极密", new Point(256, 8), new Size(52, 26), Color.FromArgb(50, 68, 90));
            _btnFitMedium = CreateMiniButton("一键适中", new Point(312, 8), new Size(76, 26), Color.FromArgb(36, 108, 92));
            _btnFitSparse = CreateMiniButton("稀疏", new Point(392, 8), new Size(52, 26), Color.FromArgb(50, 68, 90));
            _btnApplyGrid = CreateMiniButton("应用列表比例", new Point(448, 8), new Size(92, 26), Color.FromArgb(52, 86, 132));

            _btnFitDense.Click += delegate { RunAutoFit(0.01); };
            _btnFitMedium.Click += delegate { RunAutoFit(0.02); };
            _btnFitSparse.Click += delegate { RunAutoFit(0.04); };
            _btnApplyGrid.Click += delegate { ApplyGridScales(); };

            pnlGridHeader.Controls.AddRange(new Control[]
            {
                lblListTitle, _btnFitDense, _btnFitMedium, _btnFitSparse, _btnApplyGrid
            });

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                BackgroundColor = Color.FromArgb(20, 24, 30),
                GridColor = Color.FromArgb(46, 54, 68),
                BorderStyle = BorderStyle.None,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                EnableHeadersVisualStyles = false
            };

            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(34, 41, 54);
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(215, 228, 245);
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Bold);
            _grid.DefaultCellStyle.BackColor = Color.FromArgb(24, 28, 36);
            _grid.DefaultCellStyle.ForeColor = Color.FromArgb(228, 234, 244);
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(44, 72, 108);
            _grid.DefaultCellStyle.SelectionForeColor = Color.White;

            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColName", HeaderText = "线型名称", ReadOnly = true, FillWeight = 30 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColPattern", HeaderText = "原始节距", ReadOnly = true, FillWeight = 16 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColCount", HeaderText = "数量", ReadOnly = true, FillWeight = 12 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColCurrent", HeaderText = "当前比例", ReadOnly = true, FillWeight = 22 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColTarget", HeaderText = "目标比例(可改)", ReadOnly = false, FillWeight = 20 });

            _grid.CellDoubleClick += OnGridCellDoubleClick;

            // 4. 底部状态栏
            Panel pnlBottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 28,
                BackColor = Color.FromArgb(20, 23, 30),
                Padding = new Padding(10, 5, 10, 4)
            };
            _lblStatus = new Label
            {
                Dock = DockStyle.Fill,
                Text = "就绪：可拾取样板线同步，或直接点击“一键适中”按当前视图适配全图虚线。",
                ForeColor = Color.FromArgb(150, 195, 235),
                TextAlign = ContentAlignment.MiddleLeft
            };
            pnlBottom.Controls.Add(_lblStatus);

            // 注意 Dock 顺序：Fill 最后加，或先加 Fill 再调整顺序
            Controls.Add(_grid);
            Controls.Add(pnlGridHeader);
            Controls.Add(grpSample);
            Controls.Add(pnlEnv);
            Controls.Add(pnlBottom);
        }

        private Button CreateMiniButton(string text, Point loc, Size size, Color bgColor)
        {
            Button btn = new Button
            {
                Text = text,
                Location = loc,
                Size = size,
                FlatStyle = FlatStyle.Flat,
                BackColor = bgColor,
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(72, 88, 112);
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }

        public void RefreshAllFromActiveDoc()
        {
            RefreshEnvOnly();
            RefreshGridOnly();
            UpdateSampleButtonsState();
        }

        private void RefreshEnvOnly()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            DrawingLinetypeEnv env = LinetypeScaleService.GetEnvironment(doc);
            _lblEnvLtscale.Text = "LTSCALE: " + LinetypeGroupInfo.FormatScale(env.Ltscale);
            _btnTogglePslt.Text = "PSLTSCALE: " + (env.Psltscale ? "1" : "0");
            _btnTogglePslt.BackColor = env.Psltscale ? Color.FromArgb(40, 88, 76) : Color.FromArgb(90, 56, 56);
            _btnToggleMslt.Text = "MSLTSCALE: " + (env.Msltscale ? "1" : "0");
            _btnToggleMslt.BackColor = env.Msltscale ? Color.FromArgb(40, 88, 76) : Color.FromArgb(90, 56, 56);
        }

        private void RefreshGridOnly()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            _groups = LinetypeScaleService.ScanCurrentSpaceLinetypes(doc, 0.02);

            _grid.Rows.Clear();
            foreach (LinetypeGroupInfo g in _groups)
            {
                int rowIdx = _grid.Rows.Add(
                    g.Name,
                    LinetypeGroupInfo.FormatScale(g.PatternLength),
                    g.EntityCount.ToString(),
                    g.CurrentScaleDisplay,
                    LinetypeGroupInfo.FormatScale(g.TargetScale));
                _grid.Rows[rowIdx].Tag = g;
            }
        }

        private void UpdateSampleButtonsState()
        {
            bool hasSample = _sample != null && _sample.IsDashed;
            _btnApplySampleScale.Enabled = hasSample;
            _btnHalf2.Enabled = hasSample;
            _btnDiv15.Enabled = hasSample;
            _btnMul15.Enabled = hasSample;
            _btnMul2.Enabled = hasSample;
            _btnSyncAllSame.Enabled = hasSample;
            _btnSyncBoxSame.Enabled = hasSample;
            _btnSyncBoxAll.Enabled = hasSample;

            if (_sample == null)
            {
                _lblSampleInfo.Text = "尚未拾取样板线 — 请点击左侧按钮点选（支持穿透外参）";
                _lblSampleInfo.ForeColor = Color.FromArgb(200, 210, 224);
                _txtSampleScale.Text = "";
                ResetSyncButtonsToNormal(false);
            }
            else if (!_sample.IsDashed)
            {
                string prefix = _sample.IsFromXref ? string.Format("[外参:{0}] ", _sample.XrefName) : "";
                _lblSampleInfo.Text = string.Format("{0}所选图元线型为 [{1}]（非虚线），请重选一根虚线", prefix, _sample.EffectiveLinetypeName);
                _lblSampleInfo.ForeColor = Color.FromArgb(245, 185, 115);
                _txtSampleScale.Text = LinetypeGroupInfo.FormatScale(_sample.CurrentScale);
                ResetSyncButtonsToNormal(false);
            }
            else if (_sample.IsFromXref)
            {
                string extra = _sample.IsBlockReference
                    ? string.Format(" [块随层·{0}条子线]", _sample.InheritedSubEntityCount)
                    : "";
                _lblSampleInfo.Text = string.Format("[外参:{0}] 线型: {1}{2} | 节距: {3}",
                    _sample.XrefName,
                    _sample.EffectiveLinetypeName,
                    extra,
                    LinetypeGroupInfo.FormatScale(_sample.PatternLength));
                _lblSampleInfo.ForeColor = Color.FromArgb(255, 205, 120);
                _txtSampleScale.Text = LinetypeGroupInfo.FormatScale(_sample.CurrentScale);

                _btnSyncAllSame.Text = "写回外参(源图同线型)";
                _btnSyncAllSame.BackColor = Color.FromArgb(38, 108, 82);
                _btnSyncAllSame.Enabled = true;

                _btnSyncBoxSame.Text = "写回外参(仅此线)";
                _btnSyncBoxSame.BackColor = Color.FromArgb(142, 84, 38);
                _btnSyncBoxSame.Enabled = true;

                _btnSyncBoxAll.Text = "外参请点左侧写回";
                _btnSyncBoxAll.BackColor = Color.FromArgb(52, 56, 66);
                _btnSyncBoxAll.Enabled = false;
            }
            else
            {
                string extra = _sample.IsBlockReference
                    ? (_sample.InheritedSubEntityCount > 0
                        ? string.Format(" [块随层继承·{0}条子线]", _sample.InheritedSubEntityCount)
                        : " [块内无0层/ByBlock子线]")
                    : "";
                _lblSampleInfo.Text = string.Format("线型: {0}{1}  |  节距: {2}  |  图层: {3}",
                    _sample.EffectiveLinetypeName,
                    extra,
                    LinetypeGroupInfo.FormatScale(_sample.PatternLength),
                    _sample.LayerName);
                _lblSampleInfo.ForeColor = Color.FromArgb(145, 230, 175);
                _txtSampleScale.Text = LinetypeGroupInfo.FormatScale(_sample.CurrentScale);
                ResetSyncButtonsToNormal(true);
            }
        }

        private void ResetSyncButtonsToNormal(bool enabled)
        {
            _btnSyncAllSame.Text = "同步全图同线型";
            _btnSyncAllSame.BackColor = Color.FromArgb(42, 96, 78);
            _btnSyncAllSame.Enabled = enabled;

            _btnSyncBoxSame.Text = "框选同步(同线型)";
            _btnSyncBoxSame.BackColor = Color.FromArgb(48, 86, 122);
            _btnSyncBoxSame.Enabled = enabled;

            _btnSyncBoxAll.Text = "框选同步(所有虚线)";
            _btnSyncBoxAll.BackColor = Color.FromArgb(88, 72, 124);
            _btnSyncBoxAll.Enabled = enabled;
        }

        private void OnPickSampleClicked(object sender, EventArgs e)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            FocusCadView();
            Editor ed = doc.Editor;
            PromptNestedEntityOptions pneo = new PromptNestedEntityOptions("\n请选择一根参考虚线或虚线块（支持穿透外部参照）: ");
            pneo.AllowNone = false;
            PromptNestedEntityResult pner = ed.GetNestedEntity(pneo);
            if (pner.Status != PromptStatus.OK)
            {
                SetStatus("已取消拾取样板线。", Color.FromArgb(200, 180, 120));
                return;
            }

            _sample = LinetypeScaleService.GetSampleFromNestedPick(doc, pner);
            UpdateSampleButtonsState();
            if (_sample != null && _sample.IsDashed)
            {
                if (_sample.IsFromXref)
                {
                    SetStatus(string.Format("已穿透拾取外参 [{0}] 中的 [{1}]，微调满意后点击“写回外参”即可保存并重载。",
                        _sample.XrefName, _sample.EffectiveLinetypeName), Color.FromArgb(255, 205, 120));
                }
                else
                {
                    SetStatus(string.Format("已锁定样板线 [{0}]，当前比例 {1}，可微调后一键同步。",
                        _sample.EffectiveLinetypeName, LinetypeGroupInfo.FormatScale(_sample.CurrentScale)),
                        Color.FromArgb(145, 230, 175));
                }
            }
        }

        private void ApplySampleInputScale()
        {
            if (_sample == null || !_sample.IsDashed) return;
            double val;
            if (!double.TryParse(_txtSampleScale.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out val) || val <= 1e-6)
            {
                SetStatus("请输入大于 0 的有效比例数值。", Color.FromArgb(245, 145, 145));
                return;
            }
            SetSampleScale(val);
        }

        private void MultiplySampleScale(double factor)
        {
            if (_sample == null || !_sample.IsDashed) return;
            double next = LinetypeScaleService.RoundNice(_sample.CurrentScale * factor);
            SetSampleScale(next);
        }

        private void SetSampleScale(double newScale)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || _sample == null) return;

            if (LinetypeScaleService.UpdateSampleEntityScale(doc, _sample.EntityId, newScale, _settings.EnablePlinegen))
            {
                _sample.CurrentScale = newScale;
                _txtSampleScale.Text = LinetypeGroupInfo.FormatScale(newScale);
                SetStatus(string.Format("样板线比例已实时更新为 {0}（满意后请点击下方同步按钮）。",
                    LinetypeGroupInfo.FormatScale(newScale)), Color.FromArgb(145, 215, 255));
            }
            else
            {
                SetStatus("样板线更新失败（可能所在图层已锁定）。", Color.FromArgb(245, 145, 145));
            }
        }

        private void ExecuteSyncFromSample(LinetypeSyncMode mode)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || _sample == null || !_sample.IsDashed) return;

            if (_sample.IsFromXref)
            {
                bool syncAllInXref = (mode == LinetypeSyncMode.AllSameLinetypeInSpace);
                string errMsg;
                int xCount = LinetypeScaleService.WriteBackXrefScale(doc, _sample, syncAllInXref, _settings.EnablePlinegen, out errMsg);
                if (!string.IsNullOrEmpty(errMsg) && xCount == 0)
                {
                    SetStatus(errMsg, Color.FromArgb(245, 145, 145));
                    return;
                }

                string xrefName = _sample.XrefName;
                _sample = null;
                UpdateSampleButtonsState();
                RefreshGridOnly();

                if (!string.IsNullOrEmpty(errMsg))
                {
                    SetStatus(string.Format("外参 [{0}] 已写回 {1} 个图元（提示: {2}）", xrefName, xCount, errMsg), Color.FromArgb(245, 185, 115));
                }
                else
                {
                    SetStatus(string.Format("已成功写回外参 [{0}] 共 {1} 个图元并自动重载刷新！", xrefName, xCount), Color.FromArgb(145, 230, 175));
                }
                return;
            }

            ObjectId[] selIds = null;
            if (mode == LinetypeSyncMode.SelectionSameLinetype || mode == LinetypeSyncMode.SelectionAllDashed)
            {
                FocusCadView();
                Editor ed = doc.Editor;
                PromptSelectionOptions pso = new PromptSelectionOptions
                {
                    MessageForAdding = mode == LinetypeSyncMode.SelectionSameLinetype
                        ? string.Format("\n请框选要同步 [{0}] 比例的图元: ", _sample.EffectiveLinetypeName)
                        : "\n请框选要同步虚线比例的图元（实线将自动跳过）: "
                };
                PromptSelectionResult psr = ed.GetSelection(pso);
                if (psr.Status != PromptStatus.OK)
                {
                    SetStatus("已取消框选同步。", Color.FromArgb(200, 180, 120));
                    return;
                }
                selIds = psr.Value.GetObjectIds();
            }

            int skippedLocked;
            int count = LinetypeScaleService.SyncFromSample(doc, _sample, mode, selIds, _settings, out skippedLocked);
            RefreshGridOnly();

            string msg = string.Format("已同步 {0} 个虚线图元", count);
            if (skippedLocked > 0) msg += string.Format("（跳过锁定图层 {0} 个）", skippedLocked);
            msg += "，支持 Ctrl+Z 撤销。";
            SetStatus(msg, Color.FromArgb(145, 230, 175));
        }

        private void RunAutoFit(double densityRatio)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            int skippedLocked;
            int count = LinetypeScaleService.AutoFitAllInCurrentSpace(doc, densityRatio, _settings.EnablePlinegen, out skippedLocked);
            RefreshGridOnly();

            string msg = string.Format("已按当前视图一键适配 {0} 个虚线图元", count);
            if (skippedLocked > 0) msg += string.Format("（跳过锁定图层 {0} 个）", skippedLocked);
            SetStatus(msg, Color.FromArgb(145, 230, 175));
        }

        private void ApplyGridScales()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            Dictionary<ObjectId, double> targetScales = new Dictionary<ObjectId, double>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                LinetypeGroupInfo grp = row.Tag as LinetypeGroupInfo;
                if (grp == null) continue;
                string txt = Convert.ToString(row.Cells["ColTarget"].Value ?? "").Trim();
                double val;
                if (double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out val) && val > 1e-6)
                {
                    grp.TargetScale = val;
                    targetScales[grp.LinetypeId] = val;
                }
            }

            if (targetScales.Count == 0)
            {
                SetStatus("列表中没有有效的目标比例。", Color.FromArgb(245, 185, 115));
                return;
            }

            int skippedLocked;
            int count = LinetypeScaleService.ApplyGroupScales(doc, targetScales, _settings.EnablePlinegen, out skippedLocked);
            RefreshGridOnly();

            string msg = string.Format("已按列表比例更新 {0} 个虚线图元", count);
            if (skippedLocked > 0) msg += string.Format("（跳过锁定图层 {0} 个）", skippedLocked);
            SetStatus(msg, Color.FromArgb(145, 230, 175));
        }

        private void OnGridCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;
            // 如果双击的是“目标比例”编辑列，进入编辑而非选中图元
            if (e.ColumnIndex == _grid.Columns["ColTarget"].Index) return;

            LinetypeGroupInfo grp = _grid.Rows[e.RowIndex].Tag as LinetypeGroupInfo;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (grp == null || doc == null) return;

            int count = LinetypeScaleService.SelectEntitiesByLinetype(doc, grp.LinetypeId);
            SetStatus(string.Format("已在图中高亮选中 {0} 个 [{1}] 虚线图元。", count, grp.Name), Color.FromArgb(145, 215, 255));
        }

        private void FocusCadView()
        {
            try
            {
                if (AcadApp.MainWindow != null)
                {
                    SetFocus(AcadApp.MainWindow.Handle);
                }
            }
            catch { }
        }

        private void SetStatus(string text, Color color)
        {
            _lblStatus.Text = text ?? "";
            _lblStatus.ForeColor = color;
        }
    }
}
