# Template Editor 3.5.0

Template Editor is an ArcGIS Pro 3.5.9 add-in for placing configured utility templates from a JSON configuration file. It supports simple feature templates, grouped template layouts, non-spatial table records, placement previews, line splitting, parallel copy workflows, and Utility Network association prompts.

The template library opens in a narrow left sidebar tabbed with ArcGIS Pro's Contents pane by default. Administration extends that same library with template creation, editing, maintenance, version history and publishing.

The add-in does not ship with a customer-specific template configuration. Each user or team selects their own template JSON and can generate their own optional association-rule JSON from the active map.

## Current release: 3.5.0

Active development continues on [`Version-3.5`](https://github.com/justnnf/TemplateEditor/tree/Version-3.5). Version 3.5.0 starts this development line from the 3.4.31 feature and compatibility baseline.

See [release notes](RELEASE_NOTES.md) for the complete update since 3.4.4 and [the publishing threading audit](docs/publishing-threading-audit.md) for workflow checks and their limits.

- **Editor** places templates from the distributed JSON, with geometry-aware icons and Active/Obsolete visibility controlled in Settings.
- **Administration** adds authoring, bulk maintenance, retirement/restore and template revision history within the existing library view.
- A selectable **SQLite working library** stores drafts, retired templates, metadata and releases. Shared-drive masters use a local snapshot with exclusive checkout and check-in.
- **Publish and Release History** reviews a versioned snapshot and updates production JSON only after explicit acknowledgement and publication. Rollback retains current working edits.
- New templates support fixed geometry or free draw, domain-aware default attributes, and suggested names that follow key attributes until manually overridden.
- Version 3.4.31 aligns the managed SQLite dependencies with the reported ArcFM Editor XI versions and adds a packaging guard against regressions. Live ArcFM coexistence checks remain required.
- Version 3.4.30 adds reviewed bulk default-attribute maintenance. Version 3.4.29 adds Library Health and a template-level publication summary. Version 3.4.28 fixes the cross-thread error during release preparation. Both editions build from this repository; install only one edition at a time.

The files under `TemplateCreationSupportingFiles` are historical authoring inputs and optional regression fixtures. They are not bundled as the production configuration or installed by either add-in.

### Recent release packages

| Version | Main changes | Editor | Administration |
| --- | --- | --- | --- |
| 3.5.0 | Start the Version-3.5 development line; retain the 3.4.31 compatibility baseline | [Download](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.5.0.esriAddinX) | [Download](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.5.0.esriAddinX) |
| 3.4.31 | SQLite dependency compatibility with ArcFM Editor XI | [Download](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.4.31.esriAddinX) | [Download](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.4.31.esriAddinX) |
| 3.4.30 | Bulk default attributes with domain-aware inputs and shared-part review | [Download](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.4.30.esriAddinX) | [Download](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.4.30.esriAddinX) |
| 3.4.29 | Library Health and template-level publication summaries | [Download](Release/Editor/TemplateEditor.ArcPro.3.5.v.3.4.29.esriAddinX) | [Download](Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.4.29.esriAddinX) |

Use 3.5.0 for current installations. It retains the SQLite dependency alignment introduced in 3.4.31 for the reported ArcFM Editor XI version. Earlier packages are retained for version-specific testing; install only one edition at a time. [Release notes](RELEASE_NOTES.md) describe each release, validation results and remaining live Pro checks. Working-library saves do not publish production JSON.

## Requirements

- ArcGIS Pro 3.5.9 or later
- .NET 8 SDK for building from source
- A template configuration JSON file for the templates you want to place
- Optional: an ArcGIS Utility Network map if you use automatic associations, containment, structural attachment, or rule generation

## Add-In Commands

The ArcGIS Pro ribbon adds a `Templates` tab with three buttons:

- `Settings`: choose configuration files and workflow options.
- `Open Editor`: open the Template Editor dockpane.
- `Reload Config`: reload the selected template configuration JSON.

The ribbon has a separate **Find Asset** group to the right of Templates. Choose Facility ID (`facilityid`), Switch Number (`assetid`), Site ID (`SITE_ID`), or Global ID (`GLOBALID`), enter a value, and press Enter to search. Switch Number searches for the entered text anywhere in the ID, so `27B21776` can find prefixed or suffixed values; the other fields use exact matching. The magnifier indicates the search field; the **×** clears the text and current results. The results viewer stays visible in the ribbon, displays three matches at a time, and scrolls through up to 100 matches. Each row shows its layer name and matched field value. Subtype group tables are omitted so results appear under their subtype tables only. Use the icons on a row to add it to the existing selection or, for spatial features, zoom or pan to it. The action icons use ArcGIS Pro's theme-aware image resources. Search errors are logged to `%LOCALAPPDATA%\TemplateEditor\template-editor.log`.

## First-Time Setup

1. Build or install the add-in, then open an ArcGIS Pro project.
2. Open Template Settings from the existing Templates library menu and select the production configuration JSON when ready.
3. If needed, generate association rules from Template Settings > Associations with the intended map open.

Startup uses nonblocking ArcGIS Pro notifications when configuration or rules are missing. It does not open a setup wizard or file picker, and a load failure retains the selected path. Administration explicitly initializes its bundled SQLite provider before opening a working database.

## Building, Packaging, and Deployment

Build a versioned package from the repository root:

```powershell
dotnet build TemplateEditor.csproj -c Release
```

Personal preferences are in **Project > Options > Template Editor > Appearance & feedback** and **Find Asset**. The **Templates** dockpane menu opens **Template Settings** for template source and placement configuration. Choose **Session Overrides** to open the **Attribute Overrides** tab directly. Placement Test is off by default; enable it under **Project > Options > Template Editor > Advanced**, then reopen Template Settings.

Every normal build also copies the package to `Release/<edition>` with the version from `TemplateEditor.csproj`. For version 3.5.0, the standard package is `Release/Editor/TemplateEditor.ArcPro.3.5.v.3.5.0.esriAddinX`. A Debug build also installs the add-in locally by default; pass `-p:AutoDeployArcGISAddIn=false` to build Debug without installing it.

Use an explicit MSBuild target when needed:

- `dotnet msbuild TemplateEditor.csproj -target:DeployArcGISAddIn` builds and installs the current package for ArcGIS Pro. Restart ArcGIS Pro to load it.
- `dotnet msbuild TemplateEditor.csproj -target:PublishArcGISAddIn` copies the current package to `Release` with its versioned filename.

### Editor and Administration Editions

The same project builds two editions. `AddInEdition=Editor` is the default;
`AddInEdition=Administration` includes the configuration-authoring foundation.
Build both without installing either:

```powershell
dotnet msbuild TemplateEditor.csproj -target:BuildBothEditions -property:Configuration=Release
```

Or build Administration alone:

```powershell
dotnet build TemplateEditor.csproj -c Release -p:AddInEdition=Administration
```

Outputs, restore files, WPF intermediates, and packaging staging folders are
isolated by edition under `bin/<edition>` and `obj/<edition>`. Release packages are:

- `Release/Editor/TemplateEditor.ArcPro.3.5.v.3.5.0.esriAddinX`
- `Release/Administration/TemplateAdministration.ArcPro.3.5.v.3.5.0.esriAddinX`

Both packages retain the existing add-in GUID, assembly name, DAML registrations,
and user-settings location. Install one edition at a time: Administration replaces
Editor. Explicit deployment uses the same installed `TemplateEditor.esriAddinX`
filename for either edition. The original FramingEditor package also uses this GUID.
The source `Config.daml` stays unchanged; packaging stamps the edition name and
version into the packaged manifest. Administration actions are available in the
existing Templates browser; no extra ribbon group is added.

### SQLite working library

#### Portable libraries and shared-drive checkout

In **Template Settings > Working Library**, select an existing `.sqlite` or `.db`
file on a local drive or shared network folder. This master is independent of the
production JSON path in **General**. Selecting it validates a local snapshot without
publishing or changing the shared database. A production destination is optional
for authoring, but must be chosen before publishing. The original import path remains
provenance rather than an implicit destination for a selected portable library.
Leave the working path blank to retain the existing automatic local-library behavior.

The Working Library window groups actions into **Checkout**, **Library files**, and
**Recovery**, with equally sized action buttons in each responsive column layout.
Status occupies a compact area, full paths expand under **Library locations**, and
Refresh status and Close remain in a fixed footer. Small windows scroll the action
sections rather than wrapping all commands into one strip.

Use **Templates > Working Library** to manage the selected master:

- **Save library copy** creates a new portable master containing all templates,
  revisions, retirement records, dependencies, and releases. Existing files are not
  overwritten. Use this to transfer the current automatic library, then select the
  new file in Settings. The original database remains available.
- **Import JSON** creates a new portable library from a selected JSON config and its
  retirement archives. The source files are retained. Select the new library in Settings.
- **Check out** acquires an exclusive shared checkout, displays the administrator
  and machine, and retrieves a fresh local copy. Only that session can save edits.
- **Check in** verifies checkout ownership and the shared baseline, transfers a
  verified SQLite backup, and atomically replaces the shared master. One rolling
  `<library>.previous.sqlite` file retains the displaced master. Production is not
  changed. Publishing remains a separate, explicit action during checkout; check in
  afterward to share the resulting release history.
- **Refresh snapshot** retrieves the latest shared database for read-only browsing.
  Existing local snapshots can be browsed when the share is unavailable. Startup
  does not silently refresh them or create another editable master.
- **Resume checkout** reacquires a retained local draft after restarting Pro. It is
  allowed only if the shared baseline is unchanged. Otherwise edits remain local
  and an automatic overwrite is blocked.
- **Save recovery and release** preserves the full local library in a separate new
  file before releasing its checkout/recovery state. Refresh afterward to browse the
  latest shared master. Recovery files can be selected as separate libraries.

Closing Pro releases the process-held shared lock and retains local checkout data.
Another administrator may then check out the master, so resume can encounter a
conflict. Switching libraries in Settings is blocked while the current library has
a retained checkout. Check it in or save and release recovery first. Checkout owner
details remain in a small `.checkout.lock` sidecar; a leftover file alone does not
mean the library is locked. Do not delete active lock files or edit the shared master
using another SQLite application. Active WAL or rollback journals block transfer.

SQLite never opens the shared master. It opens verified local snapshots under
`TemplateEditor/LibraryCheckouts`, using a location derived from the selected master
path. Local checkout state is written separately and survives a process exit.
Check-in reacquires the shared lock, compares ownership and file hashes, and refuses
to overwrite an unrelated change. Shared storage must support Windows file-sharing
locks and atomic file replacement. Test the workflow against the intended SMB server,
permissions, and connection-loss behavior before using it as the team master. It is
single-administrator checkout, not concurrent SQL editing or automatic merging.
Synced folders such as OneDrive do not provide a shared checkout lock across machines;
use a real network share for the team master.

The importer/verifier also supports `copy-library --database <local-sqlite> --output
<new-master>` and `portable-verify --master <master> --cache <local-directory>`.
The latter copies and verifies locally; it does not check out or check in the master.

Choose **Publish and Release History** from the existing Templates library menu
to publish or inspect releases. Opening history and preparing a review never write
production. Enter a unique release name/version and notes, review the exact changes
and validation findings, then check the acknowledgement and click **Publish release**.
Configuration errors block publication; map compatibility findings and checks that
could not run are shown separately. Production must still match the reviewed state,
and normal publication also requires the working revision to remain unchanged.

Releases retain immutable snapshots and SHA256 fingerprints inside SQLite. The
production JSON contains only the legacy configuration, preserving raw values,
unknown properties, formatting, and repeated-name definitions. Release names,
notes, author, status, and history stay in SQLite. Publication stages the JSON in
the production directory and atomically replaces the destination. A publication
lock prevents cooperating administrators from publishing to that file together;
external modifications are checked before and during replacement.

Select an earlier published release or **Imported production**, choose **Review
rollback**, and explicitly publish the rollback. This creates a new numbered
release from the earlier artifact; current working edits remain intact. The Current
column identifies the last recorded production release, rather than the latest
attempt. External production drift blocks normal publication; a reviewed rollback
can restore a known artifact.

An interrupted publication remains Prepared if JSON replacement completed before
its database status was committed. **Reconcile status** compares production with
both recorded states and updates history without writing production. An unrelated
external state is recorded as Conflict, allowing an explicit rollback review.
Ordinary working saves create no JSON backups. Publishing uses temporary staging
and recovery files, normally removed after completion. Process termination can leave
temporary files in the production folder; uncertain recovery bytes are retained.
Release history and prior production bytes remain in the database. The first use of
release history upgrades schema 1 to 2 and keeps one `.before-publishing.sqlite`
backup, rather than creating a new backup for every edit.

SQLite connections and edits are local to this administrator. This is not a simultaneous multiuser
authoring server. Portable masters use exclusive checkout; independent edits are not merged.
The JSON destination must support atomic replacement and the administrator needs
write permission in its parent directory. Shared or cloud-synchronized destinations
must be validated in the intended deployment environment.

Administration uses SQLite working revisions. In automatic local mode, the config selected in
Template Settings remains the production identity and initial import source.
The standard Editor edition continues to read that production JSON directly.
Existing editing, capture, duplication, category, retirement, and restore windows
are retained; their changes now create SQLite working revisions. They do not write
production JSON or create per-edit JSON backup files. Production changes only through explicit publishing.
The browser and edit window identify the working-library mode explicitly.

On first access, Administration imports the selected config and all retirement
records in its associated `RetiredTemplates/<config-file-name>` folder. Import is
transactional and uses a temporary database before making it the active working
file. Invalid/mismatched archives or changing source files abort the import.
Production, legacy retirement files, and old backups are retained unchanged.
An existing working library is reopened rather than overwritten or automatically
reimported. External production changes are reported by verification; they are not
automatically merged into working history.

Automatic working files live under local application data in `TemplateEditor/WorkingLibraries`,
with a filename derived from the production path. Keep the database on a local,
persistent drive. It is separate from roaming settings and the distributed config.
After import the source file can be unavailable while existing working data remains
usable. Back up the database while closed, or use SQLite's supported backup API;
revision history inside a database does not replace recovery backups of that database.

Storage uses stable template IDs, immutable per-template revisions, lightweight
ordered snapshot manifests, and content-addressed raw JSON blocks. Unchanged blocks
are reused across edits and imported before/after retirement snapshots. Root metadata,
encoding/BOM, whitespace, unknown properties, literal numeric precision, and exact
repeated-name definition occurrences remain recoverable. Current group-part links
are also stored relationally and checked against the legacy placement resolver.
Working saves and retirement/restore metadata changes commit atomically. Stale
working revisions are rejected rather than overwriting another saved change.

The Templates menu adds **Verify Working Library…** and **Export JSON Preview…**.
Verification checks SQLite integrity, foreign keys, content hashes, template
identities, stored revisions, and the legacy group-part assignments of every stored
snapshot. The initial imported config must reconstruct byte for byte. Preview
exports reconstruct only the active working JSON in the existing two-array format;
SQLite IDs, revision metadata, and retired-only entries are not added to it.
A preview requires a separate new `.json` file. It cannot overwrite production or
an existing file, and it does not change the editors' configured path.

A command-line importer/verifier is available without opening ArcGIS Pro:

```powershell
dotnet run --project Tools/WorkingLibraryTool/WorkingLibraryTool.csproj -c Release -p:AddInEdition=Administration -p:AutoDeployArcGISAddIn=false -- import --config C:\GIS\Templates\FramingConfig_20261207.json
dotnet run --project Tools/WorkingLibraryTool/WorkingLibraryTool.csproj -c Release -p:AddInEdition=Administration -p:AutoDeployArcGISAddIn=false -- verify --database C:\path\working.sqlite
dotnet run --project Tools/WorkingLibraryTool/WorkingLibraryTool.csproj -c Release -p:AddInEdition=Administration -p:AutoDeployArcGISAddIn=false -- export-preview --database C:\path\working.sqlite --output C:\path\new-preview.json
```

The following workflow details still describe JSON patching and compatibility rules.
In Administration those patches are committed to SQLite; dated JSON backups apply
only to the retained legacy file-save path and its migration tests.

Administration extends the existing **Templates** browser. It uses the config
identified by **Template Settings**, using its imported SQLite working copy; there is no separate library picker
or administration DockPane. The standard Editor edition keeps its existing UI. Administration builds show an
compact **Admin** badge beside an icon and a sentence-case library status in both the Templates browser and template composition editor. Both read the same status provider; the editor refreshes the status when activated.

The composition editor includes an interactive layout preview. Scroll to zoom at
the pointer, drag to pan, and use the equal-sized toolbar buttons for Zoom In,
Zoom Out, Fit All, and Zoom to Selected. With the preview focused, Home fits all,
F focuses the selected part, plus/minus zoom, and Control with arrow keys pans.
Plain arrow keys retain part selection and Enter retains Set Origin. These actions
change only the view, never stored geometry or defaults. Number markers are spaced
to avoid collisions; the selected marker has a theme-aware accent and nearby
markers show the full part name on hover.

Drag the divider beside Template parts to resize the list. The divider accepts
keyboard focus and arrow-key resizing. Its width is retained across responsive
layout changes during the window session. Part actions use a single row of
32-DIP Esri icon buttons with descriptive tooltips and accessibility names. They
are shown beneath the preview only when the parts sidebar is collapsed. Editor
buttons share a consistent height; Save and Cancel share the same width. Library
menu actions also use Esri's theme-aware image resources, verified against SDK 3.5.

To edit an existing template:

1. Right-click a template in the existing list or tree and choose **Edit Template**.
   The window fits the owner monitor’s usable area at the current display scaling.
   Its parts sidebar collapses to a selector at smaller sizes; metadata and long
   content scroll within their own regions, while Save/Cancel remain visible.
   The keyboard context menu (Shift+F10/Menu key) provides the same command.
   Choosing a group part opens its parent group with that exact part selected.
2. Edit the description and **Template type (category)**. The editable dropdown
   lists distinct types already used in the configured library and accepts a new
   type by typing it. Select parts using the sidebar or compact part selector.
   The **Default Attributes** tab opens first, with directly editable values. Field labels, text inputs, and domain dropdowns are vertically centred within each row. Field
   aliases and internal field names are shown together. Coded domains use dropdowns
   populated from the active map and configured subtype; ordinary fields use text
   inputs. Rows whose current value or domain description is **Not Applicable** are
   hidden initially; **Show Not Applicable fields** reveals them. Hidden defaults are
   retained in JSON and participate in validation. Numeric ranges, text lengths, nullability, and read-only schema flags
   are respected. Numeric JSON values already stored against text fields are accepted;
   editing those fields uses text, including leading zeroes. Unedited numeric JSON
   representations are retained. Advanced JSON remains available in its own tab.
   Choose an eligible field from the alias-aware picker and **Add** to include a
   new default. **Remove** omits the selected default from the template; it does not
   clear the source feature's value. Asset group/type are retained for placement.
   The picker uses all eligible fields in the matching map dataset, not the capture
   preference list. It excludes existing defaults, read-only/system fields, and
   unsupported binary/geometry fields. A matching map dataset is needed to add fields.
   Newly added fields use captured source values when available; existing-template
   additions start empty/null and require an explicit valid value as appropriate.
3. For fixed layouts, change the origin or drawing order. Associations and their
   terminal IDs remain connected to the correct parts. Repeated names retain their
   original attribute-definition assignments, including across other groups.
   Group names are retained. Group parts can be removed with their related associations; simple definitions remain available to other templates. Simple-template names are editable
   in Layout & Associations; standalone simple templates also allow editing the top name.
   Renames update all matching group references, preserve repeated-definition assignments,
   and reject collisions or ambiguous unresolved references. Shared changes require review.
   Personal favourites stored under an old name may need to be added again. Sketch-driven templates can
   be edited for metadata/defaults while their sketch behavior is preserved.
   Standalone simple templates hide the Layout & Associations tab; their name is
   editable in the top name field. Group layout preview and association details
   have their own tab and do not compete
   with the default-value editor for height.
   Domain choices retain the config's existing description/code representation.
   Changing the asset group reloads subtype-specific choices, requires invalid
   values to be resolved, and updates the target SubtypeLayer consistently.
   Existing retired/out-of-domain values are retained unless edited; a subtype
   change requires values valid for that new subtype. When no matching map layer
   is available, the editor states that aliases/domains are unavailable and falls
   back to stored field names/types. A changed asset group cannot be saved without
   resolving its matching map schema.
4. Choose **Save Changes** to review current/proposed values and validation findings.
   The existing configuration validation engine checks a detached proposed config
   against the active map without changing the loaded library. Newly introduced
   structural errors block saving; existing errors, map compatibility findings,
   unchecked areas, and shared-definition impact remain visible in the review.
   **Cancel** retains the draft; **Save changes** accepts the reviewed edits.
   No-op saves skip review and revision creation. Changed entries are committed
   atomically to SQLite and the existing browser reloads; production JSON is unchanged. Attribute changes
   affecting shared definitions in other templates require an explicit review.

To create a template, use **Create Template from Selection** in the browser's
Templates menu. The
composition window opens against the same configured library. Choose **Capture
Map Selection**, review the numbered preview and fields, enter the name/category,
and choose **Save Template**. Capture options control associations and recursive contained records. In
**Template Settings > Administration**, browse map field names/aliases, search,
and check the fields to include initially. These settings are saved with the other
user settings and are preferences rather than a restriction on eligible defaults.
The capture screen no longer uses a comma-separated field editor. All eligible
source values are retained in the detached draft so adding another field after
capture uses its captured value. Saving includes only the chosen defaults. The source features remain unchanged.

The origin is part 1 and stays first in a captured layout. Other captured parts
can be reordered or removed. A line origin can use its first vertex instead of its
centroid. Arrow keys select preview parts; Enter sets the selected spatial part as
origin. Non-spatial records appear in the ordered list without a map marker.
New part names follow the existing dataset/phase/OH/UG abbreviations, with unique
part suffixes when needed. In Layout & Associations, enter a simple-template name
for the selected part to override generation; leave it blank to use the generated name.
Custom names must be unique. Existing template names cannot be overwritten by capture.

Capture reads data on the MCT through `QueuedTask.Run` and returns detached values
for the WPF interface. It never inserts or changes source features or associations.
Capture can be cancelled and is limited to 500 parts, including contained records.
Only single-part points, straight lines, and single-ring polygons are supported;
multipart geometry, polygon holes, and curves are rejected. Coordinates are X/Y
offsets in the map's linear units, rounded using the chosen increment (default
0.25); rounding that collapses a line or polygon is rejected. Z/M values are
excluded. Use the same linear units when placing these templates: the legacy JSON
does not store a spatial reference or unit conversion.

