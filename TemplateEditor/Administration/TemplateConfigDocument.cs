using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TemplateEditor.Administration;

/// <summary>
/// A UTF-8 configuration document that retains its original representation.
/// Model snapshots are for reading; existing scalar values are edited by JSON Pointer.
/// New groups are appended without rewriting existing entries.
/// </summary>
internal sealed class TemplateConfigDocument
{
	private byte[] _contents;
	private byte[] _savedContents;

	private TemplateConfigDocument(byte[] contents)
	{
		Validate(contents);
		_contents = (byte[])contents.Clone();
		_savedContents = _contents;
	}

	public string SourcePath { get; private set; }
	public string LastBackupPath { get; private set; }
	internal WorkingDocumentState WorkingState { get; private set; }
	public bool IsWorkingLibrary => WorkingState != null;
	public string WorkingDatabasePath => WorkingState?.DatabasePath;

	public TemplateConfigDocument Fork() => new TemplateConfigDocument(_contents) { SourcePath = SourcePath, _savedContents = _savedContents, WorkingState = WorkingState?.Clone() };
	public TemplateConfigDocument WithContents(byte[] contents, string workingSnapshotId = null)
	{
		var result = new TemplateConfigDocument(contents) { SourcePath = SourcePath, _savedContents = _savedContents, WorkingState = WorkingState?.Clone() };
		if (result.WorkingState != null) result.WorkingState.EntryIds.Clear();
		if (result.WorkingState != null)
			foreach (var pair in new SqliteWorkingLibrary(WorkingDatabasePath).SnapshotIds(workingSnapshotId ?? throw new InvalidOperationException("A working snapshot identity is required for exact restore."))) result.WorkingState.EntryIds.Add(pair.Key, pair.Value);
		return result;
	}
	internal static TemplateConfigDocument FromWorking(byte[] contents, string sourcePath, WorkingDocumentState state) => new(contents) { SourcePath = sourcePath, WorkingState = state };
	internal void AcceptWorkingSave(long commit, string snapshot) { WorkingState.CommitId = commit; WorkingState.SnapshotId = snapshot; _savedContents = (byte[])_contents.Clone(); }
	internal void CopyWorkingIds(TemplateConfigDocument original, IReadOnlyList<int> simple, IReadOnlyList<int> groups)
	{
		if (!IsWorkingLibrary) return;
		WorkingState.EntryIds["SimpleTemplates"] = simple.Select(index => original.WorkingState.EntryIds["SimpleTemplates"][index]).ToList();
		WorkingState.EntryIds["GroupTemplates"] = groups.Select(index => original.WorkingState.EntryIds["GroupTemplates"][index]).ToList();
	}

	public bool HasChanges => !_contents.AsSpan().SequenceEqual(_savedContents);

	public static TemplateConfigDocument FromUtf8(byte[] contents)
	{
		ArgumentNullException.ThrowIfNull(contents);
		return new TemplateConfigDocument(contents);
	}

	public static TemplateConfigDocument Load(string path)
	{
		string fullPath = GetJsonPath(path);
		return new TemplateConfigDocument(File.ReadAllBytes(fullPath)) { SourcePath = fullPath };
	}

	public byte[] GetUtf8() => (byte[])_contents.Clone();

	public static TemplateConfigDocument CreateEmpty() => FromUtf8(Encoding.UTF8.GetBytes(
		"{\n   \"SimpleTemplates\" : [],\n   \"GroupTemplates\" : []\n}\n"));

