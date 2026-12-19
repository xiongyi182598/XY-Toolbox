using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ReviewTool.UI;

public static class ReviewMarkHelper
{
	private static readonly ConditionalWeakTable<UserControl, ReviewMarkController> AttachedPanels = new ConditionalWeakTable<UserControl, ReviewMarkController>();

	public static void AttachButtons(object panelObj)
	{
		try
		{
			if (panelObj is UserControl userControl && !AttachedPanels.TryGetValue(userControl, out var _))
			{
				ListBox issueList = userControl.FindName("IssueList") as ListBox;
				TextBlock statusText = userControl.FindName("StatusText") as TextBlock;
				if (userControl.FindName("ClearHighlightBtn") is Button { Parent: UniformGrid parent } button)
				{
					ReviewMarkController reviewMarkController = new ReviewMarkController(userControl, issueList, statusText);
					AttachedPanels.Add(userControl, reviewMarkController);
					parent.Columns = 3;
					parent.Rows = 2;
					Button button2 = new Button();
					button2.Content = "生成云线";
					button2.Height = button.Height;
					button2.Margin = button.Margin;
					button2.ToolTip = "在 [_REVIEW_MARK] 图层批量绘制当前问题的审图云线与编号批注";
					button2.Click += reviewMarkController.OnGenerateMarksClick;
					Button button3 = new Button();
					button3.Content = "清除云线";
					button3.Height = button.Height;
					button3.Margin = button.Margin;
					button3.ToolTip = "一键删除图纸 [_REVIEW_MARK] 图层上的全部审图云线批注";
					button3.Click += reviewMarkController.OnClearMarksClick;
					parent.Children.Insert(2, button2);
					parent.Children.Add(button3);
				}
			}
		}
		catch
		{
		}
	}
}
