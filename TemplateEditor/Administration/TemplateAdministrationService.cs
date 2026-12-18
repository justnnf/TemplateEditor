using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ArcGIS.Desktop.Framework;
using ProMessageBox = ArcGIS.Desktop.Framework.Dialogs.MessageBox;

namespace TemplateEditor.Administration;

internal static class TemplateAdministrationService
{
	private static bool _isOpen;
	public static async Task OpenNamedDraftsAsync()
	{
		if (_isOpen) return;
		_isOpen = true;
		try
		{
			if (string.IsNullOrWhiteSpace(TemplateWorkingLibrary.SelectedPath))
				throw new InvalidOperationException("Select a portable working library in Template Settings before creating named drafts.");
			string path = ConfiguredPath(), master = TemplateWorkingLibrary.SelectedPath;
			var workspace = TemplateWorkingLibrary.Drafts();
			var shared = TemplateWorkingLibrary.Selected();
			void CheckContext()
			{
				CheckLibrary(path);
				if (!string.Equals(master, TemplateWorkingLibrary.SelectedPath, StringComparison.OrdinalIgnoreCase))
					throw new IOException("The selected library changed. Reopen Named Drafts.");
			}
			var window = new NamedDraftWindow(FrameworkApplication.Current.MainWindow, workspace, async (owner, keepEditing) =>
			{
				CheckContext();
				var review = await Task.Run(workspace.Prepare);
				var choices = new System.Collections.Generic.Dictionary<string, DraftResolution>();
				if (review.Merge.Conflicts.Count > 0)
				{
					var conflictWindow = new DraftConflictWindow(owner, review.Merge.Conflicts);
					if (conflictWindow.ShowDialog() != true) return "Check-in canceled. Your draft is saved locally.";
					choices = conflictWindow.Choices;
				}
				var merged = await Task.Run(() => review.Merge.Apply(choices));
				var changes = await Task.Run(() => SqliteWorkingLibrary.CompareWorkingCopies(review.Shared, merged));
				if (!await ReviewAsync(review.Shared, merged, owner,
					"Check in " + review.Draft.Name + " to update the shared working library. Publish from the shared library when you want editors to receive the changes.",
					"Check in draft", "Administration - Review draft check-in", changes, "I reviewed the changes to the shared working library.", checkWritable: false))
					return "Check-in canceled. Your draft is saved locally.";
				CheckContext();
				bool rebased = await Task.Run(() => workspace.CheckIn(review, choices, merged, keepEditing));
				if (!rebased) return "Check-in completed. The local draft could not be refreshed, so its prior copy is still open.";
				string status = keepEditing ? "Checked in. Your draft is open and based on the new shared save." : "Checked in. You are viewing the shared working library.";
				try { await Task.Run(shared.Refresh); }
				catch (IOException exception) { return status + "\nThe local shared snapshot could not refresh. " + exception.Message; }
				return status;
			}, EditorDockpaneViewModel.ReloadConfig);
			window.ShowDialog();
		}
		catch (Exception exception) { LogService.LogException("Named Drafts could not open.", exception); DialogService.Show(exception.Message, "Named Drafts"); }
		finally { _isOpen = false; }
	}

	public static Task CreateAsync() => OpenAsync(null);
	public static Task EditAsync(DisplayTemplate template) => template?.IsRetired == true ? Task.CompletedTask : OpenAsync(template);
	public static Task ReplaceFromSelectionAsync(DisplayTemplate template) =>
		template is { CanPlace: true, IsGroupChild: false, HasChildTemplates: true } ? OpenAsync(template, replace: true) : Task.CompletedTask;

