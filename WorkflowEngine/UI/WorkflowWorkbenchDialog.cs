using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using Visibility = System.Windows.Visibility;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using XY_Deepening_Toolbox.WorkflowEngine.Adapters;
using XY_Deepening_Toolbox.WorkflowEngine.Engine;
using XY_Deepening_Toolbox.WorkflowEngine.Models;

namespace XY_Deepening_Toolbox.WorkflowEngine.UI
{
    /// <summary>
    /// 施工图智能翻图与工作流自动化工作台（独立非模态 WPF 窗口，使用 XamlReader.Parse 零 BAML 兼容 csc.exe 编译）
    /// </summary>
    public class WorkflowWorkbenchDialog
    {
        private static readonly string DialogXaml =
@"<Window xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
        Title=""施工图智能翻图与工作流引擎 (XY-Toolbox)""
        Width=""780"" Height=""820"" MinWidth=""700"" MinHeight=""700""
        WindowStartupLocation=""CenterScreen""
        Background=""#1E222A"" Foreground=""#ECEFF4""
        FontFamily=""Segoe UI, Microsoft YaHei, 微软雅黑"" FontSize=""12""
        ResizeMode=""CanResizeWithGrip"">

    <Window.Resources>
        <Style TargetType=""Button"">
            <Setter Property=""Background"" Value=""#2E3440""/>
            <Setter Property=""Foreground"" Value=""#ECEFF4""/>
            <Setter Property=""BorderBrush"" Value=""#4C566A""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""Padding"" Value=""10,5""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""Button"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""{TemplateBinding BorderThickness}""
                                CornerRadius=""4"" Padding=""{TemplateBinding Padding}"">
                            <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#3B4252""/>
                                <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#88C0D0""/>
                            </Trigger>
                            <Trigger Property=""IsPressed"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#434C5E""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style TargetType=""CheckBox"">
            <Setter Property=""Foreground"" Value=""#D8DEE9""/>
            <Setter Property=""VerticalAlignment"" Value=""Center""/>
        </Style>
        <Style TargetType=""RadioButton"">
            <Setter Property=""Foreground"" Value=""#D8DEE9""/>
            <Setter Property=""VerticalAlignment"" Value=""Center""/>
        </Style>
        <Style TargetType=""TextBox"">
            <Setter Property=""Background"" Value=""#151820""/>
            <Setter Property=""Foreground"" Value=""#ECEFF4""/>
            <Setter Property=""BorderBrush"" Value=""#4C566A""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""Padding"" Value=""6,4""/>
            <Setter Property=""CaretBrush"" Value=""#88C0D0""/>
        </Style>
    </Window.Resources>

    <Grid Margin=""14"">
        <Grid.RowDefinitions>
            <RowDefinition Height=""Auto""/>
            <RowDefinition Height=""Auto""/>
            <RowDefinition Height=""Auto""/>
            <RowDefinition Height=""*""/>
            <RowDefinition Height=""Auto""/>
            <RowDefinition Height=""Auto""/>
        </Grid.RowDefinitions>

        <!-- 0. 标题栏与逆向录制提取 -->
        <Border Grid.Row=""0"" Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12,10"" Margin=""0,0,0,8"">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width=""*""/>
                    <ColumnDefinition Width=""Auto""/>
                </Grid.ColumnDefinitions>
                <StackPanel>
                    <TextBlock Text=""🔁 施工图智能翻图与工作流引擎 (XYFT)"" FontSize=""14"" FontWeight=""Bold"" Foreground=""#88C0D0""/>
                    <TextBlock x:Name=""txtStatusBanner"" Text=""就绪：可选择预设模板，或按 T0 -> 人工示范 -> T1 逆向提取自动生成工作流。"" FontSize=""11"" Foreground=""#94A3B8"" Margin=""0,3,0,0""/>
                </StackPanel>
                <StackPanel Grid.Column=""1"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
                    <Button x:Name=""btnCaptureT0"" Content=""📸 采集改造前 T0"" Background=""#2E4057"" BorderBrush=""#5E81AC"" Margin=""0,0,6,0""/>
                    <Button x:Name=""btnExtractT1"" Content=""✨ 提取 T1 生成工作流"" Background=""#2E5E4E"" BorderBrush=""#68B598"" Margin=""0,0,6,0""/>
                    <Button x:Name=""btnAiConfig"" Content=""⚙️ AI 配置"" Background=""#3B4252""/>
                </StackPanel>
            </Grid>
        </Border>

        <!-- 1. 模板与文件管理 -->
        <Border Grid.Row=""1"" Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""10,8"" Margin=""0,0,0,8"">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width=""Auto""/>
                    <ColumnDefinition Width=""*""/>
                    <ColumnDefinition Width=""Auto""/>
                </Grid.ColumnDefinitions>
                <TextBlock Text=""工作流模板:"" VerticalAlignment=""Center"" FontWeight=""Bold"" Foreground=""#ECEFF4"" Margin=""0,0,8,0""/>
                <ComboBox x:Name=""cboTemplates"" Grid.Column=""1"" Height=""28"" Background=""#151820"" Foreground=""#1E222A""/>
                <StackPanel Grid.Column=""2"" Orientation=""Horizontal"" Margin=""8,0,0,0"">
                    <Button x:Name=""btnLoadJson"" Content=""📂 导入 JSON"" Margin=""0,0,6,0""/>
                    <Button x:Name=""btnSaveJson"" Content=""💾 保存工作流""/>
                </StackPanel>
            </Grid>
        </Border>

