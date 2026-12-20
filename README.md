# Template Editor

An ArcGIS Pro add-in for placing utility features, grouped layouts and table records from a template library. Template Administration extends the same library view with authoring, maintenance and publishing.

## Editions

| Edition | Features |
| --- | --- |
| Editor | Browse and place templates from distributed JSON, with previews, favourites, attribute overrides and Utility Network workflows. |
| Administration | All Editor features, plus template creation and editing, SQLite working libraries, bulk maintenance, history, retirement, publishing and rollback. |

Install only one edition at a time. Both use the same add-in identity and settings. Packages are in [Release/Editor](Release/Editor) and [Release/Administration](Release/Administration).

## Get started

1. Install the add-in and open an ArcGIS Pro project.
2. Open **Templates** using **Open Editor** on the ribbon.
3. Open **Template Settings** from the library menu and choose your production configuration JSON.
4. Open the intended map. For Utility Network associations, generate or select a rule catalog in **Template Settings > Associations**.
5. Select a template and click or sketch in the map.

The add-in does not include a customer template library. Missing configurations produce a notification without forcing a file-selection dialog.

## Browse and place

- Browse by template type, search by name or description, or use **Recents** and **Favourites**. Nested types appear as folders.
- Icons distinguish points, lines, polygons, table records and combinations within groups.
- Select a group to place all its parts. To place a subset, expand the group and select a container part, such as a switch in a cubicle. Placement includes its contained units at every level and keeps the configured associations between the included parts. Right-click the container and choose **Place Without Contents** to place that part by itself.
- Standalone cards show the template ID and useful details from its name. Group parts lead with the equipment name and original part number. Cards display the name segments without pipe separators. Status badges sit on the right and move below the text in narrow cards.
- Parts nest under their configured containers, with the containment count on the container's metadata row. Uncontained parts stay at the group level. Search opens the group and container branches needed to reveal matching parts. Only containment affects the card hierarchy.
- Use **Search filters** next to the search field to combine category, publication status, template kind and placement type with your search. Pick a parent category to include its subcategories. A group matches a placement filter if it contains that type of part. Administration also offers **Library state** in the same dropdown.
- **Active** and **Obsolete** are publication flags. Template Settings sets the default visibility. The search dropdown can override it for the current session, and **Reset search filters** returns to the settings default. Obsolete templates remain placeable.
- Right-click for continuous placement, attribute overrides, mirroring and placement at an offset.
- Use compact layout for a denser library view. The pane can be docked alongside Contents.

Point templates use a point cursor. Free-draw lines and polygons use sketch tools; fixed layouts retain configured geometry. Table templates use the map-click workflow and can prompt for association targets.

### Previews and geometry

Configured layouts display a map preview. Hold **R** and move the mouse to rotate it; press **E** to reset rotation. Preview colours are configurable in ArcGIS Pro Options.

**Parallel Copy** uses selected lines with an offset distance and side. In the map prompt or floating window, choose **Left** or **Right**, then select **Create** to use the offset preview or **Draw instead** to start a new sketch. Both prompts use ArcGIS Pro controls for light and dark themes. Settings control connected spans, remembered choices and automatic prompting.

**Line Split** can split eligible lines beneath placed points or line endpoints. Settings control target groups, search distance, interior-only splitting and handling of single candidates.

