# Template Editor and Template Administration 3.5.0

Released December 14, 2026.

- Start the `Version-3.5` development branch from the 3.4.31 baseline and update the shared add-in version to **3.5.0**.
- Retain the existing authoring, library health, publication summaries, bulk maintenance and SQLite/ArcFM compatibility settings. The ArcGIS Pro SDK target remains unchanged.
- No working-library migration, production JSON conversion or new placement behavior is introduced by this version bump. Actual ArcFM coexistence verification remains pending.

Packages: [Editor 3.5.0](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.5.0.esriAddinX) and [Administration 3.5.0](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.5.0.esriAddinX). Install one edition at a time.

---

# Template Editor and Template Administration 3.4.31

Released December 14, 2026.

- Address the reported ArcFM Editor XI assembly conflicts by packaging SQLitePCLRaw batteries_v2, core and provider.e_sqlite3 with assembly identity **2.1.11.2622**.
- Use Microsoft.Data.Sqlite.Core **8.0.29**, whose declared dependencies support this wrapper generation, with explicit managed dependency pins. Keep the existing **2.1.13 native SQLite engine package** separately pinned. Dependency downgrade warnings are not suppressed.
- Probe and reuse an already initialized SQLite provider before loading our native module. Add a build-time guard against packaging mismatched managed SQLite wrappers.
- Add compatibility regression checks and fresh-process diagnostics for provider-first and add-in-first initialization. The Editor edition remains free of SQLite dependencies.

Packages: [Editor 3.4.31](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.4.31.esriAddinX) and [Administration 3.4.31](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.4.31.esriAddinX). Install one edition at a time, then fully restart Pro. Working libraries and the production JSON format are unchanged.

Validation passed 309 portable Administration tests and 3 Editor edition checks. Fresh-process provider probes passed both initialization orders, the negative packaging check rejected a mismatched assembly, and the native binary matches 3.4.30 byte for byte. Restore with transitive package auditing completed without warnings.

The dependency identities are verified against the versions in the reported warning. Actual ArcFM coexistence and vendor certification are not established by the simulated provider checks. Test startup and both add-ins' workflows in Pro before broader deployment. See the [README compatibility notes](README.md#arcfm-editor-xi-dependency-compatibility-3431) for the version policy and its limits.

---

# Template Editor and Template Administration 3.4.30

Released December 14, 2026.

- Add **Default attributes** to Manage Templates. Checked groups include resolved part definitions for this action; shared definitions are edited once.
- Load aliases and subtype-specific map domains, choose an editable field, and set values by compatible schema group. Support adding defaults that were not previously stored. Keep subtype/system edits in the individual editor.
- Review every default change, skipped target and affected group/part, including unchecked groups that use shared definitions. Require acknowledgement for shared impacts and skipped targets.
- Preserve existing coded-value storage conventions, repeated-name resolution, unrelated JSON tokens, geometry and associations. Avoid no-op normalization and ambiguous coded-description assignments. Validate Single precision bounds as well as existing field/domain constraints.
- Refresh schema before review and before save, discard stale selection inputs, reject changed review results, and require checkout for portable libraries. Save accepted changes as one working revision; production changes only through explicit Publish.

Packages: [Editor 3.4.30](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.4.30.esriAddinX) and [Administration 3.4.30](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.4.30.esriAddinX). Install one edition at a time.

Validation passed 306 portable Administration tests and 2 Editor checks, including 21 new model/SQLite tests, plus 16 light/dark detached bulk-workflow scenarios and all 20 publishing/rollback scenarios, with WPF binding, value-input and compact-footer checks. The detached host substitutes ArcGIS map schema inspection; live ArcGIS Pro validation remains pending. Production files were not published by development checks.

---

# Template Editor and Template Administration 3.4.29

Released December 14, 2026.

- Add **Library Health** to the existing Administration library menu, with searchable findings, severity filters, New/Existing/Resolved comparison against the recorded release, and explicit incomplete-coverage reporting.
- Link affected definitions to the existing editor, including selecting the correct group part. Require checkout for editing and reject stale navigation rather than guessing a target.
- Add a **Template summary** tab to production review. Show additions, updates, retirements, restores, removals, renames, category/status/default changes and groups affected by shared definitions. Keep part definitions optional and retain the full **Field details** comparison.
- Use stable SQLite identities and retirement history for comparisons. Rollback summaries describe the selected artifact and retain working drafts.
- Keep production JSON unchanged during inspection and review. Publication still requires explicit acknowledgement and Publish, using the existing validation and stale-review safeguards. No production-format extension is required.

Packages: [Editor 3.4.29](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.4.29.esriAddinX) and [Administration 3.4.29](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.4.29.esriAddinX). Install one edition at a time.

Validation passed 285 portable Administration tests and 2 Editor checks, including 11 new model/SQLite tests covering read-only baselines, stable issue identity, coverage-aware comparison, navigation, structural defects, shared defaults, renames, retirement/restore, rollback and the unchanged legacy fixture. WPF previews cover both themes, filtering, part visibility, acknowledgement and compact footers. Live Pro map/schema validation and native-host rendering remain pending.

---

# Template Editor and Template Administration 3.4.28