	public void AppendGroup(IReadOnlyList<SimpleTemplate> definitions, GroupTemplate group)
	{
		ArgumentNullException.ThrowIfNull(definitions);
		ArgumentNullException.ThrowIfNull(group);
		TemplateConfig config = ReadConfig();
		if (string.IsNullOrWhiteSpace(group.Name) || config.GroupTemplates.Any(item =>
			string.Equals(item?.Name, group.Name, StringComparison.OrdinalIgnoreCase)) ||
			config.SimpleTemplates.Any(item => string.Equals(item?.Name, group.Name, StringComparison.OrdinalIgnoreCase)))
			throw new ArgumentException("Choose a group name that is not already in this library.");
		var names = new HashSet<string>(config.SimpleTemplates.Where(item => item != null).Select(item => item.Name)
			.Concat(config.GroupTemplates.Where(item => item != null).Select(item => item.Name)), StringComparer.OrdinalIgnoreCase) { group.Name };
		var addedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (SimpleTemplate definition in definitions)
			if (string.IsNullOrWhiteSpace(definition?.Name) || !names.Add(definition.Name) || !addedNames.Add(definition.Name))
				throw new ArgumentException("New part names must be unique within the library.");
		var ids = new HashSet<int>();
		if (group.SimpleTemplates == null || group.SimpleTemplates.Count == 0)
			throw new ArgumentException("The group needs at least one part.");
		foreach (SimpleTemplateReference part in group.SimpleTemplates)
			if (part == null || part.FeatureId < 1 || !ids.Add(part.FeatureId) || !addedNames.Contains(part.Name ?? string.Empty))
				throw new ArgumentException("Each part needs a unique positive ID and a definition in this capture.");
		if (!ids.Contains(1))
			throw new ArgumentException("The group needs part ID 1 for placement.");
		foreach (AssociationObject association in group.Associations ?? new List<AssociationObject>())
			if (association == null || !ids.Contains(association.FromFeatureId) || !ids.Contains(association.ToFeatureId))
				throw new ArgumentException("An association refers to a part outside the captured group.");

		var options = new JsonSerializerOptions(TemplateJsonValues.Compact) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
		byte[] edited = AppendArray(_contents, "SimpleTemplates", JsonSerializer.SerializeToElement(definitions, options));
		edited = AppendArray(edited, "GroupTemplates", JsonSerializer.SerializeToElement(new[] { group }, options));
		Validate(edited);
		_contents = edited;
		WorkingState?.Append("SimpleTemplates", definitions.Count); WorkingState?.Append("GroupTemplates", 1);
	}

	private static byte[] AppendArray(byte[] contents, string name, JsonElement additions)
	{
		var reader = new Utf8JsonReader(Payload(contents));
		reader.Read();
		MoveToChild(ref reader, name);
		int opening = checked((int)reader.BytesConsumed) + BomLength(contents);
		int insertion = opening;
		bool hasItems = false;
		while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
		{
			hasItems = true;
			reader.Skip();
			insertion = checked((int)reader.BytesConsumed) + BomLength(contents);
		}
		string text = Encoding.UTF8.GetString(contents);
		string newline = text.Contains("\r\n") ? "\r\n" : "\n";
		Match property = Regex.Match(text, @"(?m)^([ \t]+)""(?:SimpleTemplates|GroupTemplates)""");
		bool pretty = property.Success;
		string unit = pretty ? property.Groups[1].Value : "";
		string indent = unit + unit;
		string added = string.Join(pretty ? "," + newline + indent : ",",
			additions.EnumerateArray().Select(item => pretty ? FormatNewValue(item, indent, unit, newline) : item.GetRawText()));
		string prefix = (hasItems ? "," : "") + (pretty ? newline + indent : "");
		// Empty compact arrays in otherwise pretty documents need a closing line.
		string suffix = pretty && !hasItems && contents[opening] == (byte)']' ? newline + unit : "";
		byte[] bytes = Encoding.UTF8.GetBytes(prefix + added + suffix);
		byte[] result = new byte[contents.Length + bytes.Length];
		contents.AsSpan(0, insertion).CopyTo(result);
		bytes.CopyTo(result, insertion);
		contents.AsSpan(insertion).CopyTo(result.AsSpan(insertion + bytes.Length));
		return result;
	}

	private static string FormatNewValue(JsonElement value, string indent, string unit, string newline)
	{
		string childIndent = indent + unit;
		if (value.ValueKind == JsonValueKind.Object)
		{
			var entries = value.EnumerateObject().Select(property => JsonSerializer.Serialize(property.Name) + " : " +
				FormatNewValue(property.Value, childIndent, unit, newline)).ToArray();
			return entries.Length == 0 ? "{}" : "{" + newline + childIndent +
				string.Join("," + newline + childIndent, entries) + newline + indent + "}";
		}
		if (value.ValueKind == JsonValueKind.Array)
		{
			var items = value.EnumerateArray().ToArray();
			if (items.All(item => item.ValueKind != JsonValueKind.Object && item.ValueKind != JsonValueKind.Array))
				return "[" + string.Join(", ", items.Select(item => item.GetRawText())) + "]";
			return "[" + newline + childIndent + string.Join("," + newline + childIndent,
				items.Select(item => FormatNewValue(item, childIndent, unit, newline))) + newline + indent + "]";
		}
		return value.GetRawText();
	}

