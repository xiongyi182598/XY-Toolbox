using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ReviewTool.UI;

public sealed class SuggestionCopyWatcher
{
	private readonly ListBox _listBox;

	private bool _isScanning;

	public SuggestionCopyWatcher(ListBox listBox)
	{
		_listBox = listBox;
	}

	public void OnListLoaded(object sender, RoutedEventArgs e)
	{
		ScanNow();
	}

	public void OnScrollChanged(object sender, ScrollChangedEventArgs e)
	{
		SuggestionCopyHelper.ScheduleScan(_listBox);
	}

	public void OnGeneratorStatusChanged(object sender, EventArgs e)
	{
		if (_listBox.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
		{
			SuggestionCopyHelper.ScheduleScan(_listBox);
		}
	}

	public void OnLayoutUpdated(object sender, EventArgs e)
	{
		ScanNow();
	}

	private void ScanNow()
	{
		if (_isScanning)
		{
			return;
		}
		_isScanning = true;
		try
		{
			SuggestionCopyHelper.ScanVisibleItems(_listBox);
		}
		finally
		{
			_isScanning = false;
		}
	}
}
