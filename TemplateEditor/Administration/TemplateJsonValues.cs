using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal static class TemplateJsonValues
{
	// Template values are written to JSON files and shown as plain text in the editor.
	internal static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
	internal static readonly JsonSerializerOptions Indented = new(Compact) { WriteIndented = true };

	public static bool Equal(JsonNode left, JsonNode right)
	{
		if (left is JsonObject first && right is JsonObject second)
			return first.Count == second.Count && first.All(property => second.ContainsKey(property.Key) && Equal(property.Value, second[property.Key]));
		if (left is JsonArray a && right is JsonArray b)
			return a.Count == b.Count && a.Select((item, index) => Equal(item, b[index])).All(equal => equal);
		return JsonNode.DeepEquals(left, right);
	}
}
