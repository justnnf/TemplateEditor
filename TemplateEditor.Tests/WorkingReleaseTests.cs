using System.Text;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class WorkingReleaseTests
{
    private sealed class Files : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "TemplateReleaseTests", Guid.NewGuid().ToString("N"));
        public string Source => Path.Combine(Root, "production.json");
        public SqliteWorkingLibrary Library { get; }
        public Files() { Directory.CreateDirectory(Root); File.WriteAllText(Source, "{\"SimpleTemplates\":[{\"Name\":\"Original\",\"TemplateType\":\"Test\",\"DefaultFieldValues\":{\"n\":1.00e+0}}],\"GroupTemplates\":[],\"extra\":true}", new UTF8Encoding(true)); Library = SqliteWorkingLibrary.Import(Source, Path.Combine(Root, "working.sqlite")); }
        public byte[] Edit(string name) { var doc = Library.ReadDocument(); doc.SetValue("/SimpleTemplates/0/Name", name); doc.Save(); return doc.GetUtf8(); }
        public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(Root, true); }
    }
    [Fact]
    public void ReviewAndHistoryLeaveProductionUnchangedAndMigrationRunsOnce()
    {
        using var files = new Files(); byte[] original = File.ReadAllBytes(files.Source); var info = files.Library.Info(); files.Edit("Edited");
        var plan = files.Library.PreparePublication("1.0", "First release");
        Assert.Equal(original, File.ReadAllBytes(files.Source)); Assert.Single(files.Library.Releases());
        Assert.Contains(plan.Changes, item => item.Field.Contains("Name") && item.Before.Contains("Original") && item.After.Contains("Edited"));
        string backup = files.Library.DatabasePath + ".before-publishing.sqlite"; Assert.True(File.Exists(backup)); var time = File.GetLastWriteTimeUtc(backup);
        files.Library.EnsurePublishingSchema(); Assert.Equal(time, File.GetLastWriteTimeUtc(backup)); Assert.Equal(info.ImportHash, files.Library.Info().ImportHash);
    }
    [Fact]
    public void PublishAndRollbackPreserveExactArtifactBytesAndWorkingDrafts()
    {
        using var files = new Files(); byte[] original = File.ReadAllBytes(files.Source); var baseline = files.Library.Releases().Single();
        byte[] candidate = files.Edit("Released"); var plan = files.Library.PreparePublication("1.0", "notes");
        var released = files.Library.Publish(plan); Assert.Equal("Published", released.State); Assert.Equal(candidate, File.ReadAllBytes(files.Source));
        byte[] draft = files.Edit("Future draft"); long commit = files.Library.Info().CommitId;
        var rollback = files.Library.PreparePublication("1.1 rollback", "revert", baseline.Id); files.Library.Publish(rollback);
        Assert.Equal(original, File.ReadAllBytes(files.Source)); Assert.Equal(draft, files.Library.ReadDocument().GetUtf8()); Assert.Equal(commit, files.Library.Info().CommitId);
        Assert.Equal(3, files.Library.Releases().Count); Assert.Equal(2, files.Library.Releases()[0].Number);
        Assert.Throws<ArgumentException>(() => files.Library.PreparePublication("1.0", "duplicate"));
        files.Library.Verify();
    }
    [Fact]
    public void SuggestedNotesDescribeTheReviewedCopyAndCanBeEditedBeforePublication()
    {
        using var files = new Files();
        byte[] before = File.ReadAllBytes(files.Source);
        byte[] candidate = files.Edit("Edited");
        var plan = files.Library.PreparePublication("Draft label", null);
        string notes = plan.Summary.SuggestedNotes();
        Assert.Contains("Updated Original to Edited", notes);
        Assert.Single(files.Library.Releases());
        Assert.Equal(before, File.ReadAllBytes(files.Source));
        plan = plan with { Release = plan.Release with { Label = "Final label", Notes = notes + "\nReviewed by the administrator." } };
        var published = files.Library.Publish(plan);
        Assert.Equal("Final label", published.Label);
        Assert.EndsWith("Reviewed by the administrator.", published.Notes);
        Assert.NotNull(published.CompletedUtc);
        Assert.Equal(candidate, File.ReadAllBytes(files.Source));
        var baseline = files.Library.Releases().Single(item => item.State == "Baseline");
        var republish = files.Library.PreparePublication("Earlier copy", null, baseline.Id);
        Assert.StartsWith("Republish " + baseline.Version, republish.Summary.SuggestedNotes(baseline.Version));
        Assert.Contains("Updated Edited to Original", republish.Summary.SuggestedNotes(baseline.Version));
    }
    [Fact]
    public void StaleWorkingOrProductionReviewCannotPublish()
    {
        using var files = new Files(); var plan = files.Library.PreparePublication("one", ""); files.Edit("Changed after review");
        Assert.Throws<IOException>(() => files.Library.Publish(plan)); Assert.Single(files.Library.Releases());
        plan = files.Library.PreparePublication("two", ""); File.AppendAllText(files.Source, " "); byte[] external = File.ReadAllBytes(files.Source);
        Assert.Throws<IOException>(() => files.Library.Publish(plan)); Assert.Equal(external, File.ReadAllBytes(files.Source)); Assert.Single(files.Library.Releases());
        Assert.Throws<IOException>(() => files.Library.PreparePublication("three", ""));
    }
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FailureBeforeReplacementKeepsProductionAndRecordsFailure(int step)
    {
        using var files = new Files(); var original = File.ReadAllBytes(files.Source); files.Edit("Candidate"); var plan = files.Library.PreparePublication("failure", "");
        Assert.Throws<IOException>(() => files.Library.Publish(plan, current => { if ((int)current == step) throw new IOException("simulated interruption"); }));
        Assert.Equal(original, File.ReadAllBytes(files.Source)); Assert.Equal("Failed", files.Library.Releases()[0].State); Assert.Empty(Directory.GetFiles(files.Root, "*.tmp"));
    }
    [Fact]
    public void FailureAfterReplacementReconcilesWithoutRewritingProduction()
    {
        using var files = new Files(); var candidate = files.Edit("Candidate"); var plan = files.Library.PreparePublication("recover", "");
        Assert.Throws<IOException>(() => files.Library.Publish(plan, step => { if (step == PublicationStep.ProductionWritten) throw new IOException("simulated interruption"); }));
        Assert.Equal("Prepared", files.Library.Releases()[0].State); Assert.Equal(candidate, File.ReadAllBytes(files.Source));
        Assert.Throws<IOException>(() => files.Library.PreparePublication("blocked", "")); var time = File.GetLastWriteTimeUtc(files.Source);
        files.Library.ReconcilePublication(plan.Release.Id); Assert.Equal("Published", files.Library.Releases()[0].State); Assert.Equal(time, File.GetLastWriteTimeUtc(files.Source));
    }
    [Fact]
    public void ExternalWriteDuringStagingIsPreserved()
    {
        using var files = new Files(); files.Edit("Candidate"); var plan = files.Library.PreparePublication("race", ""); byte[] external = Encoding.UTF8.GetBytes("external change");
        Assert.Throws<IOException>(() => files.Library.Publish(plan, step => { if (step == PublicationStep.Staged) File.WriteAllBytes(files.Source, external); }));
        Assert.Equal(external, File.ReadAllBytes(files.Source)); Assert.Equal("Failed", files.Library.Releases()[0].State);
    }
    [Fact]
    public void MissingProductionIsOnlyCreatedByExplicitPublish()
    {
        using var files = new Files(); byte[] bytes = files.Edit("Offline work"); File.Delete(files.Source);
        var plan = files.Library.PreparePublication("new production", ""); Assert.False(File.Exists(files.Source));
        files.Library.Publish(plan); Assert.Equal(bytes, File.ReadAllBytes(files.Source));
    }
    [Fact]
    public void ConflictingInterruptedAttemptCanBeRecordedThenExplicitlyRolledBack()
    {
        using var files = new Files(); var baseline = files.Library.Releases()[0]; var original = File.ReadAllBytes(files.Source);
        files.Edit("Candidate"); var plan = files.Library.PreparePublication("interrupted", "");
        Assert.Throws<IOException>(() => files.Library.Publish(plan, step => { if (step == PublicationStep.ProductionWritten) throw new IOException("stop"); }));
        File.WriteAllText(files.Source, "invalid external content"); var external = File.ReadAllBytes(files.Source);
        files.Library.ReconcilePublication(plan.Release.Id); Assert.Equal("Conflict", files.Library.Releases()[0].State); Assert.Equal(external, File.ReadAllBytes(files.Source));
        var rollback = files.Library.PreparePublication("recover baseline", "", baseline.Id); files.Library.Publish(rollback);
        Assert.Equal(original, File.ReadAllBytes(files.Source)); Assert.True(files.Library.Releases()[0].IsCurrent); Assert.False(files.Library.Releases().Last().IsCurrent);
    }
    [Fact]
    public void ReleaseIntegrityVerificationDetectsArtifactMetadataCorruption()
    {
        using var files = new Files(); files.Library.Releases();
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + files.Library.DatabasePath); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "UPDATE releases SET content_hash='wrong'"; command.ExecuteNonQuery();
        Assert.Throws<InvalidDataException>(() => files.Library.Verify());
    }
}