	// Never reserialize this snapshot as a replacement for the source document:
	// the placement models intentionally do not describe every source property.
	public TemplateConfig ReadConfig() => JsonSerializer.Deserialize<TemplateConfig>(Payload(_contents));

	public void AppendLibraryEntries(string name, IReadOnlyList<JsonElement> entries)
	{
		if (name is not ("SimpleTemplates" or "GroupTemplates")) throw new ArgumentException("Choose a library array.");
		if (entries.Count == 0) return;
		using var additions = JsonDocument.Parse("[" + string.Join(",", entries.Select(entry => entry.GetRawText())) + "]");
		byte[] edited = AppendArray(_contents, name, additions.RootElement);
		Validate(edited); _contents = edited;
		WorkingState?.Append(name, entries.Count);
	}

	public void SetStringProperty(string pointer, string property, string value) => SetJsonProperty(pointer, property, JsonSerializer.SerializeToElement(value));

	public void SetJsonProperty(string pointer, string property, JsonElement value)
	{
		if (string.IsNullOrEmpty(pointer) || pointer[0] != '/') throw new ArgumentException("Use a JSON Pointer beginning with '/'.");
		var reader = new Utf8JsonReader(Payload(_contents)); reader.Read();
		foreach (string segment in pointer.TrimStart('/').Split('/').Select(Unescape)) MoveToChild(ref reader, segment);
		if (reader.TokenType != JsonTokenType.StartObject) throw new ArgumentException("Choose an object.");
		int opening = checked((int)reader.BytesConsumed) + BomLength(_contents), first = -1, insertion = opening, count = 0;
		while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
		{
			if (reader.GetString() == property) { string child = pointer + "/" + property.Replace("~", "~0").Replace("/", "~1"); if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) SetJsonValue(child, value); else SetValue(child, value); return; }
			if (first < 0) first = checked((int)reader.TokenStartIndex) + BomLength(_contents);
			reader.Read(); reader.Skip(); insertion = checked((int)reader.BytesConsumed) + BomLength(_contents); count++;
		}
		string leading = Encoding.UTF8.GetString(_contents, opening, (first < 0 ? insertion : first) - opening);
		int newline = leading.LastIndexOf('\n');
		string spacing = newline >= 0 ? (leading.Contains("\r\n") ? "\r\n" : "\n") + leading.Substring(newline + 1) : leading.Length > 0 ? " " : "";
		string fragment = (count > 0 ? "," : "") + spacing + JsonSerializer.Serialize(property) + (newline >= 0 || leading.Length > 0 ? " : " : ":") + JsonSerializer.Serialize(value, TemplateJsonValues.Compact);
		ReplaceSpan(insertion, insertion, Encoding.UTF8.GetBytes(fragment));
	}

	public void ReplaceLibraryEntriesAt(string name, IReadOnlyDictionary<int, JsonElement> replacements)
	{
		if (name is not ("SimpleTemplates" or "GroupTemplates")) throw new ArgumentException("Choose a library array.");
		if (replacements.Count == 0) return;
		var reader = new Utf8JsonReader(Payload(_contents)); reader.Read(); MoveToChild(ref reader, name);
		var spans = new List<(int Start, int End, byte[] Bytes)>(); int index = 0;
		while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
		{
			int start = checked((int)reader.TokenStartIndex) + BomLength(_contents); reader.Skip();
			if (replacements.TryGetValue(index, out var replacement)) spans.Add((start, checked((int)reader.BytesConsumed) + BomLength(_contents), Encoding.UTF8.GetBytes(replacement.GetRawText())));
			index++;
		}
		if (spans.Count != replacements.Count) throw new ArgumentException("A selected entry no longer exists.");
		using var output = new MemoryStream(); int position = 0;
		foreach (var span in spans) { output.Write(_contents, position, span.Start - position); output.Write(span.Bytes); position = span.End; }
		output.Write(_contents, position, _contents.Length - position);
		byte[] edited = output.ToArray(); Validate(edited); _contents = edited;
	}

	/// <summary>
	/// Replaces one existing scalar, e.g. /SimpleTemplates/0/Description.
	/// Array indexes select occurrences, so repeated template names stay distinct.
	/// </summary>
	public void SetValue<T>(string pointer, T value)
	{
		if (string.IsNullOrEmpty(pointer) || pointer[0] != '/')
			throw new ArgumentException("Use a JSON Pointer beginning with '/'.", nameof(pointer));

		string[] segments = pointer.Substring(1).Split('/').Select(Unescape).ToArray();
		var reader = new Utf8JsonReader(Payload(_contents));
		reader.Read();
		foreach (string segment in segments)
			MoveToChild(ref reader, segment);

		if (reader.TokenType == JsonTokenType.StartArray || reader.TokenType == JsonTokenType.StartObject)
			throw new ArgumentException("Only existing scalar values can be edited.", nameof(pointer));

		JsonElement replacement = JsonSerializer.SerializeToElement(value);
		if (replacement.ValueKind == JsonValueKind.Array || replacement.ValueKind == JsonValueKind.Object)
			throw new ArgumentException("The replacement must be a scalar value.", nameof(value));

		int start = checked((int)reader.TokenStartIndex) + BomLength(_contents);
		int end = checked((int)reader.BytesConsumed) + BomLength(_contents);
		using var current = JsonDocument.Parse(_contents.AsMemory(start, end - start));
		if (current.RootElement.ValueKind == replacement.ValueKind &&
			(current.RootElement.ValueKind == JsonValueKind.String
				? current.RootElement.GetString() == replacement.GetString()
				: current.RootElement.GetRawText() == replacement.GetRawText()))
			return;

		byte[] encoded = JsonSerializer.SerializeToUtf8Bytes(replacement, TemplateJsonValues.Compact);
		byte[] edited = new byte[_contents.Length - (end - start) + encoded.Length];
		_contents.AsSpan(0, start).CopyTo(edited);
		encoded.CopyTo(edited, start);
		_contents.AsSpan(end).CopyTo(edited.AsSpan(start + encoded.Length));
		// Reject edits that the existing placement models cannot read before
		// changing this document. No global config or placement cache is touched.
		Validate(edited);
		_contents = edited;
	}

	public void Save(string note = "Edit templates")
	{
		if (IsWorkingLibrary) { new SqliteWorkingLibrary(WorkingDatabasePath).Save(this, note); return; }
		if (SourcePath == null)
			throw new InvalidOperationException("Choose a destination with SaveAs first.");
		if (!File.ReadAllBytes(SourcePath).AsSpan().SequenceEqual(_savedContents))
			throw new IOException("The configuration has changed on disk. Reload it before saving.");
		if (!HasChanges)
			return;
		ArchiveAndWrite(SourcePath, _savedContents);
		_savedContents = _contents;
	}

	public void SaveAs(string path, bool overwrite = false)
	{
		if (IsWorkingLibrary) throw new InvalidOperationException("Use JSON Preview to export a working library or Publish to explicitly update production.");
		string fullPath = GetJsonPath(path);
		if (string.Equals(fullPath, SourcePath, StringComparison.OrdinalIgnoreCase))
		{
			Save();
			return;
		}
		if (File.Exists(fullPath))
		{
			if (!overwrite) throw new IOException("The destination already exists.");
			byte[] previous = File.ReadAllBytes(fullPath);
			if (!previous.AsSpan().SequenceEqual(_contents)) ArchiveAndWrite(fullPath, previous);
		}
		else AtomicFileService.WriteAllBytes(fullPath, _contents, overwrite: false);
		SourcePath = fullPath;
		_savedContents = _contents;
	}

	private void ArchiveAndWrite(string path, byte[] previous)
	{
		string stamp = DateTimeOffset.Now.ToString("yyyy-MM-dd_HHmmss_fffzzz", CultureInfo.InvariantCulture).Replace(":", "");
		string backup = Path.Combine(Path.GetDirectoryName(path), "Backups", Path.GetFileNameWithoutExtension(path) + "_" + stamp + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
		// Archive the exact bytes we validated, including encoding and formatting.
		// Failure to create the archive aborts the save before touching the config.
		AtomicFileService.WriteAllBytes(backup, previous, overwrite: false);
		LastBackupPath = backup;
		if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(previous))
			throw new IOException("The configuration changed while it was being archived. Reload it before saving.");
		AtomicFileService.WriteAllBytes(path, _contents);
	}

	public void SetJsonValue(string pointer, JsonElement value)
	{
		if (string.IsNullOrEmpty(pointer) || pointer[0] != '/') throw new ArgumentException("Use a JSON Pointer beginning with '/'.");
		var reader = new Utf8JsonReader(Payload(_contents));
		reader.Read();
		foreach (string segment in pointer.TrimStart('/').Split('/').Select(Unescape)) MoveToChild(ref reader, segment);
		int start = checked((int)reader.TokenStartIndex) + BomLength(_contents);
		reader.Skip();
		int end = checked((int)reader.BytesConsumed) + BomLength(_contents);
		string prefix = Encoding.UTF8.GetString(_contents, 0, start);
		string indent = Regex.Match(prefix, @"(?:^|\n)([ \t]*)[^\n]*$").Groups[1].Value;
		Match property = Regex.Match(Encoding.UTF8.GetString(_contents), @"(?m)^([ \t]+)""(?:SimpleTemplates|GroupTemplates)""");
		string formatted = property.Success ? FormatNewValue(value, indent, property.Groups[1].Value, prefix.Contains("\r\n") ? "\r\n" : "\n") : value.GetRawText();
		ReplaceSpan(start, end, Encoding.UTF8.GetBytes(formatted));
	}

	public void ReorderArray(string pointer, IReadOnlyList<int> order) => SelectArrayEntries(pointer, order, false);

	public void RetainArrayEntries(string pointer, IReadOnlyList<int> order) => SelectArrayEntries(pointer, order, true);

	private void SelectArrayEntries(string pointer, IReadOnlyList<int> order, bool allowRemoval)
	{
		if (string.IsNullOrEmpty(pointer) || pointer[0] != '/') throw new ArgumentException("Use a JSON Pointer beginning with '/'.");
		var reader = new Utf8JsonReader(Payload(_contents));
		reader.Read();
		foreach (string segment in pointer.TrimStart('/').Split('/').Select(Unescape)) MoveToChild(ref reader, segment);
		if (reader.TokenType != JsonTokenType.StartArray) throw new ArgumentException("The selected value is not an array.");
		var spans = new List<(int Start, int End)>();
		while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
		{
			int start = checked((int)reader.TokenStartIndex) + BomLength(_contents);
			reader.Skip();
			spans.Add((start, checked((int)reader.BytesConsumed) + BomLength(_contents)));
		}
		if ((!allowRemoval && order.Count != spans.Count) || order.Distinct().Count() != order.Count || order.Any(index => index < 0 || index >= spans.Count))
			throw new ArgumentException("The order must contain valid, unique array indices and include every index when reordering.");
		if (order.SequenceEqual(Enumerable.Range(0, spans.Count))) return;
		using var output = new MemoryStream();
		for (int index = 0; index < order.Count; index++)
		{
			var source = spans[order[index]];
			output.Write(_contents, source.Start, source.End - source.Start);
			if (index < order.Count - 1) output.Write(_contents, spans[index].End, spans[index + 1].Start - spans[index].End);
		}
		ReplaceSpan(spans[0].Start, spans[^1].End, output.ToArray());
		if (WorkingState != null && pointer is "/SimpleTemplates" or "/GroupTemplates")
		{
			string name = pointer.Substring(1); var previous = WorkingState.EntryIds[name]; WorkingState.EntryIds[name] = order.Select(index => previous[index]).ToList();
		}
	}

	private void ReplaceSpan(int start, int end, byte[] value)
	{
		byte[] edited = new byte[_contents.Length - (end - start) + value.Length];
		_contents.AsSpan(0, start).CopyTo(edited);
		value.CopyTo(edited, start);
		_contents.AsSpan(end).CopyTo(edited.AsSpan(start + value.Length));
		Validate(edited);
		_contents = edited;
	}

	/// <summary>Retains raw entry tokens, the array envelope, and its existing separator style.</summary>
	public void ReplaceLibraryEntries(string name, IReadOnlyList<JsonElement> entries)
	{
		if (name is not ("SimpleTemplates" or "GroupTemplates")) throw new ArgumentException("Choose a library array.");
		var reader = new Utf8JsonReader(Payload(_contents));
		reader.Read(); MoveToChild(ref reader, name);
		int opening = checked((int)reader.BytesConsumed) + BomLength(_contents);
		var spans = new List<(int Start, int End)>();
		while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
		{
			int start = checked((int)reader.TokenStartIndex) + BomLength(_contents);
			reader.Skip(); spans.Add((start, checked((int)reader.BytesConsumed) + BomLength(_contents)));
		}
		int closing = checked((int)reader.TokenStartIndex) + BomLength(_contents);
		int first = spans.Count > 0 ? spans[0].Start : closing;
		int last = spans.Count > 0 ? spans[^1].End : closing;
		string separator = ",";
		if (spans.Count > 1) separator = Encoding.UTF8.GetString(_contents, spans[0].End, spans[1].Start - spans[0].End);
		else
		{
			string leading = Encoding.UTF8.GetString(_contents, opening, first - opening);
			int newline = leading.LastIndexOf('\n');
			separator += newline >= 0 ? (leading.Contains("\r\n") ? "\r\n" : "\n") + leading.Substring(newline + 1) : leading.Length > 0 ? " " : "";
		}
		ReplaceSpan(first, last, Encoding.UTF8.GetBytes(string.Join(separator, entries.Select(entry => entry.GetRawText()))));
	}

	private static ReadOnlySpan<byte> Payload(byte[] contents) => contents.AsSpan(BomLength(contents));

	private static int BomLength(byte[] contents) =>
		contents.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;

	private static void Validate(byte[] contents)
	{
		using var document = JsonDocument.Parse(contents.AsMemory(BomLength(contents)));
		JsonElement root = document.RootElement;
		if (root.ValueKind != JsonValueKind.Object)
			throw new JsonException("The configuration must be a JSON object.");
		foreach (string name in new[] { "SimpleTemplates", "GroupTemplates" })
		{
			var properties = root.EnumerateObject().Where(property => property.Name == name).ToArray();
			if (properties.Length != 1 || properties[0].Value.ValueKind != JsonValueKind.Array)
				throw new JsonException($"The configuration requires one '{name}' array.");
		}
		JsonSerializer.Deserialize<TemplateConfig>(Payload(contents));
	}

	private static string GetJsonPath(string path)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		string fullPath = Path.GetFullPath(path);
		if (!string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("The template configuration must use the .json extension.", nameof(path));
		return fullPath;
	}

	private static string Unescape(string segment)
	{
		for (int index = 0; index < segment.Length; index++)
		{
			if (segment[index] == '~' &&
				(++index == segment.Length || (segment[index] != '0' && segment[index] != '1')))
				throw new ArgumentException("Invalid JSON Pointer escape.", nameof(segment));
		}
		return segment.Replace("~1", "/").Replace("~0", "~");
	}

	private static void MoveToChild(ref Utf8JsonReader reader, string segment)
	{
		if (reader.TokenType == JsonTokenType.StartObject)
		{
			Utf8JsonReader match = default;
			int matches = 0;
			while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
			{
				string name = reader.GetString();
				reader.Read();
				if (name == segment)
				{
					match = reader;
					matches++;
				}
				reader.Skip();
			}
			if (matches != 1)
				throw new ArgumentException($"Property '{segment}' is missing or ambiguous.");
			reader = match;
			return;
		}
		if (reader.TokenType == JsonTokenType.StartArray &&
			int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out int wanted) &&
			segment == wanted.ToString(CultureInfo.InvariantCulture))
		{
			int index = 0;
			while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
			{
				if (index++ == wanted)
					return;
				reader.Skip();
			}
		}
		throw new ArgumentException($"Cannot resolve JSON Pointer segment '{segment}'.");
	}
}
