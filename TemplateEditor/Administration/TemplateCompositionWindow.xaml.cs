using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed partial class TemplateCompositionWindow : ProWindow
{
	private readonly TemplateCompositionViewModel _draft;
	private readonly Func<TemplateCompositionViewModel, Task<bool>> _commit;
	private bool _accepted;
	private bool _busy;
	private bool _positioning;
	private bool _switchingTab;
	private object _previousTab;
	private CancellationTokenSource _captureCancellation;
	private double _partsWidth = 280;
	public TemplateCompositionWindow(TemplateCompositionViewModel draft, Func<TemplateCompositionViewModel, Task<bool>> commit)
	{
		InitializeComponent();
		DataContext = _draft = draft;
		AdminIndicator.Status = TemplateWorkingLibrary.StatusLabel;
		Activated += (_, _) => AdminIndicator.Status = TemplateWorkingLibrary.StatusLabel;
		_commit = commit;
		if (draft.IsNameReadOnly) TemplateName.ToolTip = "Group names are retained. Rename individual simple templates in Layout & Associations.";
		if (!draft.IsEditing) DetailsTabs.SelectedItem = CaptureTab;
		_previousTab = DetailsTabs.SelectedItem;
		SourceInitialized += (_, _) => FitToMonitor(true);
		Loaded += (_, _) => { FitToMonitor(false); Reflow(); if (draft.IsEditing) AttributeGrid.Focus(); else TemplateName.Focus(); };
		SizeChanged += (_, _) => Reflow();
		DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() => FitToMonitor(false)), DispatcherPriority.Loaded);
		StateChanged += (_, _) => { if (WindowState == WindowState.Normal) Dispatcher.BeginInvoke(new Action(() => FitToMonitor(false)), DispatcherPriority.Loaded); };
		draft.Parts.CollectionChanged += (_, _) => Reflow();
		PropertyChangedEventHandler selectionChanged = (_, args) => { if (args.PropertyName == nameof(TemplateCompositionViewModel.SelectedPart) && draft.SelectedPart != null && PartsPane.IsVisible) PartsGrid.ScrollIntoView(draft.SelectedPart); };
		draft.PropertyChanged += selectionChanged;
		Closed += (_, _) => draft.PropertyChanged -= selectionChanged;
	}
	private void FitToMonitor(bool initial)
	{
		if (_positioning || WindowState != WindowState.Normal) return;
		_positioning = true;
		try
		{
			IntPtr handle = initial && Owner != null ? new WindowInteropHelper(Owner).Handle : new WindowInteropHelper(this).Handle;
			var pixels = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
			var source = PresentationSource.FromVisual(initial && Owner != null ? Owner : this);
			Matrix fromPixels = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
			Point origin = fromPixels.Transform(new Point(pixels.Left, pixels.Top));
			var size = fromPixels.Transform(new Vector(pixels.Width, pixels.Height));
			var bounds = TemplateEditorLayout.Fit(origin.X, origin.Y, size.X, size.Y, initial ? 1060 : ActualWidth > 0 ? ActualWidth : Width,
				initial ? 760 : ActualHeight > 0 ? ActualHeight : Height, initial ? null : Left, initial ? null : Top);
			MinWidth = Math.Min(420, bounds.MaxWidth); MinHeight = Math.Min(420, bounds.MaxHeight);
			MaxWidth = bounds.MaxWidth; MaxHeight = bounds.MaxHeight;
			Width = bounds.Width; Height = bounds.Height; Left = bounds.Left; Top = bounds.Top;
		}
		finally { _positioning = false; }
	}
	private void Reflow()
	{
		if (_draft == null) return;
		double width = ActualWidth > 0 ? ActualWidth : Width, height = ActualHeight > 0 ? ActualHeight : Height;
		bool sidebar = _draft.Parts.Count > 1 && width >= 900 && height >= 580;
		PartsPane.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
		var partsColumn = EditorBody.ColumnDefinitions[0];
		partsColumn.MinWidth = sidebar ? 200 : 0;
		partsColumn.MaxWidth = sidebar ? Math.Max(200, width - 420) : double.PositiveInfinity;
		partsColumn.Width = new GridLength(sidebar ? Math.Clamp(_partsWidth, 200, partsColumn.MaxWidth) : 0);
		EditorBody.ColumnDefinitions[1].Width = new GridLength(sidebar ? 8 : 0);
		PartsSplitter.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
		CompactLayoutActions.Visibility = sidebar ? Visibility.Collapsed : Visibility.Visible;
		LayoutFooterScroll.MaxHeight = height < 480 ? 60 : height < 560 ? 90 : 180;
		PartPicker.Visibility = _draft.Parts.Count > 1 && !sidebar ? Visibility.Visible : Visibility.Collapsed;
		bool stackMetadata = width < 680;
		Grid.SetColumnSpan(NamePanel, stackMetadata ? 3 : 1);
		Grid.SetColumn(CategoryPanel, stackMetadata ? 0 : 2); Grid.SetRow(CategoryPanel, stackMetadata ? 1 : 0); Grid.SetColumnSpan(CategoryPanel, stackMetadata ? 3 : 1);
		MetadataScroll.MaxHeight = height < 420 ? 42 : height < 480 ? 64 : height < 560 ? 120 : 174;
		SchemaScroll.MaxHeight = height < 560 ? 30 : 58;
		SchemaScroll.Visibility = height < 420 ? Visibility.Collapsed : Visibility.Visible;
		ValidationScroll.MaxHeight = height < 500 ? 26 : 54;
		AttributeGrid.Columns[0].Width = new DataGridLength(width < 600 ? 130 : 190);
		SaveHintText.TextWrapping = width < 680 ? TextWrapping.NoWrap : TextWrapping.Wrap;
	}
	private void PartsWidthChanged(object sender, DragCompletedEventArgs args) => _partsWidth = EditorBody.ColumnDefinitions[0].ActualWidth;
	private void PartsSplitterKeyUp(object sender, System.Windows.Input.KeyEventArgs args)
	{
		if (args.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right) Dispatcher.BeginInvoke(new Action(() => _partsWidth = EditorBody.ColumnDefinitions[0].ActualWidth), DispatcherPriority.Loaded);
	}
	private void ZoomPreviewIn(object sender, RoutedEventArgs args) { LayoutPreview.ZoomBy(1.25); LayoutPreview.Focus(); }
	private void ZoomPreviewOut(object sender, RoutedEventArgs args) { LayoutPreview.ZoomBy(0.8); LayoutPreview.Focus(); }
	private void FitPreview(object sender, RoutedEventArgs args) { LayoutPreview.FitAll(); LayoutPreview.Focus(); }
	private void FocusPreviewPart(object sender, RoutedEventArgs args) { LayoutPreview.FocusSelected(); LayoutPreview.Focus(); }
	private void AttributeSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs args)
	{
		if (args.Key != System.Windows.Input.Key.Down || !AvailableFields.HasItems) return;
		AvailableFields.Focus();
		AvailableFields.IsDropDownOpen = true;
		args.Handled = true;
	}
	private void AddAttribute(object sender, RoutedEventArgs args)
	{
		try { _draft.SelectedPart?.AddAttribute(AvailableFields.SelectedItem as TemplateFieldSchema); ValidationMessage.Text = "Field added. Set its default value before saving."; }
		catch (Exception exception) { ValidationMessage.Text = exception.Message; }
	}
	private void RemoveAttribute(object sender, RoutedEventArgs args)
	{
		try { _draft.SelectedPart?.RemoveAttribute(AttributeGrid.SelectedItem as TemplateAttributeRow); }
		catch (Exception exception) { ValidationMessage.Text = exception.Message; }
	}

	private async void SaveChanges(object sender, RoutedEventArgs args)
	{
		if (_busy) return;
		SetBusy(true);
		try
		{
			ValidationMessage.Text = _draft.IsWorkingLibrary ? "Saving a working revision to SQLite…" : "Saving template and archiving the previous config…";
			_draft.SchemaStatus = await TemplateAttributeSchemaService.LoadAsync(_draft.Parts);
			foreach (var part in _draft.Parts)
			{
				if (part.RequiresSubtypeRefresh) throw new InvalidOperationException("Open the matching map layer and reload its field definitions before saving a changed asset group.");
				part.CommitAttributeEdits();
			}
			if (await _commit(_draft)) { _accepted = true; DialogResult = true; }
			else ValidationMessage.Text = "Save cancelled. Your edits are still available.";
		}
		catch (Exception exception)
		{
			ValidationMessage.Text = exception.Message;
			LogService.LogException("Template save failed.", exception);
		}
		finally { SetBusy(false); }
	}
	private async void CaptureSelection(object sender, RoutedEventArgs args)
	{
		if (_busy) return;
		if (_draft.Parts.Count > 0 && _draft.HasEdits && DialogService.Show("Replace the captured parts, their attributes, and associations with the current map selection?", "Capture Template", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
		SetBusy(true);
		_captureCancellation = new CancellationTokenSource();
		try
		{
			ValidationMessage.Text = "Reading selected features and associations… Use Cancel to stop capture.";
			var capture = await TemplateSelectionCaptureService.CaptureAsync(_draft.CaptureFieldNames, _draft.IncludeAssociations, _draft.IncludeAssociations && _draft.IncludeContained, _captureCancellation.Token, _draft.IsFreeDraw);
			_draft.ReplaceCapture(capture);
			_draft.SchemaStatus = await TemplateAttributeSchemaService.LoadAsync(_draft.Parts);
			DetailsTabs.SelectedItem = DefaultsTab;
			Reflow();
			ValidationMessage.Text = "Selection captured. Review the layout and attributes, then Save Template.";
		}
		catch (OperationCanceledException) { ValidationMessage.Text = "Capture cancelled. Previous edits were retained."; }
		catch (Exception exception) { ValidationMessage.Text = exception.Message; LogService.LogException("Template capture failed.", exception); }
		finally { _captureCancellation.Dispose(); _captureCancellation = null; SetBusy(false); }
	}
	private void SetBusy(bool busy)
	{
		_busy = busy;
		EditorFields.IsEnabled = EditorBody.IsEnabled = SaveButton.IsEnabled = !busy;
	}
	private async void DomainSelectionChanged(object sender, SelectionChangedEventArgs args)
	{
		if (_busy || _draft == null || (sender as FrameworkElement)?.DataContext is not TemplateAttributeRow { IsSubtype: true, HasChanges: true } || _draft.SelectedPart == null) return;
		SetBusy(true);
		try { _draft.SchemaStatus = await TemplateAttributeSchemaService.LoadAsync(new[] { _draft.SelectedPart }); }
		catch (Exception exception) { ValidationMessage.Text = exception.Message; }
		finally { SetBusy(false); }
	}
	private async void DetailsTabChanged(object sender, SelectionChangedEventArgs args)
	{
		if (_draft == null || _switchingTab || !ReferenceEquals(args.OriginalSource, DetailsTabs)) return;
		object next = DetailsTabs.SelectedItem;
		try
		{
			_draft.SelectedPart?.CommitAttributeEdits();
			if (ReferenceEquals(_previousTab, JsonTab) && _draft.SelectedPart != null)
			{
				using var parsed = System.Text.Json.JsonDocument.Parse(_draft.SelectedPart.DefaultsJson ?? "{}");
				if (parsed.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) throw new FormatException("Default attributes must be a JSON object.");
				SetBusy(true);
				_draft.SchemaStatus = await TemplateAttributeSchemaService.LoadAsync(new[] { _draft.SelectedPart });
			}
			_previousTab = next;
		}
		catch (Exception exception)
		{
			ValidationMessage.Text = exception.Message;
			_switchingTab = true;
			DetailsTabs.SelectedItem = _previousTab ?? DefaultsTab;
			_switchingTab = false;
		}
		finally { SetBusy(false); }
	}
	private void OnClosing(object sender, CancelEventArgs args)
	{
		if (_busy && !_accepted) { _captureCancellation?.Cancel(); args.Cancel = true; return; }
		if (!_accepted && _draft.HasEdits && DialogService.Show("Discard the unsaved template edits? The config has not been changed.", "Template Editor", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
			args.Cancel = true;
	}
}
