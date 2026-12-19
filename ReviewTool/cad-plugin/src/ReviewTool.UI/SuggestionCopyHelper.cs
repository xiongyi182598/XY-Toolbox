using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ReviewTool.UI;

public static class SuggestionCopyHelper
{
	private static readonly ConditionalWeakTable<ListBox, SuggestionCopyWatcher> AttachedLists = new ConditionalWeakTable<ListBox, SuggestionCopyWatcher>();

	private static readonly ConditionalWeakTable<DependencyObject, object> ProcessedContainers = new ConditionalWeakTable<DependencyObject, object>();

	public static void Attach(object panelObj)
	{
		try
		{
			LlmProfileEnhancer.AttachModelBadge(panelObj);
			ReviewMarkHelper.AttachButtons(panelObj);
			if (!(panelObj is FrameworkElement frameworkElement))
			{
				return;
			}
			ListBox listBox = frameworkElement.FindName("IssueList") as ListBox;
			if (listBox == null)
			{
				FieldInfo field = frameworkElement.GetType().GetField("IssueList", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (field != null)
				{
					listBox = field.GetValue(frameworkElement) as ListBox;
				}
			}
			if (listBox != null)
			{
				if (!AttachedLists.TryGetValue(listBox, out var _))
				{
					SuggestionCopyWatcher suggestionCopyWatcher = new SuggestionCopyWatcher(listBox);
					AttachedLists.Add(listBox, suggestionCopyWatcher);
					listBox.Loaded += suggestionCopyWatcher.OnListLoaded;
					listBox.LayoutUpdated += suggestionCopyWatcher.OnLayoutUpdated;
					listBox.ItemContainerGenerator.StatusChanged += suggestionCopyWatcher.OnGeneratorStatusChanged;
					listBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(suggestionCopyWatcher.OnScrollChanged));
				}
				ScheduleScan(listBox);
			}
		}
		catch
		{
		}
	}