Containment, junction-junction connectivity, and attachment records between
captured parts are retained. Associations crossing the capture boundary are
reported and excluded. Internal junction-edge object association types are
rejected because this authoring workflow cannot preserve all their properties.
Connectivity from geometric coincidence is not returned as an association record.

`TemplateConfigDocument` loads UTF-8 JSON (with or without a BOM), returns detached
placement-model snapshots, and edits existing scalar values by JSON Pointer, for
example `/SimpleTemplates/0/Description`. Saving without edits preserves every
byte. Targeted edits replace only the selected value, retaining surrounding
whitespace, array and property order, repeated names, unknown properties, omitted
properties, and unedited numeric representations. Reapplying the same decoded
string retains its original escaping.

`AppendGroup` appends new simple definitions and a group together after checking
name collisions, part IDs, and association references. Existing entries are not
rewritten. New entries use the source's compact or indented style, line endings,
and BOM. Starting a new library uses the existing two-array JSON structure.

Loads require an object with one `SimpleTemplates` array and one `GroupTemplates`
array, readable by the existing placement models. Edits that break model types,
ambiguous property paths, and arbitrary structural replacements are rejected.
Pre-save review uses the existing GIS/schema/association validator and explicitly
reports checks unavailable without a map. Retirement and restore are described below.
Arbitrary vertex editing and permanent template deletion are not implemented. BOMs and line endings are retained; non-UTF-8 input is not supported.

