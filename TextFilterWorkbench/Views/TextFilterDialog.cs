using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Visibility = System.Windows.Visibility;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Colors;
using TextFilterWorkbench.Models;
using TextFilterWorkbench.Services;

namespace TextFilterWorkbench.Views
{
    /// <summary>
    /// 智能文字选择与批量过滤工作台 WPF 交互界面
    /// </summary>
    public class TextFilterDialog
    {
        private static readonly string DialogXaml =
@"<Window xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
        Title=""智能文字选择与批量过滤工作台 (XY-Toolbox)""
        Width=""820"" Height=""800"" MinWidth=""760"" MinHeight=""720""
        WindowStartupLocation=""CenterScreen""
        Background=""#1E222A"" Foreground=""#ECEFF4""
        FontFamily=""Segoe UI, Microsoft YaHei, 微软雅黑"" FontSize=""12""
        ResizeMode=""CanResizeWithGrip""
        KeyboardNavigation.DirectionalNavigation=""None""
        KeyboardNavigation.TabNavigation=""Local"">

    <Window.Resources>
        <!-- 基础按钮样式 -->
        <Style TargetType=""Button"">
            <Setter Property=""Background"" Value=""#2E3440""/>
            <Setter Property=""Foreground"" Value=""#ECEFF4""/>
            <Setter Property=""BorderBrush"" Value=""#4C566A""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""Padding"" Value=""12,6""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""Button"">
                        <Border x:Name=""btnBorder""
                                Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""{TemplateBinding BorderThickness}""
                                Padding=""{TemplateBinding Padding}""
                                CornerRadius=""4"">
                            <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""btnBorder"" Property=""Opacity"" Value=""0.88""/>
                            </Trigger>
                            <Trigger Property=""IsPressed"" Value=""True"">
                                <Setter TargetName=""btnBorder"" Property=""Opacity"" Value=""0.75""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- 文本框样式 -->
        <Style TargetType=""TextBox"">
            <Setter Property=""Background"" Value=""#16191F""/>
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
            <Setter Property=""BorderBrush"" Value=""#5E6A82""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""Padding"" Value=""6,3""/>
            <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
            <Setter Property=""CaretBrush"" Value=""#FFFFFF""/>
        </Style>

        <!-- 复选框样式 -->
        <Style TargetType=""CheckBox"">
            <Setter Property=""Foreground"" Value=""#ECEFF4""/>
            <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
        </Style>

        <!-- 单选框样式 -->
        <Style TargetType=""RadioButton"">
            <Setter Property=""Foreground"" Value=""#ECEFF4""/>
            <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
        </Style>

        <!-- 深色不可编辑 ComboBox 模板 -->
        <ControlTemplate x:Key=""DarkComboBoxTemplate"" TargetType=""{x:Type ComboBox}"">
            <Grid x:Name=""templateRoot"" SnapsToDevicePixels=""True"">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width=""*""/>
                    <ColumnDefinition MinWidth=""24"" Width=""24""/>
                </Grid.ColumnDefinitions>

                <Border x:Name=""mainBorder"" Grid.ColumnSpan=""2""
                        Background=""#16191F""
                        BorderBrush=""#5E6A82""
                        BorderThickness=""1""
                        CornerRadius=""3""/>

                <ContentPresenter Grid.Column=""0""
                                  Content=""{TemplateBinding SelectionBoxItem}""
                                  ContentTemplate=""{TemplateBinding SelectionBoxItemTemplate}""
                                  ContentTemplateSelector=""{TemplateBinding ItemTemplateSelector}""
                                  Margin=""8,3""
                                  VerticalAlignment=""Center""
                                  HorizontalAlignment=""Left""
                                  IsHitTestVisible=""False"">
                    <ContentPresenter.Resources>
                        <Style TargetType=""TextBlock"">
                            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
                            <Setter Property=""FontWeight"" Value=""Bold""/>
                        </Style>
                    </ContentPresenter.Resources>
                </ContentPresenter>