        <!-- 2. 翻图方向与作用范围 -->
        <Border Grid.Row=""2"" Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""10,8"" Margin=""0,0,0,8"">
            <StackPanel>
                <WrapPanel Margin=""0,0,0,6"">
                    <TextBlock Text=""翻图方式: "" FontWeight=""Bold"" Foreground=""#88C0D0"" VerticalAlignment=""Center"" Margin=""0,0,8,0""/>
                    <RadioButton x:Name=""radDirSame"" Content=""同向保持"" Margin=""0,0,12,0""/>
                    <RadioButton x:Name=""radDirLR"" Content=""左右镜像"" IsChecked=""True"" Margin=""0,0,12,0""/>
                    <RadioButton x:Name=""radDirTB"" Content=""上下镜像"" Margin=""0,0,12,0""/>
                    <Button x:Name=""btnPickAxis"" Content=""📏 拾取镜像轴线"" FontSize=""11"" Padding=""8,3"" Margin=""4,0,0,0""/>
                    <TextBlock x:Name=""txtAxisInfo"" Text=""(默认按图形包围盒中心轴)"" Foreground=""#94A3B8"" FontSize=""11"" VerticalAlignment=""Center"" Margin=""8,0,0,0""/>
                </WrapPanel>
                <WrapPanel>
                    <TextBlock Text=""作用范围: "" FontWeight=""Bold"" Foreground=""#A3BE8C"" VerticalAlignment=""Center"" Margin=""0,0,8,0""/>
                    <RadioButton x:Name=""radScopeAll"" Content=""整图模型空间"" IsChecked=""True"" Margin=""0,0,12,0""/>
                    <RadioButton x:Name=""radScopeSel"" Content=""手动框选范围"" Margin=""0,0,8,0""/>
                    <Button x:Name=""btnPickScope"" Content=""🎯 框选图元"" FontSize=""11"" Padding=""8,3"" Margin=""0,0,8,0""/>
                    <Button x:Name=""btnPickTplRooms"" Content=""🏠 选模板房间"" FontSize=""11"" Padding=""8,3"" Margin=""0,0,6,0""/>
                    <Button x:Name=""btnPickTgtRooms"" Content=""🏘️ 选目标房间"" FontSize=""11"" Padding=""8,3""/>
                </WrapPanel>
            </StackPanel>
        </Border>

        <!-- 3. 主体双栏：左-可勾选排序步骤流 + AI指令；右-审图冲突导航 + VLM采纳 -->
        <Grid Grid.Row=""3"" Margin=""0,0,0,8"">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width=""1.15*""/>
                <ColumnDefinition Width=""10""/>
                <ColumnDefinition Width=""*""/>
            </Grid.ColumnDefinitions>

            <!-- 左栏：步骤编排 + LLM自然语言修改 -->
            <Border Grid.Column=""0"" Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""10"">
                <Grid>
                    <Grid.RowDefinitions>
                        <RowDefinition Height=""Auto""/>
                        <RowDefinition Height=""*""/>
                        <RowDefinition Height=""Auto""/>
                        <RowDefinition Height=""Auto""/>
                    </Grid.RowDefinitions>
                    <Grid Grid.Row=""0"" Margin=""0,0,0,6"">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""Auto""/>
                        </Grid.ColumnDefinitions>
                        <TextBlock Text=""执行步骤流水线（勾选启用，支持断点幽灵预览）"" FontWeight=""Bold"" Foreground=""#ECEFF4"" VerticalAlignment=""Center""/>
                        <StackPanel Grid.Column=""1"" Orientation=""Horizontal"">
                            <Button x:Name=""btnStepUp"" Content=""▲"" Padding=""8,2"" Margin=""0,0,4,0""/>
                            <Button x:Name=""btnStepDown"" Content=""▼"" Padding=""8,2""/>
                        </StackPanel>
                    </Grid>

                    <ListBox x:Name=""lstSteps"" Grid.Row=""1"" Background=""#181C24"" BorderBrush=""#3B4252"" Foreground=""#ECEFF4"" Padding=""4"" Margin=""0,0,0,8""/>

                    <StackPanel Grid.Row=""2"" Margin=""0,0,0,6"">
                        <TextBlock Text=""AI 自然语言编排工作流 / 未知图层补全:"" FontSize=""11"" Foreground=""#88C0D0"" Margin=""0,0,0,4""/>
                        <Grid>
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""*""/>
                                <ColumnDefinition Width=""6""/>
                                <ColumnDefinition Width=""Auto""/>
                            </Grid.ColumnDefinitions>
                            <TextBox x:Name=""txtAiPrompt"" Height=""28"" Grid.Column=""0"" ToolTip=""例如：关闭Xref步骤，开启布局同步并在镜像前暂停预览""/>
                            <Button x:Name=""btnAiEditSteps"" Grid.Column=""2"" Content=""🤖 AI 调整步骤"" Background=""#3B4252"" BorderBrush=""#81A1C1""/>
                        </Grid>
                    </StackPanel>

