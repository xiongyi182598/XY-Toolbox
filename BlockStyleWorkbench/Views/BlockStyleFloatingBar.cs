using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using XYToolbox.BlockStyleWorkbench.Models;
using XYToolbox.BlockStyleWorkbench.Services;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using AcadColorDialog = Autodesk.AutoCAD.Windows.ColorDialog;

namespace XYToolbox.BlockStyleWorkbench.Views
{
    /// <summary>
    /// 块内图元颜色与线型极速修改 —— 极简深色悬浮样式条
    /// </summary>
    public class BlockStyleFloatingBar : Form
    {
        private readonly BlockStyleSettings _settings;
        private readonly Action _onEyedropperRequested;
        private readonly Action _onUndoRequested;
        private readonly Action _onStartInteractiveRequested;
        private readonly Action<BlockStylePickMode> _onPickModeChanged;

        private CheckBox _chkColor;
        private Panel _pnlColorPreview;
        private Label _lblColorName;

        private CheckBox _chkLinetype;
        private ComboBox _cmbLinetype;

        private CheckBox _chkScale;
        private ComboBox _cmbScale;

        private Button _btnScopeMode;
        private Button _btnPickMode;
        private Button _btnQuickInterior;
        private Button _btnQuickSimilar;
        private CheckBox _chkProtectText;
        private CheckBox _chkProtectHatch;
        private Button _btnUndo;
        private Label _lblStatus;

        private bool _syncingUi;
        private readonly ToolTip _toolTip = new ToolTip();
        private static Point? _lastLocation;

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        public BlockStyleFloatingBar(
            BlockStyleSettings settings,
            Action onEyedropperRequested,
            Action onUndoRequested,
            Action onStartInteractiveRequested,
            Action<BlockStylePickMode> onPickModeChanged)
        {
            _settings = settings;
            _onEyedropperRequested = onEyedropperRequested;
            _onUndoRequested = onUndoRequested;
            _onStartInteractiveRequested = onStartInteractiveRequested;
            _onPickModeChanged = onPickModeChanged;

            InitializeUi();
            ReloadLinetypesFromActiveDoc();
            SyncFromSettings();
        }