                <ToggleButton Grid.Column=""1"" Background=""Transparent"" BorderThickness=""0"" Focusable=""False""
                              IsChecked=""{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"">
                    <Path Data=""M 0 0 L 4 4 L 8 0 Z"" Fill=""#88C0D0"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                </ToggleButton>

                <Popup x:Name=""PART_Popup"" AllowsTransparency=""True"" Grid.ColumnSpan=""2""
                       IsOpen=""{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}""
                       Placement=""Bottom"" PopupAnimation=""Slide"">
                    <Border x:Name=""dropDownBorder"" Background=""#1E222A"" BorderBrush=""#5E6A82"" BorderThickness=""1""
                            CornerRadius=""3"" MaxHeight=""260"" MinWidth=""{Binding ActualWidth, ElementName=templateRoot}"">
                        <ScrollViewer SnapsToDevicePixels=""True"">
                            <ItemsPresenter KeyboardNavigation.DirectionalNavigation=""Contained""/>
                        </ScrollViewer>
                    </Border>
                </Popup>
            </Grid>
        </ControlTemplate>

        <Style TargetType=""ComboBoxItem"">
            <Setter Property=""Background"" Value=""#1E222A""/>
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
            <Setter Property=""Padding"" Value=""8,5""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""ComboBoxItem"">
                        <Border x:Name=""itemBorder"" Background=""{TemplateBinding Background}""
                                Padding=""{TemplateBinding Padding}"" SnapsToDevicePixels=""True"">
                            <ContentPresenter/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""itemBorder"" Property=""Background"" Value=""#3B4252""/>
                            </Trigger>
                            <Trigger Property=""IsSelected"" Value=""True"">
                                <Setter TargetName=""itemBorder"" Property=""Background"" Value=""#4C566A""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style TargetType=""ComboBox"">
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
            <Setter Property=""Background"" Value=""#16191F""/>
            <Setter Property=""Template"" Value=""{StaticResource DarkComboBoxTemplate}""/>
        </Style>
    </Window.Resources>

    <Grid Margin=""16,14,16,16"">
        <Grid.RowDefinitions>
            <RowDefinition Height=""Auto""/> <!-- 0: 顶部标题与吸管 -->
            <RowDefinition Height=""*""/>    <!-- 1: 过滤条件卡片列表 -->
            <RowDefinition Height=""Auto""/> <!-- 2: 范围选择 -->
            <RowDefinition Height=""Auto""/> <!-- 3: 批量修改折叠区 -->
            <RowDefinition Height=""Auto""/> <!-- 4: 底部操作栏 -->
        </Grid.RowDefinitions>

        <!-- 0. 顶部标题与吸管卡片 -->
        <Border Grid.Row=""0"" Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12"" Margin=""0,0,0,10"">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width=""*""/>
                    <ColumnDefinition Width=""Auto""/>
                </Grid.ColumnDefinitions>

                <StackPanel Grid.Column=""0"" VerticalAlignment=""Center"">
                    <StackPanel Orientation=""Horizontal"">
                        <TextBlock Text=""🔤 智能文字筛选与批量改字工作台"" FontWeight=""Bold"" FontSize=""14"" Foreground=""#ECEFF4""/>
                        <Border Background=""#4C566A"" CornerRadius=""3"" Padding=""6,1"" Margin=""10,0,0,0"">
                            <TextBlock Text=""XY-Toolbox"" FontSize=""10"" Foreground=""#A3BE8C""/>
                        </Border>
                    </StackPanel>
                    <TextBlock x:Name=""txtSampleInfo"" Text=""📌 点击右侧按钮点选图面样本文字，可自动填入下方【筛选条件】用来查找全图同类文字""
                               Foreground=""#D8DEE9"" FontSize=""11"" Margin=""0,6,0,0"" TextWrapping=""Wrap""/>
                </StackPanel>

                <Button x:Name=""btnEyedropper"" Grid.Column=""1"" Background=""#2B6CB0"" BorderBrush=""#63B3ED"" BorderThickness=""1.5"" Foreground=""#FFFFFF""
                        FontWeight=""Bold"" FontSize=""13"" MinWidth=""196"" Height=""38"" Padding=""18,8"" Margin=""14,0,0,0"" VerticalAlignment=""Center""
                        ToolTip=""从图纸点选 1 个文字，将其字高/样式/颜色/图层填入上方筛选区以查找同类文字"">
                    <StackPanel Orientation=""Horizontal"">
                        <TextBlock Text=""🔍 吸取文字填充筛选条件"" FontWeight=""Bold"" VerticalAlignment=""Center""/>
                    </StackPanel>
                </Button>
            </Grid>
        </Border>

        <!-- 1. 过滤条件主体 -->
        <ScrollViewer Grid.Row=""1"" VerticalScrollBarVisibility=""Auto"" Margin=""0,0,0,10"">
            <StackPanel>
                <!-- 卡片 1: 字高过滤 -->
                <Border Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12"" Margin=""0,0,0,10"">
                    <StackPanel>
                        <CheckBox x:Name=""chkHeight"" IsChecked=""True"" FontWeight=""Bold"" Foreground=""#88C0D0"" Content=""启用字高过滤 (Text Height)""/>
                        <Grid Margin=""0,8,0,0"">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""100""/>
                                <ColumnDefinition Width=""12""/>
                                <ColumnDefinition Width=""120""/>
                                <ColumnDefinition Width=""12""/>
                                <ColumnDefinition Width=""120""/>
                                <ColumnDefinition Width=""12""/>
                                <ColumnDefinition Width=""*""/>
                            </Grid.ColumnDefinitions>

                            <!-- 操作符 -->
                            <StackPanel Grid.Column=""0"">
                                <TextBlock Text=""比较模式:"" FontSize=""11"" Foreground=""#9AA5B8"" Margin=""0,0,0,3""/>
                                <ComboBox x:Name=""cmbHeightOp"" Height=""28"">
                                    <ComboBoxItem Content=""= (等于)"" IsSelected=""True""/>
                                    <ComboBoxItem Content=""&gt;= (大于等于)""/>
                                    <ComboBoxItem Content=""&lt;= (小于等于)""/>
                                    <ComboBoxItem Content=""范围 (Between)""/>
                                </ComboBox>
                            </StackPanel>

                            <!-- 基准字高 -->
                            <StackPanel Grid.Column=""2"">
                                <TextBlock Text=""目标字高:"" FontSize=""11"" Foreground=""#9AA5B8"" Margin=""0,0,0,3""/>
                                <TextBox x:Name=""txtHeightValue"" Text=""3.5"" Height=""28""/>
                            </StackPanel>

                            <!-- 上限字高 (用于范围) -->
                            <StackPanel Grid.Column=""4"">
                                <TextBlock Text=""上限字高 (范围):"" FontSize=""11"" Foreground=""#9AA5B8"" Margin=""0,0,0,3""/>
                                <TextBox x:Name=""txtHeightMax"" Text=""5.0"" Height=""28"" IsEnabled=""False""/>
                            </StackPanel>

                            <!-- 容差 -->
                            <StackPanel Grid.Column=""6"">
                                <TextBlock Text=""浮点容差 (±tol):"" FontSize=""11"" Foreground=""#9AA5B8"" Margin=""0,0,0,3""/>
                                <TextBox x:Name=""txtHeightTol"" Text=""0.05"" Height=""28""/>
                            </StackPanel>
                        </Grid>
                    </StackPanel>
                </Border>

                <!-- 卡片 2: 文字样式与物理字体 -->
                <Border Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12"" Margin=""0,0,0,10"">
                    <StackPanel>
                        <CheckBox x:Name=""chkStyle"" IsChecked=""False"" FontWeight=""Bold"" Foreground=""#A3BE8C"" Content=""启用文字样式 / 字体过滤 (TextStyle / Font)""/>
                        <Grid Margin=""0,8,0,0"">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""*""/>
                                <ColumnDefinition Width=""16""/>
                                <ColumnDefinition Width=""*""/>
                            </Grid.ColumnDefinitions>

                            <StackPanel Grid.Column=""0"">
                                <TextBlock Text=""图面文字样式 (TextStyle):"" FontSize=""11"" Foreground=""#9AA5B8"" Margin=""0,0,0,3""/>
                                <ComboBox x:Name=""cmbTextStyle"" Height=""28""/>
                            </StackPanel>

                            <StackPanel Grid.Column=""2"">
                                <CheckBox x:Name=""chkFont"" Content=""匹配物理字体文件名/字型:"" FontSize=""11"" Foreground=""#9AA5B8"" Margin=""0,0,0,3""/>
                                <TextBox x:Name=""txtFontName"" Height=""28"" ToolTip=""例如: gbenor, simsun, hztxt, Arial 等""/>
                            </StackPanel>
                        </Grid>
                    </StackPanel>
                </Border>

                <!-- 卡片 3: 颜色过滤 (含随层穿透解析) -->
                <Border Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12"" Margin=""0,0,0,10"">
                    <StackPanel>
                        <CheckBox x:Name=""chkColor"" IsChecked=""False"" FontWeight=""Bold"" Foreground=""#EBCB8B"" Content=""启用颜色过滤 (Color)""/>
                        <Grid Margin=""0,8,0,0"">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""240""/>
                                <ColumnDefinition Width=""20""/>
                                <ColumnDefinition Width=""*""/>
                            </Grid.ColumnDefinitions>

                            <StackPanel Grid.Column=""0"">
                                <TextBlock Text=""目标颜色 (ACI):"" FontSize=""11"" Foreground=""#9AA5B8"" Margin=""0,0,0,3""/>
                                <ComboBox x:Name=""cmbColor"" Height=""28""/>
                            </StackPanel>

                            <StackPanel Grid.Column=""2"" VerticalAlignment=""Center"">
                                <CheckBox x:Name=""chkResolveByLayer"" IsChecked=""True""
                                          Content=""穿透解析随层颜色 (ByLayer 视效穿透)"" FontWeight=""SemiBold"" Foreground=""#88C0D0""
                                          ToolTip=""勾选时，如果实体颜色为 ByLayer(随层)，将读取其所在图层的实际颜色参与匹配。例如选择红色时，红图层上的随层文字也会被精准选中！""/>
                                <TextBlock Text=""推荐保持勾选，确保所见即所得。取消后仅匹配实体硬编码颜色。"" FontSize=""10"" Foreground=""#6B7A94"" Margin=""20,2,0,0""/>
                            </StackPanel>
                        </Grid>
                    </StackPanel>
                </Border>

                <!-- 卡片 4: 图层与实体类型过滤 -->
                <Border Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12"" Margin=""0,0,0,10"">
                    <StackPanel>
                        <Grid>
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""*""/>
                                <ColumnDefinition Width=""16""/>
                                <ColumnDefinition Width=""*""/>
                            </Grid.ColumnDefinitions>

                            <!-- 图层 -->
                            <StackPanel Grid.Column=""0"">
                                <CheckBox x:Name=""chkLayer"" IsChecked=""False"" FontWeight=""Bold"" Foreground=""#D08770"" Content=""启用图层过滤 (Layer)""/>
                                <ComboBox x:Name=""cmbLayer"" Height=""28"" Margin=""0,6,0,0""/>
                            </StackPanel>

                            <!-- 实体类型 -->
                            <StackPanel Grid.Column=""2"">
                                <TextBlock Text=""包含文字实体类型:"" FontWeight=""Bold"" Foreground=""#ECEFF4"" Margin=""0,0,0,6""/>
                                <WrapPanel>
                                    <CheckBox x:Name=""chkIncludeDBText"" Content=""单行文字 (DBText)"" IsChecked=""True"" Margin=""0,0,12,4""/>
                                    <CheckBox x:Name=""chkIncludeMText"" Content=""多行文字 (MText)"" IsChecked=""True"" Margin=""0,0,12,4""/>
                                    <CheckBox x:Name=""chkIncludeAttrib"" Content=""块属性 (Attribute)"" IsChecked=""True"" Margin=""0,0,12,4""/>
                                    <CheckBox x:Name=""chkIncludeNestedBlockText"" Content=""穿透块内文字 (Block内部)"" IsChecked=""True"" Foreground=""#88C0D0"" Margin=""0,0,0,4""/>
                                </WrapPanel>
                            </StackPanel>
                        </Grid>
                    </StackPanel>
                </Border>

                <!-- 卡片 5: 内容文字过滤 -->
                <Border Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12"">
                    <StackPanel>
                        <CheckBox x:Name=""chkContent"" IsChecked=""False"" FontWeight=""Bold"" Foreground=""#B48EAD"" Content=""启用文字内容过滤 (Text Content)""/>
                        <Grid Margin=""0,8,0,0"">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""*""/>
                                <ColumnDefinition Width=""12""/>
                                <ColumnDefinition Width=""130""/>
                                <ColumnDefinition Width=""12""/>
                                <ColumnDefinition Width=""Auto""/>
                            </Grid.ColumnDefinitions>

                            <TextBox x:Name=""txtContentPattern"" Height=""28"" Grid.Column=""0""/>

                            <ComboBox x:Name=""cmbContentMatchType"" Height=""28"" Grid.Column=""2"">
                                <ComboBoxItem Content=""包含 (Contains)"" IsSelected=""True""/>
                                <ComboBoxItem Content=""精确相等 (Exact)""/>
                                <ComboBoxItem Content=""开头匹配 (StartsWith)""/>
                                <ComboBoxItem Content=""结尾匹配 (EndsWith)""/>
                                <ComboBoxItem Content=""通配符/正则""/>
                            </ComboBox>

                            <CheckBox x:Name=""chkCaseSensitive"" Content=""区分大小写"" Grid.Column=""4"" VerticalAlignment=""Center""/>
                        </Grid>
                    </StackPanel>
                </Border>
            </StackPanel>
        </ScrollViewer>

        <!-- 2. 搜索范围 -->
        <Border Grid.Row=""2"" Background=""#262B35"" BorderBrush=""#3B4252"" BorderThickness=""1"" CornerRadius=""6"" Padding=""12,8"" Margin=""0,0,0,10"">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width=""*""/>
                    <ColumnDefinition Width=""Auto""/>
                </Grid.ColumnDefinitions>
                    <StackPanel Grid.Column=""0"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
                        <TextBlock Text=""作用范围: "" FontWeight=""Bold"" VerticalAlignment=""Center"" Foreground=""#88C0D0"" Margin=""0,0,8,0""/>
                        <RadioButton x:Name=""radScopeSpace"" Content=""当前空间全图"" IsChecked=""True"" Margin=""0,0,10,0""/>
                        <RadioButton x:Name=""radScopeWindow"" Content=""手动框选范围"" Margin=""0,0,10,0""/>
                        <RadioButton x:Name=""radScopeImplied"" Content=""图面当前已选 (含夹点)"" Foreground=""#88C0D0"" Margin=""0,0,6,0""/>
                        <Button x:Name=""btnReselectImplied"" Content=""🔄 重选"" Background=""#3B4252"" BorderBrush=""#5E81AC"" Foreground=""#ECEFF4"" FontSize=""11"" Height=""26"" Padding=""8,3"" Margin=""0,0,4,0"" VerticalAlignment=""Center"" ToolTip=""重新在图面框选一批要修改的文字（替换当前选择）""/>
                        <Button x:Name=""btnAddImplied"" Content=""➕ 加选"" Background=""#2E5E4E"" BorderBrush=""#68B598"" Foreground=""#FFFFFF"" FontSize=""11"" FontWeight=""Bold"" Height=""26"" Padding=""8,3"" VerticalAlignment=""Center"" ToolTip=""保留已选对象并在图面继续点选/框选，累加合并进当前选择""/>
                        <Button x:Name=""btnPickNestedImplied"" Content=""🎯 穿透块加选"" Background=""#3E4E6E"" BorderBrush=""#81A1C1"" Foreground=""#FFFFFF"" FontSize=""11"" FontWeight=""Bold"" Height=""26"" Padding=""8,3"" Margin=""4,0,0,0"" VerticalAlignment=""Center"" ToolTip=""用靶框直接穿透点选图块/嵌套块内部的单多行文字并追加进待修改列表（可连点多个）""/>
                    </StackPanel>
                    <Button x:Name=""btnToggleBatch"" Grid.Column=""1"" Content=""✏️ 展开批量修改面板 ▼"" Background=""#2E3440"" BorderBrush=""#5E81AC"" Foreground=""#A3BE8C""
                            Height=""28"" Padding=""12,4"" VerticalAlignment=""Center""/>
                </Grid>
            </Border>

            <!-- 3. 批量修改折叠区（一体化：字体 / 字高 / 文字方向 / 颜色 / 图层） -->
            <Border x:Name=""borderBatchModify"" Grid.Row=""3"" Background=""#232832"" BorderBrush=""#434C5E"" BorderThickness=""1"" CornerRadius=""6""
                    Padding=""12"" Margin=""0,0,0,10"" Visibility=""Collapsed"">
                <StackPanel>
                    <Grid Margin=""0,0,0,8"">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""Auto""/>
                        </Grid.ColumnDefinitions>
                        <TextBlock Grid.Column=""0"" Text=""✏️ 批量修改选中文字属性 / 换字体 / 改字高与文字方向 (勾选需改项，不勾保持原样):"" FontWeight=""Bold"" Foreground=""#A3BE8C"" VerticalAlignment=""Center""/>
                        <Button x:Name=""btnSampleToBatch"" Grid.Column=""1"" Content=""🎨 吸取样板样式到此栏"" Background=""#3B526B"" BorderBrush=""#63B3ED"" Foreground=""#FFFFFF"" FontSize=""11"" FontWeight=""Bold"" Height=""26"" Padding=""12,3"" ToolTip=""点选图面样板文字，直接把它的字高/角度/样式/颜色/图层填入此修改栏用于格式刷""/>
                    </Grid>
                    <Grid>
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""8""/>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""8""/>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""8""/>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""8""/>
                            <ColumnDefinition Width=""*""/>
                        </Grid.ColumnDefinitions>

                        <StackPanel Grid.Column=""0"">
                            <CheckBox x:Name=""chkBatchHeight"" Content=""新字高:"" Margin=""0,0,0,3""/>
                            <TextBox x:Name=""txtBatchHeight"" Text=""350"" Height=""26""/>
                        </StackPanel>

                        <StackPanel Grid.Column=""2"">
                            <CheckBox x:Name=""chkBatchRotation"" Content=""方向角(0/90°):"" Margin=""0,0,0,3""/>
                            <TextBox x:Name=""txtBatchRotation"" Text=""0"" Height=""26"" ToolTip=""输入旋转角度：0=水平正排, 90=竖直向上, 180=倒向, 270=竖直向下""/>
                        </StackPanel>

                        <StackPanel Grid.Column=""4"">
                            <CheckBox x:Name=""chkBatchColor"" Content=""新颜色:"" Margin=""0,0,0,3""/>
                            <ComboBox x:Name=""cmbBatchColor"" Height=""26""/>
                        </StackPanel>

                        <StackPanel Grid.Column=""6"">
                            <CheckBox x:Name=""chkBatchLayer"" Content=""新图层:"" Margin=""0,0,0,3""/>
                            <ComboBox x:Name=""cmbBatchLayer"" Height=""26""/>
                        </StackPanel>

                        <StackPanel Grid.Column=""8"">
                            <CheckBox x:Name=""chkBatchStyle"" Content=""换为已有样式:"" Margin=""0,0,0,3""/>
                            <ComboBox x:Name=""cmbBatchStyle"" Height=""26""/>
                        </StackPanel>
                    </Grid>

                    <!-- 直接更换字体区（支持 宋体/仿宋/黑体/微软雅黑/SHX 等，独立样式不破坏未选文字） -->
                    <Grid Margin=""0,8,0,0"">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width=""Auto""/>
                            <ColumnDefinition Width=""8""/>
                            <ColumnDefinition Width=""125""/>
                            <ColumnDefinition Width=""8""/>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""8""/>
                            <ColumnDefinition Width=""Auto""/>
                            <ColumnDefinition Width=""108""/>
                        </Grid.ColumnDefinitions>
                        <CheckBox x:Name=""chkBatchFont"" Grid.Column=""0"" Content=""直接更换字体:"" FontWeight=""Bold"" Foreground=""#88C0D0"" VerticalAlignment=""Center""/>
                        <TextBox x:Name=""txtBatchFontFilter"" Grid.Column=""2"" Height=""26"" ToolTip=""输入关键词快速筛选字体，如：宋体 / 仿宋 / 微软雅黑 / tssd""/>
                        <ComboBox x:Name=""cmbBatchFont"" Grid.Column=""4"" Height=""26""/>
                        <TextBlock Grid.Column=""6"" Text=""字向:"" Foreground=""#9AA5B8"" VerticalAlignment=""Center"" Margin=""4,0,4,0""/>
                        <ComboBox x:Name=""cmbBatchVertical"" Grid.Column=""7"" Height=""26"">
                            <ComboBoxItem Content=""正常横排"" Tag=""H"" IsSelected=""True""/>
                            <ComboBoxItem Content=""垂直竖排"" Tag=""V""/>
                        </ComboBox>
                    </Grid>

                    <StackPanel Orientation=""Horizontal"" Margin=""0,8,0,0"">
                        <CheckBox x:Name=""chkBatchPreserveWidth"" IsChecked=""True"" Content=""保持原宽比"" Margin=""0,0,10,0""/>
                        <CheckBox x:Name=""chkBatchOverrideWidth"" Content=""统一宽比:"" Margin=""0,0,4,0""/>
                        <TextBox x:Name=""txtBatchWidthFactor"" Text=""1.0"" Width=""44"" Height=""22"" IsEnabled=""False"" Margin=""0,0,10,0""/>
                        <CheckBox x:Name=""chkBatchFlattenNormal"" IsChecked=""True"" Content=""归正倾斜法线(Normal→Z)"" Margin=""0,0,10,0"" ToolTip=""修复隐藏3D法线倾斜导致 Ctrl+1 参数相同却字形被压扁的问题""/>
                        <CheckBox x:Name=""chkBatchStripMText"" IsChecked=""True"" Content=""清MText内联"" Margin=""0,0,10,0""/>
                        <CheckBox x:Name=""chkBatchPenetrateBlocks"" IsChecked=""True"" Content=""穿透块文字""/>
                    </StackPanel>

                    <Button x:Name=""btnExecuteBatchModify"" Content=""🚀 确认对目标文字执行修改（换字体 / 字高 / 方向 / 属性）"" Background=""#A3BE8C"" Foreground=""#2E3440""
                            FontWeight=""Bold"" Height=""30"" Margin=""0,10,0,0""/>
                </StackPanel>
            </Border>

        <!-- 4. 底部主操作栏 -->
        <Grid Grid.Row=""4"" Margin=""0,4,0,0"">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width=""*""/>
                <ColumnDefinition Width=""Auto""/>
            </Grid.ColumnDefinitions>

            <StackPanel Grid.Column=""0"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
                <!-- 立即选中 -->
                <Button x:Name=""btnSelectToCad"" Background=""#88C0D0"" Foreground=""#1E222A"" FontWeight=""Bold""
                        Padding=""16,8"" Height=""34"" Margin=""0,0,8,0"">
                    <StackPanel Orientation=""Horizontal"">
                        <TextBlock Text=""⚡ 立即选择到图面 (带夹点)"" FontSize=""12"" FontWeight=""Bold"" VerticalAlignment=""Center""/>
                    </StackPanel>
                </Button>

                <CheckBox x:Name=""chkAppendSelection"" Content=""加选(追加到当前夹点)"" Foreground=""#88C0D0"" Margin=""0,0,12,0""
                          ToolTip=""勾选后每次筛选选中都会保留图上已有夹点并将新匹配文字合并进去""/>

                <!-- 隔离文本 -->
                <Button x:Name=""btnIsolate"" Background=""#B48EAD"" Foreground=""#1E222A"" FontWeight=""Bold""
                        Padding=""14,8"" Height=""34"" Margin=""0,0,10,0"">
                    <StackPanel Orientation=""Horizontal"">
                        <TextBlock Text=""👁️ 仅隔离显示文字"" FontSize=""12"" FontWeight=""Bold"" VerticalAlignment=""Center""/>
                    </StackPanel>
                </Button>
            </StackPanel>

            <Button x:Name=""btnClose"" Grid.Column=""1"" Content=""关闭"" Background=""#2E3440"" Foreground=""#D8DEE9"" Height=""34"" Padding=""20,8""/>
        </Grid>
    </Grid>
</Window>";

        private Window _window;
        private Database _db;
        private Editor _ed;

        // UI 控件引用
        private TextBlock _txtSampleInfo;
        private Button _btnEyedropper;

        private CheckBox _chkHeight;
        private ComboBox _cmbHeightOp;
        private TextBox _txtHeightValue;
        private TextBox _txtHeightMax;
        private TextBox _txtHeightTol;

        private CheckBox _chkStyle;
        private ComboBox _cmbTextStyle;
        private CheckBox _chkFont;
        private TextBox _txtFontName;

        private CheckBox _chkColor;
        private ComboBox _cmbColor;
        private CheckBox _chkResolveByLayer;

        private CheckBox _chkLayer;
        private ComboBox _cmbLayer;
        private CheckBox _chkIncludeDBText;
        private CheckBox _chkIncludeMText;
        private CheckBox _chkIncludeAttrib;
        private CheckBox _chkIncludeNestedBlockText;

        private CheckBox _chkContent;
        private TextBox _txtContentPattern;
        private ComboBox _cmbContentMatchType;
        private CheckBox _chkCaseSensitive;

        private RadioButton _radScopeSpace;
        private RadioButton _radScopeWindow;
        private RadioButton _radScopeImplied;
        private Button _btnReselectImplied;
        private Button _btnAddImplied;
        private Button _btnPickNestedImplied;
        private ObjectId[] _initialImpliedIds;
        private List<string> _extraSampleStyles = new List<string>();
        private List<short> _extraSampleColors = new List<short>();
        private List<string> _extraSampleLayers = new List<string>();
        private bool _isApplyingSamples;

        private Button _btnToggleBatch;
        private Button _btnSampleToBatch;
        private Border _borderBatchModify;
        private CheckBox _chkBatchHeight;
        private TextBox _txtBatchHeight;
        private CheckBox _chkBatchRotation;
        private TextBox _txtBatchRotation;
        private CheckBox _chkBatchStyle;
        private ComboBox _cmbBatchStyle;
        private CheckBox _chkBatchColor;
        private ComboBox _cmbBatchColor;
        private CheckBox _chkBatchLayer;
        private ComboBox _cmbBatchLayer;
        private CheckBox _chkBatchFont;
        private TextBox _txtBatchFontFilter;
        private ComboBox _cmbBatchFont;
        private ComboBox _cmbBatchVertical;
        private CheckBox _chkBatchPreserveWidth;
        private CheckBox _chkBatchOverrideWidth;
        private TextBox _txtBatchWidthFactor;
        private CheckBox _chkBatchFlattenNormal;
        private CheckBox _chkBatchStripMText;
        private CheckBox _chkBatchPenetrateBlocks;
        private Button _btnExecuteBatchModify;
        private List<FontChoiceItem> _fontCatalog;

        private Button _btnSelectToCad;
        private CheckBox _chkAppendSelection;
        private Button _btnIsolate;
        private Button _btnClose;

        private static readonly short[] StandardColorIndices = new short[]
        {
            1,   // 红
            2,   // 黄
            3,   // 绿
            4,   // 青
            5,   // 蓝
            6,   // 洋红
            7,   // 白/黑
            8,   // 深灰
            9,   // 浅灰
            256, // 随层 ByLayer
            0    // 随块 ByBlock
        };

        public static void ShowDialog(Database db, Editor ed)
        {
            ShowDialog(db, ed, false);
        }

        public static void ShowDialog(Database db, Editor ed, bool openForFontBatch)
        {
            TextFilterDialog dialog = new TextFilterDialog(db, ed, openForFontBatch);
            Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessWindow(dialog._window);
        }

        public TextFilterDialog(Database db, Editor ed)
            : this(db, ed, false)
        {
        }

        public TextFilterDialog(Database db, Editor ed, bool openForFontBatch)
        {
            _db = db;
            _ed = ed;
            InitializeComponent();
            PopulateDrawingData();
            DetectInitialImpliedSelection(openForFontBatch);
        }

        private void DetectInitialImpliedSelection(bool openForFontBatch)
        {
            try
            {
                if (_ed == null) return;
                PromptSelectionResult implied = _ed.SelectImplied();
                if (implied.Status == PromptStatus.OK && implied.Value != null && implied.Value.Count > 0)
                {
                    ApplyImpliedIdsToUi(implied.Value.GetObjectIds());
                }
                else if (openForFontBatch)
                {
                    _radScopeImplied.IsChecked = true;
                    _borderBatchModify.Visibility = Visibility.Visible;
                    _btnToggleBatch.Content = "✏️ 收起批量修改面板 ▲";
                    _chkBatchFont.IsChecked = true;
                }
            }
            catch { }
        }

        private void ApplyImpliedIdsToUi(ObjectId[] ids)
        {
            if (ids == null || ids.Length == 0) return;
            _initialImpliedIds = ids;
            UpdateRadScopeImpliedText(ids);
            _radScopeImplied.IsChecked = true;
            _borderBatchModify.Visibility = Visibility.Visible;
            _btnToggleBatch.Content = "✏️ 收起批量修改面板 ▲";
            _chkBatchFont.IsChecked = true;

            double sampleH, sampleRot;
            if (TextFontReplaceService.TryGetSampleTextMetrics(_db, _initialImpliedIds, out sampleH, out sampleRot))
            {
                if (sampleH > 0) _txtBatchHeight.Text = sampleH.ToString("0.###");
                _txtBatchRotation.Text = Math.Round(sampleRot, 2).ToString("0.##");
            }
        }

        private void UpdateRadScopeImpliedText(IEnumerable<ObjectId> allIds)
        {
            if (_radScopeImplied == null) return;
            int total = 0;
            int nestedCount = 0;
            if (allIds != null && _db != null)
            {
                ObjectId[] gripSafe = FilterGripSafeIds(_db, allIds, out total, out nestedCount);
            }
            _radScopeImplied.Content = nestedCount > 0
                ? string.Format("图面已选 ({0} 项, 含块内 {1})", total, nestedCount)
                : string.Format("图面已选 ({0} 项)", total);
        }

        /// <summary>
        /// 过滤出可安全置入 AutoCAD 原生夹点选择集的对象（仅当前空间顶层对象或块属性），防止传入块内图元 ID 报错
        /// </summary>
        private static ObjectId[] FilterGripSafeIds(Database db, IEnumerable<ObjectId> allIds, out int totalValidCount, out int nestedBlockTextCount)
        {
            totalValidCount = 0;
            nestedBlockTextCount = 0;
            if (db == null || allIds == null) return new ObjectId[0];

            List<ObjectId> safeList = new List<ObjectId>();
            HashSet<ObjectId> seen = new HashSet<ObjectId>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in allIds)
                {
                    if (id.IsNull || !id.IsValid || id.IsErased || !seen.Add(id)) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    totalValidCount++;
                    if (ent.OwnerId == db.CurrentSpaceId || ent is AttributeReference)
                    {
                        safeList.Add(id);
                    }
                    else
                    {
                        nestedBlockTextCount++;
                    }
                }
                tr.Commit();
            }
            return safeList.ToArray();
        }

