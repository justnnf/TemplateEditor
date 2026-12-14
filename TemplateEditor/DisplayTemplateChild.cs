using System.Linq;

namespace TemplateEditor;

public class DisplayTemplateChild
{
	public TemplatePlacementKind PlacementKind { get; set; }

	public string LibraryTemplateId { get; set; }
	public string RetirementId { get; set; }
	public string LibraryStatus { get; set; }
	public string LibraryStatusDetail { get; set; }

	public string Name { get; set; }

	public string TemplateType { get; set; }

	public string Status { get; set; } = "Active";
	public string PublicationStatus => TemplatePublicationStatus.Caption(Status);
	public string PublicationStatusDetail => TemplatePublicationStatus.Detail(Status);

	public string Description { get; set; }

	public int FeatureId { get; set; }

	public string SketchType { get; set; }

	public string ParentTemplateName { get; set; }

	public string ParentLibraryTemplateId { get; set; }

	public string SelectionKey => $"{ParentTemplateName}|{FeatureId}|{Name}";

	public bool IsSelected { get; set; }

	public string DisplayText => (FeatureId > 0 ? $"{FeatureId}. " : string.Empty) + Name;

	public string DetailText
	{
		get
		{
			return string.Join(" | ", new[] { TemplateType, SketchType, Description }
				.Where(value => !string.IsNullOrWhiteSpace(value)));
		}
	}
}
