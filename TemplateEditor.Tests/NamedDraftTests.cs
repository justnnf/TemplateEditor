using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

#if TEMPLATE_ADMINISTRATION
public class NamedDraftTests
{
    private sealed class Files : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "NamedDraftTests-" + Guid.NewGuid().ToString("N"));
        public string Production => Path.Combine(Root, "production.json");
        public string Master => Path.Combine(Root, "master.sqlite");
        public byte[] Original { get; }
        public Files()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Production, """
                {"SimpleTemplates":[{"Name":"Anchor","GroupLayer":"ElectricDevice","DefaultFieldValues":{"value":1}},
                {"Name":"Standalone","GroupLayer":"ElectricDevice","DefaultFieldValues":{"value":2}}],
                "GroupTemplates":[{"Name":"Group","SimpleTemplates":[{"Name":"Anchor","FeatureId":1,"Location":[0,0]}]}],"metadata":{"keep":true}}
                """);
            Original = File.ReadAllBytes(Production);
            SqliteWorkingLibrary.Import(Production, Master).EnsurePublishingSchema();
        }
        public PortableWorkingLibrary Session(string name) => new(Master, Path.Combine(Root, name));
        public SqliteWorkingLibrary Shared => new(Master);
        public void Dispose() => Directory.Delete(Root, true);
    }

    private static void Edit(string path, int index, int value)
    {
        var document = new SqliteWorkingLibrary(path).ReadDocument();
        document.SetValue($"/SimpleTemplates/{index}/DefaultFieldValues/value", value);
        document.Save("Edit test default");
    }

    private static int Value(TemplateConfigDocument document, int index) =>
        ((System.Text.Json.JsonElement)document.ReadConfig().SimpleTemplates[index].DefaultFieldValues["value"]).GetInt32();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConversionPreservesCheckoutEditsAndReturnsSharedSnapshotToItsBaseline(bool retained)
    {
        using var files = new Files();
        using var shared = files.Session("checkout");
        using var workspace = new NamedDraftWorkspace(shared);
        shared.CheckOut();
        Edit(shared.LocalPath, 0, 19);
        if (retained) shared.ReleaseRetainingRecovery();
        byte[] originalMaster = File.ReadAllBytes(files.Master);

        workspace.Create("Convert my edits", fromCheckout: true);

        Assert.False(shared.HasRecovery);
        Assert.False(shared.IsCheckedOut);
        Assert.Equal(19, Value(new SqliteWorkingLibrary(workspace.ActivePath).ReadDocument(), 0));
        Assert.Equal(1, Value(new SqliteWorkingLibrary(shared.LocalPath).ReadDocument(), 0));
        Assert.Equal(originalMaster, File.ReadAllBytes(files.Master));
        Assert.Equal(files.Original, File.ReadAllBytes(files.Production));
        Assert.Empty(workspace.Prepare().Merge.Conflicts);
    }

    [Fact]
    public void CheckoutWithPublicationRecordsMustBeCheckedInBeforeConversion()
    {
        using var files = new Files();
        using var shared = files.Session("checkout");
        using var workspace = new NamedDraftWorkspace(shared);
        shared.CheckOut();
        Edit(shared.LocalPath, 0, 12);
        var local = new SqliteWorkingLibrary(shared.LocalPath);
        var release = local.Publish(local.PreparePublication("A publication", ""));
        byte[] production = File.ReadAllBytes(files.Production);
        var error = Assert.Throws<IOException>(() => workspace.Create("Conversion blocked", fromCheckout: true));
        Assert.Contains("publication or retirement", error.Message);
        Assert.True(shared.IsCheckedOut);
        Assert.Empty(workspace.List());
        Assert.Contains(local.Releases(), item => item.Id == release.Id);
        Assert.Equal(production, File.ReadAllBytes(files.Production));
    }

    [Fact]
    public void RemovingClosedDraftDeletesItsGenerationsAndLeavesSharedHistoryAndProductionIntact()
    {
        using var files = new Files();
        using var workspace = new NamedDraftWorkspace(files.Session("local"));
        var draft = workspace.Create("Finished corrections");
        string firstPath = workspace.ActivePath!;
        Edit(firstPath, 0, 30);
        var review = workspace.Prepare();
        var choices = new Dictionary<string, DraftResolution>();
        Assert.True(workspace.CheckIn(review, choices, review.Merge.Apply(choices), keepEditing: true));
        string finalPath = workspace.ActivePath!;
        Edit(finalPath, 1, 90);
        var closed = workspace.Active!;
        Assert.Throws<InvalidOperationException>(() => workspace.Remove(closed));
        workspace.Dispose();
        var other = workspace.Create("Other draft");
        byte[] shared = File.ReadAllBytes(files.Master);

        Assert.True(workspace.Remove(closed));

        Assert.DoesNotContain(workspace.List(), item => item.Id == draft.Id);
        Assert.Equal(other.Id, Assert.Single(workspace.List()).Id);
        Assert.False(File.Exists(firstPath));
        Assert.False(File.Exists(finalPath));
        Assert.Equal(shared, File.ReadAllBytes(files.Master));
        Assert.Equal(30, Value(files.Shared.ReadDocument(), 0));
        Assert.Equal(2, Value(files.Shared.ReadDocument(), 1));
        Assert.Equal(files.Original, File.ReadAllBytes(files.Production));
    }

    [Fact]
    public void IndependentDraftsResumeAndMergeDifferentTemplatesThenContinueFromTheNewSharedSave()
    {
        using var files = new Files();
        using var alice = new NamedDraftWorkspace(files.Session("Alice"));
        using var bob = new NamedDraftWorkspace(files.Session("Bob"));
        var retained = alice.Create("Switch work");
        Edit(alice.ActivePath, 0, 10);
        string path = alice.ActivePath!;
        alice.Dispose();
        Assert.Throws<IOException>(() => Edit(path, 0, 99));
        bob.Create("Site work");
        Edit(bob.ActivePath, 1, 20);
        var bobReview = bob.Prepare();
        var choices = new Dictionary<string, DraftResolution>();
        Assert.True(bob.CheckIn(bobReview, choices, bobReview.Merge.Apply(choices), keepEditing: false));
        Assert.Null(bob.Active);

        alice.Open(retained.Id);
        var review = alice.Prepare();
        Assert.Empty(review.Merge.Conflicts);
        var approved = review.Merge.Apply(choices);
        Assert.Equal(10, Value(approved, 0));
        Assert.Equal(20, Value(approved, 1));
        Assert.True(alice.CheckIn(review, choices, approved, keepEditing: true));
        Assert.Equal(20, Value(new SqliteWorkingLibrary(alice.ActivePath).ReadDocument(), 1));
        Edit(alice.ActivePath, 0, 11);
        var next = alice.Prepare();
        Assert.Empty(next.Merge.Conflicts);
        Assert.True(alice.CheckIn(next, choices, next.Merge.Apply(choices), keepEditing: false));
        Assert.Equal(11, Value(files.Shared.ReadDocument(), 0));
        Assert.True(File.Exists(path));
        Assert.Equal(files.Original, File.ReadAllBytes(files.Production));
        Assert.Single(files.Shared.Releases());
        files.Shared.Verify();
    }

    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, 20)]
    public void ConflictMustBeResolvedAndStaleSharedReviewCannotCheckIn(bool keepDraft, int expected)
    {
        using var files = new Files();
        using var draft = new NamedDraftWorkspace(files.Session("draft"));
        using var shared = files.Session("checkout");
        draft.Create("Anchor updates");
        Edit(draft.ActivePath, 0, 10);
        shared.CheckOut();
        Edit(shared.LocalPath, 0, 20);
        shared.CheckIn();
        var review = draft.Prepare();
        var conflict = Assert.Single(review.Merge.Conflicts);
        Assert.Contains("10", conflict.Draft);
        Assert.Contains("20", conflict.Shared);
        Assert.Throws<ArgumentException>(() => review.Merge.Apply(new Dictionary<string, DraftResolution>()));
        var choices = new Dictionary<string, DraftResolution> { [conflict.Id] = keepDraft ? DraftResolution.Draft : DraftResolution.Shared };
        var approved = review.Merge.Apply(choices);
        shared.CheckOut();
        Edit(shared.LocalPath, 1, 99);
        shared.CheckIn();
        Assert.Throws<IOException>(() => draft.CheckIn(review, choices, approved, keepEditing: false));
        Assert.Equal(10, Value(new SqliteWorkingLibrary(draft.ActivePath).ReadDocument(), 0));

        review = draft.Prepare();
        Assert.True(draft.CheckIn(review, choices, review.Merge.Apply(choices), keepEditing: false));
        Assert.Equal(expected, Value(files.Shared.ReadDocument(), 0));
        Assert.Equal(99, Value(files.Shared.ReadDocument(), 1));
        Assert.Equal(files.Original, File.ReadAllBytes(files.Production));
    }

    [Fact]
    public void DraftCannotPublishOrResurrectSharedRetirement()
    {
        using var files = new Files();
        using var draft = new NamedDraftWorkspace(files.Session("draft"));
        using var shared = files.Session("checkout");
        draft.Create("Offline work");
        Edit(draft.ActivePath, 1, 10);
        Assert.Throws<InvalidOperationException>(() => new SqliteWorkingLibrary(draft.ActivePath).PreparePublication("Release", ""));
        shared.CheckOut();
        var library = new SqliteWorkingLibrary(shared.LocalPath);
        var retirement = TemplateRetirement.Prepare(library.ReadDocument(), new TemplateEditor.DisplayTemplate { Name = "Standalone" });
        TemplateRetirementStore.Retire(retirement);
        shared.CheckIn();
        var review = draft.Prepare();
        var choice = new Dictionary<string, DraftResolution> { [Assert.Single(review.Merge.Conflicts).Id] = DraftResolution.Draft };
        Assert.Throws<InvalidOperationException>(() => draft.CheckIn(review, choice, review.Merge.Apply(choice), keepEditing: false));
        Assert.Single(files.Shared.Retirements());
        Assert.Equal(files.Original, File.ReadAllBytes(files.Production));
    }
}
#endif