                    <Button x:Name=""btnAiMapLayers"" Grid.Row=""3"" Content=""🧩 LLM 自动识别未知图层并补全 CSV 映射"" Background=""#2E3B4E"" BorderBrush=""#5E81AC""/>
                </Grid>
            </Border>

            <!-- 右栏：冲突审图导航 + VLM 建议一键采纳 -->
            <Border Grid.Column=""2"" Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""10"">
                <Grid>
                    <Grid.RowDefinitions>
                        <RowDefinition Height=""Auto""/>
                        <RowDefinition Height=""*""/>
                        <RowDefinition Height=""Auto""/>
                        <RowDefinition Height=""Auto""/>
                    </Grid.RowDefinitions>
                    <TextBlock Grid.Row=""0"" Text=""冲突与变异导航清单（双击飞跃定位）"" FontWeight=""Bold"" Foreground=""#EBCB8B"" Margin=""0,0,0,6""/>
                    <ListBox x:Name=""lstAuditIssues"" Grid.Row=""1"" Background=""#181C24"" BorderBrush=""#3B4252"" Foreground=""#ECEFF4"" Padding=""4"" Margin=""0,0,0,8""/>
                    <TextBox x:Name=""txtVlmAdvice"" Grid.Row=""2"" Height=""62"" TextWrapping=""Wrap"" VerticalScrollBarVisibility=""Auto"" IsReadOnly=""True"" Text=""选中冲突条目后，可点击下方按钮调用 VLM 获取局部避让建议。"" Margin=""0,0,0,6""/>
                    <Grid Grid.Row=""3"">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""6""/>
                            <ColumnDefinition Width=""*""/>
                        </Grid.ColumnDefinitions>
                        <Button x:Name=""btnAskVlm"" Grid.Column=""0"" Content=""👁️ 获取 VLM 建议"" Background=""#3B4252""/>
                        <Button x:Name=""btnAdoptVlm"" Grid.Column=""2"" Content=""⚡ 一键采纳微调"" Background=""#2E5E4E"" BorderBrush=""#68B598""/>
                    </Grid>
                </Grid>
            </Border>
        </Grid>

        <!-- 4. 执行状态日志 -->
        <TextBox x:Name=""txtRunLog"" Grid.Row=""4"" Height=""64"" IsReadOnly=""True"" TextWrapping=""Wrap"" VerticalScrollBarVisibility=""Auto"" FontSize=""11"" Foreground=""#A3BE8C"" Margin=""0,0,0,8""/>

        <!-- 5. 底部执行栏 -->
        <Grid Grid.Row=""5"">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width=""*""/>
                <ColumnDefinition Width=""Auto""/>
                <ColumnDefinition Width=""Auto""/>
            </Grid.ColumnDefinitions>
            <Button x:Name=""btnRunActive"" Grid.Column=""0"" Content=""🚀 执行当前图纸翻图工作流"" Background=""#2B5B84"" BorderBrush=""#88C0D0"" Foreground=""#FFFFFF"" FontWeight=""Bold"" FontSize=""13"" Height=""36"" Margin=""0,0,8,0""/>
            <Button x:Name=""btnRunBatch"" Grid.Column=""1"" Content=""📂 后台批量处理多张 DWG"" Background=""#434C5E"" BorderBrush=""#81A1C1"" Height=""36"" Margin=""0,0,8,0""/>
            <Button x:Name=""btnClose"" Grid.Column=""2"" Content=""关闭"" Height=""36"" Padding=""20,6""/>
        </Grid>
    </Grid>
</Window>";

        private static WorkflowWorkbenchDialog _activeInstance;

        private readonly Document _doc;
        private readonly WorkflowViewModel _vm;
        private Window _window;

        private TextBlock _txtStatusBanner;
        private TextBlock _txtAxisInfo;
        private ComboBox _cboTemplates;
        private RadioButton _radDirSame;
        private RadioButton _radDirLR;
        private RadioButton _radDirTB;
        private RadioButton _radScopeAll;
        private RadioButton _radScopeSel;
        private ListBox _lstSteps;
        private ListBox _lstAuditIssues;
        private TextBox _txtAiPrompt;
        private TextBox _txtVlmAdvice;
        private TextBox _txtRunLog;

        public static void ShowDialog(Document doc)
        {
            if (doc == null) return;
            if (_activeInstance != null && _activeInstance._window != null && _activeInstance._window.IsLoaded)
            {
                try
                {
                    _activeInstance._window.Activate();
                    return;
                }
                catch { }
            }

            WorkflowWorkbenchDialog dlg = new WorkflowWorkbenchDialog(doc);
            _activeInstance = dlg;
            Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessWindow(dlg._window);
        }

        private WorkflowWorkbenchDialog(Document doc)
        {
            _doc = doc;
            _vm = new WorkflowViewModel();
            InitializeComponent();
            RefreshTemplateDropdown();
            RefreshStepList();
        }

