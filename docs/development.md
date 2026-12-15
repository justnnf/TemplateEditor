# Development

## Build

The project uses WPF, .NET 8 and the existing ArcGIS Pro SDK target. Exact SDK, dependency and package versions are defined in `TemplateEditor.csproj`.

Build both editions without installing them:

```powershell
dotnet msbuild TemplateEditor.csproj -target:BuildBothEditions -property:Configuration=Release -property:AutoDeployArcGISAddIn=false
```

Or build one edition:

```powershell
dotnet build TemplateEditor.csproj -c Release -p:AddInEdition=Administration -p:AutoDeployArcGISAddIn=false
dotnet build TemplateEditor.csproj -c Release -p:AddInEdition=Editor -p:AutoDeployArcGISAddIn=false
```

Editor is the default. Outputs and intermediates are isolated by edition. Packages are copied to `Release/<edition>` with the project version in the filename. Debug builds deploy locally unless `AutoDeployArcGISAddIn=false` is supplied. `DeployArcGISAddIn` explicitly installs; restart Pro to load an installed package.

Both editions preserve the add-in GUID, assembly name, DAML registrations and settings location. Administration replaces Editor. The original FramingEditor also uses this GUID.

## Implementation

- Extend the existing library and MVVM patterns. Use native Esri styles, compact layouts and theme resources.
- Keep WPF controls on the UI dispatcher. Capture plain values before background work.
- Use `QueuedTask.Run` for SDK calls that require the Main CIM Thread. Dispose SDK objects inside their owning operation.
- Keep production exports backwards compatible. Working metadata belongs in SQLite; production changes require explicit publication.
- Resolve repeated group-part names by occurrence using the shared resolver.
- Use ordinary hyphens and words in UI labels, without en/em dashes or arrow font glyphs.

SDK reference: [Esri QueuedTask](https://pro.arcgis.com/en/pro-app/3.5/sdk/api-reference/topic10991.html).

## SQLite compatibility

Administration pins managed SQLite wrappers to the identities reported by the required ArcFM Editor XI installation. A packaging guard checks these identities. The native engine is pinned separately. Editor excludes SQLite dependencies.

Initialization reuses a functioning process-wide provider or initializes the bundled provider. Do not update packages independently or replace DLLs in ArcFM or Pro. Changes require identity checks and actual coexistence testing; matching identities alone does not certify compatibility.

Fresh-process diagnostics are available in `Tools/WorkingLibraryTool` through `provider-check` and `provider-check --preinitialize`.

## Validation

Build both editions after UI changes. Portable Administration tests and Editor edition checks:

```powershell
dotnet test TemplateEditor.Tests/TemplateEditor.Tests.csproj -c Release -p:AddInEdition=Administration -p:AutoDeployArcGISAddIn=false --filter 'FullyQualifiedName!~AssetSearchServiceTests&FullyQualifiedName!~AssociationRuleCatalogTests&FullyQualifiedName!~PlacementAttributeEditorFieldStateTests'
dotnet test TemplateEditor.Tests/TemplateEditor.Tests.csproj -c Release -p:AddInEdition=Editor -p:AutoDeployArcGISAddIn=false --filter FullyQualifiedName~AddInEditionTests
```

Excluded tests require compatible ArcGIS runtime assemblies. Detached WPF previews check layout, bindings and dispatcher ownership while substituting the Pro host and map validator.

Before distribution, verify actual light/dark themes, keyboard navigation, map validation, point/line/polygon/table placement, terminals, rotation, offsets, Parallel Copy, splitting, associations and settings persistence in Pro. Test publication and rollback with disposable libraries and destinations. Verify ArcFM coexistence where installed.

See [Publishing and rollback checks](publishing-threading-audit.md) for coverage and limits. Development tests must not write production files.

## Placement timing

To collect timings, create an empty `placement-timing.enabled` file in `%LOCALAPPDATA%\TemplateEditor` before starting ArcGIS Pro with a build that includes placement timing. The add-in reads this switch once per session and writes lines prefixed with `Placement timing` to `template-editor.log` in the same folder. Remove the switch before starting Pro for normal use.

Use a test map and editable test data. Compare the first and repeat selections of a simple point, a free-draw line, and a large fixed group. Move the pointer in the map for a few seconds after each selection. For association hints, compare a target already in view with one that requires the map to zoom. Repeat with both the in-map prompt and separate window if both are in use.

The log separates editable target checks, sketch tool activation, preview geometry and overlay submission, candidate searches, camera focus, hints, and prompt preparation. Preview updates are sampled at most once per second. Dialog timings stop when controls load or render, so they measure preparation independently of the user's decision time. Preview timings stop when the add-in submits overlays to Pro.
