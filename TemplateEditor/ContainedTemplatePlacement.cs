using System.Collections.Generic;
using System.Linq;

namespace TemplateEditor;

internal sealed record ContainedTemplatePlacement(
	SimpleTemplateReference Root,
	IReadOnlyList<SimpleTemplateReference> Parts,
	IReadOnlyList<AssociationObject> Associations,
	(double X, double Y) Origin)
{
	internal static ContainedTemplatePlacement Create(GroupTemplate group, SimpleTemplateReference root)
	{
		if (root == null || group?.Associations == null || group.SimpleTemplates == null) return null;
		var parts = group.SimpleTemplates.Where(part => part != null).ToArray();
		var children = DisplayTemplateChild.ContainmentParents(parts.Select(part => part.FeatureId), group.Associations)
			.ToLookup(pair => pair.Value, pair => pair.Key);
		var ids = new HashSet<int> { root.FeatureId };
		var queue = new Queue<int>();
		queue.Enqueue(root.FeatureId);
		while (queue.TryDequeue(out int parent))
			foreach (int child in children[parent])
				if (ids.Add(child)) queue.Enqueue(child);
		if (ids.Count == 1) return null;

		return new(root, parts.Where(part => ids.Contains(part.FeatureId)).ToArray(),
			group.Associations.Where(link => link != null && ids.Contains(link.FromFeatureId) && ids.Contains(link.ToFeatureId)).ToArray(),
			GetOrigin(root));
	}

	private static (double X, double Y) GetOrigin(SimpleTemplateReference root)
	{
		if (root.Location?.Count >= 2) return (root.Location[0], root.Location[1]);
		var vertices = (root.Line ?? root.Polygon)?.Where(point => point?.Count >= 2).ToArray();
		if (vertices == null || vertices.Length == 0) return default;
		return ((vertices.Min(point => point[0]) + vertices.Max(point => point[0])) / 2,
			(vertices.Min(point => point[1]) + vertices.Max(point => point[1])) / 2);
	}
}
