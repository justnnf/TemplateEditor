using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;

namespace TemplateEditor;

internal sealed class AssetSearchInputControl : CustomControl
{
	protected override FrameworkElement OnCreateContent()
	{
		try
		{
			var search = new AssetSearchInputView();
			AssetSearchMapPanel.TrackLocation(search, floating =>
			{
				search.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
				if (floating)
					search.ResetSearch();
				else
					search.RefreshFields();
			});
			return search;
		}
		catch (Exception exception)
		{
			LogService.LogException("Could not create the ribbon search input.", exception);
			return new TextBlock { Text = "Search unavailable; see Template Editor log.", TextWrapping = TextWrapping.Wrap, Width = 230 };
		}
	}
}

internal sealed class AssetSearchInputView : UserControl
{
	private readonly System.Windows.Controls.ComboBox _field;
	private readonly TextBox _value;
	private readonly Action<IReadOnlyList<AssetSearchResultCard>> _showResults;
	private bool _searching;
	private int _searchVersion;
	private string _lastSearchKey;
	private DateTime _lastSearchStarted;
	private CancellationTokenSource _searchCancellation;

	public AssetSearchInputView(Action<IReadOnlyList<AssetSearchResultCard>> showResults = null)
	{
		_showResults = showResults ?? AssetSearchResultsControl.SetCards;
		const double width = 230;
		StackPanel layout = new StackPanel { Width = width, Height = 66, Margin = new Thickness(0, 0, 6, 0) };
		_field = new System.Windows.Controls.ComboBox
		{
			Height = 28,
			Margin = new Thickness(0, 2, 0, 5),
			ToolTip = "Search by field"
		};
		AutomationProperties.SetName(_field, "Asset ID field");
		_field.DisplayMemberPath = nameof(AssetSearchField.Label);
		TextSearch.SetTextPath(_field, nameof(AssetSearchField.Label));
		layout.Children.Add(_field);

		var searchBar = new Grid { Height = 29 };
		_value = new TextBox
		{
			Padding = new Thickness(4, 0, 30, 0),
			VerticalContentAlignment = VerticalAlignment.Center,
			ToolTip = "Enter a value and press Enter to search."
		};
		AutomationProperties.SetName(_value, "Asset ID to find");
		_value.KeyDown += (_, e) =>
		{
			if (e.Key == Key.Return)
			{
				e.Handled = true;
				StartSearch();
			}
			else if (e.Key == Key.Escape)
			{
				e.Handled = true;
				ResetSearch();
			}
		};
		searchBar.Children.Add(_value);

		var magnifier = Geometry.Parse("M 10,6 A 4,4 0 1 0 2,6 A 4,4 0 1 0 10,6 M 9,9 L 14,14");
		var cross = Geometry.Parse("M 3,3 L 13,13 M 13,3 L 3,13");
		var icon = new System.Windows.Shapes.Path
		{
			Width = 13,
			Height = 13,
			Stretch = Stretch.Uniform,
			StrokeThickness = 1.4
		};
		icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Esri_TextControlBrush");
		var action = new System.Windows.Controls.Button
		{
			Content = icon,
			Width = 26,
			Height = 25,
			MinWidth = 0,
			MinHeight = 0,
			Padding = new Thickness(0),
			Margin = new Thickness(0, 0, 2, 0),
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center
		};
		action.SetResourceReference(StyleProperty, "Esri_ButtonBorderless");
		action.Click += (_, _) =>
		{
			if (_value.Text.Length > 0)
			{
				ResetSearch();
			}
			_value.Focus();
		};
		_value.TextChanged += (_, _) => UpdateSearchIcon();
		UpdateSearchIcon();
		searchBar.Children.Add(action);
		layout.Children.Add(searchBar);
		Content = layout;
		RefreshFields();

		void UpdateSearchIcon()
		{
			bool hasText = _value.Text.Length > 0;
			string label = hasText ? "Clear search and results" : "Enter an asset ID to search";
			icon.Data = hasText ? cross : magnifier;
			action.ToolTip = label;
			AutomationProperties.SetName(action, label);
		}
	}

	internal void ResetSearch()
	{
		_searchCancellation?.Cancel();
		_searchCancellation = null;
		_searchVersion++;
		_searching = false;
		_lastSearchKey = null;
		_lastSearchStarted = default;
		_value.Clear();
		_showResults(Array.Empty<AssetSearchResultCard>());
	}

	internal void RefreshFields()
	{
		var fields = AddinConfiguration.Settings?.FindAssetFields ?? TemplateEditorSettings.DefaultFindAssetFields();
		if (_field.ItemsSource is IEnumerable<AssetSearchField> current && current.SequenceEqual(fields))
			return;

		string previous = (_field.SelectedItem as AssetSearchField)?.FieldName;
		ResetSearch();
		_field.ItemsSource = fields;
		_field.SelectedItem = fields.FirstOrDefault(field => string.Equals(field.FieldName, previous, StringComparison.OrdinalIgnoreCase))
			?? fields.FirstOrDefault();
	}


