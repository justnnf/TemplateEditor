using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed partial class TemplateCategoryWindow : ProWindow
{
	private readonly TemplateCategoryViewModel _model;
	private readonly Func<TemplateCategoryViewModel, Window, Task<bool>> _apply;
	private bool _busy, _accepted;
	public TemplateCategoryWindow(Window owner, TemplateCategoryViewModel model, Func<TemplateCategoryViewModel, Window, Task<bool>> apply)
	{
		InitializeComponent(); Owner = owner; DataContext = _model = model; _apply = apply;
		AdministrationWindowPlacement.Attach(this, owner, Width, Height);
		SizeChanged += (_, _) => Reflow(); Loaded += (_, _) => Reflow();
	}
	private void Reflow()
	{
		double height = ActualHeight > 0 ? ActualHeight : Height;
		FilterScroll.MaxHeight = height < 450 ? 56 : height < 580 ? 110 : 170;
		StatusScroll.MaxHeight = height < 450 ? 30 : 66;
	}
	private void SelectVisible(object sender, RoutedEventArgs args) => _model.SelectVisible();
	private void ClearSelection(object sender, RoutedEventArgs args) => _model.ClearSelection();
	private void SelectCategory(object sender, RoutedEventArgs args) { try { _model.SelectWholeCategory(); } catch (Exception exception) { Status.Text = exception.Message; } }
	private async void Review(object sender, RoutedEventArgs args)
	{
		if (_busy) return; _busy = true; Status.Text = "Preparing changes and validation…"; IsEnabled = false;
		try { if (await _apply(_model, this)) { _accepted = true; DialogResult = true; } else Status.Text = "Review cancelled. No changes were saved."; }
		catch (Exception exception) { Status.Text = exception.Message; }
		finally { _busy = false; IsEnabled = true; }
	}
	private void OnClosing(object sender, CancelEventArgs args) { if (_busy && !_accepted) args.Cancel = true; }
}
