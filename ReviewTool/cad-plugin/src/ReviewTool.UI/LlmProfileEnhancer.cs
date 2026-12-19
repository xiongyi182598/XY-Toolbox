using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace ReviewTool.UI;

public static class LlmProfileEnhancer
{
	private static readonly ConditionalWeakTable<Window, LlmProfileController> Controllers = new ConditionalWeakTable<Window, LlmProfileController>();

	private static readonly ConditionalWeakTable<FrameworkElement, LlmModelBadgeWatcher> PanelBadges = new ConditionalWeakTable<FrameworkElement, LlmModelBadgeWatcher>();

	private static Action ConfigChanged;

	public static void AttachModelBadge(object panelObj)
	{
		try
		{
			if (panelObj is UserControl userControl)
			{
				if (PanelBadges.TryGetValue(userControl, out var value))
				{
					value.Refresh();
				}
				else if (userControl.Content is Grid grid && grid.Children.Count != 0 && grid.Children[0] is StackPanel stackPanel && stackPanel.Children.Count != 0 && stackPanel.Children[0] is TextBlock textBlock)
				{
					Grid grid2 = new Grid();
					grid2.ColumnDefinitions.Add(new ColumnDefinition
					{
						Width = new GridLength(1.0, GridUnitType.Star)
					});
					grid2.ColumnDefinitions.Add(new ColumnDefinition
					{
						Width = GridLength.Auto
					});
					stackPanel.Children.RemoveAt(0);
					Grid.SetColumn(textBlock, 0);
					textBlock.VerticalAlignment = VerticalAlignment.Center;
					grid2.Children.Add(textBlock);
					Border border = new Border();
					border.CornerRadius = new CornerRadius(4.0);
					border.BorderThickness = new Thickness(1.0);
					border.Padding = new Thickness(7.0, 2.0, 7.0, 2.0);
					border.VerticalAlignment = VerticalAlignment.Center;
					border.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
					TextBlock textBlock2 = new TextBlock();
					textBlock2.FontSize = 11.5;
					textBlock2.VerticalAlignment = VerticalAlignment.Center;
					border.Child = textBlock2;
					Grid.SetColumn(border, 1);
					grid2.Children.Add(border);
					stackPanel.Children.Insert(0, grid2);
					LlmModelBadgeWatcher llmModelBadgeWatcher = new LlmModelBadgeWatcher(border, textBlock2);
					PanelBadges.Add(userControl, llmModelBadgeWatcher);
					add_ConfigChanged(llmModelBadgeWatcher.Refresh);
					llmModelBadgeWatcher.Refresh();
				}
			}
		}
		catch
		{
		}
	}

	[SpecialName]
	public static void add_ConfigChanged(Action value)
	{
		Action action = ConfigChanged;
		Action action2;
		do
		{
			action2 = action;
			Action value2 = (Action)Delegate.Combine(action2, value);
			action = Interlocked.CompareExchange(ref ConfigChanged, value2, action2);
		}
		while ((object)action != action2);
	}

	[SpecialName]
	public static void remove_ConfigChanged(Action value)
	{
		Action action = ConfigChanged;
		Action action2;
		do
		{
			action2 = action;
			Action value2 = (Action)Delegate.Remove(action2, value);
			action = Interlocked.CompareExchange(ref ConfigChanged, value2, action2);
		}
		while ((object)action != action2);
	}

	internal static void NotifyConfigChanged()
	{
		ConfigChanged?.Invoke();
	}

	public static void Enhance(object windowObj)
	{
		try
		{
			if (windowObj is Window window && !Controllers.TryGetValue(window, out var _))
			{
				TextBox textBox = window.FindName("BaseUrlBox") as TextBox;
				TextBox textBox2 = window.FindName("ModelBox") as TextBox;
				PasswordBox passwordBox = window.FindName("ApiKeyBox") as PasswordBox;
				TextBlock keyLabel = window.FindName("KeyLabel") as TextBlock;
				Button saveBtn = window.FindName("SaveBtn") as Button;
				Button testBtn = window.FindName("TestBtn") as Button;
				if (textBox != null && textBox2 != null && passwordBox != null)
				{
					LlmProfileController llmProfileController = new LlmProfileController(window, textBox, textBox2, passwordBox, keyLabel, saveBtn, testBtn);
					Controllers.Add(window, llmProfileController);
					llmProfileController.InitializeUi();
				}
			}
		}
		catch
		{
		}
	}
}