        private void InitializeComponent()
        {
            _window = (Window)XamlReader.Parse(DialogXaml);
            _window.Closed += delegate { if (_activeInstance == this) _activeInstance = null; };

            _txtStatusBanner = (TextBlock)_window.FindName("txtStatusBanner");
            _txtAxisInfo = (TextBlock)_window.FindName("txtAxisInfo");
            _cboTemplates = (ComboBox)_window.FindName("cboTemplates");
            _radDirSame = (RadioButton)_window.FindName("radDirSame");
            _radDirLR = (RadioButton)_window.FindName("radDirLR");
            _radDirTB = (RadioButton)_window.FindName("radDirTB");
            _radScopeAll = (RadioButton)_window.FindName("radScopeAll");
            _radScopeSel = (RadioButton)_window.FindName("radScopeSel");
            _lstSteps = (ListBox)_window.FindName("lstSteps");
            _lstAuditIssues = (ListBox)_window.FindName("lstAuditIssues");
            _txtAiPrompt = (TextBox)_window.FindName("txtAiPrompt");
            _txtVlmAdvice = (TextBox)_window.FindName("txtVlmAdvice");
            _txtRunLog = (TextBox)_window.FindName("txtRunLog");

            Button btnCaptureT0 = (Button)_window.FindName("btnCaptureT0");
            Button btnExtractT1 = (Button)_window.FindName("btnExtractT1");
            Button btnAiConfig = (Button)_window.FindName("btnAiConfig");
            Button btnLoadJson = (Button)_window.FindName("btnLoadJson");
            Button btnSaveJson = (Button)_window.FindName("btnSaveJson");
            Button btnPickAxis = (Button)_window.FindName("btnPickAxis");
            Button btnPickScope = (Button)_window.FindName("btnPickScope");
            Button btnPickTplRooms = (Button)_window.FindName("btnPickTplRooms");
            Button btnPickTgtRooms = (Button)_window.FindName("btnPickTgtRooms");
            Button btnStepUp = (Button)_window.FindName("btnStepUp");
            Button btnStepDown = (Button)_window.FindName("btnStepDown");
            Button btnAiEditSteps = (Button)_window.FindName("btnAiEditSteps");
            Button btnAiMapLayers = (Button)_window.FindName("btnAiMapLayers");
            Button btnAskVlm = (Button)_window.FindName("btnAskVlm");
            Button btnAdoptVlm = (Button)_window.FindName("btnAdoptVlm");
            Button btnRunActive = (Button)_window.FindName("btnRunActive");
            Button btnRunBatch = (Button)_window.FindName("btnRunBatch");
            Button btnClose = (Button)_window.FindName("btnClose");

            _cboTemplates.SelectionChanged += CboTemplates_SelectionChanged;
            _radDirSame.Checked += delegate { _vm.MirrorMode = MirrorDirectionMode.SameDirection; };
            _radDirLR.Checked += delegate { _vm.MirrorMode = MirrorDirectionMode.MirrorLeftRight; };
            _radDirTB.Checked += delegate { _vm.MirrorMode = MirrorDirectionMode.MirrorTopBottom; };
            _radScopeAll.Checked += delegate { _vm.ScopeMode = WorkflowScopeMode.FullDrawing; };
            _radScopeSel.Checked += delegate { _vm.ScopeMode = WorkflowScopeMode.ManualSelection; };

            btnCaptureT0.Click += BtnCaptureT0_Click;
            btnExtractT1.Click += BtnExtractT1_Click;
            btnAiConfig.Click += BtnAiConfig_Click;
            btnLoadJson.Click += BtnLoadJson_Click;
            btnSaveJson.Click += BtnSaveJson_Click;
            btnPickAxis.Click += BtnPickAxis_Click;
            btnPickScope.Click += BtnPickScope_Click;
            btnPickTplRooms.Click += delegate { PickRoomsInto(_vm.Context.TemplateRoomIds, "模板房间闭合多段线"); };
            btnPickTgtRooms.Click += delegate { PickRoomsInto(_vm.Context.TargetRoomIds, "目标房间闭合多段线"); };
            btnStepUp.Click += delegate { MoveSelectedStep(-1); };
            btnStepDown.Click += delegate { MoveSelectedStep(1); };
            btnAiEditSteps.Click += BtnAiEditSteps_Click;
            btnAiMapLayers.Click += BtnAiMapLayers_Click;
            btnAskVlm.Click += BtnAskVlm_Click;
            btnAdoptVlm.Click += BtnAdoptVlm_Click;
            btnRunActive.Click += BtnRunActive_Click;
            btnRunBatch.Click += BtnRunBatch_Click;
            btnClose.Click += delegate { _window.Close(); };

            _lstAuditIssues.MouseDoubleClick += LstAuditIssues_MouseDoubleClick;
            _lstAuditIssues.SelectionChanged += delegate
            {
                AuditIssue sel = GetSelectedAuditIssue();
                if (sel != null && !string.IsNullOrEmpty(sel.VlmSuggestion))
                {
                    _txtVlmAdvice.Text = sel.VlmSuggestion;
                }
            };
        }