### Template history and revision restore

Right-click an active template or exact group part in the existing library and
choose **View History**. History is available for read-only portable snapshots as
well as checked-out and automatic local libraries. It does not update production
or migrate the database schema. Repeated simple names must be selected through
their exact group part so the stored identity is unambiguous.

The timeline shows the working library revision, date, author, template name,
action, and current state. It follows the template's stable identity across
renames, category changes, retirement, and restoration. Unrelated library edits
are omitted. A group's history also includes changes to its resolved simple
definitions, even when the group JSON itself was unchanged. Library revision
numbers can have gaps because they count changes across the whole library.
History begins with the original import; older retirement archives remain
available in Retired Templates. Imported authorship is not invented.

Select a history row and choose **Compare against** to compare it with the current
working version or another recorded revision. The default for the current row is
the previous recorded state. Differences include default fields, names, category,
geometry, associations, unknown properties, definition identity, and raw-format
changes. Compared value is the chosen baseline; Selected value is the selected
history row. Column tooltips expose full values, and the grids support copying.
The divider between history and comparison accepts mouse and keyboard resizing.

Choose an earlier differing revision and **Review restore**. A portable library
must be checked out or resumed before restore is enabled. Review uses the existing
configuration validator and explicitly lists other groups affected by shared
simple definitions. Confirmation creates a new working commit recording the
source library revision. Older history is retained. It does not roll back the
whole library, check in the master, or publish production JSON.

