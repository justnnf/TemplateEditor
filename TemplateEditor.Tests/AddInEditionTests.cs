using TemplateEditor;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class AddInEditionTests
{
    [Fact]
    public void SqliteDependenciesAreOnlyReferencedByAdministration()
    {
        var references = typeof(TemplateConfig).Assembly.GetReferencedAssemblies();
        bool sqlite = references.Any(assembly => assembly.Name == "Microsoft.Data.Sqlite" || assembly.Name!.StartsWith("SQLitePCLRaw.", StringComparison.Ordinal));
#if TEMPLATE_ADMINISTRATION
        Assert.True(sqlite);
#else
        Assert.False(sqlite);
#endif
    }

    [Fact]
    public void AdministrationXamlIsOnlyPresentInTheAdministrationEdition()
    {
        using Stream stream = typeof(TemplateConfig).Assembly.GetManifestResourceStream("TemplateEditor.g.resources")!;
        Assert.NotNull(stream);
        using var resources = new System.Resources.ResourceReader(stream);
        bool hasAdministrationViews = resources.Cast<System.Collections.DictionaryEntry>().Any(entry =>
            entry.Key is string name && name.Contains("administration", StringComparison.OrdinalIgnoreCase));
#if TEMPLATE_ADMINISTRATION
        Assert.True(hasAdministrationViews);
#else
        Assert.False(hasAdministrationViews);
#endif
    }

    [Fact]
    public void AdministrationCodeIsOnlyPresentInTheAdministrationEdition()
    {
        Type? documentType = typeof(TemplateConfig).Assembly.GetType("TemplateEditor.Administration.TemplateConfigDocument");
#if TEMPLATE_ADMINISTRATION
        Assert.NotNull(documentType);
#else
        Assert.Null(documentType);
#endif
    }
}