        private void RefreshTemplateDropdown()
        {
            _cboTemplates.Items.Clear();
            _cboTemplates.Items.Add(new ComboBoxItem { Content = "★ 标准住宅翻图流水线 (默认)", Tag = "PRESET_0" });
            _cboTemplates.Items.Add(new ComboBoxItem { Content = "底图剥离 Xref 预处理", Tag = "PRESET_1" });
            _cboTemplates.Items.Add(new ComboBoxItem { Content = "纯镜像翻图 + 布局视口同步", Tag = "PRESET_2" });
            _cboTemplates.Items.Add(new ComboBoxItem { Content = "仅施工图冲突体检审图", Tag = "PRESET_3" });

            foreach (string f in _vm.ListSavedWorkflowFiles())
            {
                _cboTemplates.Items.Add(new ComboBoxItem
                {
                    Content = "[已保存] " + Path.GetFileName(f),
                    Tag = f
                });
            }
            if (_cboTemplates.Items.Count > 0) _cboTemplates.SelectedIndex = 0;
        }

        private void CboTemplates_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ComboBoxItem item = _cboTemplates.SelectedItem as ComboBoxItem;
            if (item == null || item.Tag == null) return;
            string tag = item.Tag.ToString();
            if (tag.StartsWith("PRESET_"))
            {
                int idx = 0;
                int.TryParse(tag.Substring(7), out idx);
                _vm.LoadPresetByIndex(idx);
            }
            else if (File.Exists(tag))
            {
                WorkflowPipeline loaded = WorkflowPipeline.LoadFromFile(tag);
                if (loaded != null) _vm.CurrentPipeline = loaded;
            }
            RefreshStepList();
        }

        private void RefreshStepList()
        {
            _lstSteps.Items.Clear();
            if (_vm.CurrentPipeline == null || _vm.CurrentPipeline.Steps == null) return;

            foreach (StepNode step in _vm.CurrentPipeline.Steps)
            {
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };

                CheckBox chkEnable = new CheckBox
                {
                    IsChecked = step.Enabled,
                    Content = string.Format("{0}. {1}", step.Order, step.Name),
                    Width = 260
                };
                StepNode captured = step;
                chkEnable.Checked += delegate { captured.Enabled = true; };
                chkEnable.Unchecked += delegate { captured.Enabled = false; };

                CheckBox chkPause = new CheckBox
                {
                    IsChecked = step.PauseForPreview,
                    Content = "幽灵预览暂停",
                    Foreground = System.Windows.Media.Brushes.LightSkyBlue,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                chkPause.Checked += delegate { captured.PauseForPreview = true; };
                chkPause.Unchecked += delegate { captured.PauseForPreview = false; };

                row.Children.Add(chkEnable);
                row.Children.Add(chkPause);
                _lstSteps.Items.Add(new ListBoxItem { Content = row, Tag = step });
            }
        }

        private void MoveSelectedStep(int delta)
        {
            int idx = _lstSteps.SelectedIndex;
            if (idx < 0) return;
            _vm.MoveStep(idx, delta);
            RefreshStepList();
            int nextIdx = Math.Max(0, Math.Min(_lstSteps.Items.Count - 1, idx + delta));
            if (_lstSteps.Items.Count > 0) _lstSteps.SelectedIndex = nextIdx;
        }

        private void BtnCaptureT0_Click(object sender, RoutedEventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            _vm.CaptureT0(doc.Database);
            _txtStatusBanner.Text = string.Format("已采集 T0 基准快照（{0} 个图元），请人工示范修改一处后点击「✨ 提取 T1」。",
                _vm.SnapshotT0 != null ? _vm.SnapshotT0.Entities.Count : 0);
        }

