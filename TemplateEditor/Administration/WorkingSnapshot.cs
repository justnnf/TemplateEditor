using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed record WorkingEntry(string Array, int Ordinal, byte[] Bytes, string Name, string Category, int Start, int End);
internal sealed record WorkingPiece(byte[] Bytes, string Array = null, int? Ordinal = null);

internal sealed class WorkingSnapshot
{
	public byte[] Bytes { get; }
	public string Hash => HashBytes(Bytes);
	public List<WorkingEntry> Entries { get; } = new();
	public List<WorkingPiece> Pieces { get; } = new();
	public static string HashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
	public WorkingSnapshot(byte[] bytes)
	{
		TemplateConfigDocument.FromUtf8(bytes); Bytes = bytes;
		int bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
		var reader = new Utf8JsonReader(bytes.AsSpan(bom)); reader.Read();
		while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
		{
			string name = reader.GetString(); reader.Read();
			if (name is not ("SimpleTemplates" or "GroupTemplates")) { reader.Skip(); continue; }
			int ordinal = 0;
			while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
			{
				int start = checked((int)reader.TokenStartIndex) + bom; reader.Skip(); int end = checked((int)reader.BytesConsumed) + bom;
				byte[] raw = bytes.AsSpan(start, end - start).ToArray(); using var item = JsonDocument.Parse(raw);
				string Text(string property) => item.RootElement.ValueKind == JsonValueKind.Object && item.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : "";
				Entries.Add(new(name, ordinal++, raw, Text("Name"), Text("TemplateType"), start, end));
			}
		}
		int position = 0;
		foreach (var entry in Entries.OrderBy(entry => entry.Start))
		{
			if (entry.Start > position) Pieces.Add(new(bytes.AsSpan(position, entry.Start - position).ToArray()));
			Pieces.Add(new(entry.Bytes, entry.Array, entry.Ordinal)); position = entry.End;
		}
		if (position < bytes.Length) Pieces.Add(new(bytes.AsSpan(position).ToArray()));
	}
}
