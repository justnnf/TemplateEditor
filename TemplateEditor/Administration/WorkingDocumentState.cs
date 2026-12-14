using System;
using System.Collections.Generic;
using System.Linq;

namespace TemplateEditor.Administration;

internal sealed class WorkingDocumentState
{
	public string DatabasePath { get; init; }
	public long CommitId { get; set; }
	public string SnapshotId { get; set; }
	public Dictionary<string, List<string>> EntryIds { get; init; } = new();
	public WorkingDocumentState Clone() => new() { DatabasePath = DatabasePath, CommitId = CommitId, SnapshotId = SnapshotId, EntryIds = EntryIds.ToDictionary(pair => pair.Key, pair => pair.Value.ToList()) };
	public void Append(string array, int count) { for (int index = 0; index < count; index++) EntryIds[array].Add(Guid.NewGuid().ToString("N")); }
}
