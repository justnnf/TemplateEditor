# Release notes

## 3.5.31

- **Placement responsiveness.** Activation checks each shared target once, avoids redundant recent-template writes, and shows a short status when target checks take longer. Timing logs now include placement build, edit execution, and association processing.
- **Placement recovery.** A failed line or polygon placement can restore its sketch before any edits are created. Pending placement overrides are kept for the retry. If only configured associations fail after placement, retry eligible associations using the features and rows already created.
- **Capture review.** See which parts came from the map selection, which were included through containment, and which associations were excluded because an endpoint was outside the capture.
- **Changed-template placement tests.** Test added and updated templates against the recorded production release, including groups affected by shared-part updates. The runner checks targets against the selected disposable file geodatabase and produces a report labeled with the working revision. Production changes through explicit publishing.

## 3.5.30

- **Load Break Ampacity default.** Added `LOAD_BREAK_AMPACITY` to the built-in capture defaults. Settings that use the previous built-in list pick up the new field on upgrade, and customized lists are preserved.
- **Capture settings icons.** Added ArcGIS Pro icons to **Add**, **Remove**, and **Refresh Map Fields**.

## 3.5.29

- **Capture field picker.** The Administration settings use a dropdown of eligible fields from the active map. Search by name or alias, use **Add** to include a field, and use **Remove** to drop one or more fields from the saved list.

## 3.5.28

- **Parallel Copy controls.** The in-map and floating prompts use native **Left** and **Right** radio buttons, with matching **Draw instead** and **Create** buttons and a highlighted **Create** action.

## 3.5.27

- **Replace groups from map selection.** Capture the full replacement group and review its geometry, attributes and Utility Network associations. The group keeps its name and working history.
- **Rename templates.** Change the name of a group or standalone template in **Edit Template**.
- **Permanent deletion.** **Delete Permanently** requires a removal review followed by a separate confirmation that defaults to **No**. It creates a working revision without a retirement entry. Shared definitions and earlier revisions are retained. Production changes through publishing.

## 3.5.26

- **Place a part with its contents.** Selecting a container part in the template library now places it with all its contained units by default, including nested units. The selected part anchors the placement, and configured associations between the included parts are carried through. Choose **Place Without Contents** from the part's context menu to place it by itself.

## 3.5.25

- **Asset Group and Asset Type across template parts.** Select parts that share a dataset and starting subtype, then edit both fields in **Default Attributes**. Changing Asset Group refreshes the Asset Type choices from the active map and flags defaults that need attention. Save review identifies shared definitions, and edits stay in the working library until you publish.

## 3.5.24

- **Inline multi-part editing.** Select multiple rows with **Ctrl** or **Shift** in Template Parts. The regular Default Attributes grid can edit, add, or remove defaults for parts with the same dataset and subtype. It shows compatible fields and flags mixed values.

## 3.5.23

- **Group status.** Changing a group to Active or Obsolete also updates its parts in Edit Template and Manage Templates. **Match part status** aligns existing mixed groups. Save review identifies other groups that use the affected definitions.
- **Multi-part defaults.** Introduced editing, adding, and removing defaults for selected parts from Edit Template. The workflow started in a separate dialog and moved into the regular grid in 3.5.24.

## 3.5.22

- **Preview overwrites.** Export JSON Preview asks before replacing an existing preview file and defaults to **No**. Production JSON remains a publishing destination.
- **Layer name repair.** Capture uses standard Utility Network names for recognized numbered layers such as `L0ElectricDevice`. **Fix layer names** corrects saved targets and eligible generated names through the working-library save review.

## 3.5.21

- **Save review after removing a group part.** The review matches surviving parts, associations, and definitions to their original entries. Removing a part shows the removals and any real edits, even when later entries shift position in the library.

## 3.5.20

- **Placement timing.** Added opt-in diagnostics for template activation, preview geometry and overlays, association candidate searches, map focus, and target prompts. Prompt timing ends when the controls load or render. See [Placement timing](docs/development.md#placement-timing) for setup.

## 3.5.19

- **Special characters in template fields.** Edit Template, change review, and newly written library JSON display values such as `G&W ELECTRIC` with the literal ampersand. Older escaped values still read as the original text, and the JSON writer continues to escape quotes, backslashes, and control characters where required.

## 3.5.18

- **Field search.** In Edit Template, the **Search fields** box filters available default attributes by alias or schema name. Press **Down** to open the matching fields.
- **Domain values.** Newly added coded-domain defaults save their descriptions, such as `600 A` for `LOAD_BREAK_AMPACITY`. Previously stored defaults retain their representation.
- **Named draft dialogs.** Removing a draft and converting a shared checkout use standard ArcGIS Pro confirmations with **No** as the default.

## 3.5.15

- **Template cards.** Standalone templates show their ID and useful name details without pipe separators. Group parts show their equipment name and original part number. Status badges sit on the right, with a below-text layout for narrow cards.
- **Search filters.** Both editions can narrow text searches by category, Active or Obsolete status, template kind, and placement type. Parent categories include their subcategories. Administration also offers Library state in the same dropdown. Resetting filters returns publication visibility to the Template Settings default. Search buttons use a consistent hover highlight in dark mode.
- **Containment.** Group parts appear under their configured containers. Counts appear next to the container metadata, and search opens the branches needed to reveal matching parts. Uncontained parts remain at the group level. Connectivity and structural attachment continue to work during placement. The configuration format stays compatible with existing libraries.

Current features and workflows are in the [Template Editor guide](README.md). Build and validation guidance is in [Development](docs/development.md).

Historical changes remain available in Git history.
