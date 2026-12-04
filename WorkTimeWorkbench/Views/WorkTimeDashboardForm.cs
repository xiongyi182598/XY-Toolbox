using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using WorkTimeWorkbench.Models;
using WorkTimeWorkbench.Services;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using WinColor = System.Drawing.Color;
using WinFont = System.Drawing.Font;

namespace WorkTimeWorkbench.Views
{
    public class WorkTimeDashboardForm : Form
    {
        private Document _doc;
        private Timer _refreshTimer;

        private Label lblDocTitle;
        private Label lblStateBadge;
        private Label lblBigClock;
        private Label lblSubMetrics;
        private Button btnFinalizeToggle;
        private Button btnResetHours;

        private NumericUpDown numIdleTimeout;
        private CheckBox chkShowStatusBar;

        private Button btnTabDaily;
        private Button btnTabBatch;
        private Panel pnlDailyView;
        private Panel pnlBatchView;

        private DataGridView dgvDaily;

        private TextBox txtFolderPath;
        private CheckBox chkIncludeSubDirs;
        private DataGridView dgvBatch;
        private Label lblBatchTotal;
        private List<BatchDrawingWorkTimeRow> _batchRows = new List<BatchDrawingWorkTimeRow>();

        public WorkTimeDashboardForm(Document doc)
        {
            _doc = doc;
            BuildUI();
            RefreshLiveMetrics();
            RefreshDailyGrid();

            _refreshTimer = new Timer();
            _refreshTimer.Interval = 1000;
            _refreshTimer.Tick += delegate { RefreshLiveMetrics(); };
            _refreshTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _refreshTimer != null)
            {
                _refreshTimer.Stop();
                _refreshTimer.Dispose();
                _refreshTimer = null;
            }
            base.Dispose(disposing);
        }

