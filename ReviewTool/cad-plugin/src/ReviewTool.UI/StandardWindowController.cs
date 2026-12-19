using System;
using System.Diagnostics;
using System.Windows;

namespace ReviewTool.UI;

public sealed class StandardWindowController
{
	private readonly string _stdCode;

	private readonly string _clauseHint;

	public StandardWindowController(string stdCode, string clauseHint)
	{
		_stdCode = stdCode;
		_clauseHint = clauseHint;
	}

	public void OnOfficialDirectSearchClick(object sender, RoutedEventArgs e)
	{
		string text = _stdCode;
		if (!string.IsNullOrEmpty(_clauseHint))
		{
			text = text + " " + _clauseHint;
		}
		text += " site:mohurd.gov.cn OR site:gov.cn";
		OpenUrl("https://cn.bing.com/search?q=" + Uri.EscapeDataString(text));
	}

	public void OnOfficialPlatformClick(object sender, RoutedEventArgs e)
	{
		string text = _stdCode;
		if (!string.IsNullOrEmpty(_clauseHint))
		{
			text = text + " " + _clauseHint;
		}
		text += " 条文 原文";
		OpenUrl("https://www.baidu.com/s?wd=" + Uri.EscapeDataString(text));
	}

	public void OnKscesClick(object sender, RoutedEventArgs e)
	{
		try
		{
			if (!string.IsNullOrEmpty(_stdCode))
			{
				Clipboard.SetText(_stdCode);
			}
		}
		catch
		{
		}
		OpenUrl("https://www.kscecs.com/");
	}

	private static void OpenUrl(string url)
	{
		try
		{
			Process.Start(new ProcessStartInfo(url)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			MessageBox.Show("无法打开浏览器：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Exclamation);
		}
	}
}