	internal void FocusSearch() => _value.Focus();

	private void ShowStatus(string title, string detail)
		=> _showResults(new[] { new AssetSearchResultCard(title, detail) });

	private void StartSearch() => TaskObservationService.Forget(SearchAsync(), "Asset search failed.");

	private async Task SearchAsync()
	{
		string value = _value.Text.Trim();
		if (_field.SelectedItem is not AssetSearchField field)
			return;
		string searchKey = field.FieldName + "\n" + value;
		if ((_searching && searchKey == _lastSearchKey) || string.IsNullOrEmpty(value) ||
			(searchKey == _lastSearchKey && DateTime.UtcNow - _lastSearchStarted < TimeSpan.FromMilliseconds(500)))
		{
			return;
		}

		_searchCancellation?.Cancel();
		var cancellation = new CancellationTokenSource();
		_searchCancellation = cancellation;
		_searching = true;
		int searchVersion = ++_searchVersion;
		_lastSearchKey = searchKey;
		_lastSearchStarted = DateTime.UtcNow;
		ShowStatus("Searching", "Checking live layers and tables...");
		try
		{
			AssetSearchResult result = await AssetSearchService.SearchAsync(field.FieldName, value, field.Contains,
				cancellation.Token);
			if (searchVersion != _searchVersion)
			{
				return;
			}
			_showResults(result.MatchCount == 0
				? new[] { new AssetSearchResultCard("No matches", "Try another ID or field.") }
				: result.Matches.Select(match => new AssetSearchResultCard(match)).ToArray());
			string message = result.MatchCount == 0
				? "No matches found in the current map."
				: $"Found {result.MatchCount} match(es).";
			if (result.LimitReached)
			{
				message += " Limited to 100 matches; use a more specific value.";
			}
			if (result.FailedTables > 0)
			{
				message += $" {result.FailedTables} layer(s) or table(s) failed; see the Template Editor log.";
			}
			DialogService.ShowToast(message, "Find Asset", result.FailedTables > 0 ? FeedbackSeverity.Warning
				: result.MatchCount == 0 ? FeedbackSeverity.Info : FeedbackSeverity.Success);
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			// Clearing or replacing a search needs no error notification.
		}
		catch (Exception ex)
		{
			if (searchVersion != _searchVersion)
			{
				return;
			}
			LogService.LogException("Asset search failed.", ex);
			ShowStatus("Search failed", "See the Template Editor log.");
			DialogService.ShowToast("Search failed; see the Template Editor log.", "Find Asset", FeedbackSeverity.Error);
		}
		finally
		{
			if (searchVersion == _searchVersion)
			{
				_searching = false;
				_searchCancellation = null;
			}
			cancellation.Dispose();
		}
	}
}

internal sealed class AssetSearchResultsControl : CustomControl
{
	private static AssetSearchResultsControl _current;
	private static IReadOnlyList<AssetSearchResultCard> _cards = Array.Empty<AssetSearchResultCard>();
	private AssetSearchResultsView _view;

	public AssetSearchResultsControl()
	{
		_current = this;
	}

	protected override FrameworkElement OnCreateContent()
	{
		_view = new AssetSearchResultsView();
		AssetSearchMapPanel.TrackLocation(_view, floating =>
			_view.Visibility = floating ? Visibility.Collapsed : Visibility.Visible);
		Refresh();
		return _view;
	}

	internal static void SetCards(IReadOnlyList<AssetSearchResultCard> cards)
	{
		_cards = cards;
		_current?.Refresh();
	}

	private void Refresh()
	{
		_view?.Show(_cards);
		Caption = _cards.Count == 0 || _cards[0].Match == null ? "Results" : $"Results ({_cards.Count})";
	}
}

internal sealed class AssetSearchResultsView : UserControl
{
	private readonly StackPanel _cards = new StackPanel();

	public AssetSearchResultsView(bool floating = false)
	{
		ScrollViewer scroll = new ScrollViewer
		{
			Content = _cards,
			Height = 66,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto
		};
		Border frame = new Border
		{
			Width = 280,
			Height = 68,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(0),
			Child = scroll
		};
		if (!floating)
			frame.SetResourceReference(Border.BackgroundProperty, "Esri_ControlBackgroundBrush");
		frame.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush");
		Content = frame;
	}