Restoring a group includes its historical simple-definition values, layout,
associations, and metadata. Current entries outside the restored graph are
retained. Names are checked against active entries, references to renamed simple
definitions are updated, and legacy repeated-name assignments are verified for
every group. Ambiguous reassignment is blocked. Inactive historical dependencies
are not automatically resurrected; restore them through Retired Templates first.
Restore of an inactive template also goes through Retired Templates. Stale working
commits and replaced snapshots are rejected before saving.

The local verifier supports a read-only history inspection:

```powershell
dotnet run --project Tools/WorkingLibraryTool/WorkingLibraryTool.csproj -c Release -p:AddInEdition=Administration -p:AutoDeployArcGISAddIn=false -- history --database C:\path\working.sqlite --name SS13106 --kind Group --restore-preview
```

Add `--revision <library-revision-number>` to inspect an earlier row. This command
only prepares a restore preview and never saves it. For portable masters, first
use `portable-verify` to obtain a local snapshot; do not open the master with SQL.

### Duplicate templates and maintain categories

Administration adds **Duplicate Template…** to the existing library context menu
and **Manage Templates...** to its Templates menu. Both use the configured library,
existing validation/change review, SQLite revision history, and stale-revision checks. There
is no additional ribbon group, DockPane, or library picker.

To duplicate, right-click a simple template, group, or exact group part. Enter a
unique name and choose an existing category or type a new one, then review and
choose **Create duplicate**. A group gets independent copies of each resolved
simple definition, including shared definitions. References reused within that
source group still share one copy; different repeated-name definitions remain
separate. The new part names are unique within the library. Editing copied defaults
will not affect the source. The group uses the chosen category; copied parts keep
their original categories. A copied group part becomes a standalone simple template.
Geometry precision, sketch behavior, part IDs, association terminal IDs, extra
metadata, and original entries are retained. Active template/reference names are
reserved, including unresolved references, so adding a duplicate cannot silently
resolve a broken reference in another group. Ambiguous flat names must be selected
through their exact group part or made unique first.

In **Templates > Manage Templates...**:

1. Filter by category, kind, or template/usage text. Check specific entries or use
   **Select visible**. Usage includes the owning group and part IDs to distinguish
   repeated-name definitions. Checked entries remain checked across filters; the
   summary counts entries hidden by the current filters. **Clear selection** resets
   the whole selection.
2. To rename or merge a category, filter to it and use **Select whole category**.
   This replaces the selection with all its entries, ignoring search and kind
   filters. Choose an existing target category to merge, or type a new name to rename.
   Category filtering ignores case; an explicit case-only rename is supported.
3. Enter the target category and choose **Review changes...**. Review each
   current/proposed category, then choose **Apply categories**. Only checked group
   or simple definitions change. Group parts are not implicitly recategorized; check
   their simple definitions when desired. A no-op creates no revision. Cancel keeps
   the working library unchanged.

Categories remain values of the legacy `TemplateType` property; there is no new
category registry or JSON schema. Bulk changes patch selected entries in one pass,
preserving unselected raw JSON, separators, encoding, and line endings. Missing
`TemplateType` properties can be added without reformatting their existing contents.
Unused category names disappear from the choices once no eligible library entries
use them. Source features and retirement records are unaffected.

### Retire and restore templates

Administration adds **Retire Template…** to the existing library context menu and
**Retired Templates…** to its Templates menu. Both operate on the library already
selected in Template Settings. No extra ribbon group, DockPane, or library picker
is introduced. The standard Editor edition does not include these actions.

- Right-click a top-level simple or group template and choose **Retire Template…**.
  Review the removed entries and validation findings, then choose **Retire template**.
  Group retirement includes its exclusively used simple definitions; shared definitions
  remain active. A simple definition used by active groups cannot be retired separately.
  Individual group parts are not independently retired. Ambiguous top-level names must
  be made unique first. Existing repeated-name assignments are checked before removal.
- Open **Templates > Retired Templates…**, select a record, and choose **Review restore…**.
  Review the proposed additions and choose **Restore template**. Search filters the list;
  **Show history** includes restored records and retirements that were not applied.
  Refresh reloads the on-disk records. Retiring/restoring reloads the active browser.
- Restore merges archived entries into the current config, retaining unrelated edits
  and the current values of shared definitions. Name reuse, missing/renamed shared
  dependencies, and ambiguous repeated-name assignments block restore; existing entries
  are never overwritten. Restore dependencies first if they were retired separately.
  If the config is unchanged since retirement, its original bytes are restored exactly.
  Otherwise restored entries retain their raw JSON tokens, including geometry precision,
  terminal IDs, unknown properties, and stored default-value representations.