        private void BuildUI()
        {
            this.Text = "XY 施工图有效工时统计与定稿管理 (XYGS / 隐形防篡改)";
            this.Size = new Size(760, 560);
            this.MinimumSize = new Size(700, 500);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = WinColor.FromArgb(20, 24, 32);
            this.ForeColor = WinColor.FromArgb(236, 240, 246);
            this.Font = new WinFont("Microsoft YaHei UI", 9F);
            this.ShowInTaskbar = false;

            // 1. 顶部实时工时卡片
            Panel pnlHero = new Panel
            {
                Dock = DockStyle.Top,
                Height = 148,
                BackColor = WinColor.FromArgb(28, 34, 46),
                Padding = new Padding(14, 10, 14, 10)
            };

            lblDocTitle = new Label
            {
                Location = new Point(14, 10),
                Size = new Size(510, 22),
                Font = new WinFont("Microsoft YaHei UI", 9.8F, FontStyle.Bold),
                ForeColor = WinColor.White
            };

            lblStateBadge = new Label
            {
                Location = new Point(536, 9),
                Size = new Size(194, 24),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new WinFont("Microsoft YaHei UI", 8.8F, FontStyle.Bold),
                BackColor = WinColor.FromArgb(22, 101, 52),
                ForeColor = WinColor.FromArgb(187, 247, 208)
            };

            lblBigClock = new Label
            {
                Location = new Point(14, 38),
                Size = new Size(420, 42),
                Font = new WinFont("Microsoft YaHei UI", 21F, FontStyle.Bold),
                ForeColor = WinColor.FromArgb(96, 165, 250),
                Text = "0秒"
            };

            btnFinalizeToggle = MakeBtn("🔒 最终稿完成 · 停止工时记录", WinColor.FromArgb(185, 28, 28), 204, 36);
            btnFinalizeToggle.Font = new WinFont("Microsoft YaHei UI", 9F, FontStyle.Bold);
            btnFinalizeToggle.Location = new Point(442, 42);
            btnFinalizeToggle.Click += OnFinalizeToggleClick;

            btnResetHours = MakeBtn("↺ 归零", WinColor.FromArgb(55, 65, 81), 76, 36);
            btnResetHours.Location = new Point(654, 42);
            btnResetHours.Click += OnResetHoursClick;

            lblSubMetrics = new Label
            {
                Location = new Point(14, 88),
                Size = new Size(716, 20),
                ForeColor = WinColor.FromArgb(203, 213, 225)
            };

            Label lblStealthNote = new Label
            {
                Location = new Point(14, 114),
                Size = new Size(716, 20),
                Text = "🛡 存储机制：纯底层 NOD 字典 + HMAC-SHA256 防篡改签名，图面零可见/零可打印实体，绝防误删或刻意改大时长。",
                ForeColor = WinColor.FromArgb(148, 163, 184),
                Font = new WinFont("Microsoft YaHei UI", 8.3F)
            };

            pnlHero.Controls.AddRange(new Control[]
            {
                lblDocTitle, lblStateBadge, lblBigClock, btnFinalizeToggle, btnResetHours, lblSubMetrics, lblStealthNote
            });

            // 2. 参数设置行
            Panel pnlCfg = new Panel
            {
                Dock = DockStyle.Top,
                Height = 40,
                BackColor = WinColor.FromArgb(24, 29, 39)
            };

            pnlCfg.Controls.Add(new Label
            {
                Text = "未操作自动暂停阈值(秒):",
                Location = new Point(14, 11),
                AutoSize = true,
                ForeColor = WinColor.FromArgb(186, 198, 214)
            });

            numIdleTimeout = new NumericUpDown
            {
                Location = new Point(172, 8),
                Size = new Size(68, 24),
                Minimum = 20,
                Maximum = 1800,
                Increment = 10,
                Value = WorkTimeTrackerService.Config.IdleTimeoutSeconds,
                BackColor = WinColor.FromArgb(17, 21, 28),
                ForeColor = WinColor.White
            };

            chkShowStatusBar = new CheckBox
            {
                Text = "在 CAD 右下角状态栏实时显示工时状态",
                Location = new Point(258, 10),
                AutoSize = true,
                Checked = WorkTimeTrackerService.Config.ShowStatusBarPane,
                ForeColor = WinColor.FromArgb(203, 213, 225)
            };

            Button btnSaveCfg = MakeBtn("💾 保存设置", WinColor.FromArgb(37, 99, 235), 96, 26);
            btnSaveCfg.Location = new Point(632, 7);
            btnSaveCfg.Click += delegate
            {
                WorkTimeTrackerService.ApplyUpdatedConfig((int)numIdleTimeout.Value, chkShowStatusBar.Checked);
                MessageBox.Show(this, "工时跟踪参数已保存并立即生效。", "XY 工时统计", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };

            pnlCfg.Controls.AddRange(new Control[] { numIdleTimeout, chkShowStatusBar, btnSaveCfg });

            // 3. 视图切换栏
            Panel pnlTabs = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = WinColor.FromArgb(18, 22, 29)
            };

            btnTabDaily = MakeBtn("📅 本图按日工时明细", WinColor.FromArgb(37, 99, 235), 164, 28);
            btnTabDaily.Location = new Point(14, 4);
            btnTabDaily.Click += delegate { SwitchView(true); };

            btnTabBatch = MakeBtn("📁 项目文件夹批量工时汇总", WinColor.FromArgb(45, 54, 68), 196, 28);
            btnTabBatch.Location = new Point(184, 4);
            btnTabBatch.Click += delegate { SwitchView(false); };

            pnlTabs.Controls.AddRange(new Control[] { btnTabDaily, btnTabBatch });

            // 4A. 按日明细视图
            pnlDailyView = new Panel { Dock = DockStyle.Fill, BackColor = WinColor.FromArgb(17, 21, 28) };
            dgvDaily = CreateDarkGrid();
            dgvDaily.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "工作日期", Width = 140, ReadOnly = true });
            dgvDaily.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "当日有效耗时", Width = 180, ReadOnly = true });
            dgvDaily.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "小时折算 (h)", Width = 120, ReadOnly = true });
            dgvDaily.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "占本图总工时比例", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });
            pnlDailyView.Controls.Add(dgvDaily);

            // 4B. 批量汇总视图
            pnlBatchView = new Panel { Dock = DockStyle.Fill, BackColor = WinColor.FromArgb(17, 21, 28), Visible = false };

            Panel pnlBatchTop = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = WinColor.FromArgb(24, 29, 39) };
            txtFolderPath = new TextBox
            {
                Location = new Point(14, 8),
                Size = new Size(340, 24),
                BackColor = WinColor.FromArgb(16, 20, 26),
                ForeColor = WinColor.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            if (_doc != null && !string.IsNullOrEmpty(_doc.Name))
            {
                try { txtFolderPath.Text = Path.GetDirectoryName(_doc.Name); } catch { }
            }

            Button btnBrowseDir = MakeBtn("选择目录...", WinColor.FromArgb(51, 65, 85), 88, 26);
            btnBrowseDir.Location = new Point(360, 7);
            btnBrowseDir.Click += OnBrowseFolderClick;

            chkIncludeSubDirs = new CheckBox
            {
                Text = "含子文件夹",
                Location = new Point(456, 10),
                AutoSize = true,
                Checked = true,
                ForeColor = WinColor.FromArgb(203, 213, 225)
            };

            Button btnScanDir = MakeBtn("🔍 扫描全部 DWG 工时", WinColor.FromArgb(22, 163, 74), 160, 26);
            btnScanDir.Location = new Point(568, 7);
            btnScanDir.Click += OnScanFolderClick;

            pnlBatchTop.Controls.AddRange(new Control[] { txtFolderPath, btnBrowseDir, chkIncludeSubDirs, btnScanDir });

            dgvBatch = CreateDarkGrid();
            dgvBatch.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "图纸名称", Width = 200, ReadOnly = true });
            dgvBatch.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "状态", Width = 115, ReadOnly = true });
            dgvBatch.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "累计有效工时", Width = 120, ReadOnly = true });
            dgvBatch.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "折算(h)", Width = 72, ReadOnly = true });
            dgvBatch.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "次数", Width = 52, ReadOnly = true });
            dgvBatch.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "最近保存时间", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });

            Panel pnlBatchBottom = new Panel { Dock = DockStyle.Bottom, Height = 42, BackColor = WinColor.FromArgb(24, 29, 39) };
            lblBatchTotal = new Label
            {
                Location = new Point(14, 11),
                Size = new Size(420, 20),
                Text = "选择施工图目录后可离线只读扫描全部 DWG 工时（无需逐张打开）。",
                ForeColor = WinColor.FromArgb(148, 163, 184)
            };
            Button btnExportBatchCsv = MakeBtn("📄 导出CSV报表", WinColor.FromArgb(51, 65, 85), 118, 28);
            btnExportBatchCsv.Location = new Point(494, 7);
            btnExportBatchCsv.Click += OnExportBatchCsvClick;

            Button btnInsertBatchTable = MakeBtn("📋 插CAD汇总表", WinColor.FromArgb(37, 99, 235), 114, 28);
            btnInsertBatchTable.Location = new Point(618, 7);
            btnInsertBatchTable.Click += OnInsertBatchTableClick;

            pnlBatchBottom.Controls.AddRange(new Control[] { lblBatchTotal, btnExportBatchCsv, btnInsertBatchTable });

            pnlBatchView.Controls.Add(dgvBatch);
            pnlBatchView.Controls.Add(pnlBatchTop);
            pnlBatchView.Controls.Add(pnlBatchBottom);

            // 注意 WinForms Dock 顺序：Fill 先加后加
            this.Controls.Add(pnlDailyView);
            this.Controls.Add(pnlBatchView);
            this.Controls.Add(pnlTabs);
            this.Controls.Add(pnlCfg);
            this.Controls.Add(pnlHero);
        }

        private void SwitchView(bool showDaily)
        {
            pnlDailyView.Visible = showDaily;
            pnlBatchView.Visible = !showDaily;
            btnTabDaily.BackColor = showDaily ? WinColor.FromArgb(37, 99, 235) : WinColor.FromArgb(45, 54, 68);
            btnTabBatch.BackColor = !showDaily ? WinColor.FromArgb(37, 99, 235) : WinColor.FromArgb(45, 54, 68);
            if (showDaily) RefreshDailyGrid();
        }

        private void RefreshLiveMetrics()
        {
            Document curDoc = AcadApp.DocumentManager.MdiActiveDocument;
            if (curDoc != null && !curDoc.IsDisposed) _doc = curDoc;
            if (_doc == null) return;

            WorkTimeSessionState st = WorkTimeTrackerService.GetSession(_doc);
            if (st == null) return;

            string fname = Path.GetFileName(_doc.Name ?? "未命名图纸");
            lblDocTitle.Text = "当前图纸：" + fname;
            lblBigClock.Text = WorkTimeStorageService.FormatDurationHms(st.LiveTotalSeconds);

            WorkTimeRecordData rec = st.PersistedRecord;
            if (rec.IntegrityTamperDetected)
            {
                lblStateBadge.Text = "⚠ 字典签名校验异常";
                lblStateBadge.BackColor = WinColor.FromArgb(146, 64, 14);
                lblStateBadge.ForeColor = WinColor.FromArgb(254, 240, 138);
                lblBigClock.ForeColor = WinColor.FromArgb(251, 191, 36);
            }
            else if (rec.IsFinalized)
            {
                lblStateBadge.Text = "🔒 已定稿封存 · 停表";
                lblStateBadge.BackColor = WinColor.FromArgb(127, 29, 29);
                lblStateBadge.ForeColor = WinColor.FromArgb(254, 202, 202);
                lblBigClock.ForeColor = WinColor.FromArgb(248, 113, 113);
                btnFinalizeToggle.Text = "🔓 返工解锁 · 恢复计时";
                btnFinalizeToggle.BackColor = WinColor.FromArgb(217, 119, 6);
            }
            else
            {
                btnFinalizeToggle.Text = "🔒 最终稿完成 · 停止工时记录";
                btnFinalizeToggle.BackColor = WinColor.FromArgb(185, 28, 28);
                lblBigClock.ForeColor = WinColor.FromArgb(96, 165, 250);

                if (st.IsActivelyCounting)
                {
                    lblStateBadge.Text = "🟢 有效绘图中 · 正在计时";
                    lblStateBadge.BackColor = WinColor.FromArgb(22, 101, 52);
                    lblStateBadge.ForeColor = WinColor.FromArgb(187, 247, 208);
                }
                else
                {
                    lblStateBadge.Text = st.IsPausedFocusLost ? "⏸ 已切出CAD · 暂停" : "⏸ 长时间未操作 · 暂停";
                    lblStateBadge.BackColor = WinColor.FromArgb(55, 65, 81);
                    lblStateBadge.ForeColor = WinColor.FromArgb(209, 213, 219);
                }
            }

            long todaySec = GetTodaySeconds(st);
            lblSubMetrics.Text = string.Format(
                "今日累计: {0}  |  本次未存增量: {1}  |  保存计数: {2}次  |  上次保存: {3}",
                WorkTimeStorageService.FormatDurationHms(todaySec),
                WorkTimeStorageService.FormatDurationHms(st.UnsavedActiveSeconds),
                rec.SessionCount,
                string.IsNullOrEmpty(rec.LastSavedAt) ? "尚未保存记录" : rec.LastSavedAt);
        }

        private static long GetTodaySeconds(WorkTimeSessionState st)
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            long sum = 0;
            if (st.PersistedRecord != null && st.PersistedRecord.DailyLogs != null)
            {
                foreach (DailyWorkLog d in st.PersistedRecord.DailyLogs)
                {
                    if (string.Equals(d.Date, today, StringComparison.OrdinalIgnoreCase)) sum += d.ActiveSeconds;
                }
            }
            long unsavedToday;
            if (st.UnsavedDailySeconds.TryGetValue(today, out unsavedToday)) sum += unsavedToday;
            return sum;
        }

        private void RefreshDailyGrid()
        {
            dgvDaily.Rows.Clear();
            if (_doc == null) return;
            WorkTimeSessionState st = WorkTimeTrackerService.GetSession(_doc);
            if (st == null) return;

            Dictionary<string, long> merged = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (st.PersistedRecord != null && st.PersistedRecord.DailyLogs != null)
            {
                foreach (DailyWorkLog d in st.PersistedRecord.DailyLogs)
                {
                    long v;
                    merged.TryGetValue(d.Date, out v);
                    merged[d.Date] = v + d.ActiveSeconds;
                }
            }
            foreach (KeyValuePair<string, long> kv in st.UnsavedDailySeconds)
            {
                long v;
                merged.TryGetValue(kv.Key, out v);
                merged[kv.Key] = v + kv.Value;
            }

            List<KeyValuePair<string, long>> list = new List<KeyValuePair<string, long>>(merged);
            list.Sort(delegate(KeyValuePair<string, long> a, KeyValuePair<string, long> b)
            {
                return string.Compare(b.Key, a.Key, StringComparison.Ordinal);
            });

            long grandTotal = Math.Max(1L, st.LiveTotalSeconds);
            foreach (KeyValuePair<string, long> kv in list)
            {
                double hours = kv.Value / 3600.0;
                double pct = (kv.Value * 100.0) / grandTotal;
                dgvDaily.Rows.Add(
                    kv.Key,
                    WorkTimeStorageService.FormatDurationHms(kv.Value),
                    hours.ToString("0.00") + " h",
                    pct.ToString("0.0") + "%");
            }
        }

        private void OnFinalizeToggleClick(object sender, EventArgs e)
        {
            if (_doc == null) return;
            WorkTimeSessionState st = WorkTimeTrackerService.GetSession(_doc);
            if (st == null) return;

            if (!st.PersistedRecord.IsFinalized)
            {
                DialogResult dr = MessageBox.Show(this,
                    string.Format("确定将本图标记为【最终稿定稿】并永久停止工时记录吗？\n\n当前累计有效工时：{0}\n" +
                                  "封存标记写入图纸隐藏加密字典，今后任何人打开本图均自动停止计时（记得保存图纸使之永久落盘）。",
                        WorkTimeStorageService.FormatDurationHms(st.LiveTotalSeconds)),
                    "定稿封存工时",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (dr != DialogResult.Yes) return;

                WorkTimeTrackerService.FinalizeCurrentDrawing(_doc);
                RefreshLiveMetrics();
                RefreshDailyGrid();
                MessageBox.Show(this, "已完成定稿封存！请按 Ctrl+S 保存图纸，此后打开将不再计时。", "XY 工时统计", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                DialogResult dr = MessageBox.Show(this,
                    "本图目前处于【已定稿封存】状态，确定要解锁并继续在原累计工时上恢复计时吗？",
                    "返工解锁继续计时",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (dr != DialogResult.Yes) return;

                WorkTimeTrackerService.UnlockCurrentDrawing(_doc);
                RefreshLiveMetrics();
            }
        }

        private void OnResetHoursClick(object sender, EventArgs e)
        {
            if (_doc == null) return;
            DialogResult dr = MessageBox.Show(this,
                "确定要将当前图纸的累计工时和定稿标记全部清零重新计时吗？",
                "确认清零重计",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (dr != DialogResult.Yes) return;

            WorkTimeTrackerService.ResetCurrentDrawing(_doc);
            RefreshLiveMetrics();
            RefreshDailyGrid();
        }

        private void OnBrowseFolderClick(object sender, EventArgs e)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "选择包含施工图 DWG 的项目文件夹";
                if (!string.IsNullOrEmpty(txtFolderPath.Text) && Directory.Exists(txtFolderPath.Text))
                {
                    fbd.SelectedPath = txtFolderPath.Text;
                }
                if (fbd.ShowDialog(this) == DialogResult.OK)
                {
                    txtFolderPath.Text = fbd.SelectedPath;
                }
            }
        }

        private void OnScanFolderClick(object sender, EventArgs e)
        {
            string dir = (txtFolderPath.Text ?? "").Trim();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                MessageBox.Show(this, "请选择有效的施工图文件夹路径。", "XY 工时统计", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Cursor prev = this.Cursor;
            this.Cursor = Cursors.WaitCursor;
            try
            {
                _batchRows = WorkTimeStorageService.ScanFolderWorkTimes(dir, chkIncludeSubDirs.Checked);
                dgvBatch.Rows.Clear();
                long totalSecAll = 0;
                int recordedCnt = 0;

                foreach (BatchDrawingWorkTimeRow r in _batchRows)
                {
                    totalSecAll += r.TotalSeconds;
                    if (r.HasRecord) recordedCnt++;
                    int ri = dgvBatch.Rows.Add(
                        r.FileName,
                        r.StatusText,
                        WorkTimeStorageService.FormatDurationHms(r.TotalSeconds),
                        (r.TotalSeconds / 3600.0).ToString("0.00"),
                        r.SessionCount,
                        r.LastSavedAt);

                    if (r.IsTampered) dgvBatch.Rows[ri].Cells[1].Style.ForeColor = WinColor.FromArgb(251, 191, 36);
                    else if (r.IsFinalized) dgvBatch.Rows[ri].Cells[1].Style.ForeColor = WinColor.FromArgb(248, 113, 113);
                    else if (r.HasRecord) dgvBatch.Rows[ri].Cells[1].Style.ForeColor = WinColor.FromArgb(74, 222, 128);
                }

                lblBatchTotal.Text = string.Format("共扫描 {0} 张 DWG（含记录 {1} 张）· 合计工时：{2} ({3:0.00}小时)",
                    _batchRows.Count, recordedCnt, WorkTimeStorageService.FormatDurationHms(totalSecAll), totalSecAll / 3600.0);
            }
            finally
            {
                this.Cursor = prev;
            }
        }

        private void OnExportBatchCsvClick(object sender, EventArgs e)
        {
            if (_batchRows == null || _batchRows.Count == 0)
            {
                MessageBox.Show(this, "请先执行扫描，再导出工时报表。", "XY 工时统计", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "导出项目施工图工时汇总表";
                sfd.Filter = "CSV 表格 (*.csv)|*.csv";
                sfd.FileName = "施工图工时汇总表_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv";
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    WorkTimeStorageService.ExportBatchCsv(sfd.FileName, _batchRows);
                    MessageBox.Show(this, "已导出工时汇总报表：\n" + sfd.FileName, "XY 工时统计", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void OnInsertBatchTableClick(object sender, EventArgs e)
        {
            if (_batchRows == null || _batchRows.Count == 0 || _doc == null) return;
            PromptPointResult ptRes;
            this.Visible = false;
            try
            {
                Autodesk.AutoCAD.Internal.Utils.SetFocusToDwgView();
                ptRes = _doc.Editor.GetPoint("\n请点选项目工时汇总表左上角插入点:");
            }
            finally
            {
                this.Visible = true;
                this.Activate();
            }
            if (ptRes.Status != PromptStatus.OK) return;

            Database db = _doc.Database;
            double th = 250.0;
            double rowH = th * 2.4;
            int rows = _batchRows.Count + 2;
            int cols = 5;
            double[] widths = new double[] { th * 18, th * 9, th * 11, th * 6, th * 14 };

            using (_doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                Table tbl = new Table();
                tbl.TableStyle = db.Tablestyle;
                tbl.SetSize(rows, cols);
                tbl.Position = ptRes.Value;
                for (int c = 0; c < cols; c++) tbl.Columns[c].Width = widths[c];
                for (int r = 0; r < rows; r++) tbl.Rows[r].Height = rowH;

                tbl.Cells[0, 0].TextString = "项目施工图工时汇总表";
                tbl.Cells[0, 0].TextHeight = th * 1.15;
                tbl.Cells[0, 0].Alignment = CellAlignment.MiddleCenter;

                string[] headers = new string[] { "图纸名称", "状态", "累计工时", "保存次", "最近保存" };
                for (int c = 0; c < cols; c++)
                {
                    tbl.Cells[1, c].TextString = headers[c];
                    tbl.Cells[1, c].TextHeight = th;
                    tbl.Cells[1, c].Alignment = CellAlignment.MiddleCenter;
                }

                for (int i = 0; i < _batchRows.Count; i++)
                {
                    BatchDrawingWorkTimeRow br = _batchRows[i];
                    int r = i + 2;
                    tbl.Cells[r, 0].TextString = br.FileName ?? "";
                    tbl.Cells[r, 1].TextString = br.StatusText ?? "";
                    tbl.Cells[r, 2].TextString = WorkTimeStorageService.FormatDurationHms(br.TotalSeconds);
                    tbl.Cells[r, 3].TextString = br.SessionCount.ToString();
                    tbl.Cells[r, 4].TextString = br.LastSavedAt ?? "";
                    for (int c = 0; c < cols; c++)
                    {
                        tbl.Cells[r, c].TextHeight = th * 0.85;
                        tbl.Cells[r, c].Alignment = c == 0 ? CellAlignment.MiddleLeft : CellAlignment.MiddleCenter;
                    }
                }

                tbl.GenerateLayout();
                space.AppendEntity(tbl);
                tr.AddNewlyCreatedDBObject(tbl, true);
                tr.Commit();
            }

            MessageBox.Show(this, string.Format("已在图面生成 {0} 张图纸的工时汇总表。", _batchRows.Count), "XY 工时统计", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private Button MakeBtn(string text, WinColor bg, int w, int h)
        {
            Button b = new Button
            {
                Text = text,
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = WinColor.White,
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = WinColor.FromArgb(62, 74, 94);
            return b;
        }

        private DataGridView CreateDarkGrid()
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
                EnableHeadersVisualStyles = false
            };
            g.RowTemplate.Height = 25;
            g.ColumnHeadersHeight = 28;
            g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = WinColor.FromArgb(30, 38, 52),
                ForeColor = WinColor.FromArgb(226, 232, 240),
                Font = new WinFont("Microsoft YaHei UI", 8.6F, FontStyle.Bold)
            };
            g.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = WinColor.FromArgb(20, 25, 34),
                ForeColor = WinColor.FromArgb(226, 232, 240),
                SelectionBackColor = WinColor.FromArgb(30, 58, 138),
                SelectionForeColor = WinColor.White
            };
            return g;
        }
    }
}