	internal void Show(IEnumerable<AssetSearchResultCard> cards)
	{
		_cards.Children.Clear();
		foreach (AssetSearchResultCard card in cards)
		{
			Grid row = new Grid { Height = 21 };
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			TextBlock title = new TextBlock
			{
				Text = card.Title,
				FontSize = 11,
				TextTrimming = TextTrimming.CharacterEllipsis,
				VerticalAlignment = VerticalAlignment.Center,
				Margin = new Thickness(7, 0, 3, 0)
			};
			title.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextControlBrush");
			row.Children.Add(title);
			if (card.Match != null)
			{
				StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, 0) };
				actions.Children.Add(ActionButton(card, "Add to selection", AssetSearchService.ResultAction.AddToSelection));
				if (card.Match.IsSpatial)
				{
					actions.Children.Add(ActionButton(card, "Zoom to", AssetSearchService.ResultAction.ZoomTo));
					actions.Children.Add(ActionButton(card, "Pan to", AssetSearchService.ResultAction.PanTo));
				}
				Grid.SetColumn(actions, 1);
				row.Children.Add(actions);
			}
			Border tile = new Border
			{
				BorderThickness = new Thickness(0, 0, 0, 1),
				CornerRadius = new CornerRadius(0),
				ToolTip = string.IsNullOrEmpty(card.Detail) ? card.Title : card.Title + " · " + card.Detail,
				Child = row
			};
			tile.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush");
			_cards.Children.Add(tile);
		}
	}

	private static System.Windows.Controls.Button ActionButton(
		AssetSearchResultCard card, string tooltip, AssetSearchService.ResultAction action)
	{
		string icon = action switch
		{
			AssetSearchService.ResultAction.AddToSelection => "SelectionMethodAdd16",
			AssetSearchService.ResultAction.ZoomTo => "SelectionZoomToSelected16",
			AssetSearchService.ResultAction.PanTo => "SelectionPanToSelected16",
			_ => throw new ArgumentOutOfRangeException(nameof(action))
		};
		var image = new Image { Width = 16, Height = 16 };
		image.SetResourceReference(Image.SourceProperty, icon);
		if (FrameworkApplication.ApplicationTheme == ApplicationTheme.Dark && !SystemParameters.HighContrast)
		{
			image.Effect = new DropShadowEffect
			{
				Color = Colors.White,
				ShadowDepth = 0,
				BlurRadius = 3,
				Opacity = 0.6
			};
		}
		System.Windows.Controls.Button button = new System.Windows.Controls.Button
		{
			Width = 24,
			Height = 20,
			MinWidth = 0,
			MinHeight = 0,
			HorizontalContentAlignment = HorizontalAlignment.Center,
			VerticalContentAlignment = VerticalAlignment.Center,
			Padding = new Thickness(0),
			Background = Brushes.Transparent,
			BorderThickness = new Thickness(0),
			Content = image,
			ToolTip = tooltip,
			Cursor = Cursors.Hand
		};
		var surface = new FrameworkElementFactory(typeof(Border));
		surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
		var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
		presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
		presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
		surface.AppendChild(presenter);
		var template = new ControlTemplate(typeof(System.Windows.Controls.Button)) { VisualTree = surface };
		surface.Name = "IconSurface";
		var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
		hover.Setters.Add(new Setter(Border.BackgroundProperty,
			new DynamicResourceExtension("Esri_BackgroundHoverSelectedBrush"), "IconSurface"));
		template.Triggers.Add(hover);
		button.Template = template;
		AutomationProperties.SetName(button, $"{tooltip} {card.Title}");
		button.Click += (_, e) =>
		{
			e.Handled = true;
			card.Run(action);
		};
		return button;
	}
}

public sealed class AssetSearchResultCard
{
	internal AssetSearchMatch Match { get; }
	public string Title { get; }
	public string Detail { get; }

	internal AssetSearchResultCard(string title, string detail)
	{
		Title = title;
		Detail = detail;
	}

	internal AssetSearchResultCard(AssetSearchMatch match)
	{
		Match = match;
		Title = match.Source + " - " + match.Value;
		Detail = $"{(match.IsSpatial ? "Feature" : "Table row")} · Object ID {match.ObjectID}";
	}

	internal void Run(AssetSearchService.ResultAction action)
	{
		if (Match != null)
		{
			TaskObservationService.Forget(RunAsync(action), "Asset search result action failed.");
		}
	}

	private async Task RunAsync(AssetSearchService.ResultAction action)
	{
		try
		{
			await AssetSearchService.ApplyResultAsync(Match, action);
			if (action == AssetSearchService.ResultAction.AddToSelection)
			{
				DialogService.ShowToast("Added result to the current selection.", "Find Asset", FeedbackSeverity.Success);
			}
		}
		catch (Exception ex)
		{
			LogService.LogException("Asset search result action failed.", ex);
			DialogService.ShowToast(ex.Message, "Find Asset", FeedbackSeverity.Error);
		}
	}
}