The active working snapshot retains the legacy two-array structure. Retired entries
remain recoverable in SQLite snapshots and revisions, while the active snapshot
excludes them. Retirement metadata, before/after snapshot IDs, and restored status
are stored in the database. No new archive files are written by Administration.

Legacy `RetiredTemplates/<config-file-name>/<operation-id>.json` records are imported
once with their existing status, timestamps, snapshots, and source fingerprints.
Those source files remain unchanged. Before/after JSON is stored as deduplicated
content blocks and manifests rather than repeated base64 documents. A Prepared
legacy record is preserved and an unapplied retirement is recognized in history.

Retirement or restore changes and the retirement record update commit together in
one SQLite transaction. Failure rolls back both; stale working revisions and changed
retirement metadata are rejected. Shared dependency and name-conflict checks still
apply. Production JSON is unaffected.

### Legacy standalone JSON file-save behavior

The following file-save API is retained for migration compatibility and tests.
Live Administration saves use SQLite instead.

Before overwriting a changed config, the exact previous bytes are archived beside
it in `Backups`, for example:

```text
Backups/FramingConfig_2026-12-11_143025_123-0700_a1b2c3d4.json
```

Names include the local date, time, offset, milliseconds, and a unique suffix.
Archives retain the original encoding, formatting, and contents. An archive
failure aborts the save. No-op saves do not create backups. Overwriting an existing
Save As destination also archives that destination first.

Writes use a temporary file beside the destination followed by a rename. `Save`
checks that source bytes still match the last load/save, then checks them again
after archiving; external changes stop the save. This is an optimistic check,
not a shared-file lock. The edit window also refuses to save if the configured
library path changed while it was open. Cancelling the window leaves the config
unchanged. Successful saves reload the active template browser.

Run checks for each edition:

```powershell
dotnet test TemplateEditor.Tests/TemplateEditor.Tests.csproj -c Release -p:AddInEdition=Editor -p:AutoDeployArcGISAddIn=false
dotnet test TemplateEditor.Tests/TemplateEditor.Tests.csproj -c Release -p:AddInEdition=Administration -p:AutoDeployArcGISAddIn=false
```

Administration tests include byte-preserving saves, scalar edits, group append,
origin/order/rounding behavior, terminal/association remapping, duplicate names,
unknown properties, encoding, invalid input, and file-conflict protection. When
`TemplateCreationSupportingFiles/FramingConfig.json` is available, a read-only
source fixture is copied into the test output and exercised through temporary
exports; otherwise that optional test is skipped. The configuration and edition
tests do not need the ArcGIS runtime. Existing SDK-dependent tests require a
matching ArcGIS Pro 3.5 runtime; compilation against SDK reference assemblies alone
does not provide that runtime. An installed newer Pro release does not establish
3.5 runtime compatibility. To run only the administration and edition checks, append
`--filter "FullyQualifiedName~TemplateConfigDocumentTests|FullyQualifiedName~TemplateCompositionTests|FullyQualifiedName~TemplateEditSessionTests|FullyQualifiedName~TemplateEditorSchemaTests|FullyQualifiedName~AddInEditionTests"`
to the Administration test command.

Before deployment, exercise capture and placement in ArcGIS Pro 3.5.9 with an
actual map/Utility Network. Offscreen WPF renders with substitute light/dark Esri
brush values can check layout and bindings, but do not establish host integration,
live selection/association behavior, or compatibility with the original FramingEditor.

User preferences are stored outside the add-in package at:

```text
%APPDATA%\TemplateEditor\user-settings.json
```

Generated rule and favourite files use the same roaming app-data folder. Existing files in `%LOCALAPPDATA%\TemplateEditor` are copied there on first use. Logs remain local at:

```text
%LOCALAPPDATA%\TemplateEditor\template-editor.log
```

If the roaming profile is late, the add-in retries missing settings when **Open** or **Settings** is clicked. An unreadable settings file is retained for diagnosis and is not silently overwritten. The log records the resolved settings directory and ribbon search creation errors. The add-in package itself must still be available to ArcGIS Pro through its configured add-in location.

## Configuration Files

### Template Config JSON

The template config JSON is the primary input. It defines the simple templates, grouped templates, target layers/tables, default field values, configured geometry, and configured group associations that Template Editor can place.

The add-in stores only the selected file path in user settings. The template JSON itself is not embedded in the add-in.

Group parts may share a simple-template name. When several definitions have that name, each group reference uses the next matching definition in JSON order. A single definition can be reused by multiple references.

### Association Rules JSON

Association rules help the add-in decide which Utility Network associations are valid for automatic prompts and configured association creation. The setup guide generates them to reach the `Config and rules ready` state; placement can still proceed without a rule catalog.

The default rule path is:

```text
%APPDATA%\TemplateEditor\AllowedAssociationRules.json
```

Users can also choose another rule JSON path in `Settings > Associations > Rule Catalog`.

The source repository may contain a sample or working `TemplateEditor\AllowedAssociationRules.json`, but it is intentionally excluded from the `.esriAddinX` package. End users can generate their own rule JSON from their active map using the settings window.

### Placement Attribute Overrides

Override fields are configured directly under `Settings > Attribute Overrides`.
Enter one field per line using `FieldName | Label | Description | DomainName`;
only the field name is required. Definitions and session values are saved with
the add-in's normal user settings—there is no separate override JSON catalog.

Template preview fill/line and outline colors are configurable under
`Project > Options > Template Editor > Appearance & feedback` using six-digit HEX values.

## Editor Dockpane

The dockpane includes:

- Search box with recent-search history
- `All`, `Recents`, and `Favourites` views using the same template-type tree and detailed template cards
- Favorites and recent-template tracking
- Placement status and configuration health indicators
- Optional compact layout

The editor uses the narrow sidebar layout by default and opens in the Contents pane's left-side dock group as another tab. You can switch the sidebar layout in `Settings > Interface`; ArcGIS Pro controls the saved position after you move the pane.

The `All` view opens by default. Expand a folder such as Overhead Primary to browse its templates; types such as `Framing | Primary` create nested folders, and group parts appear beneath their parent template. `Recents` and `Favourites` show the same template cards directly, without type folders. Search opens matching folders in `All` automatically. Press Enter or click the search icon to save a query to Recent Searches. Click a highlighted template card again to place another copy.

## Placing Templates

1. Select a template in the dockpane.
2. The add-in activates the matching placement tool.
3. Click or sketch in the map.
4. Finish the sketch.
5. The add-in creates the feature, table row, or group.
6. Optional post-placement prompts run based on settings.

Template type behavior:

- Point templates use a point placement cursor.
- Line templates use a line sketch tool.
- Polygon templates use a polygon sketch tool.
- Non-spatial table templates run from the map click workflow and can prompt for association targets.
- Group templates create all configured parts together.
- Expanded group parts create only the selected part.

Right-click a template to place it continuously, mirror its configured geometry, or set attribute overrides. With continuous placement on, **Place With Overrides** applies those values to each placement until you stop continuous placement or select a different template. With continuous placement off, the values apply to the next placement.

For Utility Network line sketches, the add-in uses the device each endpoint snaps to. It prompts for that device's terminal after the first vertex and at the final vertex, using the junction-edge rules for the selected line asset type. An endpoint without a valid device snap has no terminal prompt. The From and To choices follow the first and last sketch vertices and are written to the line's terminal fields when it is created. Canceling a choice leaves that endpoint's terminal at the template default. These prompts apply to line sketches; parallel copy uses its existing placement workflow.

