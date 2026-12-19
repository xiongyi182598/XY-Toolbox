using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ReviewTool.UI;

public sealed class LlmProfileController
{
	private readonly Window _window;

	private readonly TextBox _baseUrlBox;

	private readonly TextBox _modelBox;

	private readonly PasswordBox _apiKeyBox;

	private readonly TextBlock _keyLabel;

	private readonly Button _saveBtn;

	private readonly Button _testBtn;

	private ComboBox _profileCombo;

	private Button _saveAsBtn;

	private Button _deleteBtn;

	private TextBlock _websiteBlock;

	private Hyperlink _websiteLink;

	private Run _websiteRun;

	private readonly List<LlmProfileItem> _profiles = new List<LlmProfileItem>();

	private bool _suppressSelectionChanged;

	public LlmProfileController(Window window, TextBox baseUrlBox, TextBox modelBox, PasswordBox apiKeyBox, TextBlock keyLabel, Button saveBtn, Button testBtn)
	{
		_window = window;
		_baseUrlBox = baseUrlBox;
		_modelBox = modelBox;
		_apiKeyBox = apiKeyBox;
		_keyLabel = keyLabel;
		_saveBtn = saveBtn;
		_testBtn = testBtn;
	}

	public void InitializeUi()
	{
		if (!(_window.Content is Grid grid))
		{
			return;
		}
		grid.RowDefinitions.Insert(1, new RowDefinition
		{
			Height = GridLength.Auto
		});
		foreach (UIElement child in grid.Children)
		{
			int row = Grid.GetRow(child);
			if (row >= 1)
			{
				Grid.SetRow(child, row + 1);
			}
		}
		StackPanel stackPanel = new StackPanel();
		stackPanel.Margin = new Thickness(0.0, 0.0, 0.0, 10.0);
		Grid.SetRow(stackPanel, 1);
		TextBlock textBlock = new TextBlock();
		textBlock.Text = "常用 AI 预设 / 已保存配置（切换后仅需填写 API Key）：";
		textBlock.FontSize = 12.0;
		textBlock.Foreground = new SolidColorBrush(Color.FromRgb(75, 85, 99));
		textBlock.Margin = new Thickness(0.0, 0.0, 0.0, 4.0);
		stackPanel.Children.Add(textBlock);
		Grid grid2 = new Grid();
		grid2.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(1.0, GridUnitType.Star)
		});
		grid2.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		grid2.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		_profileCombo = new ComboBox();
		_profileCombo.Height = 28.0;
		_profileCombo.VerticalContentAlignment = VerticalAlignment.Center;
		_profileCombo.SelectionChanged += OnProfileSelectionChanged;
		Grid.SetColumn(_profileCombo, 0);
		grid2.Children.Add(_profileCombo);
		_saveAsBtn = new Button();
		_saveAsBtn.Content = "另存";
		_saveAsBtn.Height = 28.0;
		_saveAsBtn.Padding = new Thickness(10.0, 0.0, 10.0, 0.0);
		_saveAsBtn.Margin = new Thickness(6.0, 0.0, 0.0, 0.0);
		_saveAsBtn.ToolTip = "将当前网关、模型和 API Key 另存为新的独立配置";
		_saveAsBtn.Click += OnSaveAsClick;
		Grid.SetColumn(_saveAsBtn, 1);
		grid2.Children.Add(_saveAsBtn);
		_deleteBtn = new Button();
		_deleteBtn.Content = "删除";
		_deleteBtn.Height = 28.0;
		_deleteBtn.Padding = new Thickness(10.0, 0.0, 10.0, 0.0);
		_deleteBtn.Margin = new Thickness(4.0, 0.0, 0.0, 0.0);
		_deleteBtn.ToolTip = "删除当前自定义配置（内置常用预设仅清除已存 Key）";
		_deleteBtn.Click += OnDeleteClick;
		Grid.SetColumn(_deleteBtn, 2);
		grid2.Children.Add(_deleteBtn);
		stackPanel.Children.Add(grid2);
		_websiteBlock = new TextBlock();
		_websiteBlock.FontSize = 11.5;
		_websiteBlock.Margin = new Thickness(0.0, 5.0, 0.0, 0.0);
		_websiteBlock.Foreground = new SolidColorBrush(Color.FromRgb(107, 114, 128));
		_websiteBlock.TextWrapping = TextWrapping.Wrap;
		Run item = new Run("API 官网 / 获取密钥：");
		_websiteRun = new Run("");
		_websiteLink = new Hyperlink(_websiteRun);
		_websiteLink.Foreground = new SolidColorBrush(Color.FromRgb(37, 99, 235));
		_websiteLink.Click += OnWebsiteLinkClick;
		_websiteBlock.Inlines.Add(item);
		_websiteBlock.Inlines.Add(_websiteLink);
		stackPanel.Children.Add(_websiteBlock);
		grid.Children.Add(stackPanel);
		if (_saveBtn != null)
		{
			_saveBtn.PreviewMouseLeftButtonDown += OnBeforeSaveOrTest;
			_saveBtn.Click += OnAfterSaveClick;
		}
		if (_testBtn != null)
		{
			_testBtn.PreviewMouseLeftButtonDown += OnBeforeSaveOrTest;
		}
		LoadProfilesAndBind();
	}

	private void LoadProfilesAndBind()
	{
		_profiles.Clear();
		List<LlmProfileItem> builtInPresets = GetBuiltInPresets();
		List<LlmProfileItem> list = LlmProfileStorage.LoadProfiles();
		foreach (LlmProfileItem item2 in builtInPresets)
		{
			LlmProfileItem llmProfileItem = FindByName(list, item2.get_Name());
			if (llmProfileItem != null)
			{
				item2.set_ApiKey(llmProfileItem.get_ApiKey() ?? string.Empty);
				if (!string.IsNullOrEmpty(llmProfileItem.get_BaseUrl()))
				{
					item2.set_BaseUrl(llmProfileItem.get_BaseUrl());
				}
				if (!string.IsNullOrEmpty(llmProfileItem.get_Model()))
				{
					item2.set_Model(llmProfileItem.get_Model());
				}
			}
			_profiles.Add(item2);
		}
		foreach (LlmProfileItem item3 in list)
		{
			if (!item3.get_IsBuiltIn() && FindByName(_profiles, item3.get_Name()) == null)
			{
				_profiles.Add(item3);
			}
		}
		string text = (_baseUrlBox.Text ?? string.Empty).Trim();
		string text2 = (_modelBox.Text ?? string.Empty).Trim();
		string text3 = LlmProfileStorage.ReadCurrentActiveKeyFromLlmConfig();
		int num = FindMatchingIndex(text, text2);
		if (num < 0 && !string.IsNullOrEmpty(text))
		{
			LlmProfileItem llmProfileItem2 = new LlmProfileItem();
			llmProfileItem2.set_Name((!string.IsNullOrEmpty(text2)) ? (text2 + "（当前配置）") : "当前自定义配置");
			llmProfileItem2.set_BaseUrl(text);
			llmProfileItem2.set_Model(text2);
			llmProfileItem2.set_ApiKey(text3);
			llmProfileItem2.set_WebsiteUrl(GuessWebsiteUrl(text));
			llmProfileItem2.set_IsBuiltIn(value: false);
			LlmProfileItem item = llmProfileItem2;
			_profiles.Add(item);
			num = _profiles.Count - 1;
		}
		else if (num >= 0 && string.IsNullOrEmpty(_profiles[num].get_ApiKey()) && !string.IsNullOrEmpty(text3))
		{
			_profiles[num].set_ApiKey(text3);
		}
		RefreshCombo((num >= 0) ? num : 0);
		UpdateWebsiteAndKeyHint();
	}

	private void RefreshCombo(int selectedIndex)
	{
		_suppressSelectionChanged = true;
		try
		{
			_profileCombo.Items.Clear();
			foreach (LlmProfileItem profile in _profiles)
			{
				_profileCombo.Items.Add(profile);
			}
			if (_profiles.Count > 0)
			{
				if (selectedIndex < 0 || selectedIndex >= _profiles.Count)
				{
					selectedIndex = 0;
				}
				_profileCombo.SelectedIndex = selectedIndex;
			}
		}
		finally
		{
			_suppressSelectionChanged = false;
		}
	}

	private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_suppressSelectionChanged && _profileCombo.SelectedItem is LlmProfileItem llmProfileItem)
		{
			_baseUrlBox.Text = llmProfileItem.get_BaseUrl() ?? string.Empty;
			_modelBox.Text = llmProfileItem.get_Model() ?? string.Empty;
			_apiKeyBox.Password = llmProfileItem.get_ApiKey() ?? string.Empty;
			UpdateWebsiteAndKeyHint();
		}
	}

	private void UpdateWebsiteAndKeyHint()
	{
		if (!(_profileCombo.SelectedItem is LlmProfileItem llmProfileItem))
		{
			return;
		}
		string text = ((!string.IsNullOrEmpty(llmProfileItem.get_WebsiteUrl())) ? llmProfileItem.get_WebsiteUrl() : GuessWebsiteUrl(llmProfileItem.get_BaseUrl()));
		if (!string.IsNullOrEmpty(text))
		{
			_websiteBlock.Visibility = Visibility.Visible;
			_websiteRun.Text = text;
			_websiteLink.Tag = text;
		}
		else
		{
			_websiteBlock.Visibility = Visibility.Collapsed;
			_websiteRun.Text = string.Empty;
			_websiteLink.Tag = null;
		}
		if (_keyLabel != null)
		{
			if (!string.IsNullOrEmpty(llmProfileItem.get_ApiKey()))
			{
				_keyLabel.Text = "API Key（已保存该配置密钥：" + MaskKey(llmProfileItem.get_ApiKey()) + "；可直接使用或重新输入覆盖）";
			}
			else
			{
				_keyLabel.Text = "API Key（尚未填写，请点击上方官网获取密钥后填入）";
			}
		}
		if (_deleteBtn != null)
		{
			_deleteBtn.Content = (llmProfileItem.get_IsBuiltIn() ? "清空Key" : "删除");
		}
	}

	private void OnBeforeSaveOrTest(object sender, MouseButtonEventArgs e)
	{
		SyncCurrentInputsToSelectedProfile(persistToDisk: false);
	}

	private void OnAfterSaveClick(object sender, RoutedEventArgs e)
	{
		SyncCurrentInputsToSelectedProfile(persistToDisk: true);
	}

	private void SyncCurrentInputsToSelectedProfile(bool persistToDisk)
	{
		try
		{
			if (!(_profileCombo.SelectedItem is LlmProfileItem llmProfileItem))
			{
				return;
			}
			string text = (_baseUrlBox.Text ?? string.Empty).Trim();
			string text2 = (_modelBox.Text ?? string.Empty).Trim();
			string text3 = (_apiKeyBox.Password ?? string.Empty).Trim();
			if (!string.IsNullOrEmpty(text3))
			{
				llmProfileItem.set_ApiKey(text3);
			}
			else if (!string.IsNullOrEmpty(llmProfileItem.get_ApiKey()))
			{
				_apiKeyBox.Password = llmProfileItem.get_ApiKey();
			}
			if (!llmProfileItem.get_IsBuiltIn())
			{
				llmProfileItem.set_BaseUrl(text);
				llmProfileItem.set_Model(text2);
				if (string.IsNullOrEmpty(llmProfileItem.get_WebsiteUrl()))
				{
					llmProfileItem.set_WebsiteUrl(GuessWebsiteUrl(text));
				}
			}
			else if (string.Equals(llmProfileItem.get_BaseUrl(), text, StringComparison.OrdinalIgnoreCase))
			{
				string.Equals(llmProfileItem.get_Model(), text2, StringComparison.OrdinalIgnoreCase);
			}
			if (persistToDisk)
			{
				LlmProfileStorage.SaveProfiles(_profiles);
				int selectedIndex = _profileCombo.SelectedIndex;
				RefreshCombo(selectedIndex);
				UpdateWebsiteAndKeyHint();
				_window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(LlmProfileEnhancer.NotifyConfigChanged));
			}
		}
		catch
		{
		}
	}

	private void OnSaveAsClick(object sender, RoutedEventArgs e)
	{
		string text = (_baseUrlBox.Text ?? string.Empty).Trim();
		string text2 = (_modelBox.Text ?? string.Empty).Trim();
		string text3 = (_apiKeyBox.Password ?? string.Empty).Trim();
		if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(text2))
		{
			MessageBox.Show("请先填写 API Base URL 和模型名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Asterisk);
			return;
		}
		string defaultText = text2;
		string text4 = PromptInputName(_window, "另存为配置", "请输入配置名称：", defaultText);
		if (string.IsNullOrWhiteSpace(text4))
		{
			return;
		}
		text4 = text4.Trim();
		LlmProfileItem llmProfileItem = FindByName(_profiles, text4);
		if (llmProfileItem != null)
		{
			if (llmProfileItem.get_IsBuiltIn())
			{
				MessageBox.Show("不能覆盖内置预设名称，请使用其他名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Exclamation);
				return;
			}
			llmProfileItem.set_BaseUrl(text);
			llmProfileItem.set_Model(text2);
			if (!string.IsNullOrEmpty(text3))
			{
				llmProfileItem.set_ApiKey(text3);
			}
			llmProfileItem.set_WebsiteUrl(GuessWebsiteUrl(text));
			LlmProfileStorage.SaveProfiles(_profiles);
			RefreshCombo(_profiles.IndexOf(llmProfileItem));
			UpdateWebsiteAndKeyHint();
			return;
		}
		if (string.IsNullOrEmpty(text3) && _profileCombo.SelectedItem is LlmProfileItem llmProfileItem2 && !string.IsNullOrEmpty(llmProfileItem2.get_ApiKey()))
		{
			text3 = llmProfileItem2.get_ApiKey();
		}
		LlmProfileItem llmProfileItem3 = new LlmProfileItem();
		llmProfileItem3.set_Name(text4);
		llmProfileItem3.set_BaseUrl(text);
		llmProfileItem3.set_Model(text2);
		llmProfileItem3.set_ApiKey(text3);
		llmProfileItem3.set_WebsiteUrl(GuessWebsiteUrl(text));
		llmProfileItem3.set_IsBuiltIn(value: false);
		LlmProfileItem item = llmProfileItem3;
		_profiles.Add(item);
		LlmProfileStorage.SaveProfiles(_profiles);
		RefreshCombo(_profiles.Count - 1);
		UpdateWebsiteAndKeyHint();
	}

	private void OnDeleteClick(object sender, RoutedEventArgs e)
	{
		if (!(_profileCombo.SelectedItem is LlmProfileItem llmProfileItem))
		{
			return;
		}
		if (llmProfileItem.get_IsBuiltIn())
		{
			llmProfileItem.set_ApiKey(string.Empty);
			_apiKeyBox.Password = string.Empty;
			LlmProfileStorage.SaveProfiles(_profiles);
			RefreshCombo(_profileCombo.SelectedIndex);
			UpdateWebsiteAndKeyHint();
			return;
		}
		int num = _profileCombo.SelectedIndex;
		_profiles.Remove(llmProfileItem);
		LlmProfileStorage.SaveProfiles(_profiles);
		if (num >= _profiles.Count)
		{
			num = _profiles.Count - 1;
		}
		RefreshCombo(num);
		if (_profileCombo.SelectedItem is LlmProfileItem llmProfileItem2)
		{
			_baseUrlBox.Text = llmProfileItem2.get_BaseUrl() ?? string.Empty;
			_modelBox.Text = llmProfileItem2.get_Model() ?? string.Empty;
			_apiKeyBox.Password = llmProfileItem2.get_ApiKey() ?? string.Empty;
		}
		UpdateWebsiteAndKeyHint();
	}

	private void OnWebsiteLinkClick(object sender, RoutedEventArgs e)
	{
		try
		{
			string text = ((sender is Hyperlink hyperlink) ? (hyperlink.Tag as string) : null);
			if (!string.IsNullOrEmpty(text))
			{
				Process.Start(new ProcessStartInfo(text)
				{
					UseShellExecute = true
				});
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show("无法打开浏览器：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Exclamation);
		}
	}

	private int FindMatchingIndex(string url, string model)
	{
		if (string.IsNullOrEmpty(url))
		{
			return -1;
		}
		for (int i = 0; i < _profiles.Count; i++)
		{
			if (string.Equals(_profiles[i].get_BaseUrl(), url, StringComparison.OrdinalIgnoreCase) && string.Equals(_profiles[i].get_Model(), model, StringComparison.OrdinalIgnoreCase))
			{
				return i;
			}
		}
		for (int j = 0; j < _profiles.Count; j++)
		{
			if (string.Equals(_profiles[j].get_BaseUrl(), url, StringComparison.OrdinalIgnoreCase))
			{
				return j;
			}
		}
		return -1;
	}

	private static LlmProfileItem FindByName(List<LlmProfileItem> list, string name)
	{
		foreach (LlmProfileItem item in list)
		{
			if (string.Equals(item.get_Name(), name, StringComparison.OrdinalIgnoreCase))
			{
				return item;
			}
		}
		return null;
	}

	private static string MaskKey(string key)
	{
		if (string.IsNullOrEmpty(key))
		{
			return string.Empty;
		}
		if (key.Length <= 8)
		{
			return "****";
		}
		return key.Substring(0, 4) + "****" + key.Substring(key.Length - 4);
	}

	private static string GuessWebsiteUrl(string baseUrl)
	{
		if (string.IsNullOrEmpty(baseUrl))
		{
			return string.Empty;
		}
		string text = baseUrl.ToLowerInvariant();
		if (text.Contains("deepseek.com"))
		{
			return "https://platform.deepseek.com/api_keys";
		}
		if (text.Contains("dashscope.aliyuncs.com"))
		{
			return "https://bailian.console.aliyun.com";
		}
		if (text.Contains("agnes-ai.com"))
		{
			return "https://apihub.agnes-ai.com";
		}
		if (text.Contains("openai.com"))
		{
			return "https://platform.openai.com/api-keys";
		}
		if (text.Contains("openrouter.ai"))
		{
			return "https://openrouter.ai/keys";
		}
		if (text.Contains("bigmodel.cn"))
		{
			return "https://open.bigmodel.cn/usercenter/apikeys";
		}
		if (text.Contains("moonshot.cn"))
		{
			return "https://platform.moonshot.cn/console/api-keys";
		}
		return string.Empty;
	}

	private static List<LlmProfileItem> GetBuiltInPresets()
	{
		List<LlmProfileItem> list = new List<LlmProfileItem>();
		LlmProfileItem llmProfileItem = new LlmProfileItem();
		llmProfileItem.set_Name("DeepSeek-V3（推荐 · 国内直连）");
		llmProfileItem.set_BaseUrl("https://api.deepseek.com/v1");
		llmProfileItem.set_Model("deepseek-chat");
		llmProfileItem.set_WebsiteUrl("https://platform.deepseek.com/api_keys");
		llmProfileItem.set_IsBuiltIn(value: true);
		list.Add(llmProfileItem);
		LlmProfileItem llmProfileItem2 = new LlmProfileItem();
		llmProfileItem2.set_Name("通义千问 Qwen-Plus（阿里云百炼）");
		llmProfileItem2.set_BaseUrl("https://dashscope.aliyuncs.com/compatible-mode/v1");
		llmProfileItem2.set_Model("qwen-plus");
		llmProfileItem2.set_WebsiteUrl("https://bailian.console.aliyun.com");
		llmProfileItem2.set_IsBuiltIn(value: true);
		list.Add(llmProfileItem2);
		LlmProfileItem llmProfileItem3 = new LlmProfileItem();
		llmProfileItem3.set_Name("Agnes AI（默认网关）");
		llmProfileItem3.set_BaseUrl("https://apihub.agnes-ai.com/v1");
		llmProfileItem3.set_Model("agnes-3.0-flash");
		llmProfileItem3.set_WebsiteUrl("https://apihub.agnes-ai.com");
		llmProfileItem3.set_IsBuiltIn(value: true);
		list.Add(llmProfileItem3);
		LlmProfileItem llmProfileItem4 = new LlmProfileItem();
		llmProfileItem4.set_Name("OpenAI GPT-4o-mini");
		llmProfileItem4.set_BaseUrl("https://api.openai.com/v1");
		llmProfileItem4.set_Model("gpt-4o-mini");
		llmProfileItem4.set_WebsiteUrl("https://platform.openai.com/api-keys");
		llmProfileItem4.set_IsBuiltIn(value: true);
		list.Add(llmProfileItem4);
		LlmProfileItem llmProfileItem5 = new LlmProfileItem();
		llmProfileItem5.set_Name("OpenAI GPT-4.1-mini");
		llmProfileItem5.set_BaseUrl("https://api.openai.com/v1");
		llmProfileItem5.set_Model("gpt-4.1-mini");
		llmProfileItem5.set_WebsiteUrl("https://platform.openai.com/api-keys");
		llmProfileItem5.set_IsBuiltIn(value: true);
		list.Add(llmProfileItem5);
		LlmProfileItem llmProfileItem6 = new LlmProfileItem();
		llmProfileItem6.set_Name("OpenRouter（聚合平台）");
		llmProfileItem6.set_BaseUrl("https://openrouter.ai/api/v1");
		llmProfileItem6.set_Model("openai/gpt-4o-mini");
		llmProfileItem6.set_WebsiteUrl("https://openrouter.ai/keys");
		llmProfileItem6.set_IsBuiltIn(value: true);
		list.Add(llmProfileItem6);
		LlmProfileItem llmProfileItem7 = new LlmProfileItem();
		llmProfileItem7.set_Name("智谱 GLM-4-Flash");
		llmProfileItem7.set_BaseUrl("https://open.bigmodel.cn/api/paas/v4");
		llmProfileItem7.set_Model("glm-4-flash");
		llmProfileItem7.set_WebsiteUrl("https://open.bigmodel.cn/usercenter/apikeys");
		llmProfileItem7.set_IsBuiltIn(value: true);
		list.Add(llmProfileItem7);
		LlmProfileItem llmProfileItem8 = new LlmProfileItem();
		llmProfileItem8.set_Name("Kimi（Moonshot）");
		llmProfileItem8.set_BaseUrl("https://api.moonshot.cn/v1");
		llmProfileItem8.set_Model("moonshot-v1-8k");
		llmProfileItem8.set_WebsiteUrl("https://platform.moonshot.cn/console/api-keys");
		llmProfileItem8.set_IsBuiltIn(value: true);
		list.Add(llmProfileItem8);
		return list;
	}

	private static string PromptInputName(Window owner, string title, string prompt, string defaultText)
	{
		Window window = new Window();
		window.Title = title;
		window.Width = 340.0;
		window.SizeToContent = SizeToContent.Height;
		window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		window.ResizeMode = ResizeMode.NoResize;
		window.Owner = owner;
		StackPanel stackPanel = new StackPanel();
		stackPanel.Margin = new Thickness(14.0);
		TextBlock textBlock = new TextBlock();
		textBlock.Text = prompt;
		textBlock.Margin = new Thickness(0.0, 0.0, 0.0, 6.0);
		stackPanel.Children.Add(textBlock);
		TextBox textBox = new TextBox();
		textBox.Height = 26.0;
		textBox.VerticalContentAlignment = VerticalAlignment.Center;
		textBox.Text = defaultText ?? string.Empty;
		textBox.SelectAll();
		stackPanel.Children.Add(textBox);
		StackPanel stackPanel2 = new StackPanel();
		stackPanel2.Orientation = Orientation.Horizontal;
		stackPanel2.HorizontalAlignment = HorizontalAlignment.Right;
		stackPanel2.Margin = new Thickness(0.0, 12.0, 0.0, 0.0);
		Button button = new Button();
		button.Content = "确定";
		button.Width = 72.0;
		button.Height = 26.0;
		button.IsDefault = true;
		button.Tag = window;
		button.Click += OnInputOkClick;
		Button button2 = new Button();
		button2.Content = "取消";
		button2.Width = 72.0;
		button2.Height = 26.0;
		button2.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
		button2.IsCancel = true;
		stackPanel2.Children.Add(button);
		stackPanel2.Children.Add(button2);
		stackPanel.Children.Add(stackPanel2);
		window.Content = stackPanel;
		textBox.Focus();
		if (!window.ShowDialog().GetValueOrDefault())
		{
			return null;
		}
		return textBox.Text;
	}

	private static void OnInputOkClick(object sender, RoutedEventArgs e)
	{
		Window window = ((sender is Button button) ? (button.Tag as Window) : null);
		if (window != null)
		{
			window.DialogResult = true;
		}
	}
}
