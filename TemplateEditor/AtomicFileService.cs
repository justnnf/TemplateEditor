using System;
using System.IO;
using System.Text;

namespace TemplateEditor;

internal static class AtomicFileService
{
	public static string NormalizeJsonFilePath(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			throw new ArgumentException("A JSON file path is required.", "path");
		}
		string fullPath = Path.GetFullPath(path.Trim());
		if (!string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("The association rules file must use the .json extension.", "path");
		}
		return fullPath;
	}

	public static void WriteAllText(string path, string contents)
	{
		WriteAllBytes(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(contents ?? string.Empty));
	}

	public static void WriteAllBytes(string path, byte[] contents, bool overwrite = true)
	{
		string fullPath = Path.GetFullPath(path);
		string directoryName = Path.GetDirectoryName(fullPath);
		if (string.IsNullOrWhiteSpace(directoryName))
		{
			throw new InvalidOperationException("The output file must have a valid directory.");
		}
		Directory.CreateDirectory(directoryName);
		// Create the temporary file beside the destination so the final rename is
		// confined to one volume and readers never observe partially written JSON.
		string text = Path.Combine(directoryName, Path.GetRandomFileName());
		try
		{
			File.WriteAllBytes(text, contents);
			File.Move(text, fullPath, overwrite);
		}
		finally
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}
}