`Settings > General > Line End Terminals` filters these choices by terminal name. `Ignored terminal names` defaults to `Single Terminal`, so those endpoints are placed with terminal `None` without a prompt. Add other comma-separated names to ignore, or enter `Allowed terminal names` as a whitelist; a blank whitelist allows all names not ignored. If filtering removes every terminal at an endpoint, the add-in writes `None` (code `0`) for that endpoint, even when the line template specifies a terminal default. The terminal prompt also offers an explicit `None` choice. Matching is case-insensitive. These settings do not affect parallel copy.

## Preview, Rotation, and Mirror

Configured group layouts can show a preview before placement. Point, line, and polygon placement tools keep preview state in sync with the selected template.

Keyboard controls:

- Hold `R` and move the mouse to rotate a configured preview.
- Release `R` to stop rotating.
- Press `E` to reset rotation.

The dockpane also supports placement mirror modes where configured geometry needs to be flipped before placement.

## Line Splitting

Template Editor can prompt to split underlying lines after placement.

Supported cases include:

- Point templates placed on eligible target lines
- Line endpoints placed on eligible target lines
- Configured group line parts with start/end split behavior

Settings control candidate distance, eligible placement groups, eligible target groups, duplicate prompt suppression, interior-only splitting, and whether the add-in always asks or auto-splits when only one candidate exists. The Line Split settings also include an included target asset groups list. It defaults to `ElectricLine: Overhead Primary` and `ElectricLine: Underground Primary`, so only those lines are offered as split candidates. Entries are comma-separated `FeatureClass: Asset Group` pairs; an asset group name without a feature class applies to all target line classes. Clear the list to allow every asset group.

## Parallel Copy

When placing a line template, Template Editor can create a parallel copy from selected line features.

The workflow supports:

- Default offset distance
- Left/right side selection
- Remembering the last distance and side
- Multi-segment selected-line spans
- Optional connected-span enforcement
- Optional automatic creation when selected lines exist

The parallel-copy prompt opens near the lower-right of the ArcGIS Pro window and sizes itself to its content so controls are not clipped.

## Utility Network Associations

Template Editor can create or prompt for several association types:

- Configured group associations
- Structural attachment
- Containment in structure points
- Containment in structure boundaries or lines
- Junction-junction connectivity
- Non-spatial record associations

Association behavior is controlled in `Settings > Associations`.

Candidate prompts can highlight the selected feature on the map, controlled by `Settings > Interface`. Association prompts zoom only when the placed feature and candidates fall outside the current view. Line split prompts keep the current map extent so a long candidate line does not pull the view away from the placement point. Post-placement searches reuse layer and rule information where possible to reduce repeated work.

Prompt modes:

- `Always ask`
- `Auto-create when one candidate`
- `Review multiple only`
- `Never create`

Configured group associations can run in:

- `Fast`: batch configured group associations into one edit operation.
- `Debug`: create associations one at a time to isolate exact failures.

Automatic prompts that create associations with multiple targets run the target edits together on the ArcGIS main thread while keeping each association as a separate operation.

## Placement Attribute Overrides

Template Editor supports two override scopes:

- Session overrides: configured in Settings and applied across placements.
- One-time placement overrides: opened from the template context workflow and applied only to the next placement.

Override definitions and session selections are saved in `user-settings.json`. Favorites for placement overrides are saved in:

```text
%APPDATA%\TemplateEditor\placement-override-favourites.json
```

## Settings Tabs

The settings window is organized into:

- `General`: template config path and validation.
- `Line Split`: split prompting, candidate limits, target groups, and target names.
- `Parallel Copy`: offset defaults, multi-segment behavior, and selected-line automation.
- `Associations`: prompt modes, search distances, fallback groups, and rule catalog generation.
- `Attribute Overrides`: session-level placement attribute overrides.
- `Interface`: sidebar and compact layouts, recent template count, map hint and preview colors, and diagnostics.

## Troubleshooting

### The Editor Does Not Open

Check that a template configuration JSON is selected in `Settings > General` and that the file still exists.

If validation is enabled, resolve validation errors before opening the editor.

### A Template Is Missing

Check that:

- The search box is clear.
- The correct view is selected.
- The template exists in the selected config JSON.
- `Reload Config` has been run after editing the JSON.

### Group Parts Are Not Visible

Switch to `Groups` view and expand the group row. Group parts are not expanded in the `All` view.

### Associations Are Not Prompting

Check:

- Association prompts are enabled.
- The target layer is selectable and present in the map.
- A valid association rule exists or fallback target settings match the map.
- Search distances are large enough for the placement.
- The selected prompt mode allows prompting.

### Terminal Choices Are Not Appearing

Check that the line is being drawn with the line sketch tool, the endpoint snaps to a device feature in the active map, the line belongs to a Utility Network, and a junction-edge rule permits a terminal on that device for the line's asset group and type. The line layer must have `FROMDEVICETERMINAL` and `TODEVICETERMINAL` fields.

### Split Prompts Are Not Appearing

Check:

- Line split prompts are enabled.
- The placed template group is listed as eligible.
- The target line group or subtype/layer name is listed as eligible.
- The split search distance is large enough.
- Interior-only splitting is not filtering out endpoint candidates.

### Parallel Copy Is Not Offered

Check:

- The selected template is a line template.
- At least one source line is selected.
- Parallel copy prompts are enabled.
- Multi-segment settings match the selected geometry.

### Placement Fails

Common causes:

- Missing target layer or table
- Invalid subtype or domain value
- Required field missing from defaults
- Utility Network rule does not allow the requested association
- Selected feature is not a valid target
- The active map is connected to `DEFAULT` and default-version placement prevention is enabled

Read the popup details, adjust the template/config/map selection, and try again.

## Developer notes

Build the ArcGIS Pro 3.5.9 add-in from the repository root:

```powershell
dotnet build TemplateEditor.csproj --no-restore
dotnet test TemplateEditor.Tests/TemplateEditor.Tests.csproj --no-restore
```

ArcGIS Core and Mapping objects must be read or changed on the Main CIM Thread
through `QueuedTask.Run`. WPF windows and controls must be accessed through the
application dispatcher. Keep disposable ArcGIS rows, cursors, definitions,
feature classes, and overlay handles inside the scope that owns them.

A successful build verifies compilation and packaging, but not DAML registration
or interactive behavior. Before release, exercise point, line, polygon, and table
placement; terminal choices at both line ends; preview rotation; offset/parallel
copy; line splitting; Utility Network associations; settings persistence; and
light/dark UI resources in ArcGIS Pro 3.5.9.

UI labels use ordinary hyphens and words instead of en/em dashes and arrow glyphs.

### Library usability and part removal (3.4.20)

- Working Library uses one scrolling body with a fixed footer. Expanding Library locations grows the normal window to the available monitor height; path/status text has no independent vertical scrollbar. Smaller screens retain one body scrollbar.
- Both editions show point, line, polygon, table-record, or complex-group icons, based on all resolved group parts. Explicit geometry and sketch types take precedence; active-map dataset types are queried on the MCT. Unavailable custom datasets retain a generic icon. Native resource references respond to light/dark theme changes.
- In Edit Template, select a group part and choose Remove. Save Changes reviews the removed part and incident associations. Fixed-layout origin removal picks the next spatial part, rebases coordinates, and updates surviving association IDs. Sketch placement drivers and the final part remain protected. Shared definitions and other groups are retained; View History can restore removed membership.
- Manage Categories opens with standalone templates and collapsed groups. Expand a group to check individual parts. Shared definitions share checkbox state across groups. Select visible excludes collapsed parts and contextual parent rows; Whole category explicitly includes every matching definition, including collapsed parts. All action buttons use the same dimensions and native icons.
- These edits save working SQLite revisions. Production JSON and publishing behavior are unchanged.