	internal static void ScheduleScan(ListBox listBox)
	{
		listBox?.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action<ListBox>(ScanVisibleItems), listBox);
	}

	internal static void ScanVisibleItems(ListBox listBox)
	{
		try
		{
			if (listBox == null || listBox.Items.Count == 0)
			{
				return;
			}
			int count = listBox.Items.Count;
			for (int i = 0; i < count; i++)
			{
				DependencyObject dependencyObject = listBox.ItemContainerGenerator.ContainerFromIndex(i);
				if (dependencyObject != null && !ProcessedContainers.TryGetValue(dependencyObject, out var _) && ConvertSuggestionTextBlocks(dependencyObject))
				{
					ProcessedContainers.Add(dependencyObject, new object());
				}
			}
		}
		catch
		{
		}
	}

	private static bool ConvertSuggestionTextBlocks(DependencyObject root)
	{
		if (root == null)
		{
			return false;
		}
		if (VisualTreeHelper.GetChildrenCount(root) == 0)
		{
			return false;
		}
		List<TextBlock> list = new List<TextBlock>();
		CollectTargetTextBlocks(root, list);
		if (list.Count == 0)
		{
			return false;
		}
		bool result = false;
		foreach (TextBlock item in list)
		{
			if (ProcessedContainers.TryGetValue(item, out var _))
			{
				result = true;
				continue;
			}
			ProcessedContainers.Add(item, new object());
			if (ReplaceTextBlockWithSelectableTextBox(item))
			{
				result = true;
			}
		}
		return result;
	}

	private static void CollectTargetTextBlocks(DependencyObject parent, List<TextBlock> results)
	{
		int childrenCount = VisualTreeHelper.GetChildrenCount(parent);
		for (int i = 0; i < childrenCount; i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(parent, i);
			if (child is TextBlock textBlock && IsSuggestionTextBlock(textBlock))
			{
				results.Add(textBlock);
			}
			else
			{
				CollectTargetTextBlocks(child, results);
			}
		}
	}

	private static bool IsSuggestionTextBlock(TextBlock tb)
	{
		BindingExpression bindingExpression = BindingOperations.GetBindingExpression(tb, TextBlock.TextProperty);
		if (bindingExpression != null && bindingExpression.ParentBinding != null && bindingExpression.ParentBinding.Path != null && string.Equals(bindingExpression.ParentBinding.Path.Path, "ExtraInfo", StringComparison.Ordinal))
		{
			return true;
		}
		string text = tb.Text;
		if (!string.IsNullOrEmpty(text) && text.StartsWith("整改建议", StringComparison.Ordinal))
		{
			return true;
		}
		return false;
	}

	private static bool ReplaceTextBlockWithSelectableTextBox(TextBlock tb)
	{
		if (!(VisualTreeHelper.GetParent(tb) is Panel panel))
		{
			return false;
		}
		int num = panel.Children.IndexOf(tb);
		if (num < 0)
		{
			return false;
		}
		TextBox textBox = new TextBox();
		textBox.IsReadOnly = true;
		textBox.IsReadOnlyCaretVisible = true;
		textBox.IsTabStop = false;
		textBox.BorderThickness = new Thickness(0.0);
		textBox.Background = Brushes.Transparent;
		textBox.Padding = new Thickness(0.0);
		textBox.Margin = tb.Margin;
		textBox.FontFamily = tb.FontFamily;
		textBox.FontSize = tb.FontSize;
		textBox.FontStyle = tb.FontStyle;
		textBox.FontWeight = tb.FontWeight;
		textBox.Foreground = tb.Foreground;
		textBox.TextWrapping = tb.TextWrapping;
		textBox.TextAlignment = tb.TextAlignment;
		textBox.HorizontalAlignment = tb.HorizontalAlignment;
		textBox.VerticalAlignment = tb.VerticalAlignment;
		textBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
		textBox.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
		textBox.AcceptsReturn = true;
		textBox.Cursor = Cursors.IBeam;
		Grid.SetRow(textBox, Grid.GetRow(tb));
		Grid.SetColumn(textBox, Grid.GetColumn(tb));
		Grid.SetRowSpan(textBox, Grid.GetRowSpan(tb));
		Grid.SetColumnSpan(textBox, Grid.GetColumnSpan(tb));
		Binding binding = BindingOperations.GetBinding(tb, TextBlock.TextProperty);
		if (binding != null)
		{
			Binding binding2 = new Binding();
			binding2.Path = binding.Path;
			binding2.Mode = BindingMode.OneWay;
			binding2.Converter = binding.Converter;
			binding2.ConverterParameter = binding.ConverterParameter;
			binding2.StringFormat = binding.StringFormat;
			binding2.FallbackValue = binding.FallbackValue;
			binding2.TargetNullValue = binding.TargetNullValue;
			textBox.SetBinding(TextBox.TextProperty, binding2);
		}
		else
		{
			textBox.Text = tb.Text;
		}
		Binding binding3 = BindingOperations.GetBinding(tb, UIElement.VisibilityProperty);
		if (binding3 != null)
		{
			Binding binding4 = new Binding();
			binding4.Path = binding3.Path;
			binding4.Mode = BindingMode.OneWay;
			binding4.Converter = binding3.Converter;
			binding4.ConverterParameter = binding3.ConverterParameter;
			binding4.FallbackValue = binding3.FallbackValue;
			binding4.TargetNullValue = binding3.TargetNullValue;
			textBox.SetBinding(UIElement.VisibilityProperty, binding4);
		}
		else
		{
			textBox.Visibility = tb.Visibility;
		}
		ContextMenu contextMenu = new ContextMenu();
		MenuItem menuItem = new MenuItem();
		menuItem.Header = "复制选中内容";
		menuItem.Command = ApplicationCommands.Copy;
		menuItem.CommandTarget = textBox;
		MenuItem menuItem2 = new MenuItem();
		menuItem2.Header = "复制整条整改建议";
		menuItem2.Tag = textBox;
		menuItem2.Click += OnCopyAllClick;
		MenuItem menuItem3 = new MenuItem();
		menuItem3.Header = "全选";
		menuItem3.Command = ApplicationCommands.SelectAll;
		menuItem3.CommandTarget = textBox;
		contextMenu.Items.Add(menuItem);
		contextMenu.Items.Add(menuItem2);
		contextMenu.Items.Add(new Separator());
		contextMenu.Items.Add(menuItem3);
		textBox.ContextMenu = contextMenu;
		panel.Children.RemoveAt(num);
		panel.Children.Insert(num, textBox);
		return true;
	}

	private static void OnCopyAllClick(object sender, RoutedEventArgs e)
	{
		try
		{
			TextBox textBox = ((sender is MenuItem menuItem) ? (menuItem.Tag as TextBox) : null);
			if (textBox != null && !string.IsNullOrEmpty(textBox.Text))
			{
				Clipboard.SetText(textBox.Text);
			}
		}
		catch
		{
		}
	}
}