        private void BtnExtractT1_Click(object sender, RoutedEventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string msg;
            if (_vm.ExtractPipelineFromT1(doc.Database, out msg))
            {
                RefreshStepList();
                _txtStatusBanner.Text = msg;
            }
            else
            {
                MessageBox.Show(msg, "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnPickAxis_Click(object sender, RoutedEventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            _window.Visibility = Visibility.Hidden;
            try
            {
                PromptPointResult p1 = doc.Editor.GetPoint("\n[翻图工作流] 请点选镜像轴线起点: ");
                if (p1.Status != PromptStatus.OK) return;
                PromptPointOptions p2Opt = new PromptPointOptions("\n[翻图工作流] 请点选镜像轴线终点: ");
                p2Opt.UseBasePoint = true;
                p2Opt.BasePoint = p1.Value;
                PromptPointResult p2 = doc.Editor.GetPoint(p2Opt);
                if (p2.Status != PromptStatus.OK) return;

                _vm.Context.AxisPt1 = p1.Value;
                _vm.Context.AxisPt2 = p2.Value;
                _vm.Context.HasAxis = true;
                _txtAxisInfo.Text = string.Format("已拾取轴线 ({0:0},{1:0})->({2:0},{3:0})",
                    p1.Value.X, p1.Value.Y, p2.Value.X, p2.Value.Y);
            }
            finally
            {
                _window.Visibility = Visibility.Visible;
                _window.Activate();
            }
        }

        private void BtnPickScope_Click(object sender, RoutedEventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            _window.Visibility = Visibility.Hidden;
            try
            {
                PromptSelectionOptions pso = new PromptSelectionOptions();
                pso.MessageForAdding = "\n[翻图工作流] 请框选要处理的目标图元范围: ";
                PromptSelectionResult psr = doc.Editor.GetSelection(pso);
                if (psr.Status == PromptStatus.OK && psr.Value != null)
                {
                    _vm.Context.SelectedEntityIds.Clear();
                    _vm.Context.SelectedEntityIds.AddRange(psr.Value.GetObjectIds());
                    _radScopeSel.IsChecked = true;
                    _txtStatusBanner.Text = string.Format("已框选 {0} 个图元作为当前工作流范围。", _vm.Context.SelectedEntityIds.Count);
                }
            }
            finally
            {
                _window.Visibility = Visibility.Visible;
                _window.Activate();
            }
        }

        private void PickRoomsInto(List<ObjectId> targetList, string desc)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            _window.Visibility = Visibility.Hidden;
            try
            {
                PromptSelectionOptions pso = new PromptSelectionOptions();
                pso.MessageForAdding = "\n[翻图工作流] 请选择" + desc + ": ";
                PromptSelectionResult psr = doc.Editor.GetSelection(pso);
                if (psr.Status == PromptStatus.OK && psr.Value != null)
                {
                    targetList.Clear();
                    targetList.AddRange(psr.Value.GetObjectIds());
                    _txtStatusBanner.Text = string.Format("已拾取 {0} 个{1}。", targetList.Count, desc);
                }
            }
            finally
            {
                _window.Visibility = Visibility.Visible;
                _window.Activate();
            }
        }

        private void BtnLoadJson_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog ofd = new Microsoft.Win32.OpenFileDialog();
            ofd.Filter = "工作流配置文件 (*.workflow.json;*.json)|*.workflow.json;*.json";
            ofd.InitialDirectory = WorkflowViewModel.GetWorkflowStorageDir();
            if (ofd.ShowDialog() == true)
            {
                WorkflowPipeline p = WorkflowPipeline.LoadFromFile(ofd.FileName);
                if (p != null)
                {
                    _vm.CurrentPipeline = p;
                    RefreshStepList();
                    _txtStatusBanner.Text = "已加载工作流: " + p.Name;
                }
            }
        }