### Working Library sizing correction (3.4.21)

Library locations now remeasures after both expansion and collapse, fits the current checkout status, and resets the scroll position. Collapsing no longer restores an undersized window after status text changes. A single scrollbar remains available when the monitor cannot fit the content.

### Placement contents and lifecycle browsing (3.4.22)

Both editions use theme-aware vector placement silhouettes. Groups have a frame; points, lines and polygons can appear together, and a small table grid independently indicates records. All 15 nonempty combinations are supported. Tooltips describe the contents and part counts; unavailable types remain explicit instead of erasing known contents.

Administration opens with **All states**, including current standalone templates, expandable groups and retired roots. The **Library state** filter narrows the same library view to Published, Working or Retired. Status has its own text, symbol and colored badge:

- **Published** matches the current recorded production release (the imported production baseline before the first publish).
- **Working** is new or differs from that release. A group's comparison includes its resolved shared definitions. This describes unpublished changes; it does not exclude a template from the next explicit publication.
- **Retired** is absent from the working library and retained in a retirement archive. The tooltip distinguishes retirement pending publication from retirement already reflected in the current release.

Retired entries and their expanded parts are browse-only. Their context menu offers **Restore Template...** on the root and **View History**; editing, duplication, retirement and placement are unavailable until restored. Imported retirement archives remain available for historical comparison even when retirement predates the first SQLite commit. Restored identities appear once in the current library, and identical names do not merge active and retired entries.

Lifecycle browsing reads SQLite snapshots without upgrading the schema or initializing publishing. Stable identities survive renames; publishing and rollback refresh status against the current release. Archived display entries never enter the placement configuration or JSON export. Check-in, release history, explicit publishing and backwards-compatible JSON remain unchanged.

### Active and Obsolete production flags (3.4.23)

Simple and group template objects support an optional `Status` property alongside `TemplateType`, for example `"TemplateType": "Underground Switch", "Status": "Obsolete"`. The supported values are `Active` and `Obsolete`. Missing, null or empty values are read as Active. Older config files retain their exact bytes until edited; unknown text values are retained and shown as Unknown instead of being silently relabeled Active.

Both editions display the flag and provide a **Template status** filter. Obsolete templates remain visible and placeable. This flag does not retire templates or remove them from production. In Administration the separate **Library state** filter shows Published, Working and Retired, with All states as the default. Published means the working definition matches the current recorded release.

Use the Status selector beside Template type in Edit Template to change a group's or standalone template's flag. The selected part's Status selector in Layout & Associations changes its simple definition. Group flags do not cascade to their parts; shared simple-definition changes identify other affected groups during review. New captures default to Active.

Status changes create normal SQLite working revisions and appear in change review, history and publishing. Only explicit publication changes production JSON. The status is stored on the template object, never inside DefaultFieldValues. Retirement, restore, duplicate, release rollback and raw JSON export retain the flag without a database schema migration.

### Bulk Active/Obsolete maintenance (3.4.24)

Open **Templates > Manage Templates...**, filter by category, kind, name or current template status, and check the entries to change. Groups remain collapsed initially; expand one to check its exact simple definitions. Select visible excludes collapsed parts. Whole category includes all matching definitions, including collapsed parts, and ignores the other filters.

At the bottom choose **Change > Template status**, choose Active or Obsolete, then **Review changes...**. Review lists each current/proposed flag and identifies groups using changed shared definitions. Applying creates one SQLite working revision. Production JSON changes only through an explicit Publish. No-op status assignments create no revision. Cancel and invalid selections leave the library unchanged.

Group status changes do not cascade to parts. To change component definitions, check those parts explicitly. Status flags do not retire templates or prevent placement. Category maintenance remains available through **Change > Category** in the same window; the selected operation alone is applied. The status column shows the production Active/Obsolete flag, not the Published/Working/Retired library state.

### Template status visibility in Settings (3.4.25)

The library pane no longer contains the Active/Obsolete filter. In **Template Settings > General > Template Library > Show template statuses**, choose All statuses, Active only or Obsolete only, then save. This personal preference persists across sessions in both editions and refreshes the library when settings are saved or the pane reopens. Older settings default to All statuses. Cancel leaves the current filter unchanged.

Status badges remain in the library. Administration's Library state filter and status-editing controls, including bulk changes in Manage Templates, remain available. This visibility setting does not change template flags, SQLite revisions or production JSON.

### Capture fixed geometry or free-draw templates (3.4.26)

In Create Template from Selection, open **Capture Selection > Geometry at placement**:

- **Fixed geometry** (default) saves the source shapes and relative offsets. The resulting layout is placed at an insertion point. Rounding applies to stored coordinates.
- **Free draw** retains attributes, parts, internal associations, feature IDs and terminal references, and draws new geometry during placement. Every spatial part uses the same new sketch. Table records can accompany the spatial parts. All spatial parts must have the same geometry type; mixed point/line/polygon layouts require fixed geometry.

Choose the mode before Capture Map Selection. For ordinary single-part straight source geometry you can also change modes after capture, before saving. The layout preview in Free draw is labeled as a source sample; captured coordinates are not exported, and rounding is disabled. Free-draw lines and polygons use the existing `SketchType` format. Free points use a legacy-compatible zero offset at the clicked location. No new production-config property or placement-engine change is required.

Free draw can capture curved/multipart source shapes and use geographic maps, because the source coordinates are only a preview. Switching such a capture to Fixed geometry requires recapturing compatible straight, single-part geometry in a projected map. Existing fixed capture safeguards remain in place. Existing templates retain their original geometry when edited; the new mode selector applies when creating templates.

Creation and change review save working SQLite revisions. Production JSON remains unchanged until explicit publication.


### Suggested names for new templates (3.4.27)

Create Template from Selection now prefills the name from the primary spatial part (part 1). The checked Auto option beside Template name keeps the suggestion synchronized with the current Default Attributes or Advanced JSON values. Changing the origin or recapturing selection also refreshes it. Typing a custom name turns Auto off; check Auto again to use the current suggestion. Existing template editing and explicit simple-part names remain manual.

The suggestion follows the current library naming convention: Compatible Unit, then Framing Number with an SS prefix, then Item Number. Empty, Unknown and Not Applicable identifiers are skipped. Without an identifier, it uses asset group and asset type descriptions, then the dataset name. Primary and secondary line templates append a phase suffix such as C5320120-3S, using asset type or normal phases. Coded values are resolved through the active map schema when available. Source attributes can supply a suggestion even when they were not included in the initial default-field selection; explicit defaults take precedence.

Suggestions update without committing or rebuilding the attribute grid. Incomplete numeric values or malformed JSON retain the last valid suggestion until corrected. Existing library names are compared without case and suggestions receive a numeric suffix when needed. Generated part names use the current asset group/type descriptions and the final template name. No naming metadata is added to the production config; saving still creates a working SQLite revision and production changes only on explicit Publish.

Validation: portable Administration regression tests, Editor edition checks, and both SDK 3.5.9 release builds. Detached WPF previews exercise suggested-name bindings, manual overrides, Auto restore and compact layouts in light and dark themes. Live ArcGIS Pro testing remains required for host-specific rendering and map capture.


### Release preparation UI threading fix (3.4.28)

Publish release and Review rollback now capture the release name and notes on the window's UI thread before starting background SQLite preparation. Previously the background lambda read the dialog's TextBox properties directly, which caused "The calling thread cannot access this object because a different thread owns it." after submitting the release details. This error occurred before the production review and publication steps. Errors inside release actions now also record the exception stack in the existing log.