Released December 14, 2026. This release collects the Administration milestones and Editor improvements since the last source release, 3.4.4.

## Packages and compatibility

- [Template Editor 3.4.28](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.4.28.esriAddinX)
- [Template Administration 3.4.28](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.4.28.esriAddinX)

Both editions target the existing ArcGIS Pro 3.5 SDK and .NET 8. They share their add-in identity and settings; install one edition at a time. Administration includes the regular Editor placement tools. Edition-specific output and intermediate directories let the same codebase build both packages without mixing dependencies or registrations.

## Administration and the working library

- Create templates from selected map features and related records, retaining default attributes and internal associations.
- Edit templates from the existing library context menu. The configured library is used directly.
- Store templates, working revisions, retirement records and release metadata in SQLite instead of creating a separate JSON backup for every edit.
- Import existing JSON and retirement archives and reconstruct the legacy JSON representation without adding working-library metadata to production.
- Select a portable SQLite master on a local or shared drive. Shared masters use local snapshots, exclusive checkout, check-in, refresh, retained checkout recovery and separate recovery copies. This is a single-writer workflow, not simultaneous SQLite editing over the network.
- Browse published, working and retired templates with status badges. Compare template revisions and restore a previous revision as a new working edit.
- Duplicate templates, assign categories in bulk, and assign Active/Obsolete publication flags in bulk with change review. Manage Templates shows groups collapsed initially, with parts expandable beneath them.
- Retire and restore templates without removing their history. Removing a group part also removes its incident associations; retained shared definitions are preserved.

## Authoring and interface improvements

- Default-attribute editing uses field aliases, subtype-aware domains and validation. Numeric values in text fields are accepted.
- Add available dataset fields from the editor. Configured capture defaults are a starting selection, not a restriction on which fields can be included.
- Hide Not Applicable fields by default, with an option to show them. Simple-only editing hides layout tools that do not apply.
- Choose an existing category or type a new one. Rename simple templates and explicitly name captured parts.
- Responsive editor sizing, a resizable parts pane, a single-row icon toolbar, preview pan/zoom, consistent actions and menu icons improve dense templates.
- A compact Admin badge and library state match between the main library and editor window.
- Startup reports missing configuration through notifications rather than opening a setup wizard or file picker. SQLite initialization handles the ArcGIS Pro add-in loader.

## Recent milestones

- **3.4.22:** Placement icons differentiate spatial geometry combinations and associated table records. Administration browsing includes published, working and retired states.
- **3.4.23:** Active and Obsolete are production flags alongside TemplateType. Missing Status is treated as Active; Obsolete templates remain placeable.
- **3.4.24:** Manage Templates supports reviewed bulk Active/Obsolete changes that remain in the working library until publication.
- **3.4.25:** Production-status visibility moves to Template Settings rather than a selector in the main library.
- **3.4.26:** Capture supports fixed geometry or free draw. Free-draw templates retain attributes and associations but use the new placement sketch instead of captured coordinates. All spatial parts must have the same geometry type; table records can accompany them.
- **3.4.27:** New names follow the primary part's Compatible Unit, Framing Number or Item Number, with line phase and Primary/Secondary suffixes where available. Auto updates the suggestion as key defaults change. Manual naming disables Auto, and existing template names remain manual.
- **3.4.28:** Release preparation captures the name and notes on the UI thread before background SQLite work. This fixes the thread-ownership error after submitting release details for publishing or rollback. Release action failures now log their exception details.

## Publishing, rollback and production safety

Saving, duplicating, changing flags, retiring and restoring templates create working-library revisions. Production JSON changes only through an explicit Publish action.

Publishing prepares a named release, validates the candidate, reviews changes against production and requires acknowledgement before replacing the production file. Recorded releases retain their exact artifact bytes. Rollback publishes a selected recorded artifact as another release and retains newer working edits. Fingerprints, working-revision checks and publication locks reject stale reviews and competing updates. Interrupted publications can be reconciled without rewriting production.

The exported format preserves existing template structure and placement semantics. The optional Status property contains Active or Obsolete; internal lifecycle state, SQLite identities, history and release metadata are not exported. Legacy standalone file-save behavior remains available in the code, with dated backups for that path.

## Validation and remaining checks

- Both edition release builds completed without warnings or errors; packaged manifests identify version 3.4.28.
- 274 portable Administration checks and 2 Editor edition checks passed.
- The follow-up audit passed 20 WPF release-workflow scenarios in light and dark preview themes, plus all 10 release regression tests. It covered cancellation, validation blocking/failure, publish, rollback, stale review rejection and Published/Failed/Conflict reconciliation.
- Detached previews checked bindings, suggested-name behavior, manual overrides and compact light/dark layouts.

The detached WPF harness substitutes the ProWindow host and ArcGIS map validator. It verifies service/dialog threading and real SQLite publication against temporary files; it does not replace live ArcGIS Pro validation of map capture, schema, associations or native theme behavior. Seven host-dependent checks were excluded from the portable suite because the installed Pro runtime differs from the SDK target. No real working library or production config was published by development tests.

See the [README](README.md) for setup, checkout, publishing and build instructions, and the [threading audit](docs/publishing-threading-audit.md) for its detailed scope.
