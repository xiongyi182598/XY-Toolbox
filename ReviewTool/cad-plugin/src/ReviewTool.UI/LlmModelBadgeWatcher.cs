using System.Windows.Controls;
using System.Windows.Media;

namespace ReviewTool.UI;

public sealed class LlmModelBadgeWatcher
{
	private readonly Border _badgeBorder;

	private readonly TextBlock _badgeText;

	public LlmModelBadgeWatcher(Border badgeBorder, TextBlock badgeText)
	{
		_badgeBorder = badgeBorder;
		_badgeText = badgeText;
	}

	public void Refresh()
	{
		try
		{
			LlmProfileStorage.ReadCurrentSummary(out var enabled, out var model, out var hasKey);
			if (enabled)
			{
				string text = ((!string.IsNullOrEmpty(model)) ? model : "未指定模型");
				if (hasKey)
				{
					_badgeText.Text = "模型: " + text;
					_badgeText.Foreground = new SolidColorBrush(Color.FromRgb(29, 78, 216));
					_badgeBorder.Background = new SolidColorBrush(Color.FromRgb(239, 246, byte.MaxValue));
					_badgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(191, 219, 254));
				}
				else
				{
					_badgeText.Text = "模型: " + text + " (未配Key)";
					_badgeText.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
					_badgeBorder.Background = new SolidColorBrush(Color.FromRgb(byte.MaxValue, 251, 235));
					_badgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(253, 230, 138));
				}
			}
			else
			{
				_badgeText.Text = "AI模型: 未启用";
				_badgeText.Foreground = new SolidColorBrush(Color.FromRgb(107, 114, 128));
				_badgeBorder.Background = new SolidColorBrush(Color.FromRgb(243, 244, 246));
				_badgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(229, 231, 235));
			}
		}
		catch
		{
		}
	}
}