	public static async Task DeleteAsync(DisplayTemplate target)
	{
		if (_isOpen || target is not { CanPlace: true, IsGroupChild: false }) return;
		_isOpen = true;
		try
		{
			string path = ConfiguredPath(), master = TemplateWorkingLibrary.SelectedPath, draft = TemplateWorkingLibrary.ActiveDraftName;
			var document = await Task.Run(() => TemplateWorkingLibrary.Load(path));
			var plan = await Task.Run(() => TemplateLibraryMaintenance.Delete(document, target));
			var owner = FrameworkApplication.Current.MainWindow;
			if (!await ReviewAsync(document, plan.Proposed, owner, plan.Explanation,
				"Continue to confirmation", "Administration - Review deletion", plan.Changes)) return;
			if (ProMessageBox.Show(owner, $"Permanently delete '{target.Name}' from this working library?\n\n" +
				"It will be removed from the library without a retirement entry. Earlier library revisions remain available.",
				"Confirm permanent deletion", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
			CheckEditingContext(path, master, draft, document);
			await Task.Run(() => plan.Proposed.Save("Delete template: " + target.Name));
			EditorDockpaneViewModel.ReloadConfig();
			DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(plan.Proposed, "Template deleted."), "Template Administration", FeedbackSeverity.Success);
		}
		catch (Exception exception) { LogService.LogException("Template deletion failed.", exception); DialogService.Show(exception.Message, "Template Deletion"); }
		finally { _isOpen = false; }
	}
	public static async Task RestoreAsync(DisplayTemplate target)
	{
		if (_isOpen || target is not { IsRetired: true, IsGroupChild: false } || string.IsNullOrEmpty(target.RetirementId)) return;
		_isOpen = true;
		try
		{
			RequireSharedRetirement();
			string path = ConfiguredPath(), master = TemplateWorkingLibrary.SelectedPath;
			var library = await Task.Run(() => TemplateWorkingLibrary.Open(path));
			void CheckContext() { CheckLibrary(path); if (!string.Equals(master, TemplateWorkingLibrary.SelectedPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("The selected library changed. Reopen Restore."); PortableWorkingLibrary.AssertWritable(library.DatabasePath); }
			CheckContext(); var document = await Task.Run(library.ReadDocument);
			var catalog = await Task.Run(() => library.ReadBrowseCatalog(document));
			if (!catalog.Retired.Any(item => item.LibraryTemplateId == target.LibraryTemplateId && item.RetirementId == target.RetirementId)) throw new IOException("This retirement is no longer current. Reload Templates.");
			var entry = await Task.Run(() => library.Hydrate(library.Retirements().Single(item => item.Record.Id == target.RetirementId)));
			var plan = await Task.Run(() => TemplateRetirement.PrepareRestore(document, entry.Record));
			if (!await ReviewAsync(document, plan.Proposed, FrameworkApplication.Current.MainWindow, plan.Explanation, "Restore template", "Administration - Review restore", TemplateRetirement.ReviewChanges(plan.Record, restoring: true))) return;
			CheckContext(); await Task.Run(() => TemplateRetirementStore.Restore(entry, plan));
			EditorDockpaneViewModel.ReloadConfig();
			DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(plan.Proposed, "Template restored."), "Template Administration", FeedbackSeverity.Success);
		}
		catch (Exception exception) { LogService.LogException("Template restore failed.", exception); DialogService.Show(exception.Message, "Template Restore"); }
		finally { _isOpen = false; }
	}
	public static async Task ViewHistoryAsync(DisplayTemplate target)
	{
		if (_isOpen) return; _isOpen = true;
		try
		{
			string path = ConfiguredPath(), selectedMaster = TemplateWorkingLibrary.SelectedPath;
			var library = await Task.Run(() => TemplateWorkingLibrary.Open(path));
			var document = await Task.Run(library.ReadDocument);
			string identity = library.HistoryIdentity(document, target);
			var entries = await Task.Run(() => library.TemplateHistory(identity));
			void CheckContext()
			{
				CheckLibrary(path);
				if (!string.Equals(selectedMaster, TemplateWorkingLibrary.SelectedPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("The selected working library changed. Reopen History from the template library.");
			}
			bool CanEdit() { try { PortableWorkingLibrary.AssertWritable(library.DatabasePath); return true; } catch { return false; } }
			var current = entries.FirstOrDefault(item => item.IsCurrent) ?? entries[0];
			var window = new TemplateHistoryWindow(FrameworkApplication.Current.MainWindow, current.Name, current.Kind, entries,
				async () => { CheckContext(); return await Task.Run(() => library.TemplateHistory(identity)); },
				(selected, baseline) => Task.Run(() => library.CompareTemplateHistory(selected, baseline)),
				async (selected, owner) =>
				{
					CheckContext(); PortableWorkingLibrary.AssertWritable(library.DatabasePath);
					var original = await Task.Run(library.ReadDocument);
					var plan = await Task.Run(() => library.PrepareTemplateRevisionRestore(original, selected));
					if (!plan.Proposed.HasChanges) { DialogService.ShowToast("This template already matches the selected revision.", "Template History", FeedbackSeverity.Success); return false; }
					if (!await ReviewAsync(original, plan.Proposed, owner, plan.Explanation, "Restore working revision", "Administration - Review revision restore", plan.Changes)) return false;
					CheckContext();
					await Task.Run(() => plan.Proposed.Save("Restore template revision " + selected.CommitId + ": " + selected.Name));
					EditorDockpaneViewModel.ReloadConfig();
					DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(plan.Proposed, "Template revision restored."), "Template History", FeedbackSeverity.Success);
					return true;
				}, CanEdit);
			window.ShowDialog();
		}
		catch (Exception exception) { LogService.LogException("Template history could not be opened.", exception); DialogService.Show(exception.Message, "Template History"); }
		finally { _isOpen = false; }
	}
	public static async Task OpenWorkingLibraryAsync()
	{
		if (_isOpen) return; _isOpen = true;
		try
		{
			string production = AddinConfiguration.TemplateConfigFilePath;
			var selected = string.IsNullOrWhiteSpace(TemplateWorkingLibrary.SelectedPath) ? null : TemplateWorkingLibrary.Selected();
			if (TemplateWorkingLibrary.ActiveDraftName != null)
				throw new InvalidOperationException("Use Named Drafts to check in or keep the open draft before using the shared checkout.");
			string paths = "Working master: " + (selected?.MasterPath ?? "Automatic local library") + "\nLocal snapshot: " + (selected?.LocalPath ?? (string.IsNullOrWhiteSpace(production) ? "Not imported" : TemplateWorkingLibrary.DatabaseFor(production))) + "\nProduction JSON: " + (string.IsNullOrWhiteSpace(production) ? "Not configured" : production);
			string Destination(string title)
			{
				var dialog = new Microsoft.Win32.SaveFileDialog { Title = title, Filter = "SQLite library (*.sqlite)|*.sqlite", DefaultExt = ".sqlite", FileName = "TemplateLibrary.sqlite", OverwritePrompt = true };
				return dialog.ShowDialog(FrameworkApplication.Current.MainWindow) == true ? dialog.FileName : null;
			}
			var window = new WorkingLibraryWindow(FrameworkApplication.Current.MainWindow, paths,
				() => Task.Run(() => selected?.Status() ?? "Automatic local library. Save library copy to create a portable master, then select it in Template Settings > Working Library. Existing local editing remains available."),
				async command =>
				{
					if (command is "copy" or "recover")
					{
						string destination = Destination(command == "copy" ? "Save portable library copy" : "Save recovery copy and release checkout"); if (destination == null) return;
						if (command == "recover") { if (selected == null) throw new InvalidOperationException("Select a portable library first."); await Task.Run(() => selected.SaveAndReleaseRecovery(destination)); }
						else await Task.Run(() => PortableWorkingLibrary.CopyLibrary(TemplateWorkingLibrary.Open(production), destination));
						DialogService.ShowToast("Library copy saved to " + destination + ". Select it in Template Settings when ready. Production JSON is unchanged.", "Working Library", FeedbackSeverity.Success);
					}
					else if (command == "import")
					{
						var input = new Microsoft.Win32.OpenFileDialog { Title = "Import production JSON into a new working library", Filter = "JSON config (*.json)|*.json", CheckFileExists = true };
						if (input.ShowDialog(FrameworkApplication.Current.MainWindow) != true) return;
						string destination = Destination("Create portable working library"); if (destination == null) return;
						string inputPath = input.FileName;
						await Task.Run(() =>
						{
							string temporary = Path.Combine(AddinConfiguration.LocalUserDataDirectoryPath, "WorkingLibraries", "portable-import-" + Guid.NewGuid().ToString("N") + ".sqlite");
							try { PortableWorkingLibrary.CopyLibrary(SqliteWorkingLibrary.Import(inputPath, temporary), destination); }
							finally { if (File.Exists(temporary)) File.Delete(temporary); }
						});
						DialogService.ShowToast("Working library created. Select it in Template Settings > Working Library. The imported JSON and retirement archives were retained.", "Working Library", FeedbackSeverity.Success);
					}
					else
					{
						if (selected == null) throw new InvalidOperationException("Select a portable SQLite file in Template Settings > Working Library first.");
						await Task.Run(() => { switch (command) { case "checkout": selected.CheckOut(); break; case "resume": selected.Resume(); break; case "checkin": selected.CheckIn(); break; case "refresh": selected.Refresh(); break; default: throw new ArgumentException("Unknown library action."); } });
					}
					if (AddinConfiguration.HasValidTemplateConfigPath()) EditorDockpaneViewModel.ReloadConfig();
				}, command => command switch
				{
					"import" => true,
					"copy" => AddinConfiguration.HasValidTemplateConfigPath(),
					"checkout" => selected != null && !selected.IsCheckedOut && !selected.HasRecovery,
					"resume" => selected != null && !selected.IsCheckedOut && selected.HasRecovery,
					"checkin" => selected?.IsCheckedOut == true,
					"refresh" => selected != null && !selected.HasRecovery && !selected.IsCheckedOut,
					"recover" => selected?.HasRecovery == true,
					_ => false
				});
			window.ShowDialog();
			if (AddinConfiguration.HasValidTemplateConfigPath()) EditorDockpaneViewModel.ReloadConfig();
		}
		catch (Exception exception) { LogService.LogException("Working-library operation failed.", exception); DialogService.Show(exception.Message, "Working Library"); }
		finally { _isOpen = false; }
	}
	public static async Task OpenReleasesAsync()
	{
		if (_isOpen) return; _isOpen = true;
		try
		{
			string path = ConfiguredPath(), master = TemplateWorkingLibrary.SelectedPath;
			var library = await Task.Run(() => TemplateWorkingLibrary.Open(path));
			var releases = await Task.Run(() => library.Releases());
			var revisions = await Task.Run(library.WorkingRevisions);
			bool writable;
			try { PortableWorkingLibrary.AssertWritable(library.DatabasePath); writable = true; }
			catch (InvalidOperationException) { writable = false; }
			catch (IOException) { writable = false; }
			void CheckContext()
			{
				CheckLibrary(path);
				if (!string.Equals(master, TemplateWorkingLibrary.SelectedPath, StringComparison.OrdinalIgnoreCase))
					throw new IOException("The selected working library changed. Reopen Library History.");
				PortableWorkingLibrary.AssertWritable(library.DatabasePath);
			}
			var window = new ReleaseHistoryWindow(FrameworkApplication.Current.MainWindow, path, releases, async (target, owner) =>
			{
				CheckContext();
				long next = releases.Max(item => item.Number) + 1;
				string label = target == null ? "Release " + next : "Republish " + target.Number + " as " + next;
				while (releases.Any(item => string.Equals(item.Label, label, StringComparison.OrdinalIgnoreCase))) label += " (new)";
				// Generate notes from the exact candidate that will be reviewed and published.
				var plan = await Task.Run(() => library.PreparePublication(label, null, target?.Id));
				var details = new ReleaseDetailsWindow(owner, label,
					target == null ? "Send the current working templates to editors. Review the changes before confirming."
						: "Send the templates from " + target.Version + " to editors again.", plan.Summary.SuggestedNotes(target?.Version));
				if (details.ShowDialog() != true) return false;
				string releaseName = details.ReleaseName.Trim();
				if (releases.Any(item => string.Equals(item.Label, releaseName, StringComparison.OrdinalIgnoreCase)))
					throw new ArgumentException("That release name is already in Library History. Choose a unique name.");
				plan = plan with { Release = plan.Release with { Label = releaseName, Notes = details.Notes.Trim() } };
				var report = await CommonFunctions.ValidateConfigurationAsync(TemplateConfigDocument.FromUtf8(plan.Bytes).ReadConfig());
				string source = target == null ? "Working revision " + plan.WorkingCommit : "Earlier release " + target.Version;
				string findings = "This will send " + source + " to editors using the production file below.\n" + path + "\n\n" + (report.Errors.Any() ? "Resolve the configuration errors before publishing.\n" : "") + report.CopyText;
				if (new TemplateSaveReviewWindow(owner, plan.Changes, findings, !report.Errors.Any(), target == null ? "Publish to editors" : "Republish to editors", "Administration - Review production changes", requireAcknowledgement: true, publication: plan.Summary).ShowDialog() != true) return false;
				CheckContext();
				var published = await Task.Run(() => library.Publish(plan));
				EditorDockpaneViewModel.ReloadConfig();
				DialogService.ShowToast("Published " + published.Version + ". Production JSON was updated.", "Template Administration", FeedbackSeverity.Success);
				return true;
			}, async release => { CheckContext(); return await Task.Run(() => library.ReconcilePublication(release.Id)); }, revisions, async (selected, owner) =>
			{
				CheckContext();
				var current = await Task.Run(library.ReadDocument);
				var plan = await Task.Run(() => library.PrepareWorkingRestore(current, selected));
				if (!plan.Proposed.HasChanges)
				{
					DialogService.Show("The working templates already match this save.", "Library History");
					return false;
				}
				if (!await ReviewAsync(current, plan.Proposed, owner, plan.Explanation, "Restore working copy", "Administration - Review working restore", plan.Changes,
					"I understand this restores the entire working template list to the selected save.")) return false;
				CheckContext();
				await Task.Run(() => plan.Proposed.Save("Restore working copy from revision " + selected.Commit));
				DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(plan.Proposed, "Working copy restored."), "Library History", FeedbackSeverity.Success);
				return true;
			}, writable, TemplateWorkingLibrary.ActiveDraftName);
			window.ShowDialog();
			EditorDockpaneViewModel.ReloadConfig();
		}
		catch (Exception exception) { LogService.LogException("Template release operation failed.", exception); DialogService.Show(exception.Message, "Template Releases"); }
		finally { _isOpen = false; }
	}

    public static async Task OpenHealthAsync()
    {
        if (_isOpen) return;
        bool reopen;
        do
        {
            reopen = false; DisplayTemplate target = null; _isOpen = true;
            try
            {
                string path = ConfiguredPath(), master = TemplateWorkingLibrary.SelectedPath;
                var library = await Task.Run(() => TemplateWorkingLibrary.Open(path));
                var current = await Task.Run(library.ReadDocument);
                var baseline = await Task.Run(library.ReadPublishedBaseline);
                var map = ArcGIS.Desktop.Mapping.MapView.Active;
                var report = await CommonFunctions.ValidateConfigurationAsync(current.ReadConfig());
                var previous = await CommonFunctions.ValidateConfigurationAsync(baseline.ReadConfig());
                bool sameMap = ReferenceEquals(map, ArcGIS.Desktop.Mapping.MapView.Active);
                var health = LibraryHealthReports.Compare(current, report.HealthFindings, sameMap ? baseline : null, sameMap ? previous.HealthFindings : null,
                    "Working revision " + current.WorkingState.CommitId + " compared with the last recorded production release. Retired templates are excluded from the candidate. Map checks describe the active map. " + (sameMap ? "Use Coverage findings for checks that were skipped." : "The active map changed; findings are not classified as new or existing. Refresh to compare again."));
                bool editable; try { PortableWorkingLibrary.AssertWritable(library.DatabasePath); editable = true; } catch { editable = false; }
                var window = new LibraryHealthWindow(FrameworkApplication.Current.MainWindow, health, editable);
                if (window.ShowDialog() == true)
                {
                    if (window.SelectedTarget != null)
                    {
                        CheckLibrary(path);
                        if (!string.Equals(master, TemplateWorkingLibrary.SelectedPath, StringComparison.OrdinalIgnoreCase) || (await Task.Run(library.Info)).CommitId != current.WorkingState.CommitId)
                            throw new IOException("The working library changed. Refresh Library health before opening a template.");
                    }
                    target = window.SelectedTarget; reopen = window.RefreshRequested || target != null;
                }
            }
            catch (Exception exception) { LogService.LogException("Library health report failed.", exception); DialogService.Show(exception.Message, "Library Health"); }
            finally { _isOpen = false; }
            if (target != null) await EditAsync(target);
        } while (reopen);
    }

	public static async Task VerifyWorkingLibraryAsync()
	{
		if (_isOpen) return; _isOpen = true;
		try
		{
			string path = ConfiguredPath();
			var result = await Task.Run(() => { var library = TemplateWorkingLibrary.Open(path); return (Info: library.Info(), Report: library.Verify()); });
			DialogService.Show($"Working library: {result.Info.DatabasePath}\nWorking revision: {result.Info.CommitId}\nActive entries: {result.Info.Templates}\nRetirement records: {result.Info.Retirements}\n\nVerified {result.Report.Snapshots} snapshots and {result.Report.Links} group-part assignments. The imported config reconstructs byte for byte.\nProduction still matches the imported baseline: {(result.Report.ProductionMatchesImport ? "Yes" : "No - production differs or is unavailable")}\n\nProduction JSON is not written by working-library saves. Use Library History and Publishing to review and explicitly publish a release.", "Working Library Verification");
		}
		catch (Exception exception) { LogService.LogException("Working-library verification failed.", exception); DialogService.Show(exception.Message, "Working Library Verification"); }
		finally { _isOpen = false; }
	}

	public static async Task ExportPreviewAsync()
	{
		if (_isOpen) return; _isOpen = true;
		try
		{
			string path = ConfiguredPath();
			var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Export working JSON preview", Filter = "JSON config (*.json)|*.json", DefaultExt = ".json", FileName = Path.GetFileNameWithoutExtension(path) + ".working-preview.json", OverwritePrompt = false };
			if (dialog.ShowDialog(FrameworkApplication.Current.MainWindow) != true) return;
			string destination = dialog.FileName;
			CheckLibrary(path);
			var library = await Task.Run(() =>
			{
				var workingLibrary = TemplateWorkingLibrary.Open(path);
				workingLibrary.ValidatePreviewDestination(destination);
				return workingLibrary;
			});
			bool overwrite = File.Exists(destination);
			if (overwrite && ProMessageBox.Show(FrameworkApplication.Current.MainWindow,
				$"Replace the existing JSON file?\n\n{destination}", "Overwrite working preview",
				MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
			CheckLibrary(path);
			await Task.Run(() => library.ExportPreview(destination, overwrite));
			DialogService.ShowToast("Working preview exported to:\n" + destination, "Template Administration", FeedbackSeverity.Success);
		}
		catch (Exception exception) { LogService.LogException("Working preview export failed.", exception); DialogService.Show(exception.Message, "Export Working Preview"); }
		finally { _isOpen = false; }
	}

	private static string ConfiguredPath()
	{
		AddinConfiguration.ReloadUserSettingsIfMissing();
		if (!AddinConfiguration.HasValidTemplateConfigPath()) throw new InvalidOperationException("Choose a template config in Template Settings first.");
		return string.IsNullOrWhiteSpace(AddinConfiguration.TemplateConfigFilePath) ? null : Path.GetFullPath(AddinConfiguration.TemplateConfigFilePath);
	}
	private static void CheckLibrary(string path)
	{
		if (!string.Equals(ConfiguredPath(), path, StringComparison.OrdinalIgnoreCase)) throw new IOException("The configured library changed. Reopen this operation from the Templates library.");
	}

	public static async Task DuplicateAsync(DisplayTemplate target)
	{
		if (_isOpen || target?.IsRetired == true) return; _isOpen = true;
		try
		{
			string path = ConfiguredPath(); var document = await Task.Run(() => TemplateWorkingLibrary.Load(path));
			var source = TemplateLibraryMaintenance.ResolveTarget(document, target);
			var window = new DuplicateTemplateWindow(FrameworkApplication.Current.MainWindow, source, TemplateLibraryMaintenance.Categories(document), async (name, category, owner) =>
			{
				CheckLibrary(path);
				var plan = await Task.Run(() => TemplateLibraryMaintenance.Duplicate(document, source, name, category));
				if (!await ReviewAsync(document, plan.Proposed, owner, plan.Explanation, "Create duplicate", "Administration - Review duplicate", plan.Changes)) return false;
				CheckLibrary(path); await Task.Run(() => plan.Proposed.Save("Duplicate template: " + name.Trim()));
				EditorDockpaneViewModel.ReloadConfig();
				DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(plan.Proposed, "Created '" + name.Trim() + "'."), "Template Administration", FeedbackSeverity.Success);
				return true;
			});
			window.ShowDialog();
		}
		catch (Exception exception) { LogService.LogException("Template duplication failed.", exception); DialogService.Show(exception.Message, "Duplicate Template"); }
		finally { _isOpen = false; }
	}

	public static async Task ManageCategoriesAsync()
	{
		if (_isOpen) return; _isOpen = true;
		try
		{
			string path = ConfiguredPath(), master = TemplateWorkingLibrary.SelectedPath; var document = await Task.Run(() => TemplateWorkingLibrary.Load(path));
            void CheckContext() { CheckLibrary(path); if (!string.Equals(master, TemplateWorkingLibrary.SelectedPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("The selected working library changed. Reopen Manage Templates."); }
			var window = new TemplateCategoryWindow(FrameworkApplication.Current.MainWindow, new TemplateCategoryViewModel(document), async (model, owner) =>
			{
                CheckContext();
                if (model.IsAttributeAction)
                {
                    if (!document.IsWorkingLibrary) throw new InvalidOperationException("Bulk defaults require a SQLite working library.");
                    PortableWorkingLibrary.AssertWritable(document.WorkingDatabasePath);
                    var bulk = model.Bulk ?? throw new ArgumentException("Load checked fields before reviewing default attributes.");
                    var selectedDefaults = model.CheckedEntries.ToArray(); var requests = bulk.Requests(); string field = bulk.Field.Name;
                    await LoadBulkSchemasAsync(bulk.Targets, bulk.MapContext);
                    var defaultsPlan = await Task.Run(() => TemplateBulkAttributes.Prepare(document, selectedDefaults, bulk.Targets, field, requests));
                    if (defaultsPlan.Updated == 0)
                    {
                        new TemplateSaveReviewWindow(owner, defaultsPlan.Changes, defaultsPlan.Explanation + "\nNo eligible defaults would change. Adjust the field, values or schema groups.", false, "Save working revision", "Administration - Review default attributes").ShowDialog();
                        return false;
                    }
                    string acknowledge = defaultsPlan.HasSharedImpact || defaultsPlan.Skipped > 0 ? "I reviewed the skipped definitions and all affected groups, including groups I did not check. Production JSON will not change." : null;
                    if (!await ReviewAsync(document, defaultsPlan.Proposed, owner, defaultsPlan.Explanation, "Save working revision", "Administration - Review default attributes", defaultsPlan.Changes, acknowledge)) return false;
                    CheckContext();
                    await LoadBulkSchemasAsync(bulk.Targets, bulk.MapContext);
                    var rechecked = await Task.Run(() => TemplateBulkAttributes.Prepare(document, selectedDefaults, bulk.Targets, field, requests));
                    if (!rechecked.Proposed.GetUtf8().AsSpan().SequenceEqual(defaultsPlan.Proposed.GetUtf8()))
                        throw new IOException("A field schema or its eligibility changed during review. Reload checked fields and review again.");
                    CheckContext(); PortableWorkingLibrary.AssertWritable(document.WorkingDatabasePath);
                    await Task.Run(() => defaultsPlan.Proposed.Save("Bulk default attribute: " + field));
                    EditorDockpaneViewModel.ReloadConfig();
                    DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(defaultsPlan.Proposed, defaultsPlan.Updated + " default definitions updated."), "Template Administration", FeedbackSeverity.Success);
                    return true;
                }
				var selected = model.CheckedEntries.ToArray(); string category = model.TargetCategory, status = model.TargetStatus; bool statusChange = model.IsStatusAction;
				var plan = await Task.Run(() => statusChange ? TemplateLibraryMaintenance.AssignStatus(document, selected, status) : TemplateLibraryMaintenance.AssignCategory(document, selected, category));
				if (!plan.Proposed.HasChanges) { DialogService.ShowToast("The checked entries already have the requested values.", "Template Administration", FeedbackSeverity.Success); return true; }
				if (!await ReviewAsync(document, plan.Proposed, owner, plan.Explanation, statusChange ? "Apply statuses" : "Apply categories", "Administration - Review template changes", plan.Changes)) return false;
				CheckLibrary(path); await Task.Run(() => plan.Proposed.Save(statusChange ? "Assign template status: " + status : "Assign category: " + category.Trim()));
				EditorDockpaneViewModel.ReloadConfig();
				DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(plan.Proposed, statusChange ? "Template statuses updated." : "Categories updated."), "Template Administration", FeedbackSeverity.Success);
				return true;
			}, async selected =>
            {
                CheckContext();
                if (!document.IsWorkingLibrary) throw new InvalidOperationException("Bulk defaults require a SQLite working library.");
                PortableWorkingLibrary.AssertWritable(document.WorkingDatabasePath);
                var targets = await Task.Run(() => TemplateBulkAttributes.Resolve(document, selected));
                var map = ArcGIS.Desktop.Mapping.MapView.Active ?? throw new InvalidOperationException("Open the intended map before loading default-attribute fields.");
                string status = await LoadBulkSchemasAsync(targets, map);
                return new TemplateBulkAttributeViewModel(targets, status, map);
            });
			window.ShowDialog();
		}
		catch (Exception exception) { LogService.LogException("Template maintenance failed.", exception); DialogService.Show(exception.Message, "Manage Templates"); }
		finally { _isOpen = false; }
	}

    private static async Task<string> LoadBulkSchemasAsync(System.Collections.Generic.IReadOnlyList<BulkAttributeTarget> targets, object expectedMap)
    {
        var map = ArcGIS.Desktop.Mapping.MapView.Active;
        if (map == null || !ReferenceEquals(map, expectedMap)) throw new IOException("The active map changed. Reload checked fields.");
        // A failed refresh must not leave a stale schema available for saving.
        foreach (var target in targets) target.Part.ApplyFieldSchemas(new System.Collections.Generic.Dictionary<string, TemplateFieldSchema>(StringComparer.OrdinalIgnoreCase));
        string status = await TemplateAttributeSchemaService.LoadAsync(targets.Select(target => target.Part));
        if (!ReferenceEquals(map, ArcGIS.Desktop.Mapping.MapView.Active)) throw new IOException("The active map changed. Reload checked fields.");
        return status.Replace("Fields without map schema use their stored names and types.", "Definitions without map schema will be skipped for bulk changes.", StringComparison.Ordinal);
    }

	public static async Task RetireAsync(DisplayTemplate target)
	{
		if (_isOpen || target?.IsRetired == true) return;
		_isOpen = true;
		try
		{
			RequireSharedRetirement();
			string path = ConfiguredPath();
			var document = await Task.Run(() => TemplateWorkingLibrary.Load(path));
			var plan = await Task.Run(() => TemplateRetirement.Prepare(document, target));
			if (!await ReviewAsync(document, plan.Proposed, FrameworkApplication.Current.MainWindow, plan.Explanation, "Retire template", "Administration - Review retirement", TemplateRetirement.ReviewChanges(plan.Record, restoring: false))) return;
			CheckLibrary(path);
			string warning = await Task.Run(() => TemplateRetirementStore.Retire(plan));
			EditorDockpaneViewModel.ReloadConfig();
			DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(plan.Proposed, "Template retired. Restore it from the Retired Templates menu."), "Template Administration", FeedbackSeverity.Success);
			if (warning != null) DialogService.Show(warning, "Retirement record status");
		}
		catch (Exception exception) { LogService.LogException("Template retirement failed.", exception); DialogService.Show(exception.Message, "Template Retirement"); }
		finally { _isOpen = false; }
	}

	public static async Task OpenRetiredAsync()
	{
		if (_isOpen) return;
		_isOpen = true;
		try
		{
			string path = ConfiguredPath();
			var entries = await Task.Run(() => TemplateWorkingLibrary.Open(path).Retirements());
			var window = new RetiredTemplatesWindow(FrameworkApplication.Current.MainWindow, path, entries, async (entry, owner) =>
			{
				RequireSharedRetirement();
				CheckLibrary(path);
				var current = await Task.Run(() => TemplateWorkingLibrary.Load(path));
				entry = await Task.Run(() => TemplateWorkingLibrary.Hydrate(entry, current));
				var plan = await Task.Run(() => TemplateRetirement.PrepareRestore(current, entry.Record));
				if (!await ReviewAsync(current, plan.Proposed, owner, plan.Explanation, "Restore template", "Administration - Review restore", TemplateRetirement.ReviewChanges(plan.Record, restoring: true))) return false;
				CheckLibrary(path);
				string warning = await Task.Run(() => TemplateRetirementStore.Restore(entry, plan));
				EditorDockpaneViewModel.ReloadConfig();
				DialogService.ShowToast(TemplateWorkingLibrary.SavedMessage(plan.Proposed, "Template restored."), "Template Administration", FeedbackSeverity.Success);
				if (warning != null) DialogService.Show(warning, "Retirement record status");
				return true;
			});
			window.ShowDialog();
		}
		catch (Exception exception) { LogService.LogException("Retired templates could not be opened.", exception); DialogService.Show(exception.Message, "Retired Templates"); }
		finally { _isOpen = false; }
	}

	private static void RequireSharedRetirement()
	{
		if (TemplateWorkingLibrary.ActiveDraftName != null)
			throw new InvalidOperationException("Keep the open draft and return to the shared library to retire or restore an archived template.");
	}

	private static async Task<bool> ReviewAsync(TemplateConfigDocument original, TemplateConfigDocument proposed, Window owner, string explanation, string action = "Save changes", string title = "Administration - Review template changes", System.Collections.Generic.IReadOnlyList<TemplateValueChange> changes = null, string acknowledgementText = null, bool checkWritable = true)
	{
		if (checkWritable && original.IsWorkingLibrary) PortableWorkingLibrary.AssertWritable(original.WorkingDatabasePath);
		var baseline = await CommonFunctions.ValidateConfigurationAsync(original.ReadConfig());
		var report = await CommonFunctions.ValidateConfigurationAsync(proposed.ReadConfig());
		var newErrors = report.Errors.Except(baseline.Errors).ToArray();
		string findings = (newErrors.Length > 0 ? "Save blocked: new configuration errors must be resolved.\n" + string.Join("\n", newErrors) + "\n\n" : original.IsWorkingLibrary ? "These changes create a SQLite working revision. Production JSON is unchanged.\n\n" : "The previous config will be archived before saving.\n\n") + explanation + "\n\n" + report.CopyText;
		return new TemplateSaveReviewWindow(owner, changes ?? TemplateChangeReview.Compare(original, proposed), findings, newErrors.Length == 0, action, title, acknowledgementText: acknowledgementText).ShowDialog() == true;
	}

	private static void CheckEditingContext(string path, string master, string draft, TemplateConfigDocument document)
	{
		CheckLibrary(path);
		if (!string.Equals(master, TemplateWorkingLibrary.SelectedPath, StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(draft, TemplateWorkingLibrary.ActiveDraftName, StringComparison.OrdinalIgnoreCase))
			throw new IOException("The working library or draft changed. Reopen the template from the library.");
		PortableWorkingLibrary.AssertWritable(document.WorkingDatabasePath);
	}

	private static async Task OpenAsync(DisplayTemplate target, bool replace = false)
	{
		if (_isOpen) return;
		_isOpen = true;
		try
		{
			AddinConfiguration.ReloadUserSettingsIfMissing();
			if (!AddinConfiguration.HasValidTemplateConfigPath())
				throw new InvalidOperationException("Choose a template config in Template Settings before creating or editing templates.");
			string path = ConfiguredPath(), master = TemplateWorkingLibrary.SelectedPath, activeDraft = TemplateWorkingLibrary.ActiveDraftName;
			var document = await Task.Run(() => TemplateWorkingLibrary.Load(path));
			if (replace) TemplateLibraryMaintenance.RequireCurrentWorkingTarget(document, target);
			var session = target == null || replace ? null : new TemplateEditSession(document, target);
			PortableWorkingLibrary.AssertWritable(document.WorkingDatabasePath);
			var draft = session?.Draft ?? new TemplateCompositionViewModel(new TemplateCapture { Units = "map units" })
			{
				IsReplacingGroup = replace, SourceLabel = path, CaptureFieldNames = string.Join(",", AddinConfiguration.Settings.TemplateCaptureFieldNames ?? TemplateDefaultFields.Initial())
			};
			draft.IsWorkingLibrary = document.IsWorkingLibrary;
			draft.SourceLabel = document.WorkingDatabasePath ?? path;
			var library = document.ReadConfig();
			if (replace)
			{
				var group = library.GroupTemplates.Single(item => string.Equals(item?.Name, target.Name, StringComparison.OrdinalIgnoreCase));
				draft.Name = group.Name;
				draft.Description = group.Description;
				draft.Category = group.TemplateType;
				draft.TemplateStatus = group.Status;
				if (group.SimpleTemplates?.Any(part => part?.SketchType != null) == true) draft.GeometryMode = "Free draw";
			}
			draft.SetExistingTemplateNames(library.SimpleTemplates.Select(item => item?.Name).Concat(library.GroupTemplates.Select(item => item?.Name)));
			draft.SetTemplateTypes(library.SimpleTemplates.Where(item => item != null).Select(item => item.TemplateType)
				.Concat(library.GroupTemplates.Where(item => item != null).Select(item => item.TemplateType)));
			if (draft.Parts.Count > 0) draft.SchemaStatus = await TemplateAttributeSchemaService.LoadAsync(draft.Parts);
			draft.MarkClean();
			string savedMessage = null;
			bool savedChanges = false;
			var window = new TemplateCompositionWindow(draft, async model =>
			{
				CheckEditingContext(path, master, activeDraft, document);
				TemplateConfigDocument edited;
				IReadOnlyList<TemplateValueChange> changes = null;
				string replacementExplanation = null;
				if (session != null)
				{
					(edited, changes) = session.ApplyForReview();
				}
				else
				{
					var built = model.Build();
					if (replace)
					{
						var plan = await Task.Run(() => TemplateLibraryMaintenance.ReplaceGroup(document, target, built.Definitions, built.Group));
						edited = plan.Proposed;
						changes = plan.Changes;
						replacementExplanation = plan.Explanation;
					}
					else
					{
						edited = document.Fork();
						edited.AppendGroup(built.Definitions, built.Group);
					}
				}
				savedChanges = edited.HasChanges;
				if (savedChanges)
				{
					string explanation = replacementExplanation ?? (session != null ? session.SharedChangesMessage() ?? "" :
						model.IsFreeDraw ? "Free draw uses the placement sketch and retains the captured defaults and associations." : "Fixed geometry retains the captured shapes and relative positions.");
					if (!await ReviewAsync(document, edited, Application.Current.Windows.OfType<TemplateCompositionWindow>().FirstOrDefault() ?? FrameworkApplication.Current.MainWindow,
						explanation, replace ? "Replace group" : "Save changes", changes: changes)) return false;
				}
				CheckEditingContext(path, master, activeDraft, document);
				await Task.Run(() => edited.Save(session?.RevisionNote ?? (replace ? "Replace group: " : "Create template: ") + model.Name));
				savedMessage = TemplateWorkingLibrary.SavedMessage(edited, replace ? "Group replaced." : "Template saved.");
				return true;
			}) { Owner = FrameworkApplication.Current.MainWindow };
			if (window.ShowDialog() == true)
			{
				EditorDockpaneViewModel.ReloadConfig();
				DialogService.ShowToast(savedChanges ? savedMessage : "No changes were needed.", "Template Administration", FeedbackSeverity.Success);
			}
		}
		catch (Exception exception)
		{
			LogService.LogException("Template administration failed.", exception);
			DialogService.Show(exception.Message, "Template Administration");
		}
		finally { _isOpen = false; }
	}
}