The existing change review, acknowledgement, production validation, explicit Publish action and rollback safeguards remain in place. Validation reproduces the original WPF thread error and exercises the fixed publish and rollback preparation paths using temporary SQLite libraries in light and dark preview themes. It verifies captured names/notes, rollback targets, unchanged working drafts, unchanged production bytes and no new release records during preparation. The live ArcGIS Pro publish workflow still needs user verification; no production publish is performed during development.


### Library health and publication summaries (3.4.29)

Open **Library Health** from the existing Templates library menu in Administration. The report inspects the current working snapshot and compares findings with the last recorded production release using stable template identities. It lists structural errors, active-map compatibility warnings, placement advisories and checks that could not run. Search the findings or filter by severity and by New, Existing, Resolved or Not compared. Retired templates are historical records and are excluded from the working publication candidate. Legitimate repeated simple-template names retain the existing occurrence-aware resolver; they are not automatically treated as duplicate errors.

Structural checks include missing names/targets, duplicate group names, unresolved parts, missing/repeated part IDs, malformed coordinates and broken or unsupported associations. Existing SDK validation supplies map target, field/default/domain, geometry and association-catalog findings. Map warnings describe the active map rather than every editor's deployment environment. Incomplete coverage is shown explicitly and does not falsely resolve previous warnings. If the active map view changes during the comparison, findings are left Not compared.

Select a finding and choose **Open template** to edit its current working definition. A simple definition used inside a group opens that group with the affected part selected. Ambiguous names and resolved/library-wide findings do not guess an editable target. A portable library must be checked out before editing. The report checks the selected library and working revision before opening the editor and refreshes after it closes. Refresh also reloads changed snapshots. Some structural defects prevent the existing editor from loading a template; those still require maintenance, revision restore or source repair as appropriate.

Production change review now opens on **Template summary**, with Added, Updated, Retired, Restored and Removed rows. It identifies renames, category/status/default changes and groups affected by shared part definitions. Part definitions are hidden initially and available through **Show part definitions**. **Field details** retains the complete comparison, including library metadata, ordering and formatting differences. Rollback summaries compare the selected release artifact against captured production bytes, not against newer working edits. Retirement labels use working-library history; an otherwise unrecorded disappearance is labeled Removed.

Health inspection and change review do not publish production. Existing validation gates, explicit acknowledgement, stale-review checks, byte verification and publication locks remain in place. No new production JSON properties are introduced by this milestone.

Validation includes 11 new model/SQLite regression tests, the existing portable suite, light/dark WPF health/summary previews and the 20-scenario publication/rollback workflow check. Detached previews substitute the Pro host and map validator; live ArcGIS Pro map/schema and native-theme verification remains required.


### Bulk default attributes in Manage Templates (3.4.30)

In the Administration library menu, open **Manage Templates**, check the intended templates or individual parts, then set **Change** to **Default attributes**. For this action, checking a group includes all of its resolved simple definitions. Shared definitions and repeated-name occurrences are resolved using the existing placement resolver and each definition is edited once. To omit a part from a group, uncheck the group and check the desired parts individually. Category and Template status retain their existing selection behavior.

In the **Default attributes** tab, choose **Load checked fields** with the intended map active. Choose a field by alias/name; the picker shows how many loaded definitions have an editable field. Fields do not have to be in the initial capture-field list or already stored as defaults. Compatible schemas share one input row. Different types, domains, nullability, lengths or ranges receive separate inputs, even when the field name is the same. Hover over a row's target context to see its definitions. Current defaults show their common value or a mixed-value indication.

Edit a value to enable **Apply** for that schema group, or explicitly check Apply to use the shown value. Coded fields use domain choices; other fields use typed scalar input, including Null when permitted. Only checked schema groups contribute requested changes. Subtype and system fields are excluded from bulk editing; change subtypes in Edit Template so dependent domains can be refreshed. Targets without applicable schema, missing/read-only fields and unchecked schema groups are listed as skipped during review.

**Review changes** lists old/new defaults for every changed definition and every affected group/part, including unchecked groups that share a changed definition. Shared impacts or skipped definitions require a working-library acknowledgement before Save. Existing numeric codes, string codes and domain descriptions retain their storage representation; newly added coded defaults use the legacy description convention. Ambiguous domain descriptions are skipped rather than silently selecting another code. Numbers in text fields are accepted, and a numeric no-op preserves the existing number token and formatting.

Map schemas are refreshed before review and again before saving. A failed schema refresh clears stale field metadata. If the reviewed changes would differ after refresh, saving is rejected until fields are reloaded and the changes reviewed again. Selection changes discard loaded inputs, and the selected library and database revision are checked before saving. Portable snapshots require checkout.

Accepted changes create **one SQLite working revision**. The source features, template names, categories, statuses, geometry and associations are retained. Production JSON is unchanged until explicit Publish; publication summaries and history include the changed defaults and affected groups. No new production-config property is required.

Validation includes 21 new model/SQLite tests, light/dark WPF controls and compact-layout checks, and 16 detached bulk-workflow scenarios covering save/cancel, shared acknowledgement, approved partial application, schema changes, invalid values, missing maps and read-only snapshots. Live ArcGIS Pro schema/host verification remains required.


### ArcFM Editor XI dependency compatibility (3.4.31)

ArcGIS Pro can report assembly conflicts when Template Administration and ArcFM Editor XI package different SQLitePCLRaw versions. The reported ArcFM installation uses assembly version **2.1.11.2622** for batteries_v2, core and provider.e_sqlite3. Version 3.4.30 of Administration shipped 2.1.13.3146.

The compatibility build uses **Microsoft.Data.Sqlite.Core 8.0.29** with explicitly pinned **SQLitePCLRaw.bundle_e_sqlite3/core 2.1.11**, resolving provider.e_sqlite3 2.1.11 as well. This is a supported dependency graph, not a suppressed NuGet downgrade. Microsoft.Data.Sqlite.Core 8.0.29 permits this wrapper generation; later 8.x packages require newer wrappers. The separately pinned **SQLitePCLRaw.lib.e_sqlite3 2.1.13** retains the same bundled native SQLite engine as 3.4.30. Managed wrapper and native-engine package versions are independent. See [Microsoft's custom SQLite configuration guidance](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions) and the [8.0.29 package dependencies](https://www.nuget.org/packages/Microsoft.Data.Sqlite.Core/8.0.29).

Initialization probes for an existing process-wide provider before preloading our native module or calling Batteries.Init. An already functioning provider is reused by this initializer. A packaging check rejects any of the three managed SQLitePCLRaw DLLs whose assembly version differs from 2.1.11.2622. The standard Editor edition continues to exclude SQLite dependencies.

Replace the installed Template Administration package with 3.4.31 through the normal add-in installation process and fully restart ArcGIS Pro. No library migration or production JSON conversion is required. Do not manually replace DLLs inside ArcFM or ArcGIS Pro. If ArcFM is upgraded to a different dependency generation, review the pins and repeat coexistence checks rather than assuming this version policy remains appropriate.

Validation covers exact managed identities, native binary comparison with 3.4.30, fresh-process initialization with and without a preinitialized provider, concurrent initialization/queries and the existing portable library regression suite. Provider-check diagnostics are available through the working-library tool with `provider-check` and `provider-check --preinitialize`. The latter simulates an already initialized provider, not the actual ArcFM application. Full startup and workflow verification with both installed add-ins remains required; matching the reported identities does not certify vendor compatibility.