        private void BtnSaveJson_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.SaveFileDialog sfd = new Microsoft.Win32.SaveFileDialog();
            sfd.Filter = "工作流配置文件 (*.workflow.json)|*.workflow.json";
            sfd.InitialDirectory = WorkflowViewModel.GetWorkflowStorageDir();
            sfd.FileName = "custom_flip.workflow.json";
            if (sfd.ShowDialog() == true)
            {
                WorkflowPipeline.SaveToFile(_vm.CurrentPipeline, sfd.FileName);
                RefreshTemplateDropdown();
                _txtStatusBanner.Text = "已保存工作流至: " + Path.GetFileName(sfd.FileName);
            }
        }

        private void BtnRunActive_Click(object sender, RoutedEventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            _vm.SyncContextBeforeRun(doc.Database);
            _txtRunLog.Text = "正在执行工作流...";

            WorkflowRunReport report = WorkflowRunner.ExecuteInActiveDocument(
                doc,
                _vm.CurrentPipeline,
                _vm.Context,
                delegate(StepNode step, string previewMsg)
                {
                    MessageBoxResult dr = MessageBox.Show(
                        previewMsg,
                        "工作流断点幽灵预览确认",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    return dr == MessageBoxResult.Yes;
                });

            _txtRunLog.Text = string.Join("\n", report.StepLogs.ToArray()) + "\n" + report.Summary;
            _vm.UpdateAuditIssues(report.AuditIssues);
            RefreshAuditList();
            try { doc.Editor.Regen(); } catch { }
        }

        private void BtnRunBatch_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog ofd = new Microsoft.Win32.OpenFileDialog();
            ofd.Multiselect = true;
            ofd.Filter = "AutoCAD 图纸 (*.dwg)|*.dwg";
            if (ofd.ShowDialog() != true || ofd.FileNames == null || ofd.FileNames.Length == 0) return;

            _txtRunLog.Text = "正在后台 Side-Database 批处理...\n";
            List<WorkflowRunReport> reports = WorkflowRunner.ExecuteBatchOnFiles(
                ofd.FileNames,
                _vm.CurrentPipeline,
                _vm.Context,
                delegate(string line) { _txtRunLog.AppendText(line + "\n"); });

            _txtStatusBanner.Text = string.Format("后台批处理完成：共处理 {0} 份 DWG 文件。", reports.Count);
        }

        private void RefreshAuditList()
        {
            _lstAuditIssues.Items.Clear();
            foreach (AuditIssue iss in _vm.AuditIssues)
            {
                _lstAuditIssues.Items.Add(new ListBoxItem
                {
                    Content = string.Format("[{0}] {1}", iss.Severity, iss.Description),
                    Tag = iss
                });
            }
        }

        private AuditIssue GetSelectedAuditIssue()
        {
            ListBoxItem item = _lstAuditIssues.SelectedItem as ListBoxItem;
            return item != null ? (item.Tag as AuditIssue) : null;
        }

        private void LstAuditIssues_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            AuditIssue iss = GetSelectedAuditIssue();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (iss == null || doc == null) return;
            CompareDiffAdapter.ZoomToBounds(doc, iss.ToExtents3d());
        }

        private void BtnAiEditSteps_Click(object sender, RoutedEventArgs e)
        {
            string instruction = (_txtAiPrompt.Text ?? "").Trim();
            if (string.IsNullOrEmpty(instruction))
            {
                MessageBox.Show("请先输入自然语言调整指令（如：关闭Xref，只保留镜像和审图）。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string curJson = _vm.CurrentPipeline.ToJson();
            _txtStatusBanner.Text = "正在异步请求 LLM 调整工作流步骤...";

            Thread t = new Thread(delegate()
            {
                string err;
                string newJson = AiGatewayAdapter.RequestWorkflowEditJson(curJson, instruction, out err);
                _window.Dispatcher.BeginInvoke(new Action(delegate()
                {
                    if (!string.IsNullOrEmpty(newJson))
                    {
                        WorkflowPipeline p = WorkflowPipeline.FromJson(newJson);
                        if (p != null && p.Steps != null && p.Steps.Count > 0)
                        {
                            _vm.CurrentPipeline = p;
                            RefreshStepList();
                            _txtStatusBanner.Text = "AI 已根据指令更新工作流步骤，请核对后执行。";
                            return;
                        }
                    }
                    _txtStatusBanner.Text = "AI 调整未生效：" + (string.IsNullOrEmpty(err) ? "返回结构无效" : err);
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        private void BtnAiMapLayers_Click(object sender, RoutedEventArgs e)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            List<string> unmapped;
            double hitRate = LayerMappingAdapter.ComputeMappingHitRate(doc.Database, out unmapped);
            if (unmapped.Count == 0)
            {
                MessageBox.Show(string.Format("当前图层映射命中率 {0:P0}，全部图层均已覆盖。", hitRate), "图层映射完整", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _txtStatusBanner.Text = string.Format("命中率 {0:P0}（{1} 个未知图层），正在异步调用 LLM 补全...", hitRate, unmapped.Count);
            Thread t = new Thread(delegate()
            {
                string err;
                Dictionary<string, string> suggested = AiGatewayAdapter.RequestLayerMappings(unmapped, out err);
                _window.Dispatcher.BeginInvoke(new Action(delegate()
                {
                    if (suggested == null || suggested.Count == 0)
                    {
                        MessageBox.Show("未能获取 AI 图层映射：" + err, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    foreach (KeyValuePair<string, string> kv in suggested)
                    {
                        sb.AppendLine(kv.Key + "  ->  " + kv.Value);
                    }
                    if (MessageBox.Show("AI 建议补全以下映射，是否写入本地 CSV 缓存？\n\n" + sb.ToString(),
                        "确认写入图层映射", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        WorkflowViewModel.ApplyAiLayerMappingsToCsv(doc.Database, suggested);
                        _txtStatusBanner.Text = string.Format("已采纳并缓存 {0} 条 AI 图层映射规则。", suggested.Count);
                    }
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        private void BtnAskVlm_Click(object sender, RoutedEventArgs e)
        {
            AuditIssue iss = GetSelectedAuditIssue();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (iss == null || doc == null)
            {
                MessageBox.Show("请先在右侧冲突清单中选择一条记录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            CompareDiffAdapter.ZoomToBounds(doc, iss.ToExtents3d());
            byte[] png = AiGatewayAdapter.CaptureActiveViewPng(doc, 1024);
            _txtVlmAdvice.Text = "正在异步请求 VLM 分析当前碰撞局部视图...";

            Thread t = new Thread(delegate()
            {
                string err;
                string advice = AiGatewayAdapter.RequestVlmCollisionAdvice(png, iss.Description, out err);
                _window.Dispatcher.BeginInvoke(new Action(delegate()
                {
                    if (!string.IsNullOrEmpty(advice))
                    {
                        iss.VlmSuggestion = advice;
                        _txtVlmAdvice.Text = advice;
                    }
                    else
                    {
                        _txtVlmAdvice.Text = "获取 VLM 建议失败：" + err;
                    }
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        private void BtnAdoptVlm_Click(object sender, RoutedEventArgs e)
        {
            AuditIssue iss = GetSelectedAuditIssue();
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (iss == null || doc == null) return;

            string msg;
            _vm.TryApplySuggestedShift(doc, iss, out msg);
            _txtStatusBanner.Text = msg;
            _txtRunLog.AppendText("\n[采纳建议] " + msg);
        }

        private void BtnAiConfig_Click(object sender, RoutedEventArgs e)
        {
            WorkflowAiConfig cfg = AiGatewayAdapter.LoadConfig();
            string maskedKey = "";
            if (!string.IsNullOrEmpty(cfg.ApiKey))
            {
                maskedKey = cfg.ApiKey.Length > 8
                    ? (cfg.ApiKey.Substring(0, 4) + "********" + cfg.ApiKey.Substring(cfg.ApiKey.Length - 4))
                    : "********";
            }

            Window cw = new Window
            {
                Title = "AI 网关配置 (默认兼容 Agnes / 可手动调整)",
                Width = 480,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = _window,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 34, 42)),
                ResizeMode = ResizeMode.NoResize
            };

            StackPanel sp = new StackPanel { Margin = new Thickness(14) };
            TextBlock lblHint = new TextBlock
            {
                Text = "默认自动继承 %LOCALAPPDATA%\\XY_ReviewTool\\llm_config.json (Agnes)，也可手动覆盖：",
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(136, 192, 208)),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };

            TextBox tbEp = new TextBox
            {
                Text = cfg.Endpoint ?? "https://apihub.agnes-ai.com/v1",
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 24, 32)),
                Foreground = System.Windows.Media.Brushes.White,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 2, 0, 8)
            };
            TextBox tbKey = new TextBox
            {
                Text = "",
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 24, 32)),
                Foreground = System.Windows.Media.Brushes.White,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 2, 0, 8)
            };
            TextBox tbLlm = new TextBox
            {
                Text = cfg.LlmModel ?? "agnes-3.0-flash",
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 24, 32)),
                Foreground = System.Windows.Media.Brushes.White,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 2, 0, 8)
            };
            TextBox tbVlm = new TextBox
            {
                Text = cfg.VlmModel ?? "agnes-3.0-flash",
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 24, 32)),
                Foreground = System.Windows.Media.Brushes.White,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 2, 0, 10)
            };

            StackPanel btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button btnSyncAgnes = new Button { Content = "🔄 读取 Agnes 配置", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 0) };
            Button btnTest = new Button { Content = "🔌 测试连接", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 0) };
            Button btnSave = new Button
            {
                Content = "💾 保存配置",
                Padding = new Thickness(14, 5, 14, 5),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(43, 91, 132)),
                Foreground = System.Windows.Media.Brushes.White
            };

            btnSyncAgnes.Click += delegate
            {
                WorkflowAiConfig rc = AiGatewayAdapter.LoadFromReviewToolConfig();
                tbEp.Text = rc.Endpoint ?? "https://apihub.agnes-ai.com/v1";
                tbLlm.Text = rc.LlmModel ?? "agnes-3.0-flash";
                tbVlm.Text = rc.VlmModel ?? "agnes-3.0-flash";
                if (!string.IsNullOrEmpty(rc.ApiKey))
                {
                    cfg.ApiKey = rc.ApiKey;
                    tbKey.Text = "";
                }
                MessageBox.Show("已从 XY_ReviewTool 读取 Agnes 配置！", "同步成功", MessageBoxButton.OK, MessageBoxImage.Information);
            };

            btnTest.Click += delegate
            {
                WorkflowAiConfig testCfg = new WorkflowAiConfig
                {
                    Endpoint = tbEp.Text.Trim(),
                    ApiKey = !string.IsNullOrEmpty(tbKey.Text.Trim()) ? tbKey.Text.Trim() : cfg.ApiKey,
                    LlmModel = tbLlm.Text.Trim(),
                    VlmModel = tbVlm.Text.Trim()
                };
                string testMsg;
                bool ok = AiGatewayAdapter.TestConnection(testCfg, out testMsg);
                MessageBox.Show(testMsg, ok ? "连接测试通过" : "连接测试失败", MessageBoxButton.OK,
                    ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            };

            btnSave.Click += delegate
            {
                cfg.Endpoint = tbEp.Text.Trim();
                if (!string.IsNullOrEmpty(tbKey.Text.Trim()))
                {
                    cfg.ApiKey = tbKey.Text.Trim();
                }
                cfg.LlmModel = tbLlm.Text.Trim();
                cfg.VlmModel = tbVlm.Text.Trim();
                AiGatewayAdapter.SaveConfig(cfg);
                cw.Close();
            };

            sp.Children.Add(lblHint);
            sp.Children.Add(new TextBlock { Text = "API Base URL (Agnes / OpenAI 兼容):", Foreground = System.Windows.Media.Brushes.White });
            sp.Children.Add(tbEp);
            sp.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(maskedKey)
                    ? "API Key:"
                    : string.Format("API Key (当前已保存: {0}，留空表示保留原密钥):", maskedKey),
                Foreground = System.Windows.Media.Brushes.White
            });
            sp.Children.Add(tbKey);
            sp.Children.Add(new TextBlock { Text = "LLM Model (文本编排/图层映射):", Foreground = System.Windows.Media.Brushes.White });
            sp.Children.Add(tbLlm);
            sp.Children.Add(new TextBlock { Text = "VLM Model (视觉碰撞建议):", Foreground = System.Windows.Media.Brushes.White });
            sp.Children.Add(tbVlm);

            btnRow.Children.Add(btnSyncAgnes);
            btnRow.Children.Add(btnTest);
            btnRow.Children.Add(btnSave);
            sp.Children.Add(btnRow);

            cw.Content = sp;
            cw.ShowDialog();
        }
    }
}
