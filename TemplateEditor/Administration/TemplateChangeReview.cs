using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal sealed record TemplateValueChange(string Action, string Field, string Before, string After);

internal static class TemplateChangeReview
{
	public static IReadOnlyList<TemplateValueChange> Compare(TemplateConfigDocument original, TemplateConfigDocument proposed)
	{
		JsonNode Parse(TemplateConfigDocument document)
		{
			byte[] bytes = document.GetUtf8();
			return JsonNode.Parse(bytes.AsSpan(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
		}
		var changes = new List<TemplateValueChange>();
		static string Display(JsonNode node) => node?.ToJsonString(TemplateJsonValues.Compact) ?? "null";
		void Visit(JsonNode before, JsonNode after, string path)
		{
			if (TemplateJsonValues.Equal(before, after)) return;
			if (before is JsonObject oldObject && after is JsonObject newObject)
			{
				foreach (string key in oldObject.Select(item => item.Key).Union(newObject.Select(item => item.Key)))
				{
					string field = path + " / " + key;
					if (!oldObject.ContainsKey(key)) changes.Add(new("Added", field, "(absent)", Display(newObject[key])));
					else if (!newObject.ContainsKey(key)) changes.Add(new("Removed", field, Display(oldObject[key]), "(absent)"));
					else Visit(oldObject[key], newObject[key], field);
				}
			}
			else if (before is JsonArray oldArray && after is JsonArray newArray)
			{
				for (int index = 0; index < Math.Max(oldArray.Count, newArray.Count); index++)
				{
					string label = (index < newArray.Count ? newArray[index] : oldArray[index]) is JsonObject item ? item["Name"]?.ToString() : null;
					string field = path + $" [{index + 1}]" + (label == null ? "" : " " + label);
					if (index >= oldArray.Count) changes.Add(new("Added", field, "(absent)", Display(newArray[index])));
					else if (index >= newArray.Count) changes.Add(new("Removed", field, Display(oldArray[index]), "(absent)"));
					else Visit(oldArray[index], newArray[index], field);
				}
			}
			else changes.Add(new("Changed", path, Display(before), Display(after)));
		}
		Visit(Parse(original), Parse(proposed), "Library");
		return changes;
	}
}
