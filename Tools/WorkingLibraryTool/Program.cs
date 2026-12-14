using System.Text.Json;
using TemplateEditor.Administration;

try
{
    if (args.Length >= 1 && args[0] == "provider-check")
    {
		if (args.Skip(1).Any(arg => arg != "--preinitialize")) throw new ArgumentException("provider-check accepts only --preinitialize.");
		if (args.Contains("--preinitialize")) SQLitePCL.Batteries_V2.Init();
        bool initiallyReady;
        try { initiallyReady = SQLitePCL.raw.sqlite3_libversion_number() > 0; } catch { initiallyReady = false; }
        SqliteRuntime.EnsureInitialized();
		using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:"); connection.Open();
		using var command = connection.CreateCommand(); command.CommandText = "SELECT sqlite_version()";
        Console.WriteLine(JsonSerializer.Serialize(new { InitiallyReady = initiallyReady, ReusedProvider = SqliteRuntime.ReusedProvider, Version = SQLitePCL.raw.sqlite3_libversion_number(), SqliteVersion = command.ExecuteScalar(), WrapperVersion = typeof(SQLitePCL.raw).Assembly.GetName().Version?.ToString() })); return 0;
    }
    if (args.Length == 0) throw new ArgumentException("Commands: import --config <json> [--database <sqlite>], verify --database <sqlite>, review --database <sqlite> [--label <version>], export-preview --database <sqlite> --output <new-json>, copy-library --database <local-sqlite> --output <new-master>, portable-verify --master <sqlite> --cache <local-directory>, history --database <local-sqlite> --name <template> [--kind Group|Simple] [--revision <number>] [--restore-preview], provider-check. No command publishes production.");
    string? Option(string name) { int index = Array.IndexOf(args, name); return index >= 0 && index + 1 < args.Length ? args[index + 1] : null; }
    string Required(string name) => Option(name) ?? throw new ArgumentException("Missing " + name);
    if (args[0] == "portable-verify")
    {
        using var session = new PortableWorkingLibrary(Required("--master"), Required("--cache")); session.Refresh(); var snapshot = new SqliteWorkingLibrary(session.LocalPath);
        Console.WriteLine(JsonSerializer.Serialize(new { session.MasterPath, session.LocalPath, Library = snapshot.Info(), Verification = snapshot.Verify() }, new JsonSerializerOptions { WriteIndented = true })); return 0;
    }
    SqliteWorkingLibrary library;
    if (args[0] == "import")
    {
        string config = Required("--config"); library = SqliteWorkingLibrary.Import(config, Option("--database") ?? TemplateWorkingLibrary.DatabaseFor(config));
    }
    else library = new SqliteWorkingLibrary(Required("--database"));
    if (args[0] == "history")
    {
        var document = library.ReadDocument();
        var matches = TemplateLibraryMaintenance.Catalog(document).Where(item => string.Equals(item.Name, Required("--name"), StringComparison.OrdinalIgnoreCase) && (Option("--kind") == null || string.Equals(item.Kind, Option("--kind"), StringComparison.OrdinalIgnoreCase))).ToArray();
        if (matches.Length != 1) throw new ArgumentException("Choose a unique active name and --kind Group or Simple. Repeated simple names can be selected through their exact group part in the add-in.");
        string id = document.WorkingState.EntryIds[matches[0].ArrayName][matches[0].Index]; var rows = library.TemplateHistory(id);
        var selected = Option("--revision") is string revision ? rows.Single(item => item.CommitId == long.Parse(revision)) : rows[0];
        var plan = args.Contains("--restore-preview") && selected.IsPresent ? library.PrepareTemplateRevisionRestore(document, selected) : null;
        Console.WriteLine(JsonSerializer.Serialize(new { Template = matches[0], History = rows, Changes = library.CompareTemplateHistory(selected), RestorePreview = plan == null ? null : new { plan.Proposed.HasChanges, plan.Explanation, Changes = plan.Changes.Count }, Library = library.Info() }, new JsonSerializerOptions { WriteIndented = true })); return 0;
    }
    if (args[0] == "copy-library") { PortableWorkingLibrary.CopyLibrary(library, Required("--output")); Console.WriteLine("Portable library copy created. Production JSON is unchanged."); return 0; }
    if (args[0] == "review")
    {
        var plan = library.PreparePublication(Option("--label") ?? "Verification preview", "Prepared for verification only; not published.");
        Console.WriteLine(JsonSerializer.Serialize(new { Release = plan.Release, plan.WorkingCommit, Bytes = plan.Bytes.Length, Changes = plan.Changes, Verification = library.Verify() }, new JsonSerializerOptions { WriteIndented = true })); return 0;
    }
    if (args[0] == "export-preview") library.ExportPreview(Required("--output"));
    else if (args[0] is not ("import" or "verify")) throw new ArgumentException("Unknown command.");
    Console.WriteLine(JsonSerializer.Serialize(new { Library = library.Info(), Verification = library.Verify(), Preview = Option("--output") }, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}
catch (Exception exception) { Console.Error.WriteLine(exception.Message); return 1; }
