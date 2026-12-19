using System.Windows;
using ReviewTool.Core.Client;

namespace ReviewTool.UI;

public partial class LlmSettingsWindow : Window
{
    private readonly ReviewEngineClient _client;
    private readonly LlmConfigView _initial;

    public LlmSettingsWindow(ReviewEngineClient client, LlmConfigView initial)
    {
        InitializeComponent();
        _client = client;
        _initial = initial;

        EnabledCheck.IsChecked = initial.Enabled;
        BaseUrlBox.Text = string.IsNullOrWhiteSpace(initial.BaseUrl)
            ? "https://apihub.agnes-ai.com/v1"
            : initial.BaseUrl;
        ModelBox.Text = string.IsNullOrWhiteSpace(initial.Model)
            ? "agnes-3.0-flash"
            : initial.Model;

        if (initial.HasApiKey)
        {
            KeyLabel.Text = $"API Key（当前已保存：{initial.ApiKeyMasked}；留空表示保留原密钥）";
        }

        HintText.Text = string.IsNullOrWhiteSpace(initial.ConfigPath)
            ? "仅将含中文语义的说明/标注句子发送至接口，并按句哈希本地缓存。"
            : $"配置文件：{initial.ConfigPath}";
        LlmProfileEnhancer.Enhance(this);
    }

    private LlmConfigUpdateRequest BuildRequest() => new()
    {
        Enabled = EnabledCheck.IsChecked == true,
        BaseUrl = BaseUrlBox.Text.Trim(),
        Model = ModelBox.Text.Trim(),
        ApiKey = string.IsNullOrWhiteSpace(ApiKeyBox.Password) ? null : ApiKeyBox.Password.Trim(),
    };

    private async void OnTestClick(object sender, RoutedEventArgs e)
    {
        TestBtn.IsEnabled = false;
        HintText.Text = "正在测试模型连通性...";
        try
        {
            var resp = await _client.TestLlmConfigAsync(BuildRequest());
            HintText.Text = resp.Message;
            MessageBox.Show(
                resp.Message,
                resp.Ok ? "连通性正常" : "连通性测试失败",
                MessageBoxButton.OK,
                resp.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            HintText.Text = "测试失败：" + ex.Message;
            MessageBox.Show(ex.Message, "AI 配置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            TestBtn.IsEnabled = true;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        SaveBtn.IsEnabled = false;
        try
        {
            var saved = await _client.SaveLlmConfigAsync(BuildRequest());
            if (saved.Enabled && !saved.HasApiKey)
            {
                MessageBox.Show("已开启语义校对，但尚未填写 API Key，请填入后生效。", "AI 配置", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存失败：" + ex.Message, "AI 配置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SaveBtn.IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