        private void InitializeComponent()
        {
            _window = (Window)XamlReader.Parse(DialogXaml);

            _txtSampleInfo = (TextBlock)_window.FindName("txtSampleInfo");
            _btnEyedropper = (Button)_window.FindName("btnEyedropper");

            _chkHeight = (CheckBox)_window.FindName("chkHeight");
            _cmbHeightOp = (ComboBox)_window.FindName("cmbHeightOp");
            _txtHeightValue = (TextBox)_window.FindName("txtHeightValue");
            _txtHeightMax = (TextBox)_window.FindName("txtHeightMax");
            _txtHeightTol = (TextBox)_window.FindName("txtHeightTol");

            _chkStyle = (CheckBox)_window.FindName("chkStyle");
            _cmbTextStyle = (ComboBox)_window.FindName("cmbTextStyle");
            _chkFont = (CheckBox)_window.FindName("chkFont");
            _txtFontName = (TextBox)_window.FindName("txtFontName");

            _chkColor = (CheckBox)_window.FindName("chkColor");
            _cmbColor = (ComboBox)_window.FindName("cmbColor");
            _chkResolveByLayer = (CheckBox)_window.FindName("chkResolveByLayer");

            _chkLayer = (CheckBox)_window.FindName("chkLayer");
            _cmbLayer = (ComboBox)_window.FindName("cmbLayer");
            _chkIncludeDBText = (CheckBox)_window.FindName("chkIncludeDBText");
            _chkIncludeMText = (CheckBox)_window.FindName("chkIncludeMText");
            _chkIncludeAttrib = (CheckBox)_window.FindName("chkIncludeAttrib");
            _chkIncludeNestedBlockText = (CheckBox)_window.FindName("chkIncludeNestedBlockText");

            _chkContent = (CheckBox)_window.FindName("chkContent");
            _txtContentPattern = (TextBox)_window.FindName("txtContentPattern");
            _cmbContentMatchType = (ComboBox)_window.FindName("cmbContentMatchType");
            _chkCaseSensitive = (CheckBox)_window.FindName("chkCaseSensitive");

            _radScopeSpace = (RadioButton)_window.FindName("radScopeSpace");
            _radScopeWindow = (RadioButton)_window.FindName("radScopeWindow");
            _radScopeImplied = (RadioButton)_window.FindName("radScopeImplied");
            _btnReselectImplied = (Button)_window.FindName("btnReselectImplied");
            _btnAddImplied = (Button)_window.FindName("btnAddImplied");
            _btnPickNestedImplied = (Button)_window.FindName("btnPickNestedImplied");

            _btnToggleBatch = (Button)_window.FindName("btnToggleBatch");
            _btnSampleToBatch = (Button)_window.FindName("btnSampleToBatch");
            _borderBatchModify = (Border)_window.FindName("borderBatchModify");
            _chkBatchHeight = (CheckBox)_window.FindName("chkBatchHeight");
            _txtBatchHeight = (TextBox)_window.FindName("txtBatchHeight");
            _chkBatchRotation = (CheckBox)_window.FindName("chkBatchRotation");
            _txtBatchRotation = (TextBox)_window.FindName("txtBatchRotation");
            _chkBatchStyle = (CheckBox)_window.FindName("chkBatchStyle");
            _cmbBatchStyle = (ComboBox)_window.FindName("cmbBatchStyle");
            _chkBatchColor = (CheckBox)_window.FindName("chkBatchColor");
            _cmbBatchColor = (ComboBox)_window.FindName("cmbBatchColor");
            _chkBatchLayer = (CheckBox)_window.FindName("chkBatchLayer");
            _cmbBatchLayer = (ComboBox)_window.FindName("cmbBatchLayer");
            _chkBatchFont = (CheckBox)_window.FindName("chkBatchFont");
            _txtBatchFontFilter = (TextBox)_window.FindName("txtBatchFontFilter");
            _cmbBatchFont = (ComboBox)_window.FindName("cmbBatchFont");
            _cmbBatchVertical = (ComboBox)_window.FindName("cmbBatchVertical");
            _chkBatchPreserveWidth = (CheckBox)_window.FindName("chkBatchPreserveWidth");
            _chkBatchOverrideWidth = (CheckBox)_window.FindName("chkBatchOverrideWidth");
            _txtBatchWidthFactor = (TextBox)_window.FindName("txtBatchWidthFactor");
            _chkBatchFlattenNormal = (CheckBox)_window.FindName("chkBatchFlattenNormal");
            _chkBatchStripMText = (CheckBox)_window.FindName("chkBatchStripMText");
            _chkBatchPenetrateBlocks = (CheckBox)_window.FindName("chkBatchPenetrateBlocks");
            _btnExecuteBatchModify = (Button)_window.FindName("btnExecuteBatchModify");

            _chkBatchFont.Checked += delegate { if (_chkBatchStyle.IsChecked == true) _chkBatchStyle.IsChecked = false; };
            _chkBatchStyle.Checked += delegate { if (_chkBatchFont.IsChecked == true) _chkBatchFont.IsChecked = false; };
            _chkBatchPreserveWidth.Checked += delegate
            {
                if (_chkBatchOverrideWidth.IsChecked == true) _chkBatchOverrideWidth.IsChecked = false;
            };
            _chkBatchOverrideWidth.Checked += delegate
            {
                _txtBatchWidthFactor.IsEnabled = true;
                if (_chkBatchPreserveWidth.IsChecked == true) _chkBatchPreserveWidth.IsChecked = false;
            };
            _chkBatchOverrideWidth.Unchecked += delegate
            {
                _txtBatchWidthFactor.IsEnabled = false;
            };
            _txtBatchFontFilter.TextChanged += delegate { PopulateFontCombo(_txtBatchFontFilter.Text.Trim()); };
            _cmbBatchFont.SelectionChanged += delegate
            {
                if (_cmbBatchFont.SelectedItem != null && _cmbBatchFont.IsDropDownOpen)
                {
                    _chkBatchFont.IsChecked = true;
                }
            };
            _btnReselectImplied.Click += delegate { PickObjectsForImpliedSelection(false); };
            _btnAddImplied.Click += delegate { PickObjectsForImpliedSelection(true); };
            _btnPickNestedImplied.Click += delegate { PickNestedTextsForImpliedSelection(); };
            _btnSampleToBatch.Click += BtnSampleToBatch_Click;

            _btnSelectToCad = (Button)_window.FindName("btnSelectToCad");
            _chkAppendSelection = (CheckBox)_window.FindName("chkAppendSelection");
            _btnIsolate = (Button)_window.FindName("btnIsolate");
            _btnClose = (Button)_window.FindName("btnClose");

            _cmbTextStyle.SelectionChanged += delegate { if (!_isApplyingSamples) _extraSampleStyles.Clear(); };
            _cmbColor.SelectionChanged += delegate { if (!_isApplyingSamples) _extraSampleColors.Clear(); };
            _cmbLayer.SelectionChanged += delegate { if (!_isApplyingSamples) _extraSampleLayers.Clear(); };

            // 事件绑定
            _btnEyedropper.Click += BtnEyedropper_Click;
            _cmbHeightOp.SelectionChanged += CmbHeightOp_SelectionChanged;
            _btnToggleBatch.Click += BtnToggleBatch_Click;
            _btnExecuteBatchModify.Click += BtnExecuteBatchModify_Click;
            _btnSelectToCad.Click += BtnSelectToCad_Click;
            _btnIsolate.Click += BtnIsolate_Click;
            _btnClose.Click += delegate { _window.Close(); };
        }

