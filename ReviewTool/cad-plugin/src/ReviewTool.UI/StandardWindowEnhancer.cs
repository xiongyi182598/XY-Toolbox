using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ReviewTool.UI;

public static class StandardWindowEnhancer
{
	private static readonly Regex StdCodeRegex = new Regex("(?:GB/?T?|JGJ/?T?|CJJ/?T?|CECS|DB\\d+/?T?)\\s*[-－]?\\s*\\d{3,6}(?:[-－]\\d{2,4})?", RegexOptions.IgnoreCase);

	private static readonly Regex ClauseNumRegex = new Regex("第\\s*\\d+(?:\\.\\d+)*\\s*[条章节]");

	public static void Enhance(object windowObj)
	{
		try
		{
			if (!(windowObj is Window window))
			{
				return;
			}
			string stdCode = ExtractStdCode(window);
			string clauseHint = ExtractClauseHint(window);
			StandardWindowController @object = new StandardWindowController(stdCode, clauseHint);
			TextBlock textBlock = window.FindName("ClauseText") as TextBlock;
			TextBlock textBlock2 = window.FindName("ContextText") as TextBlock;
			TextBlock textBlock3 = window.FindName("RelatedText") as TextBlock;
			string text = ((textBlock != null) ? (textBlock.Text ?? string.Empty) : string.Empty);
			string text2 = ((textBlock2 != null) ? (textBlock2.Text ?? string.Empty) : string.Empty);
			string text3 = ((textBlock3 != null) ? (textBlock3.Text ?? string.Empty) : string.Empty);
			string text4 = StandardClauseLibrary.Lookup(stdCode, text + " " + text2 + " " + text3);
			if (textBlock != null && !string.IsNullOrEmpty(text4))
			{
				string text5 = (string.IsNullOrWhiteSpace(text) ? text4 : (text4 + "\n\n【当前问题摘要】\n" + text));
				ReplaceTextBlockWithSelectableTextBox(textBlock, text5);
			}
			else if (textBlock != null)
			{
				ReplaceTextBlockWithSelectableTextBox(textBlock, text);
			}
			if (textBlock3 != null && !string.IsNullOrEmpty(textBlock3.Text))
			{
				string text6 = textBlock3.Text.Trim();
				if (text6.StartsWith("[") && text6.EndsWith("]"))
				{
					text6 = text6.Substring(1, text6.Length - 2);
					string[] array = text6.Split(new string[1] { "'," }, StringSplitOptions.RemoveEmptyEntries);
					for (int i = 0; i < array.Length; i++)
					{
						array[i] = "• " + array[i].Trim().Trim('\'').Trim('"')
							.Trim();
					}
					textBlock3.Text = string.Join("\n", array);
				}
			}
		}
		catch
		{
		}
	}

	private static string ExtractClauseHint(Window win)
	{
		if (win.FindName("ClauseText") is TextBlock textBlock && !string.IsNullOrEmpty(textBlock.Text))
		{
			Match match = ClauseNumRegex.Match(textBlock.Text);
			if (match.Success)
			{
				return match.Value.Replace(" ", "");
			}
		}
		if (win.FindName("ContextText") is TextBlock textBlock2 && !string.IsNullOrEmpty(textBlock2.Text))
		{
			Match match2 = ClauseNumRegex.Match(textBlock2.Text);
			if (match2.Success)
			{
				return match2.Value.Replace(" ", "");
			}
		}
		return string.Empty;
	}

	private static string ExtractStdCode(Window win)
	{
		string text = FindStdCodeRecursive(win.Content as DependencyObject);
		if (!string.IsNullOrEmpty(text))
		{
			return text;
		}
		return "GB 50222-2017";
	}

	private static string FindStdCodeRecursive(DependencyObject root)
	{
		if (root == null)
		{
			return string.Empty;
		}
		if (root is TextBlock textBlock && !string.IsNullOrEmpty(textBlock.Text))
		{
			Match match = StdCodeRegex.Match(textBlock.Text);
			if (match.Success)
			{
				return match.Value.Trim();
			}
		}
		int childrenCount = VisualTreeHelper.GetChildrenCount(root);
		if (childrenCount > 0)
		{
			for (int i = 0; i < childrenCount; i++)
			{
				string text = FindStdCodeRecursive(VisualTreeHelper.GetChild(root, i));
				if (!string.IsNullOrEmpty(text))
				{
					return text;
				}
			}
		}
		else
		{
			foreach (object child in LogicalTreeHelper.GetChildren(root))
			{
				if (child is DependencyObject root2)
				{
					string text2 = FindStdCodeRecursive(root2);
					if (!string.IsNullOrEmpty(text2))
					{
						return text2;
					}
				}
			}
		}
		return string.Empty;
	}

	private static void ReplaceTextBlockWithSelectableTextBox(TextBlock tb, string text)
	{
		if (tb == null)
		{
			return;
		}
		if (!(tb.Parent is Panel panel))
		{
			tb.Text = text;
			return;
		}
		int num = panel.Children.IndexOf(tb);
		if (num < 0)
		{
			tb.Text = text;
			return;
		}
		TextBox textBox = new TextBox();
		textBox.Text = text ?? string.Empty;
		textBox.IsReadOnly = true;
		textBox.TextWrapping = TextWrapping.Wrap;
		textBox.BorderThickness = new Thickness(0.0);
		textBox.Background = Brushes.Transparent;
		textBox.Foreground = tb.Foreground;
		textBox.FontSize = tb.FontSize;
		textBox.FontFamily = tb.FontFamily;
		textBox.Margin = tb.Margin;
		textBox.Padding = new Thickness(0.0);
		textBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
		textBox.MaxHeight = 280.0;
		panel.Children.RemoveAt(num);
		panel.Children.Insert(num, textBox);
	}

	private static Button CloneButtonStyle(Button template, string content, string tooltip)
	{
		return new Button
		{
			Content = content,
			ToolTip = tooltip,
			Height = template.Height,
			Padding = template.Padding,
			Margin = template.Margin,
			Background = template.Background,
			Foreground = template.Foreground,
			BorderThickness = template.BorderThickness,
			BorderBrush = template.BorderBrush
		};
	}
}