When a group shares a target layer or table across parts, activation checks that target once. Reopening the most recent template also skips a redundant settings write. A brief status message appears if target checks take longer than expected. Optional placement timing measures activation, previews, target prompts, edit creation, and association processing. See [Placement timing](docs/development.md#placement-timing) for setup.

When line or polygon placement fails before creating edits, the add-in tries to restore the sketch and preserves pending placement overrides so you can correct the issue and try again. If features or rows were created and a configured association can be retried, **Retry failed associations** uses the existing rows.

### Attributes and associations

Session attribute overrides apply across placements. Placement overrides apply to the next placement, or each placement while continuous mode remains enabled. Configure fields and saved choices under **Attribute Overrides**.

Utility Network workflows support configured group associations, structural attachment, containment, connectivity and non-spatial records. Prompt modes can always ask, handle one candidate automatically, review multiple candidates only, or disable creation. Candidate highlighting and search distances are configurable.

When sketching lines, snapping an endpoint to an eligible device can prompt for its terminal. Choices follow the first and last vertices. Allowed and ignored terminal names are configured in **General**; the prompt also offers **None**. Parallel Copy uses its own workflow.

### Find Asset

The ribbon searches Facility ID, Switch Number, Site ID or Global ID. Switch Number uses a contains search; the others use exact matches. Results support adding to selection, zooming and panning for spatial features. Clear the search to clear its results.

## Author and maintain

Administration adds an **Admin** badge and library status to the existing library view.

### Create and edit templates

- Choose **Create Template from Selection** after preparing map features, attributes and associations.
- After a capture, open **Capture Selection** to review the features and records that came from the map selection or from containment, along with the captured links and links excluded because an endpoint was outside the capture.
- In **Template Settings > Administration**, search the active map's eligible fields by name or alias. Choose a field from the dropdown and click **Add**. Select one or more saved fields and click **Remove**, then save your settings. **Add**, **Remove**, and **Refresh Map Fields** use ArcGIS Pro icons.
- Load Break Ampacity (`LOAD_BREAK_AMPACITY`) is included in the built-in capture defaults when available. Existing settings that still use the previous built-in list pick up the new field automatically. If you use a customized list, you can add it from the dropdown. Asset Group and Asset Type are captured automatically when available.
- Selection capture uses standard Utility Network layer names such as `ElectricDevice`. If an existing template has a numbered layer name such as `L0ElectricDevice`, open **Edit Template > Default Attributes > Fix layer names**. Review the corrected target and generated names before saving.
- Choose fixed geometry or free draw. Free draw uses captured features for defaults and associations while geometry follows the placement sketch. Fixed capture requires supported geometry in a projected map.
- Suggested names follow identifying attributes while **Auto** is enabled. Typing a custom name turns Auto off.
- Right-click and choose **Edit Template** to rename a group or standalone template in **Template name**, or to edit descriptions, template types, defaults and parts. Individual part names are editable in **Layout & Associations**.
- To rebuild a group, select the full set of replacement features on the map, including any parts you want to keep. Right-click the existing group and choose **Replace from Map Selection**. Review the captured geometry, defaults and Utility Network associations before saving. The group keeps its name and history, and shared definitions stay available to other groups.
- In **Default Attributes**, use **Search fields** to filter available fields by alias or schema name. Press **Down** to open the matching fields, select one, and click **+** to add it. The picker uses the active map schema, including fields outside your capture preferences.
- Use **Ctrl** or **Shift** in **Template Parts** to select multiple rows and edit, add, or remove defaults in the same **Default Attributes** grid. The selection must share a dataset and subtype, and the grid offers compatible fields. **Mixed values** marks differences in existing defaults. Enter a new value to apply it to the selection.
- To change **Asset Group** and **Asset Type** together, choose the new Asset Group first. The grid reloads fields and domain choices from the active map and flags values that are invalid for the new group. Choose the new Asset Type and review any other flagged defaults before saving. Review also identifies other templates that use the edited definitions. Saved changes stay in the working library until you publish.
- Default inputs use subtype-specific domains from the active map. New coded-domain defaults save the selected description, such as `600 A` for **Load Break Ampacity**. Existing coded defaults keep their storage format. **Not Applicable** values can be hidden.
- Attribute values such as `G&W ELECTRIC` stay readable in Edit Template, change review, and newly written library JSON. The add-in also reads older JSON escapes such as `\u0026` as their original characters.
- Reorder parts, choose the origin or remove a part. Removing a part also removes its internal associations and its simple definition if no group still uses it. Pan and zoom the preview and resize the parts pane.
- When you save a group edit, the review tracks the original parts, associations, and template definitions. It lists removals and actual edits, including any geometry or association changes from choosing a new origin.

### Manage Templates

Use **Manage Templates** for bulk categories, Active/Obsolete flags and default attributes. Groups expand to show their parts.

Changing a group's **Active** or **Obsolete** status in **Edit Template** or **Manage Templates** also updates its parts. In **Edit Template**, use **Match part status** to align an existing mixed group. The save review identifies other groups that use a changed part definition.

For default attributes, check templates, load their fields with the intended map active, choose a field and set values for applicable schemas. Checking a group includes its resolved simple definitions. Domain choices and typed inputs reflect each schema; fields need not already be stored as defaults.

Review lists old/new values, skipped definitions and every group affected by shared parts, including unchecked groups. Shared changes require acknowledgement. Schemas and library revisions are checked again before saving. Accepted bulk changes create one working revision.

Templates can also be duplicated, retired and restored. Retirement is separate from Active/Obsolete: retired templates stay in the working library and are omitted from publication. Administration can browse published, working and retired states with distinct badges. Template history supports reviewing and restoring revisions.

To remove a group or standalone template from the working library without a retirement entry, right-click it and choose **Delete Permanently**. Review the removals, choose **Continue to confirmation**, then confirm in a separate dialog that defaults to **No**. Shared definitions and earlier library revisions are retained. Production picks up the removal when you publish.

## Working library

SQLite stores templates, drafts, retirement records, metadata, revisions and releases. **Saving working edits does not change production JSON.**

Select a local or shared `.sqlite` or `.db` master in **Template Settings > Working Library**, independently of the production destination. A blank working path uses the automatic local library.

Use **Working Library** from the library menu to:

- **Check out** a portable master for exclusive editing in a local copy.
- **Check in** verified changes to the master. One rolling previous copy is retained.
- **Refresh snapshot** for the latest read-only shared state.
- **Resume checkout** after restarting Pro if the shared baseline is unchanged.
- **Save and release** to preserve a recovery library before releasing a retained checkout.
- **Save library copy** to create a portable copy, or **Import JSON** to create a library from a config and its retirement archives.

Closing Pro releases the shared lock and retains local checkout data. Another administrator may then check out the master; conflicting drafts cannot overwrite newer shared changes. Check in or preserve and release a retained checkout before switching libraries.

Shared storage must support Windows file-sharing locks and atomic replacement. Do not edit the shared master using another SQLite application or delete active checkout locks. Local snapshots remain browsable when the share is unavailable.

### Named drafts

Named drafts are local copies of a portable shared working library. Select the shared SQLite file in **Template Settings > Working Library**, then open **Named Drafts** from the Templates menu.

1. **Create and open draft** starts from the latest shared save. Edit templates through the usual library view. Use **Keep draft and return to shared** to pause, and **Open draft** to resume on the same computer.
2. **Review check-in** compares your draft with its starting point and the latest shared save. Changes to different templates merge automatically. If both copies changed the same template, compare the original, shared and draft values, then choose which copy to keep. If the shared save changes during the review, start the review again.
3. **Check in draft** saves the reviewed result to the shared SQLite library. Leave **Keep the draft open after check-in** checked to continue editing from that merged save, or clear it to return to the shared library.
4. To send changes to editors, return to the shared library, check it out, and choose **Publish current working copy** in **Library History and Publishing**. Use the shared checkout for retirement and archive restore as well.
5. When you finish with a draft, close it, select it in **Named Drafts**, and choose **Remove draft**. Select **Yes** in the ArcGIS Pro confirmation to discard the local copy and any edits you haven’t checked in. Checked-in revisions and published releases remain available in Library History.

If you already have a shared checkout, choose **Convert checkout to draft** and select **Yes** in the ArcGIS Pro confirmation to carry over the saved edits and release the checkout. Check in first if the checkout has new publication or retirement records. If the shared library has moved ahead of a retained checkout, use **Working Library > Save and release** to preserve a recovery copy.

## Review and publish

1. Open **Library Health** to inspect structure and active-map compatibility. Filter findings by severity or comparison with the last published release. Checks without coverage are identified explicitly.
2. To exercise changed placements, open **Template Settings > Placement Test** in a projected test map and choose its disposable file geodatabase. The default scope covers templates added or updated since the recorded production release, including groups with changed shared parts. The report identifies the working revision and tallies the features, table rows, and configured associations created. Save the report for review and discard the test edits in ArcGIS Pro when finished.
3. Use **Export JSON Preview** to inspect backwards-compatible output. If the preview file exists, confirm before replacing it. Choose a separate file from the production JSON.
4. Open **Library History and Publishing** and choose **Publish current working copy**. Enter a release name and edit the suggested notes as needed. The notes summarize the changes being reviewed.
5. Review the template summary and full field details, including additions, changes, retirements, restores and shared-part impacts.
6. Resolve blocking validation errors, acknowledge the review and explicitly publish.

Only explicit publication writes production JSON. Checkout and check-in do not publish. With a portable library, check in after publication to share release history.

The timeline shows working saves and published releases together. To send editors an earlier copy, select the release and choose **Republish selected release**. For an interrupted attempt, **Check publish status** compares it with the production file and updates its status in history.

To go back to an earlier working save, choose its date and time and select **Restore working copy**. A restore creates a new working save. You can return to the previous copy from the same list. Use a template's **View History** action to restore just that template. If a working restore crosses a retirement or restoration, review that lifecycle change through **Retired Templates** or **Retire Template** first.

## Settings and configuration

**Template Settings** contains source paths and status visibility, working-library selection in Administration, line splitting, Parallel Copy, associations, attribute overrides and interface options. Personal appearance, feedback and Find Asset preferences are under **Project > Options > Template Editor**.

Production JSON defines simple templates, groups, targets, defaults, geometry and internal associations. `Status` sits alongside `TemplateType`; missing status means Active. Working metadata stays in SQLite. Existing config structure is retained for distribution to editors.

Group parts can share definition names. A single definition can be reused; repeated definitions resolve by occurrence in JSON order. Shared-part review follows this same resolution.

The optional rule catalog can be generated from the active map. Its default location is `%APPDATA%\TemplateEditor\AllowedAssociationRules.json`. Customer configs and rule files are not bundled.

## Troubleshooting

| Issue | Check |
| --- | --- |
| Missing template | Search, current view, status visibility and library; reload after external JSON changes. |
| Placement unavailable | Open map, editable targets and a named geodatabase version if DEFAULT placement is blocked. |
| Invalid defaults | Subtypes, domains and required fields in the intended map. |
| No associations | Rule catalog, prompt modes, eligible targets and search distances. |
| No terminal choices | Device snapping, junction-edge rules, terminal fields and terminal filters. |
| No splitting or Parallel Copy | Eligible groups, source lines, distances and workflow settings. |
| Library read-only | Checkout ownership, share availability and retained recovery state. |

Logs: `%LOCALAPPDATA%\TemplateEditor\template-editor.log`.

See [Development](docs/development.md) for build and validation guidance and [Release notes](RELEASE_NOTES.md) for recent changes. The original Excel, toolbox and FME files under `TemplateCreationSupportingFiles` serve as references and regression fixtures.