        public void SetStatus(string text, System.Drawing.Color? color)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(delegate { SetStatus(text, color); }));
                return;
            }
            _lblStatus.Text = text ?? "";
            _lblStatus.ForeColor = color.HasValue ? color.Value : System.Drawing.Color.FromArgb(165, 195, 230);
        }

        public void SyncFromSettings()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(SyncFromSettings));
                return;
            }

            _syncingUi = true;
            try
            {
                _chkColor.Checked = _settings.ModifyColor;
                _lblColorName.Text = _settings.GetColorDisplayName();
                _pnlColorPreview.BackColor = ToWinFormsPreviewColor(_settings.TargetColor);

                _chkLinetype.Checked = _settings.ModifyLinetype;
                if (!string.IsNullOrEmpty(_settings.TargetLinetypeName))
                {
                    _cmbLinetype.Text = _settings.TargetLinetypeName;
                }

                _chkScale.Checked = _settings.ModifyLinetypeScale;
                _cmbScale.Text = _settings.TargetLinetypeScale.ToString("0.###", CultureInfo.InvariantCulture);

                if (_settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName)
                {
                    _btnScopeMode.Text = "[联] 联动同名块 (M)";
                    _btnScopeMode.BackColor = System.Drawing.Color.FromArgb(40, 72, 112);
                    _btnScopeMode.ForeColor = System.Drawing.Color.FromArgb(220, 240, 255);
                }
                else
                {
                    _btnScopeMode.Text = "[独] 仅改当前块 (M)";
                    _btnScopeMode.BackColor = System.Drawing.Color.FromArgb(118, 68, 34);
                    _btnScopeMode.ForeColor = System.Drawing.Color.FromArgb(255, 236, 210);
                }

                if (_settings.PickMode == BlockStylePickMode.SmartPointOrBox)
                {
                    _btnPickMode.Text = "[靶] 点选/拉框 (P)";
                    _btnPickMode.BackColor = System.Drawing.Color.FromArgb(42, 86, 72);
                }
                else if (_settings.PickMode == BlockStylePickMode.ForceBox)
                {
                    _btnPickMode.Text = "[框] 强制拉框 (B)";
                    _btnPickMode.BackColor = System.Drawing.Color.FromArgb(52, 76, 112);
                }
                else if (_settings.PickMode == BlockStylePickMode.WholeBlock)
                {
                    _btnPickMode.Text = "[块] 整块修改 (A)";
                    _btnPickMode.BackColor = System.Drawing.Color.FromArgb(88, 62, 112);
                }
                else if (_settings.PickMode == BlockStylePickMode.WholeBlockInterior)
                {
                    _btnPickMode.Text = "[内] 识别内部线 (I)";
                    _btnPickMode.BackColor = System.Drawing.Color.FromArgb(30, 110, 130);
                }
                else
                {
                    _btnPickMode.Text = "[类] 同类内部线 (K)";
                    _btnPickMode.BackColor = System.Drawing.Color.FromArgb(120, 88, 30);
                }

                _btnQuickInterior.BackColor = (_settings.PickMode == BlockStylePickMode.WholeBlockInterior)
                    ? System.Drawing.Color.FromArgb(0, 132, 165)
                    : System.Drawing.Color.FromArgb(44, 52, 66);
                _btnQuickSimilar.BackColor = (_settings.PickMode == BlockStylePickMode.SimilarInteriorLines)
                    ? System.Drawing.Color.FromArgb(165, 110, 28)
                    : System.Drawing.Color.FromArgb(44, 52, 66);

                _chkProtectText.Checked = _settings.ProtectTextAndDimension;
                _chkProtectHatch.Checked = _settings.ProtectHatch;
            }
            finally
            {
                _syncingUi = false;
            }
        }

        public void UpdateUndoCount(int count)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(delegate { UpdateUndoCount(count); }));
                return;
            }
            _btnUndo.Enabled = count > 0;
            _btnUndo.Text = count > 0 ? ("<- 撤销(" + count + ")") : "<- 撤销(U)";
        }

        public void ReloadLinetypesFromActiveDoc()
        {
            if (IsDisposed) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            List<string> names = BlockStyleEngine.GetAvailableLinetypeNames(doc != null ? doc.Database : null);

            _syncingUi = true;
            try
            {
                string cur = _settings.TargetLinetypeName;
                _cmbLinetype.Items.Clear();
                foreach (string n in names)
                {
                    _cmbLinetype.Items.Add(n);
                }
                if (!string.IsNullOrEmpty(cur))
                {
                    _cmbLinetype.Text = cur;
                }
            }
            finally
            {
                _syncingUi = false;
            }
        }

        private void InitializeUi()
        {
            this.Text = "XY 块内改色与线型 (KYS)";
            this.Size = new Size(448, 224);
            this.FormBorderStyle = FormBorderStyle.FixedToolWindow;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.BackColor = System.Drawing.Color.FromArgb(24, 27, 34);
            this.ForeColor = System.Drawing.Color.FromArgb(235, 240, 248);
            this.Font = new System.Drawing.Font("Microsoft YaHei", 8.5F, FontStyle.Regular);

            if (_lastLocation.HasValue)
            {
                this.StartPosition = FormStartPosition.Manual;
                this.Location = _lastLocation.Value;
            }
            else
            {
                this.StartPosition = FormStartPosition.CenterScreen;
            }

            this.LocationChanged += delegate
            {
                if (this.Visible) _lastLocation = this.Location;
            };

            // Row 1: 颜色勾选 + 当前预览 + 高频色块条
            int y = 10;
            _chkColor = CreateCheckBox("颜色", 10, y + 2, 52);
            _chkColor.CheckedChanged += delegate
            {
                if (_syncingUi) return;
                _settings.ModifyColor = _chkColor.Checked;
                ReturnFocusToCad();
            };
            this.Controls.Add(_chkColor);

            _pnlColorPreview = new Panel();
            _pnlColorPreview.Location = new Point(64, y + 2);
            _pnlColorPreview.Size = new Size(18, 18);
            _pnlColorPreview.BorderStyle = BorderStyle.FixedSingle;
            _pnlColorPreview.Cursor = Cursors.Hand;
            _pnlColorPreview.Click += delegate { OpenCadColorDialog(); };
            this.Controls.Add(_pnlColorPreview);

            _lblColorName = new Label();
            _lblColorName.Location = new Point(85, y + 4);
            _lblColorName.Size = new Size(80, 16);
            _lblColorName.ForeColor = System.Drawing.Color.FromArgb(200, 220, 245);
            this.Controls.Add(_lblColorName);

            int sx = 170;
            AddSpecialColorChip("层", AcadColor.FromColorIndex(ColorMethod.ByLayer, 256), System.Drawing.Color.FromArgb(52, 58, 70), System.Drawing.Color.White, "ByLayer (随层)", sx, y); sx += 22;
            AddSpecialColorChip("块", AcadColor.FromColorIndex(ColorMethod.ByBlock, 0), System.Drawing.Color.FromArgb(52, 58, 70), System.Drawing.Color.Gold, "ByBlock (随块)", sx, y); sx += 22;

            short[] acis = new short[] { 8, 9, 252, 1, 2, 3, 4, 5, 7 };
            System.Drawing.Color[] swatchColors = new System.Drawing.Color[]
            {
                System.Drawing.Color.FromArgb(128, 128, 128),
                System.Drawing.Color.FromArgb(192, 192, 192),
                System.Drawing.Color.FromArgb(88, 88, 88),
                System.Drawing.Color.FromArgb(230, 50, 50),
                System.Drawing.Color.FromArgb(240, 220, 40),
                System.Drawing.Color.FromArgb(50, 210, 80),
                System.Drawing.Color.FromArgb(40, 215, 230),
                System.Drawing.Color.FromArgb(65, 130, 245),
                System.Drawing.Color.White
            };
            for (int i = 0; i < acis.Length; i++)
            {
                short aci = acis[i];
                AddSpecialColorChip("", AcadColor.FromColorIndex(ColorMethod.ByAci, aci), swatchColors[i],
                    System.Drawing.Color.Black, "ACI " + aci, sx, y);
                sx += 20;
            }

            Button btnMoreColor = CreateFlatButton("...", sx, y, 28, 22,
                System.Drawing.Color.FromArgb(46, 54, 68), System.Drawing.Color.White);
            btnMoreColor.Click += delegate { OpenCadColorDialog(); };
            this.Controls.Add(btnMoreColor);

            // Row 2: 线型 + 比例 + 吸管
            y = 40;
            _chkLinetype = CreateCheckBox("线型", 10, y + 3, 52);
            _chkLinetype.CheckedChanged += delegate
            {
                if (_syncingUi) return;
                _settings.ModifyLinetype = _chkLinetype.Checked;
                ReturnFocusToCad();
            };
            this.Controls.Add(_chkLinetype);

            _cmbLinetype = new ComboBox();
            _cmbLinetype.Location = new Point(64, y);
            _cmbLinetype.Size = new Size(134, 23);
            _cmbLinetype.BackColor = System.Drawing.Color.FromArgb(35, 40, 50);
            _cmbLinetype.ForeColor = System.Drawing.Color.White;
            _cmbLinetype.FlatStyle = FlatStyle.Flat;
            _cmbLinetype.DropDownStyle = ComboBoxStyle.DropDown;
            _cmbLinetype.SelectedIndexChanged += delegate
            {
                if (_syncingUi) return;
                ApplySelectedLinetype();
            };
            _cmbLinetype.Leave += delegate
            {
                if (_syncingUi) return;
                ApplySelectedLinetype();
            };
            this.Controls.Add(_cmbLinetype);

            _chkScale = CreateCheckBox("比例", 206, y + 3, 50);
            _chkScale.CheckedChanged += delegate
            {
                if (_syncingUi) return;
                _settings.ModifyLinetypeScale = _chkScale.Checked;
                ReturnFocusToCad();
            };
            this.Controls.Add(_chkScale);

            _cmbScale = new ComboBox();
            _cmbScale.Location = new Point(258, y);
            _cmbScale.Size = new Size(64, 23);
            _cmbScale.BackColor = System.Drawing.Color.FromArgb(35, 40, 50);
            _cmbScale.ForeColor = System.Drawing.Color.White;
            _cmbScale.FlatStyle = FlatStyle.Flat;
            _cmbScale.Items.AddRange(new object[] { "0.1", "0.2", "0.5", "1", "2", "5", "10", "50", "100" });
            _cmbScale.SelectedIndexChanged += delegate
            {
                if (_syncingUi) return;
                ApplySelectedScale();
            };
            _cmbScale.Leave += delegate
            {
                if (_syncingUi) return;
                ApplySelectedScale();
            };
            this.Controls.Add(_cmbScale);

            Button btnEyedrop = CreateFlatButton("[吸] 吸管样式(S)", 328, y, 104, 23,
                System.Drawing.Color.FromArgb(38, 86, 118), System.Drawing.Color.White);
            btnEyedrop.Click += delegate
            {
                if (_onEyedropperRequested != null) _onEyedropperRequested();
            };
            this.Controls.Add(btnEyedrop);

            // Row 3: 联动/独占 + 拾取模式切换 + 文字/填充保护
            y = 72;
            _btnScopeMode = CreateFlatButton("[联] 联动同名块 (M)", 10, y, 138, 26,
                System.Drawing.Color.FromArgb(40, 72, 112), System.Drawing.Color.White);
            _btnScopeMode.Click += delegate
            {
                _settings.ScopeMode = (_settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName)
                    ? BlockEditScopeMode.ExclusiveCloneCurrent
                    : BlockEditScopeMode.LinkedAllSameName;
                SyncFromSettings();
                SetStatus(_settings.ScopeMode == BlockEditScopeMode.LinkedAllSameName
                    ? "已切换[联动同名块]：修改块定义，全图同类块同步变"
                    : "已切换[仅改当前块]：自动克隆新块，不伤其它同类块",
                    System.Drawing.Color.FromArgb(140, 210, 255));
                ReturnFocusToCad();
            };
            this.Controls.Add(_btnScopeMode);

            _btnPickMode = CreateFlatButton("[靶] 点选/拉框 (P)", 154, y, 146, 26,
                System.Drawing.Color.FromArgb(42, 86, 72), System.Drawing.Color.White);
            _btnPickMode.Click += delegate
            {
                BlockStylePickMode next;
                if (_settings.PickMode == BlockStylePickMode.SmartPointOrBox) next = BlockStylePickMode.WholeBlockInterior;
                else if (_settings.PickMode == BlockStylePickMode.WholeBlockInterior) next = BlockStylePickMode.SimilarInteriorLines;
                else if (_settings.PickMode == BlockStylePickMode.SimilarInteriorLines) next = BlockStylePickMode.ForceBox;
                else if (_settings.PickMode == BlockStylePickMode.ForceBox) next = BlockStylePickMode.WholeBlock;
                else next = BlockStylePickMode.SmartPointOrBox;

                SwitchPickModeFromUi(next);
            };
            this.Controls.Add(_btnPickMode);

            _chkProtectText = CreateCheckBox("保文字", 306, y + 4, 62);
            _chkProtectText.CheckedChanged += delegate
            {
                if (_syncingUi) return;
                _settings.ProtectTextAndDimension = _chkProtectText.Checked;
                ReturnFocusToCad();
            };
            this.Controls.Add(_chkProtectText);

            _chkProtectHatch = CreateCheckBox("跳填充", 370, y + 4, 62);
            _chkProtectHatch.CheckedChanged += delegate
            {
                if (_syncingUi) return;
                _settings.ProtectHatch = _chkProtectHatch.Checked;
                ReturnFocusToCad();
            };
            this.Controls.Add(_chkProtectHatch);

            // Row 4: 一键直达智能识别内部线快捷按钮 + 开始 + 撤销
            y = 104;
            _btnQuickInterior = CreateFlatButton("[内] 仅改内部线(I)", 10, y, 118, 26,
                System.Drawing.Color.FromArgb(44, 52, 66), System.Drawing.Color.FromArgb(205, 240, 255));
            _toolTip.SetToolTip(_btnQuickInterior, "选块后自动分离外轮廓与内部线：外框/外圈椅子不动，只改里面线条");
            _btnQuickInterior.Click += delegate { SwitchPickModeFromUi(BlockStylePickMode.WholeBlockInterior); };
            this.Controls.Add(_btnQuickInterior);

            _btnQuickSimilar = CreateFlatButton("[类] 同类内线(K)", 132, y, 112, 26,
                System.Drawing.Color.FromArgb(44, 52, 66), System.Drawing.Color.FromArgb(255, 232, 185));
            _toolTip.SetToolTip(_btnQuickSimilar, "用靶框点中1根内部纹理线，智能找出块内同层同色的其它内部碎线一次性改完");
            _btnQuickSimilar.Click += delegate { SwitchPickModeFromUi(BlockStylePickMode.SimilarInteriorLines); };
            this.Controls.Add(_btnQuickSimilar);

            Button btnRun = CreateFlatButton("继续拾取", 248, y, 86, 26,
                System.Drawing.Color.FromArgb(0, 122, 204), System.Drawing.Color.White);
            btnRun.Font = new System.Drawing.Font("Microsoft YaHei", 8.5F, FontStyle.Bold);
            btnRun.Click += delegate
            {
                if (_onStartInteractiveRequested != null) _onStartInteractiveRequested();
            };
            this.Controls.Add(btnRun);

            _btnUndo = CreateFlatButton("<- 撤销(U)", 338, y, 94, 26,
                System.Drawing.Color.FromArgb(60, 64, 76), System.Drawing.Color.White);
            _btnUndo.Enabled = false;
            _btnUndo.Click += delegate
            {
                if (_onUndoRequested != null) _onUndoRequested();
            };
            this.Controls.Add(_btnUndo);

            // Row 5: 状态栏
            _lblStatus = new Label();
            _lblStatus.Location = new Point(10, 138);
            _lblStatus.Size = new Size(422, 34);
            _lblStatus.ForeColor = System.Drawing.Color.FromArgb(145, 195, 235);
            _lblStatus.Text = "提示：直接用靶框点选块内线条，或点击空白处拉框（按 Esc 结束拾取）";
            this.Controls.Add(_lblStatus);
        }

        private void SwitchPickModeFromUi(BlockStylePickMode mode)
        {
            _settings.PickMode = mode;
            SyncFromSettings();
            if (_onPickModeChanged != null)
            {
                _onPickModeChanged(mode);
            }
            ReturnFocusToCad();
        }

        private void ApplySelectedLinetype()
        {
            string val = (_cmbLinetype.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(val))
            {
                _settings.TargetLinetypeName = val;
                _settings.ModifyLinetype = true;
                SyncFromSettings();
            }
            ReturnFocusToCad();
        }

        private void ApplySelectedScale()
        {
            double s;
            if (double.TryParse((_cmbScale.Text ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out s) && s > 0)
            {
                _settings.TargetLinetypeScale = s;
                _settings.ModifyLinetypeScale = true;
                SyncFromSettings();
            }
            ReturnFocusToCad();
        }

        private void OpenCadColorDialog()
        {
            try
            {
                AcadColorDialog dlg = new AcadColorDialog();
                dlg.IncludeByBlockByLayer = true;
                if (_settings.TargetColor != null)
                {
                    dlg.Color = _settings.TargetColor;
                }
                if (dlg.ShowDialog() == DialogResult.OK && dlg.Color != null)
                {
                    _settings.TargetColor = dlg.Color;
                    _settings.ModifyColor = true;
                    SyncFromSettings();
                }
            }
            catch { }
            ReturnFocusToCad();
        }

        private void AddSpecialColorChip(
            string label,
            AcadColor acadColor,
            System.Drawing.Color backColor,
            System.Drawing.Color foreColor,
            string tip,
            int x,
            int y)
        {
            Button btn = new Button();
            btn.Location = new Point(x, y);
            btn.Size = new Size(18, 22);
            btn.Text = label;
            btn.BackColor = backColor;
            btn.ForeColor = foreColor;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = System.Drawing.Color.FromArgb(75, 82, 95);
            btn.Font = new System.Drawing.Font("Microsoft YaHei", 7.5F, FontStyle.Bold);
            btn.Cursor = Cursors.Hand;
            btn.Padding = new Padding(0);

            _toolTip.SetToolTip(btn, tip);

            btn.Click += delegate
            {
                _settings.TargetColor = acadColor;
                _settings.ModifyColor = true;
                SyncFromSettings();
                ReturnFocusToCad();
            };

            this.Controls.Add(btn);
        }

        private CheckBox CreateCheckBox(string text, int x, int y, int width)
        {
            CheckBox cb = new CheckBox();
            cb.Text = text;
            cb.Location = new Point(x, y);
            cb.Size = new Size(width, 20);
            cb.ForeColor = System.Drawing.Color.FromArgb(230, 236, 244);
            cb.BackColor = System.Drawing.Color.Transparent;
            return cb;
        }

        private Button CreateFlatButton(string text, int x, int y, int w, int h, System.Drawing.Color bg, System.Drawing.Color fg)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Location = new Point(x, y);
            btn.Size = new Size(w, h);
            btn.BackColor = bg;
            btn.ForeColor = fg;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private static System.Drawing.Color ToWinFormsPreviewColor(AcadColor col)
        {
            if (col == null) return System.Drawing.Color.Gray;
            if (col.IsByLayer) return System.Drawing.Color.FromArgb(65, 75, 92);
            if (col.IsByBlock) return System.Drawing.Color.FromArgb(200, 170, 50);
            try
            {
                return col.ColorValue;
            }
            catch
            {
                return System.Drawing.Color.Gray;
            }
        }

        private void ReturnFocusToCad()
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null && doc.Window != null)
                {
                    SetFocus(doc.Window.Handle);
                }
            }
            catch { }
        }
    }
}
