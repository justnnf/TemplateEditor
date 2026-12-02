using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace TemplateEditor;

internal sealed class FindAssetFieldRow
{
	public string Label { get; set; }
	public string FieldName { get; set; }
	public bool Contains { get; set; }
}

internal sealed class FindAssetOptionsPage : TemplateOptionsPage
{
	private string _location;
	private string _mapPosition;

	public ObservableCollection<FindAssetFieldRow> Fields { get; } = new();

	public string Location
	{
		get => _location;
		set { if (SetProperty(ref _location, value, () => Location)) MarkChanged(); }
	}

	public string MapPosition
	{
		get => _mapPosition;
		set { if (SetProperty(ref _mapPosition, value, () => MapPosition)) MarkChanged(); }
	}

	protected override void LoadDraft()
	{
		Location = Draft.FloatFindAssetInMap ? "Map" : "Ribbon";
		MapPosition = Draft.FindAssetMapPosition;
		Fields.Clear();
		foreach (AssetSearchField field in Draft.FindAssetFields)
			Fields.Add(new FindAssetFieldRow { Label = field.Label, FieldName = field.FieldName, Contains = field.Contains });
	}

	protected override bool HasChanges() =>
		Location != (Original.FloatFindAssetInMap ? "Map" : "Ribbon") ||
		MapPosition != Original.FindAssetMapPosition ||
		Fields.Count != Original.FindAssetFields.Count ||
		Fields.Where((field, index) =>
			field.Label != Original.FindAssetFields[index].Label ||
			field.FieldName != Original.FindAssetFields[index].FieldName ||
			field.Contains != Original.FindAssetFields[index].Contains).Any();

	public void AddField()
	{
		Fields.Add(new FindAssetFieldRow());
		MarkChanged();
	}

	public void RemoveField(FindAssetFieldRow row)
	{
		Fields.Remove(row);
		MarkChanged();
	}

	protected override void ValidateDraft()
	{
		if (Fields.Count == 0) { SetValidation("Add at least one search field."); return; }
		if (Fields.Any(field => string.IsNullOrWhiteSpace(field.Label) || string.IsNullOrWhiteSpace(field.FieldName)))
		{ SetValidation("Each search field needs a display label and field name."); return; }
		if (Fields.GroupBy(field => field.FieldName.Trim(), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
		{ SetValidation("Each field name can be listed only once."); return; }
		SetValidation(null);
	}

	protected override void ApplyDraft(TemplateEditorSettings current)
	{
		current.FloatFindAssetInMap = Location == "Map";
		current.FindAssetMapPosition = MapPosition;
		current.FindAssetFields = Fields.Select(field => new AssetSearchField(field.Label.Trim(), field.FieldName.Trim(), field.Contains)).ToList();
	}
}

public partial class FindAssetOptionsView : UserControl
{
	public FindAssetOptionsView()
	{
		InitializeComponent();
		AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => Changed()));
		AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => Changed()));
		AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => Changed()));
	}

	private void Changed() => Dispatcher.BeginInvoke(DispatcherPriority.DataBind,
		new Action(() => (DataContext as FindAssetOptionsPage)?.MarkChanged()));
	private void AddField(object sender, RoutedEventArgs e) => (DataContext as FindAssetOptionsPage)?.AddField();
	private void RemoveField(object sender, RoutedEventArgs e)
	{
		if (DataContext is FindAssetOptionsPage page && (sender as FrameworkElement)?.DataContext is FindAssetFieldRow row)
			page.RemoveField(row);
	}
}
