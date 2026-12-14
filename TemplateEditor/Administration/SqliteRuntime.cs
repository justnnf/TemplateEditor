using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TemplateEditor.Administration;

internal static class SqliteRuntime
{
	private static readonly object Gate = new();
	private static bool _initialized;
	private static IntPtr _native;
	internal static bool ReusedProvider { get; private set; }
	public static void EnsureInitialized()
	{
		lock (Gate)
		{
			if (_initialized) return;
			// Another add-in may already own the process-wide SQLitePCL provider.
			// Probe it before loading our native module or setting any provider.
			if (ProviderIsReady()) { ReusedProvider = true; _initialized = true; return; }
			// Pro's add-in loader does not necessarily run the bundle discovery used
			// by standalone .NET apps. Keep the native module loaded for the provider.
			string native = Path.Combine(Path.GetDirectoryName(typeof(SqliteRuntime).Assembly.Location), "e_sqlite3.dll");
			if (File.Exists(native)) _native = NativeLibrary.Load(native);
			if (!ProviderIsReady()) SQLitePCL.Batteries_V2.Init();
			if (SQLitePCL.raw.sqlite3_libversion_number() <= 0) throw new InvalidOperationException("The SQLite provider could not be initialized.");
			_initialized = true;
		}
	}
	private static bool ProviderIsReady()
	{
		try { return SQLitePCL.raw.sqlite3_libversion_number() > 0; }
		catch (Exception exception) when (exception.Message.Contains("SetProvider", StringComparison.Ordinal)) { return false; }
	}
}