        private void CmbHeightOp_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_cmbHeightOp == null || _txtHeightMax == null) return;
            // 选项索引 3 是 "范围 (Between)"
            _txtHeightMax.IsEnabled = (_cmbHeightOp.SelectedIndex == 3);
        }

        private void BtnToggleBatch_Click(object sender, RoutedEventArgs e)
        {
            if (_borderBatchModify.Visibility == Visibility.Visible)
            {
                _borderBatchModify.Visibility = Visibility.Collapsed;
                _btnToggleBatch.Content = "✏️ 展开批量修改面板 ▼";
            }
            else
            {
                _borderBatchModify.Visibility = Visibility.Visible;
                _btnToggleBatch.Content = "✏️ 收起批量修改面板 ▲";
            }
        }

        /// <summary>
        /// 从当前图纸加载文字样式、图层、标准颜色下拉项
        /// </summary>
        private void PopulateDrawingData()
        {
            // 1. 加载标准颜色
            _cmbColor.Items.Clear();
            _cmbBatchColor.Items.Clear();
            foreach (short c in StandardColorIndices)
            {
                string name = TextFilterService.GetAciColorName(c);
                ComboBoxItem item = new ComboBoxItem { Content = name, Tag = c };
                _cmbColor.Items.Add(item);

                ComboBoxItem batchItem = new ComboBoxItem { Content = name, Tag = c };
                _cmbBatchColor.Items.Add(batchItem);
            }
            if (_cmbColor.Items.Count > 0) _cmbColor.SelectedIndex = 0; // 默认红色
            if (_cmbBatchColor.Items.Count > 0) _cmbBatchColor.SelectedIndex = 0;

            // 2. 加载文字样式与图层
            using (Transaction tr = _db.TransactionManager.StartTransaction())
            {
                // 文字样式
                TextStyleTable st = tr.GetObject(_db.TextStyleTableId, OpenMode.ForRead) as TextStyleTable;
                _cmbTextStyle.Items.Clear();
                _cmbBatchStyle.Items.Clear();
                if (st != null)
                {
                    foreach (ObjectId id in st)
                    {
                        TextStyleTableRecord r = tr.GetObject(id, OpenMode.ForRead) as TextStyleTableRecord;
                        if (r != null && !string.IsNullOrEmpty(r.Name))
                        {
                            _cmbTextStyle.Items.Add(new ComboBoxItem { Content = r.Name, Tag = r.Name });
                            _cmbBatchStyle.Items.Add(new ComboBoxItem { Content = r.Name, Tag = r.Name });
                        }
                    }
                }
                if (_cmbTextStyle.Items.Count > 0) _cmbTextStyle.SelectedIndex = 0;
                if (_cmbBatchStyle.Items.Count > 0) _cmbBatchStyle.SelectedIndex = 0;

                // 图层
                LayerTable lt = tr.GetObject(_db.LayerTableId, OpenMode.ForRead) as LayerTable;
                _cmbLayer.Items.Clear();
                _cmbBatchLayer.Items.Clear();
                if (lt != null)
                {
                    foreach (ObjectId id in lt)
                    {
                        LayerTableRecord r = tr.GetObject(id, OpenMode.ForRead) as LayerTableRecord;
                        if (r != null && !string.IsNullOrEmpty(r.Name))
                        {
                            _cmbLayer.Items.Add(new ComboBoxItem { Content = r.Name, Tag = r.Name });
                            _cmbBatchLayer.Items.Add(new ComboBoxItem { Content = r.Name, Tag = r.Name });
                        }
                    }
                }
                if (_cmbLayer.Items.Count > 0) _cmbLayer.SelectedIndex = 0;
                if (_cmbBatchLayer.Items.Count > 0) _cmbBatchLayer.SelectedIndex = 0;

                tr.Commit();
            }

            // 3. 加载可直接切换的字体清单（TTF + SHX 组合）
            _fontCatalog = TextFontReplaceService.GetFontCatalog();
            PopulateFontCombo("");
        }

        private void PopulateFontCombo(string filter)
        {
            if (_cmbBatchFont == null || _fontCatalog == null) return;
            _cmbBatchFont.Items.Clear();
            foreach (FontChoiceItem item in _fontCatalog)
            {
                if (!string.IsNullOrEmpty(filter))
                {
                    bool hit = (item.DisplayName != null && item.DisplayName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                               (item.PrimaryFont != null && item.PrimaryFont.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                               (item.BigFont != null && item.BigFont.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!hit) continue;
                }
                _cmbBatchFont.Items.Add(new ComboBoxItem { Content = item.DisplayName, Tag = item });
            }
            if (_cmbBatchFont.Items.Count > 0) _cmbBatchFont.SelectedIndex = 0;
        }

        private bool PickTextSampleFromCad(out ObjectId pickedId, out TextSampleInfo sample)
        {
            pickedId = ObjectId.Null;
            sample = null;
            _window.Visibility = Visibility.Hidden;
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                Editor ed = doc.Editor;
                PromptNestedEntityOptions opt = new PromptNestedEntityOptions("\n[XY-Toolbox] 请点选参考文字（支持穿透点选图块/嵌套块内部文字）: ");
                opt.AllowNone = false;

                PromptNestedEntityResult res = ed.GetNestedEntity(opt);
                if (res.Status != PromptStatus.OK)
                {
                    ed.WriteMessage("\n已取消吸取。");
                    return false;
                }

                pickedId = res.ObjectId;
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    Entity ent = tr.GetObject(pickedId, OpenMode.ForRead, false) as Entity;
                    if (ent == null || (!(ent is DBText) && !(ent is MText) && !(ent is AttributeReference)))
                    {
                        MessageBox.Show("点选的不是单行文字 (DBText)、多行文字 (MText) 或块属性 (Attribute)，请对准文字笔画点击！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                        return false;
                    }
                    if (ent.Database != doc.Database)
                    {
                        MessageBox.Show("暂不支持吸取外部参照 (Xref) 内的只读文字。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                        return false;
                    }
                    sample = TextFilterService.ExtractSample(pickedId, doc.Database, tr);
                    tr.Commit();
                }
                return sample != null;
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("吸取文字属性失败: " + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            finally
            {
                _window.Visibility = Visibility.Visible;
                _window.Activate();
            }
        }

        private static void CollectSamplesFromBlockRef(
            BlockReference br,
            Database db,
            Transaction tr,
            List<TextSampleInfo> samples,
            HashSet<ObjectId> visitedBtrs)
        {
            if (br == null) return;
            if (br.AttributeCollection != null)
            {
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    TextSampleInfo s = TextFilterService.ExtractSample(attId, db, tr);
                    if (s != null) samples.Add(s);
                }
            }
            BlockTableRecord btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead, false) as BlockTableRecord;
            if (btr != null && !btr.IsFromExternalReference && !btr.IsFromOverlayReference && !btr.IsDependent && visitedBtrs.Add(btr.ObjectId))
            {
                CollectSamplesFromBtr(btr, db, tr, samples, visitedBtrs);
            }
        }

        private static void CollectSamplesFromBtr(
            BlockTableRecord btr,
            Database db,
            Transaction tr,
            List<TextSampleInfo> samples,
            HashSet<ObjectId> visitedBtrs)
        {
            foreach (ObjectId cid in btr)
            {
                Entity ent = tr.GetObject(cid, OpenMode.ForRead, false) as Entity;
                if (ent == null || ent.IsErased) continue;
                if (ent is DBText || ent is MText || ent is AttributeReference)
                {
                    TextSampleInfo s = TextFilterService.ExtractSample(cid, db, tr);
                    if (s != null) samples.Add(s);
                }
                else if (ent is BlockReference)
                {
                    CollectSamplesFromBlockRef((BlockReference)ent, db, tr, samples, visitedBtrs);
                }
            }
        }

        /// <summary>
        /// 吸取参考文字（支持穿透点选块内文字，也支持按 B 拉框批量吸取多类样本） -> 填入上方【筛选条件】
        /// </summary>
        private void BtnEyedropper_Click(object sender, RoutedEventArgs e)
        {
            _window.Visibility = Visibility.Hidden;
            try
            {
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                Editor ed = doc.Editor;

                List<TextSampleInfo> samples = new List<TextSampleInfo>();
                HashSet<ObjectId> visitedBtrs = new HashSet<ObjectId>();
                HashSet<ObjectId> pickedIds = new HashSet<ObjectId>();

                while (true)
                {
                    PromptNestedEntityOptions opt = new PromptNestedEntityOptions(
                        string.Format("\n[XY-Toolbox] 请点选参考文字(支持穿透块内，已吸 {0} 个) [拉框/选块(B)/完成(Enter)]: ", samples.Count));
                    opt.AllowNone = true;
                    opt.Keywords.Add("B");

                    PromptNestedEntityResult res = ed.GetNestedEntity(opt);
                    if (res.Status == PromptStatus.Keyword && string.Equals(res.StringResult, "B", StringComparison.OrdinalIgnoreCase))
                    {
                        PromptSelectionOptions pso = new PromptSelectionOptions();
                        pso.MessageForAdding = "\n[XY-Toolbox] 请拉框选择参考文字或图块（自动穿透提取块内文字）: ";
                        TypedValue[] tv = new TypedValue[]
                        {
                            new TypedValue((int)DxfCode.Operator, "<OR"),
                            new TypedValue((int)DxfCode.Start, "TEXT"),
                            new TypedValue((int)DxfCode.Start, "MTEXT"),
                            new TypedValue((int)DxfCode.Start, "INSERT"),
                            new TypedValue((int)DxfCode.Operator, "OR>")
                        };
                        PromptSelectionResult psr = ed.GetSelection(pso, new SelectionFilter(tv));
                        if (psr.Status == PromptStatus.OK && psr.Value != null)
                        {
                            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                            {
                                foreach (ObjectId id in psr.Value.GetObjectIds())
                                {
                                    Entity ent = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                                    if (ent == null || ent.Database != doc.Database) continue;
                                    if (ent is DBText || ent is MText || ent is AttributeReference)
                                    {
                                        if (pickedIds.Add(id))
                                        {
                                            TextSampleInfo s = TextFilterService.ExtractSample(id, doc.Database, tr);
                                            if (s != null) samples.Add(s);
                                        }
                                    }
                                    else if (ent is BlockReference)
                                    {
                                        CollectSamplesFromBlockRef((BlockReference)ent, doc.Database, tr, samples, visitedBtrs);
                                    }
                                }
                                tr.Commit();
                            }
                            break;
                        }
                        continue;
                    }

                    if (res.Status == PromptStatus.OK)
                    {
                        using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                        {
                            Entity ent = tr.GetObject(res.ObjectId, OpenMode.ForRead, false) as Entity;
                            if (ent == null || (!(ent is DBText) && !(ent is MText) && !(ent is AttributeReference)))
                            {
                                ed.WriteMessage("\n  [提示] 点选的不是文字 (DBText / MText / Attribute)，请对准文字笔画点击。");
                            }
                            else if (ent.Database != doc.Database)
                            {
                                ed.WriteMessage("\n  [跳过] 暂不支持提取外部参照 (Xref) 内文字。");
                            }
                            else if (pickedIds.Add(res.ObjectId))
                            {
                                TextSampleInfo s = TextFilterService.ExtractSample(res.ObjectId, doc.Database, tr);
                                if (s != null)
                                {
                                    samples.Add(s);
                                    ed.WriteMessage(string.Format("\n  + 已吸取{0}: \"{1}\" (字高 {2:0.###} / 样式 {3}，共 {4} 个)",
                                        ent.OwnerId == doc.Database.CurrentSpaceId ? "" : "[块内穿透]",
                                        s.CleanContent, s.Height, s.TextStyleName, samples.Count));
                                }
                            }
                            tr.Commit();
                        }
                        continue;
                    }

                    // Enter / Cancel 结束连续吸取
                    break;
                }

                if (samples.Count == 0)
                {
                    ed.WriteMessage("\n未吸取到可用文字样本。");
                    return;
                }

                ApplySamplesToUi(samples);
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("吸取文字筛选条件失败: " + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _window.Visibility = Visibility.Visible;
                _window.Activate();
            }
        }

        private void ApplySamplesToUi(List<TextSampleInfo> samples)
        {
            if (samples == null || samples.Count == 0) return;
            if (samples.Count == 1)
            {
                _extraSampleStyles.Clear();
                _extraSampleColors.Clear();
                _extraSampleLayers.Clear();
                ApplySampleToUi(samples[0]);
                return;
            }

            _isApplyingSamples = true;
            try
            {
                double minH = double.MaxValue, maxH = double.MinValue;
                List<string> styles = new List<string>();
                List<short> colors = new List<short>();
                List<string> layers = new List<string>();

                foreach (TextSampleInfo s in samples)
                {
                    if (s.Height < minH) minH = s.Height;
                    if (s.Height > maxH) maxH = s.Height;
                    if (!string.IsNullOrEmpty(s.TextStyleName) && !styles.Contains(s.TextStyleName))
                        styles.Add(s.TextStyleName);
                    short cIdx = s.IsByLayer ? s.EffectiveColorIndex : s.ColorIndex;
                    if (!colors.Contains(cIdx)) colors.Add(cIdx);
                    if (!string.IsNullOrEmpty(s.LayerName) && !layers.Contains(s.LayerName))
                        layers.Add(s.LayerName);
                }

                // 1. 字高（相等用等于，不等自动设为范围 Min~Max）
                _chkHeight.IsChecked = true;
                if (Math.Abs(maxH - minH) <= 0.01)
                {
                    _cmbHeightOp.SelectedIndex = 0;
                    _txtHeightValue.Text = minH.ToString("0.###");
                }
                else
                {
                    _cmbHeightOp.SelectedIndex = 3;
                    _txtHeightValue.Text = minH.ToString("0.###");
                    _txtHeightMax.Text = maxH.ToString("0.###");
                }

                // 2. 多样式
                _extraSampleStyles.Clear();
                if (styles.Count > 0)
                {
                    _chkStyle.IsChecked = true;
                    SelectComboByTag(_cmbTextStyle, styles[0], true);
                    for (int i = 1; i < styles.Count; i++) _extraSampleStyles.Add(styles[i]);
                }

                // 3. 多颜色
                _extraSampleColors.Clear();
                if (colors.Count > 0)
                {
                    _chkColor.IsChecked = true;
                    EnsureAndSelectColorCombo(_cmbColor, colors[0]);
                    for (int i = 1; i < colors.Count; i++) _extraSampleColors.Add(colors[i]);
                }

                // 4. 多图层
                _extraSampleLayers.Clear();
                if (layers.Count > 0)
                {
                    SelectComboByTag(_cmbLayer, layers[0], true);
                    for (int i = 1; i < layers.Count; i++) _extraSampleLayers.Add(layers[i]);
                }

                string hDesc = Math.Abs(maxH - minH) <= 0.01
                    ? minH.ToString("0.###")
                    : string.Format("{0:0.###}~{1:0.###}", minH, maxH);
                _txtSampleInfo.Text = string.Format("🎯 已多选 {0} 个参考样本 | 字高: {1} | 样式: {2} | 颜色: {3}种 | 图层: {4}个",
                    samples.Count, hDesc, string.Join(", ", styles.ToArray()), colors.Count, layers.Count);
            }
            finally
            {
                _isApplyingSamples = false;
            }
        }

        private void EnsureAndSelectColorCombo(ComboBox cmb, short targetColor)
        {
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                ComboBoxItem item = cmb.Items[i] as ComboBoxItem;
                if (item != null && item.Tag is short && (short)item.Tag == targetColor)
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
            string customName = TextFilterService.GetAciColorName(targetColor);
            ComboBoxItem customItem = new ComboBoxItem { Content = customName, Tag = targetColor };
            cmb.Items.Add(customItem);
            cmb.SelectedItem = customItem;
        }

        /// <summary>
        /// 吸取样板样式 -> 填入下方【批量修改】目标栏（格式刷用法）
        /// </summary>
        private void BtnSampleToBatch_Click(object sender, RoutedEventArgs e)
        {
            ObjectId pickedId;
            TextSampleInfo s;
            if (!PickTextSampleFromCad(out pickedId, out s)) return;

            _borderBatchModify.Visibility = Visibility.Visible;
            _btnToggleBatch.Content = "✏️ 收起批量修改面板 ▲";

            _chkBatchHeight.IsChecked = true;
            _txtBatchHeight.Text = s.Height.ToString("0.###");

            double sh, srot;
            if (TextFontReplaceService.TryGetSampleTextMetrics(_db, new ObjectId[] { pickedId }, out sh, out srot))
            {
                _chkBatchRotation.IsChecked = true;
                _txtBatchRotation.Text = Math.Round(srot, 2).ToString("0.##");
            }

            _chkBatchStyle.IsChecked = true;
            SelectComboByTag(_cmbBatchStyle, s.TextStyleName, true);

            _chkBatchColor.IsChecked = true;
            short targetCol = s.IsByLayer ? (short)256 : s.ColorIndex;
            SelectComboByShortTag(_cmbBatchColor, targetCol);

            _chkBatchLayer.IsChecked = true;
            SelectComboByTag(_cmbBatchLayer, s.LayerName, true);

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                doc.Editor.WriteMessage(string.Format("\n[XY-Toolbox 修改样板已填入] 样式: {0} | 字高: {1:0.###} | 图层: {2}\n",
                    s.TextStyleName, s.Height, s.LayerName));
            }
        }

        private static void SelectComboByTag(ComboBox cmb, string targetTag, bool ignoreCase)
        {
            if (cmb == null || string.IsNullOrEmpty(targetTag)) return;
            StringComparison comp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                ComboBoxItem item = cmb.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, targetTag, comp))
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
        }

        private static void SelectComboByShortTag(ComboBox cmb, short target)
        {
            if (cmb == null) return;
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                ComboBoxItem item = cmb.Items[i] as ComboBoxItem;
                if (item != null && item.Tag is short && (short)item.Tag == target)
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
        }

        private void ApplySampleToUi(TextSampleInfo s)
        {
            _txtSampleInfo.Text = string.Format("🎯 【已吸取参考】{0} | 字高: {1:0.###} | 样式: {2} | 颜色: {3} | 图层: {4} | 内容: '{5}'",
                s.EntityTypeName, s.Height, s.TextStyleName, s.GetColorDisplayName(), s.LayerName,
                s.CleanContent.Length > 20 ? s.CleanContent.Substring(0, 20) + "..." : s.CleanContent);

            // 1. 字高
            _chkHeight.IsChecked = true;
            _cmbHeightOp.SelectedIndex = 0; // 等于
            _txtHeightValue.Text = s.Height.ToString("0.###");

            // 2. 样式
            _chkStyle.IsChecked = true;
            for (int i = 0; i < _cmbTextStyle.Items.Count; i++)
            {
                ComboBoxItem item = _cmbTextStyle.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, s.TextStyleName, StringComparison.OrdinalIgnoreCase))
                {
                    _cmbTextStyle.SelectedIndex = i;
                    break;
                }
            }
            if (!string.IsNullOrEmpty(s.FontName))
            {
                _txtFontName.Text = s.FontName;
            }

            // 3. 颜色
            _chkColor.IsChecked = true;
            short targetColor = s.IsByLayer ? s.EffectiveColorIndex : s.ColorIndex;
            bool colorFound = false;
            for (int i = 0; i < _cmbColor.Items.Count; i++)
            {
                ComboBoxItem item = _cmbColor.Items[i] as ComboBoxItem;
                if (item != null && item.Tag is short && (short)item.Tag == targetColor)
                {
                    _cmbColor.SelectedIndex = i;
                    colorFound = true;
                    break;
                }
            }
            if (!colorFound)
            {
                // 如果是特殊颜色号，临时加入
                ComboBoxItem newItem = new ComboBoxItem { Content = TextFilterService.GetAciColorName(targetColor), Tag = targetColor };
                _cmbColor.Items.Add(newItem);
                _cmbColor.SelectedItem = newItem;
            }
            _chkResolveByLayer.IsChecked = true;

            // 4. 图层
            _chkLayer.IsChecked = false; // 默认不限制图层，便于跨图层查同样字高的文字
            for (int i = 0; i < _cmbLayer.Items.Count; i++)
            {
                ComboBoxItem item = _cmbLayer.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, s.LayerName, StringComparison.OrdinalIgnoreCase))
                {
                    _cmbLayer.SelectedIndex = i;
                    break;
                }
            }
        }

        private TextFilterCriteria BuildCriteriaFromUi()
        {
            TextFilterCriteria c = new TextFilterCriteria();

            c.IncludeDBText = _chkIncludeDBText.IsChecked == true;
            c.IncludeMText = _chkIncludeMText.IsChecked == true;
            c.IncludeAttribute = _chkIncludeAttrib.IsChecked == true;
            c.IncludeNestedBlockText = (_chkIncludeNestedBlockText == null || _chkIncludeNestedBlockText.IsChecked == true);

            // 字高
            c.FilterByHeight = _chkHeight.IsChecked == true;
            c.HeightOperator = (HeightCompareOperator)_cmbHeightOp.SelectedIndex;
            double hVal;
            if (double.TryParse(_txtHeightValue.Text, out hVal)) c.HeightValue = hVal;
            double hMax;
            if (double.TryParse(_txtHeightMax.Text, out hMax)) c.HeightMax = hMax;
            double tol;
            if (double.TryParse(_txtHeightTol.Text, out tol)) c.HeightTolerance = tol;

            // 样式与字体
            c.FilterByStyle = _chkStyle.IsChecked == true;
            if (_cmbTextStyle.SelectedItem is ComboBoxItem)
            {
                c.TextStyleName = (_cmbTextStyle.SelectedItem as ComboBoxItem).Tag as string;
            }
            c.AdditionalStyleNames = new List<string>(_extraSampleStyles);
            c.FilterByFont = _chkFont.IsChecked == true;
            c.FontName = _txtFontName.Text.Trim();

            // 颜色
            c.FilterByColor = _chkColor.IsChecked == true;
            if (_cmbColor.SelectedItem is ComboBoxItem && (_cmbColor.SelectedItem as ComboBoxItem).Tag is short)
            {
                c.ColorIndex = (short)(_cmbColor.SelectedItem as ComboBoxItem).Tag;
            }
            c.AdditionalColorIndices = new List<short>(_extraSampleColors);
            c.ResolveByLayerEffectiveColor = _chkResolveByLayer.IsChecked == true;

            // 图层
            c.FilterByLayer = _chkLayer.IsChecked == true;
            if (_cmbLayer.SelectedItem is ComboBoxItem)
            {
                c.LayerName = (_cmbLayer.SelectedItem as ComboBoxItem).Tag as string;
            }
            c.AdditionalLayerNames = new List<string>(_extraSampleLayers);

            // 内容
            c.FilterByContent = _chkContent.IsChecked == true;
            c.ContentPattern = _txtContentPattern.Text;
            c.ContentMatchType = (ContentMatchType)_cmbContentMatchType.SelectedIndex;
            c.CaseSensitive = _chkCaseSensitive.IsChecked == true;

            return c;
        }

        private List<ObjectId> ExecuteFilterWithScope(out string scopeDesc)
        {
            scopeDesc = "当前空间全图";
            TextFilterCriteria criteria = BuildCriteriaFromUi();

            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return new List<ObjectId>();

            IEnumerable<ObjectId> scopeEntities = null;
            if (_radScopeWindow.IsChecked == true)
            {
                // 手动框选
                _window.Visibility = Visibility.Hidden;
                try
                {
                    PromptSelectionOptions pso = new PromptSelectionOptions();
                    pso.MessageForAdding = "\n[XY-Toolbox] 请在图纸中框选查找范围: ";
                    PromptSelectionResult psr = doc.Editor.GetSelection(pso);
                    if (psr.Status == PromptStatus.OK && psr.Value != null)
                    {
                        scopeEntities = psr.Value.GetObjectIds();
                        scopeDesc = string.Format("框选范围 (包含 {0} 个对象)", scopeEntities != null ? psr.Value.Count : 0);
                    }
                    else
                    {
                        doc.Editor.WriteMessage("\n已取消框选。");
                        return new List<ObjectId>();
                    }
                }
                finally
                {
                    _window.Visibility = Visibility.Visible;
                    _window.Activate();
                }
            }

            List<ObjectId> results = new List<ObjectId>();
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                results = TextFilterService.FilterTexts(doc.Database, tr, criteria, scopeEntities);
                tr.Commit();
            }

            return results;
        }

        private static List<ObjectId> GetCurrentMergedImpliedIds(Database db, Editor ed, ObjectId[] storedIds)
        {
            List<ObjectId> result = new List<ObjectId>();
            HashSet<ObjectId> seen = new HashSet<ObjectId>();
            if (db == null) return result;

            bool hasLiveGrips = false;
            if (ed != null)
            {
                PromptSelectionResult cur = ed.SelectImplied();
                if (cur.Status == PromptStatus.OK && cur.Value != null && cur.Value.Count > 0)
                {
                    hasLiveGrips = true;
                    foreach (ObjectId id in cur.Value.GetObjectIds())
                    {
                        if (!id.IsNull && id.IsValid && !id.IsErased && seen.Add(id)) result.Add(id);
                    }
                }
            }

            if (storedIds != null && storedIds.Length > 0)
            {
                if (!hasLiveGrips)
                {
                    foreach (ObjectId sid in storedIds)
                    {
                        if (!sid.IsNull && sid.IsValid && !sid.IsErased && seen.Add(sid)) result.Add(sid);
                    }
                }
                else
                {
                    // 保留仅存于工作台中的块内部图元（无法放入 CAD 顶层夹点）
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        foreach (ObjectId sid in storedIds)
                        {
                            if (sid.IsNull || !sid.IsValid || sid.IsErased || seen.Contains(sid)) continue;
                            Entity ent = tr.GetObject(sid, OpenMode.ForRead, false) as Entity;
                            if (ent != null && !ent.IsErased && ent.OwnerId != db.CurrentSpaceId && !(ent is AttributeReference))
                            {
                                seen.Add(sid);
                                result.Add(sid);
                            }
                        }
                        tr.Commit();
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// 立即选择到图面 (带夹点，支持叠加加选与块内文字)
        /// </summary>
        private void BtnSelectToCad_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string scopeDesc;
                List<ObjectId> matched = ExecuteFilterWithScope(out scopeDesc);
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                if (matched.Count == 0)
                {
                    MessageBox.Show("在 " + scopeDesc + " 未找到任何匹配的文字对象！\n请检查过滤条件 (如字高容差、颜色或图层)。",
                        "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                List<ObjectId> finalIds = matched;
                bool appended = false;
                if (_chkAppendSelection != null && _chkAppendSelection.IsChecked == true)
                {
                    List<ObjectId> prev = GetCurrentMergedImpliedIds(doc.Database, doc.Editor, _initialImpliedIds);
                    HashSet<ObjectId> merged = new HashSet<ObjectId>(prev);
                    List<ObjectId> ordered = new List<ObjectId>(prev);
                    foreach (ObjectId mid in matched)
                    {
                        if (!mid.IsNull && mid.IsValid && !mid.IsErased && merged.Add(mid)) ordered.Add(mid);
                    }
                    finalIds = ordered;
                    appended = true;
                }

                int totalValid, nestedCount;
                ObjectId[] gripArr = FilterGripSafeIds(doc.Database, finalIds, out totalValid, out nestedCount);
                try { doc.Editor.SetImpliedSelection(gripArr); } catch { }
                _initialImpliedIds = finalIds.ToArray();
                UpdateRadScopeImpliedText(_initialImpliedIds);

                if (nestedCount > 0)
                {
                    _radScopeImplied.IsChecked = true;
                    _borderBatchModify.Visibility = Visibility.Visible;
                    _btnToggleBatch.Content = "✏️ 收起批量修改面板 ▲";
                }

                doc.Editor.WriteMessage(string.Format(
                    appended
                        ? "\n[XY-Toolbox] 本次新匹配 {0} 个，已合并到待处理列表（共 {1} 个，其中当前空间夹点 {2} 个 / 块内穿透 {3} 个）！\n"
                        : "\n[XY-Toolbox] 成功匹配 {1} 个文字（当前空间夹点 {2} 个 / 块内穿透 {3} 个），可直接在本看板执行批量修改！\n",
                    matched.Count, totalValid, gripArr.Length, nestedCount));
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("选择失败: " + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 仅隔离显示文字 (Isolate)
        /// </summary>
        private void BtnIsolate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string scopeDesc;
                List<ObjectId> matched = ExecuteFilterWithScope(out scopeDesc);
                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                if (matched.Count == 0)
                {
                    MessageBox.Show("未找到匹配文字，无法执行隔离。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                int totalValid, nestedCount;
                ObjectId[] gripArr = FilterGripSafeIds(doc.Database, matched, out totalValid, out nestedCount);
                if (gripArr.Length == 0)
                {
                    MessageBox.Show(
                        string.Format("匹配到的 {0} 个文字全部位于图块内部，AutoCAD 原生隔离命令仅支持当前空间顶层对象。\n请直接展开批量修改面板执行修改！", nestedCount),
                        "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // 选中当前空间顶层文字并调用 CAD 内置 ISOLATEOBJECTS
                doc.Editor.SetImpliedSelection(gripArr);
                doc.SendStringToExecute("_.ISOLATEOBJECTS ", true, false, false);
                doc.Editor.WriteMessage(string.Format(
                    nestedCount > 0
                        ? "\n[XY-Toolbox] 已隔离显示 {0} 个顶层匹配文字（另有 {1} 个位于块内部无法单独隔离；输入 UNISOLATEOBJECTS 恢复显示）\n"
                        : "\n[XY-Toolbox] 已隔离显示 {0} 个匹配文字！(输入 UNISOLATEOBJECTS 可恢复全部显示)\n",
                    gripArr.Length, nestedCount));
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("隔离文字失败: " + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PickObjectsForImpliedSelection(bool appendMode)
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            List<ObjectId> mergedList = appendMode
                ? GetCurrentMergedImpliedIds(doc.Database, doc.Editor, _initialImpliedIds)
                : new List<ObjectId>();
            HashSet<ObjectId> mergedSet = new HashSet<ObjectId>(mergedList);

            _window.Visibility = Visibility.Hidden;
            try
            {
                PromptSelectionOptions pso = new PromptSelectionOptions();
                pso.MessageForAdding = appendMode
                    ? string.Format("\n>> [XY文字看板·加选模式] 已有 {0} 项，请继续点选或框选要追加的文字/图块（回车确认）: ", mergedList.Count)
                    : "\n>> [XY文字看板·重选] 请框选或点选要修改的文字 / 图块（回车确认）: ";
                PromptSelectionResult psr = doc.Editor.GetSelection(pso);
                if (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
                {
                    foreach (ObjectId nid in psr.Value.GetObjectIds())
                    {
                        if (!nid.IsNull && nid.IsValid && !nid.IsErased && mergedSet.Add(nid)) mergedList.Add(nid);
                    }
                }

                if (mergedList.Count > 0)
                {
                    ObjectId[] allIds = mergedList.ToArray();
                    int totalValid, nestedCount;
                    ObjectId[] gripArr = FilterGripSafeIds(doc.Database, allIds, out totalValid, out nestedCount);
                    try { doc.Editor.SetImpliedSelection(gripArr); } catch { }
                    ApplyImpliedIdsToUi(allIds);
                    doc.Editor.WriteMessage("\n[XY-Toolbox] 当前已选定 {0} 项（含块内穿透 {1} 项）。\n", totalValid, nestedCount);
                }
            }
            catch { }
            finally
            {
                _window.Visibility = Visibility.Visible;
                _window.Activate();
            }
        }

        /// <summary>
        /// 靶框穿透点选图块内部文字并持续加选进待修改列表
        /// </summary>
        private void PickNestedTextsForImpliedSelection()
        {
            Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            List<ObjectId> mergedList = GetCurrentMergedImpliedIds(doc.Database, ed, _initialImpliedIds);
            HashSet<ObjectId> mergedSet = new HashSet<ObjectId>(mergedList);
            List<ObjectId> sessionAdded = new List<ObjectId>();

            _window.Visibility = Visibility.Hidden;
            try
            {
                while (true)
                {
                    PromptNestedEntityOptions opt = new PromptNestedEntityOptions(
                        string.Format("\n>> [穿透块加选] 当前已选 {0} 项，请用靶框点选块内或外部文字 [拉框/选块(B)/撤上个(U)/完成(Enter)]: ", mergedList.Count));
                    opt.AllowNone = true;
                    opt.Keywords.Add("B");
                    opt.Keywords.Add("U");

                    PromptNestedEntityResult res = ed.GetNestedEntity(opt);
                    if (res.Status == PromptStatus.Keyword)
                    {
                        if (string.Equals(res.StringResult, "U", StringComparison.OrdinalIgnoreCase))
                        {
                            if (sessionAdded.Count > 0)
                            {
                                ObjectId lastId = sessionAdded[sessionAdded.Count - 1];
                                sessionAdded.RemoveAt(sessionAdded.Count - 1);
                                mergedSet.Remove(lastId);
                                mergedList.Remove(lastId);
                                ed.WriteMessage(string.Format("\n  <- 已撤销上个点选，剩余 {0} 项。", mergedList.Count));
                            }
                            else
                            {
                                ed.WriteMessage("\n  (本次穿透点选暂无更多可撤销项)");
                            }
                            continue;
                        }
                        if (string.Equals(res.StringResult, "B", StringComparison.OrdinalIgnoreCase))
                        {
                            PromptSelectionOptions pso = new PromptSelectionOptions();
                            pso.MessageForAdding = "\n>> [穿透块加选·拉框] 请框选要追加的文字或图块（回车继续点选）: ";
                            PromptSelectionResult psr = ed.GetSelection(pso);
                            if (psr.Status == PromptStatus.OK && psr.Value != null)
                            {
                                int addCnt = 0;
                                foreach (ObjectId bid in psr.Value.GetObjectIds())
                                {
                                    if (!bid.IsNull && bid.IsValid && !bid.IsErased && mergedSet.Add(bid))
                                    {
                                        mergedList.Add(bid);
                                        sessionAdded.Add(bid);
                                        addCnt++;
                                    }
                                }
                                ed.WriteMessage(string.Format("\n  + 拉框追加 {0} 项，当前共 {1} 项。", addCnt, mergedList.Count));
                            }
                            continue;
                        }
                    }

                    if (res.Status == PromptStatus.OK)
                    {
                        using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                        {
                            Entity ent = tr.GetObject(res.ObjectId, OpenMode.ForRead, false) as Entity;
                            if (ent == null || (!(ent is DBText) && !(ent is MText) && !(ent is AttributeReference)))
                            {
                                ed.WriteMessage("\n  [提示] 点选的不是文字 (DBText / MText / Attribute)，请对准块内文字笔画点击。");
                            }
                            else if (ent.Database != doc.Database)
                            {
                                ed.WriteMessage("\n  [跳过] 该文字位于外部参照 (Xref) 内，不可直接跨图修改。");
                            }
                            else if (mergedSet.Add(res.ObjectId))
                            {
                                mergedList.Add(res.ObjectId);
                                sessionAdded.Add(res.ObjectId);
                                TextSampleInfo sample = TextFilterService.ExtractSample(res.ObjectId, doc.Database, tr);
                                string preview = (sample != null && !string.IsNullOrEmpty(sample.CleanContent))
                                    ? (sample.CleanContent.Length > 18 ? sample.CleanContent.Substring(0, 18) + "..." : sample.CleanContent)
                                    : ent.GetType().Name;
                                ed.WriteMessage(string.Format("\n  + 已加选{0}: \"{1}\" (当前共 {2} 项)",
                                    ent.OwnerId == doc.Database.CurrentSpaceId ? "" : "[块内穿透]",
                                    preview, mergedList.Count));
                            }
                            else
                            {
                                ed.WriteMessage("\n  (该文字已在待处理列表中，已跳过重复)");
                            }
                            tr.Commit();
                        }
                        continue;
                    }

                    break;
                }

                if (mergedList.Count > 0)
                {
                    ObjectId[] allIds = mergedList.ToArray();
                    int totalValid, nestedCount;
                    ObjectId[] gripArr = FilterGripSafeIds(doc.Database, allIds, out totalValid, out nestedCount);
                    try { ed.SetImpliedSelection(gripArr); } catch { }
                    ApplyImpliedIdsToUi(allIds);
                    ed.WriteMessage(string.Format("\n[XY-Toolbox] 穿透加选完成：共 {0} 项待修改（其中块内穿透 {1} 项）。\n", totalValid, nestedCount));
                }
            }
            catch { }
            finally
            {
                _window.Visibility = Visibility.Visible;
                _window.Activate();
            }
        }

        /// <summary>
        /// 批量修改属性、字高、文字方向与直接更换字体
        /// </summary>
        private void BtnExecuteBatchModify_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                double? newHeight = null;
                if (_chkBatchHeight.IsChecked == true)
                {
                    double h;
                    if (!double.TryParse((_txtBatchHeight.Text ?? "").Trim(), out h) || h <= 0)
                    {
                        MessageBox.Show("请输入大于 0 的有效字高！", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    newHeight = h;
                }

                double? newRotationDeg = null;
                if (_chkBatchRotation.IsChecked == true)
                {
                    string rotStr = (_txtBatchRotation.Text ?? "").Replace("°", "").Trim();
                    double rDeg;
                    if (!double.TryParse(rotStr, out rDeg))
                    {
                        MessageBox.Show("请输入有效的文字方向角度（例如 0 / 90 / 180 / 270）！", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    newRotationDeg = rDeg;
                }

                FontChoiceItem targetFont = null;
                if (_chkBatchFont.IsChecked == true && _cmbBatchFont.SelectedItem is ComboBoxItem)
                {
                    targetFont = (_cmbBatchFont.SelectedItem as ComboBoxItem).Tag as FontChoiceItem;
                }

                string newStyle = null;
                if (targetFont == null && _chkBatchStyle.IsChecked == true && _cmbBatchStyle.SelectedItem is ComboBoxItem)
                {
                    newStyle = (_cmbBatchStyle.SelectedItem as ComboBoxItem).Tag as string;
                }

                short? newColor = null;
                if (_chkBatchColor.IsChecked == true && _cmbBatchColor.SelectedItem is ComboBoxItem)
                {
                    newColor = (short)(_cmbBatchColor.SelectedItem as ComboBoxItem).Tag;
                }

                string newLayer = null;
                if (_chkBatchLayer.IsChecked == true && _cmbBatchLayer.SelectedItem is ComboBoxItem)
                {
                    newLayer = (_cmbBatchLayer.SelectedItem as ComboBoxItem).Tag as string;
                }

                double? overrideW = null;
                if (_chkBatchOverrideWidth.IsChecked == true)
                {
                    double w;
                    if (!double.TryParse((_txtBatchWidthFactor.Text ?? "").Trim(), out w) || w <= 0)
                    {
                        MessageBox.Show("请输入大于 0 的有效宽度因子（如 0.75 / 1.0）！", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    overrideW = w;
                }

                bool wantVertical = false;
                if (_cmbBatchVertical.SelectedItem is ComboBoxItem)
                {
                    string tag = (_cmbBatchVertical.SelectedItem as ComboBoxItem).Tag as string;
                    wantVertical = string.Equals(tag, "V", StringComparison.OrdinalIgnoreCase);
                }

                if (!newHeight.HasValue && !newRotationDeg.HasValue && targetFont == null &&
                    string.IsNullOrEmpty(newStyle) && !newColor.HasValue && string.IsNullOrEmpty(newLayer) &&
                    !overrideW.HasValue && _chkBatchFlattenNormal.IsChecked != true)
                {
                    MessageBox.Show("请至少勾选并指定一项需要修改的项目 (直接换字体 / 字高 / 文字方向 / 样式 / 颜色 / 图层 / 宽比 / 归正法线)！", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                Document doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                List<ObjectId> matched;
                if (_radScopeImplied.IsChecked == true)
                {
                    matched = GetCurrentMergedImpliedIds(doc.Database, doc.Editor, _initialImpliedIds);
                    if (matched.Count == 0)
                    {
                        _window.Visibility = Visibility.Hidden;
                        try
                        {
                            PromptSelectionOptions pso = new PromptSelectionOptions();
                            pso.MessageForAdding = "\n>> [XY-Toolbox] 请框选需要更换字体/字高/方向的文字或图块: ";
                            PromptSelectionResult psr = doc.Editor.GetSelection(pso);
                            if (psr.Status != PromptStatus.OK || psr.Value == null || psr.Value.Count == 0)
                            {
                                return;
                            }
                            matched = new List<ObjectId>(psr.Value.GetObjectIds());
                            ApplyImpliedIdsToUi(matched.ToArray());
                        }
                        finally
                        {
                            _window.Visibility = Visibility.Visible;
                            _window.Activate();
                        }
                    }
                }
                else
                {
                    string scopeDesc;
                    matched = ExecuteFilterWithScope(out scopeDesc);
                }

                if (matched == null || matched.Count == 0)
                {
                    MessageBox.Show("未找到需要修改的目标文字对象。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                string fontOrStyleSummary = targetFont != null
                    ? string.Format("直接换字体 -> {0} [{1}]", targetFont.DisplayName, wantVertical ? "垂直竖排" : "正常横排")
                    : (!string.IsNullOrEmpty(newStyle) ? ("已有样式 -> " + newStyle) : "(不修改)");

                string confirmMsg = string.Format("共选定 {0} 个对象。\n确定执行批量修改吗？\n\n- 字体/样式: {1}\n- 新字高: {2}\n- 新方向(旋转): {3}\n- 新颜色: {4}\n- 新图层: {5}\n- 宽度因子: {6}",
                    matched.Count,
                    fontOrStyleSummary,
                    newHeight.HasValue ? newHeight.Value.ToString("0.###") : "(不修改)",
                    newRotationDeg.HasValue ? (newRotationDeg.Value.ToString("0.##") + "°") : "(保持原方向)",
                    newColor.HasValue ? TextFilterService.GetAciColorName(newColor.Value) : "(不修改)",
                    !string.IsNullOrEmpty(newLayer) ? newLayer : "(不修改)",
                    overrideW.HasValue ? ("统一改为 " + overrideW.Value.ToString("0.###")) : (_chkBatchPreserveWidth.IsChecked == true ? "保持原宽比(防压墙线)" : "默认 1.0"));

                if (MessageBox.Show(confirmMsg, "确认批量修改", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    return;
                }

                TextFontReplaceOptions opts = new TextFontReplaceOptions();
                opts.TargetFont = targetFont;
                opts.ExplicitStyleName = newStyle;
                opts.NewHeight = newHeight;
                opts.NewRotationDegrees = newRotationDeg;
                opts.SetVerticalStyle = wantVertical;
                opts.NewColorIndex = newColor;
                opts.NewLayerName = newLayer;
                opts.PreserveVisualWidthFactor = (_chkBatchPreserveWidth.IsChecked == true);
                opts.OverrideWidthFactor = overrideW;
                opts.FlattenAbnormalNormal = (_chkBatchFlattenNormal.IsChecked == true);
                opts.StripMTextInlineFonts = (_chkBatchStripMText.IsChecked == true);
                opts.PenetrateBlocks = (_chkBatchPenetrateBlocks.IsChecked == true);

                TextFontReplaceResult res = TextFontReplaceService.ApplyBatchToIds(doc, matched, opts);

                int totalValidAfter, nestedAfter;
                ObjectId[] safeAfter = FilterGripSafeIds(doc.Database, matched, out totalValidAfter, out nestedAfter);
                _initialImpliedIds = matched.ToArray();
                UpdateRadScopeImpliedText(_initialImpliedIds);
                try { doc.Editor.SetImpliedSelection(safeAfter); } catch { }
                doc.Editor.WriteMessage(string.Format("\n√ [XY-Toolbox] 成功处理 {0} 个文字！{1}{2}{3}\n",
                    res.ModifiedTextCount,
                    !string.IsNullOrEmpty(res.AppliedStyleName) ? ("使用样式 [" + res.AppliedStyleName + "]，") : "",
                    res.FlattenedNormalCount > 0 ? ("已归正3D倾斜法线 " + res.FlattenedNormalCount + " 处，") : "",
                    res.MTextCleanedCount > 0 ? ("清理 MText 内联覆写 " + res.MTextCleanedCount + " 处") : "图面已刷新并保持选中"));

                string doneText = string.Format("成功更新 {0} 个文字！\n图面已更新并保持选中。", res.ModifiedTextCount);
                if (nestedAfter > 0)
                {
                    doneText += string.Format("\n其中包含 {0} 个图块内部穿透文字（所属图块实例已联动重绘）。", nestedAfter);
                }
                if (!string.IsNullOrEmpty(res.AppliedStyleName))
                {
                    doneText += string.Format("\n当前目标样式：{0}（未选中的文字保持原样）", res.AppliedStyleName);
                }
                if (res.FlattenedNormalCount > 0)
                {
                    doneText += string.Format("\n已将 {0} 个存在 3D 倾斜法线的压扁文字拍平归正到 Z 轴正平面！", res.FlattenedNormalCount);
                }
                if (res.MTextCleanedCount > 0)
                {
                    doneText += string.Format("\n已自动清理 {0} 处 MText 内联旧字体覆写。", res.MTextCleanedCount);
                }
                if (res.TianzhengSkippedCount > 0)
                {
                    doneText += string.Format("\n注：包含 {0} 个天正自定义文字对象（受天正内核控制，需在天正样式或先转普通文字后改）。", res.TianzhengSkippedCount);
                }

                MessageBox.Show(doneText, "批量修改完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (System.Exception ex)
            {
                MessageBox.Show("批量修改失败: " + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
