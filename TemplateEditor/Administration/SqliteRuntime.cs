using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TemplateEditor.Administration;

internal static class SqliteRuntime
{
	private static readonly object Gate = new();
	private static bool _initialized;
	private static IntPtr _native;
	public static void EnsureInitialized()
	{
		lock (Gate)
		{
			if (_initialized) return;
			// Pro's add-in loader does not necessarily run the bundle discovery used
			// by standalone .NET apps. Keep the native module loaded for the provider.
			string native = Path.Combine(Path.GetDirectoryName(typeof(SqliteRuntime).Assembly.Location), "e_sqlite3.dll");
			if (File.Exists(native)) _native = NativeLibrary.Load(native);
			try { SQLitePCL.raw.sqlite3_libversion_number(); }
			catch (Exception exception) when (exception.Message.Contains("SetProvider", StringComparison.Ordinal))
			{
				SQLitePCL.Batteries_V2.Init();
			}
			if (SQLitePCL.raw.sqlite3_libversion_number() <= 0) throw new InvalidOperationException("The SQLite provider could not be initialized.");
			_initialized = true;
		}
	}
}
