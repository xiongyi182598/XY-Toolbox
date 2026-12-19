using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using ReviewTool.Core.Standards;

namespace ReviewTool.UI;

public partial class StandardSearchWindow : Window
{
    private readonly StandardSourceManager _manager = new();

    public StandardSearchWindow(string? initialQuery = null)
    {
        InitializeComponent();
        Closed += (_, _) => _manager.Dispose();

        if (!string.IsNullOrWhiteSpace(initialQuery))
        {
            QueryBox.Text = initialQuery.Trim();
            Loaded += async (_, _) => await ExecuteSearchAsync();
        }
        else
        {
            LoadOfflineCacheList();
        }
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e) => await ExecuteSearchAsync();

    private async void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await ExecuteSearchAsync();
    }

    private void OnShowCacheClick(object sender, RoutedEventArgs e) => LoadOfflineCacheList();

    private void LoadOfflineCacheList()
    {
        var items = _manager.Cache.SearchOffline(QueryBox.Text);
        ResultList.ItemsSource = items.Select(r => new StandardResultViewItem(r)).ToList();
        StatusText.Text = $"本地缓存共 {items.Count} 条规范（缓存目录：{_manager.Cache.CacheDirectory}）";
    }

    private async Task ExecuteSearchAsync()
    {
        var query = QueryBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
        {
            LoadOfflineCacheList();
            return;
        }

        SearchBtn.IsEnabled = false;
        StatusText.Text = $"正在从配置数据源检索 [{query}]...";
        try
        {
            var resp = await _manager.SearchAsync(query);
            ResultList.ItemsSource = resp.Records.Select(r => new StandardResultViewItem(r)).ToList();
            if (resp.Records.Count > 0)
            {
                ResultList.SelectedIndex = 0;
                var notice = resp.Notices.Count > 0 ? " | " + string.Join("；", resp.Notices) : string.Empty;
                StatusText.Text = $"已找到 {resp.Records.Count} 条结果（当前源：{resp.UsedSourceName}）{notice}";
            }
            else
            {
                StatusText.Text = resp.Notices.Count > 0
                    ? string.Join("；", resp.Notices)
                    : $"未检索到 [{query}]";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "检索异常：" + ex.Message;
        }
        finally
        {
            SearchBtn.IsEnabled = true;
        }
    }

    private StandardRecord? GetSelectedRecord() =>
        (ResultList.SelectedItem as StandardResultViewItem)?.Record;

    private void OnOnlineReadClick(object sender, RoutedEventArgs e)
    {
        var rec = GetSelectedRecord();
        if (rec is null || string.IsNullOrWhiteSpace(rec.OnlineUrl))
        {
            MessageBox.Show("请先选择一条包含在线链接的规范记录。", "规范检索", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (rec.IsThirdParty)
        {
            MessageBox.Show($"该内容来自第三方网站（{rec.SourceName}），正式使用前请核对官方版。", "来源提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        Process.Start(new ProcessStartInfo(rec.OnlineUrl) { UseShellExecute = true });
    }

    private async void OnDownloadOrOpenClick(object sender, RoutedEventArgs e)
    {
        var rec = GetSelectedRecord();
        if (rec is null)
        {
            MessageBox.Show("请先选择一条规范记录。", "规范检索", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (rec.HasLocalPdf)
        {
            Process.Start(new ProcessStartInfo(rec.LocalPdfPath) { UseShellExecute = true });
            return;
        }

        DownloadOrOpenBtn.IsEnabled = false;
        StatusText.Text = $"正在下载并缓存 [{rec.Code}] PDF...";
        try
        {
            var localPath = await _manager.DownloadPdfAsync(rec);
            StatusText.Text = $"PDF 已缓存至：{localPath}";
            ResultList.Items.Refresh();
            Process.Start(new ProcessStartInfo(localPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            MessageBox.Show(ex.Message, "下载/缓存提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            DownloadOrOpenBtn.IsEnabled = true;
        }
    }

    private void OnBindLocalPdfClick(object sender, RoutedEventArgs e)
    {
        var rec = GetSelectedRecord();
        if (rec is null)
        {
            MessageBox.Show("请先选择一条规范记录。", "关联本地 PDF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = $"选择 [{rec.Code}] 对应的本地 PDF 文件",
            Filter = "PDF 文件 (*.pdf)|*.pdf",
        };
        if (dlg.ShowDialog() != true)
            return;

        rec.LocalPdfPath = dlg.FileName;
        rec.DownloadedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        _manager.Cache.UpsertRecord(rec);
        ResultList.Items.Refresh();
        StatusText.Text = $"已将 [{rec.Code}] 关联至本地文件：{dlg.FileName}";
    }

    private sealed class StandardResultViewItem
    {
        public StandardResultViewItem(StandardRecord record)
        {
            Record = record;
        }

        public StandardRecord Record { get; }

        public string TitleLine => $"[{Record.Code}] {Record.Title}  （状态：{Record.Status}）";

        public string MetaLine =>
            $"发布日期：{(string.IsNullOrEmpty(Record.PublishDate) ? "未公开" : Record.PublishDate)}  |  " +
            $"实施日期：{(string.IsNullOrEmpty(Record.ImplementDate) ? "未公开" : Record.ImplementDate)}  |  " +
            $"来源：{Record.SourceName}" +
            (Record.IsThirdParty ? "（第三方，使用前请核对官方版）" : "（官方源）");

        public string CacheLine => Record.HasLocalPdf
            ? $"已离线缓存：{Path.GetFileName(Record.LocalPdfPath)}（时间：{Record.DownloadedAt}）"
            : "未缓存本地 PDF（可点击“在线阅读跳转”或“关联本地PDF”）";
    }
}
