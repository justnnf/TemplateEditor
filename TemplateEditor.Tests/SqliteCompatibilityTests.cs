using Microsoft.Data.Sqlite;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class SqliteCompatibilityTests
{
    [Fact]
    public void ManagedWrappersMatchTheReportedArcFmAssemblyVersion()
    {
        var expected = new Version(2, 1, 11, 2622);
        Assert.Equal(expected, typeof(SQLitePCL.raw).Assembly.GetName().Version);
        Assert.Equal(expected, typeof(SQLitePCL.Batteries_V2).Assembly.GetName().Version);
        Assert.Equal(expected, typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly.GetName().Version);
        var requested = typeof(SqliteConnection).Assembly.GetReferencedAssemblies().Single(assembly => assembly.Name == "SQLitePCLRaw.core");
        Assert.True(requested.Version <= expected); // No suppressed NuGet downgrade or newer API requirement.
    }

    [Fact]
    public void InitializationIsRepeatableAcrossConcurrentLibraryOperations()
    {
        Parallel.For(0, 24, _ =>
        {
            SqliteRuntime.EnsureInitialized();
            using var connection = new SqliteConnection("Data Source=:memory:"); connection.Open();
            using var command = connection.CreateCommand(); command.CommandText = "SELECT 21 + 21";
            Assert.Equal(42L, command.ExecuteScalar());
        });
        Assert.True(SQLitePCL.raw.sqlite3_libversion_number() > 0);
    }
}
