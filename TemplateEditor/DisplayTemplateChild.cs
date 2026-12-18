using System;
using System.Collections.Generic;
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

	internal int? ContainerFeatureId { get; private set; }

	internal static void SetContainment(IReadOnlyList<DisplayTemplateChild> parts, IEnumerable<AssociationObject> associations)
	{
		var parents = ContainmentParents(parts.Select(part => part.FeatureId), associations);
		foreach (var part in parts)
			part.ContainerFeatureId = parents.TryGetValue(part.FeatureId, out int parent) ? parent : null;
	}

	internal static Dictionary<int, int> ContainmentParents(IEnumerable<int> partIds, IEnumerable<AssociationObject> associations)
	{
		var uniqueIds = partIds.GroupBy(id => id).Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet();
		var parents = (associations ?? Enumerable.Empty<AssociationObject>()).Where(link => link != null &&
			string.Equals(link.Type?.Trim(), "Containment", StringComparison.OrdinalIgnoreCase) &&
			link.FromFeatureId != link.ToFeatureId && uniqueIds.Contains(link.FromFeatureId) && uniqueIds.Contains(link.ToFeatureId))
			.Select(link => (Child: link.ToFeatureId, Parent: link.FromFeatureId)).Distinct()
			.GroupBy(link => link.Child).Where(group => group.Count() == 1)
			.ToDictionary(group => group.Key, group => group.Single().Parent);

		var validParents = new Dictionary<int, int>();
		foreach (var (child, parent) in parents)
		{
			// A chain that cannot reach a root is displayed flat so every part stays accessible.
			var visited = new HashSet<int> { child };
			int ancestor = parent;
			while (visited.Add(ancestor))
			{
				if (!parents.TryGetValue(ancestor, out ancestor))
				{
					validParents.Add(child, parent);
					break;
				}
			}
		}
		return validParents;
	}

	internal DisplayTemplate ToBrowseTemplate(DisplayTemplate group) => new()
	{
		Status = Status, LibraryTemplateId = LibraryTemplateId, LibraryStatus = LibraryStatus,
		LibraryStatusDetail = LibraryStatusDetail, RetirementId = RetirementId, PlacementKind = PlacementKind,
		Name = Name, TemplateType = TemplateType, Description = Description, IsGroupChild = true,
		ParentTemplateName = group.Name, ParentLibraryTemplateId = group.LibraryTemplateId,
		FeatureId = FeatureId, SketchType = SketchType
	};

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
