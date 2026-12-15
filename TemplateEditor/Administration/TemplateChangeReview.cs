using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal sealed record TemplateValueChange(string Action, string Field, string Before, string After);

internal static class TemplateChangeReview
{
	public static IReadOnlyList<TemplateValueChange> Compare(TemplateConfigDocument original, TemplateConfigDocument proposed,
		IReadOnlyDictionary<string, int[]> originalArrayIndices = null)
	{
		JsonNode Parse(TemplateConfigDocument document)
		{
			byte[] bytes = document.GetUtf8();
			return JsonNode.Parse(bytes.AsSpan(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
		}
		var changes = new List<TemplateValueChange>();
		static string Display(JsonNode node) => node?.ToJsonString(TemplateJsonValues.Compact) ?? "null";
		static string ItemPath(string path, JsonNode item, int index)
		{
			string label = (item as JsonObject)?["Name"]?.ToString();
			return path + $" [{index + 1}]" + (label == null ? "" : " " + label);
		}
		void Visit(JsonNode before, JsonNode after, string path, string pointer)
		{
			if (TemplateJsonValues.Equal(before, after)) return;
			if (before is JsonObject oldObject && after is JsonObject newObject)
			{
				foreach (string key in oldObject.Select(item => item.Key).Union(newObject.Select(item => item.Key)))
				{
					string field = path + " / " + key;
					if (!oldObject.ContainsKey(key)) changes.Add(new("Added", field, "(absent)", Display(newObject[key])));
					else if (!newObject.ContainsKey(key)) changes.Add(new("Removed", field, Display(oldObject[key]), "(absent)"));
					else Visit(oldObject[key], newObject[key], field, pointer + "/" + key.Replace("~", "~0").Replace("/", "~1"));
				}
			}
			else if (before is JsonArray oldArray && after is JsonArray newArray)
			{
				if (originalArrayIndices?.TryGetValue(pointer, out var order) == true)
				{
					var proposedIndexByOriginal = order.Select((originalIndex, proposedIndex) => (originalIndex, proposedIndex))
						.ToDictionary(pair => pair.originalIndex, pair => pair.proposedIndex);
					for (int index = 0; index < oldArray.Count; index++)
					{
						var item = oldArray[index];
						string field = ItemPath(path, item, index);
						if (proposedIndexByOriginal.TryGetValue(index, out int proposedIndex))
							Visit(item, newArray[proposedIndex], field, pointer + "/" + index);
						else
							changes.Add(new("Removed", field, Display(item), "(absent)"));
					}
					if (!order.SequenceEqual(order.OrderBy(index => index)))
						changes.Add(new("Reordered", path, "Original order", "Relative order changed"));
					return;
				}

				for (int index = 0; index < Math.Max(oldArray.Count, newArray.Count); index++)
				{
					string field = ItemPath(path, index < newArray.Count ? newArray[index] : oldArray[index], index);
					if (index >= oldArray.Count) changes.Add(new("Added", field, "(absent)", Display(newArray[index])));
					else if (index >= newArray.Count) changes.Add(new("Removed", field, Display(oldArray[index]), "(absent)"));
					else Visit(oldArray[index], newArray[index], field, pointer + "/" + index);
				}
			}
			else changes.Add(new("Changed", path, Display(before), Display(after)));
		}
		Visit(Parse(original), Parse(proposed), "Library", "");
		return changes;
	}
}
