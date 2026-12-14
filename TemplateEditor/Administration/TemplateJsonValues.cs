using System.Linq;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal static class TemplateJsonValues
{
	public static bool Equal(JsonNode left, JsonNode right)
	{
		if (left is JsonObject first && right is JsonObject second)
			return first.Count == second.Count && first.All(property => second.ContainsKey(property.Key) && Equal(property.Value, second[property.Key]));
		if (left is JsonArray a && right is JsonArray b)
			return a.Count == b.Count && a.Select((item, index) => Equal(item, b[index])).All(equal => equal);
		return JsonNode.DeepEquals(left, right);
	}
}
