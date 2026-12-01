using System.Collections.Generic;
using System.Linq;
using ArcGIS.Core.Data.UtilityNetwork;

namespace TemplateEditor;

internal sealed class PlacementEnhancementResult
{
	private readonly Dictionary<AssociationType, int> _associations = new();

	public int SplitCount { get; private set; }

	public int NonSpatialRowCount { get; private set; }

	public bool HasFailures { get; private set; }

	public int AssociationCount => _associations.Values.Sum();

	public IReadOnlyDictionary<AssociationType, int> Associations => _associations;

	public void RecordSplit() => SplitCount++;

	public void RecordNonSpatialRow() => NonSpatialRowCount++;

	public void RecordFailure() => HasFailures = true;

	public void RecordAssociation(AssociationType type)
	{
		_associations.TryGetValue(type, out int count);
		_associations[type] = count + 1;
	}

	public void Include(PlacementEnhancementResult other)
	{
		if (other == null) return;
		foreach (var association in other.Associations)
		{
			_associations.TryGetValue(association.Key, out int count);
			_associations[association.Key] = count + association.Value;
		}
		SplitCount += other.SplitCount;
		NonSpatialRowCount += other.NonSpatialRowCount;
		HasFailures |= other.HasFailures;
	}
}
