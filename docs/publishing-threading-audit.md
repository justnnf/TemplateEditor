# Publishing and rollback threading audit

Audited version: 3.4.28. No further production-code changes were needed.

## Code paths reviewed

- TemplateAdministrationService.OpenReleasesAsync: entry from the library menu, release loading, prepare, validation, change review, publish, rollback, reconciliation, dockpane refresh and notifications.
- ReleaseHistoryWindow: selection reads, async action handlers, errors, disabled/enabled state and modal completion.
- ReleaseDetailsWindow: UI-thread snapshot of release name and notes before background preparation (the existing 3.4.28 fix).
- TemplateSaveReviewWindow: acknowledgement, validation blocking, cancellation and dialog completion remain on the UI thread.
- CommonFunctions.ValidateConfigurationAsync: map/schema/geometry/association inspection uses QueuedTask; validation results are plain data; caller awaits before constructing the review UI.
- WorkingReleases, SqliteWorkingLibrary and PortableWorkingLibrary: release background operations use plain records/bytes, file operations and locally scoped SQLite connections/transactions, without WPF controls. SQLite provider initialization and portable writer registry use locks.
- DialogService and EditorDockpaneViewModel: release callbacks return to the UI context before reload/error feedback; toast creation is dispatched to the UI.

No additional cross-thread UI access or context-losing ConfigureAwait(false) was found in these release paths. No SQL connection, reader, ArcGIS row or schema object escapes its operation into a UI callback.

## Executed workflow checks

The detached WPF harness compiled the actual TemplateAdministrationService, release dialog classes and SQLite publication code. Dispatcher-driven automation exercised ten scenarios in both light and dark preview themes, for 20 checks:

1. Cancel release details.
2. Cancel production change review.
3. Block publication for validation errors, including with acknowledgement checked.
4. Recover the release window after a validation exception.
5. Publish reviewed working bytes and update release history.
6. Roll back to baseline bytes while retaining newer working edits.
7. Reject a stale production review and preserve the external change.
8. Reconcile an interrupted publication to Published without rewriting production.
9. Reconcile an interrupted publication to Failed when prior production remains.
10. Reconcile an external production change to Conflict without rewriting it.

Assertions checked UI dispatcher ownership for validation entry/continuation, notifications, reloads and error feedback. Publication stayed disabled until explicit acknowledgement; cancellation and reconciliation did not create releases or rewrite production; working drafts were retained. All 20 checks passed.

The 10 WorkingReleaseTests also passed, covering exact bytes, rollback, staging failures, interruption recovery, stale working/production state, external changes and artifact integrity.

## Limits and data safety

The harness substitutes the ProWindow host and ArcGIS map validator. It tests actual service/dialog threading and SQLite behavior, but does not replace live ArcGIS Pro map/schema validation or native-host testing. No new add-in package is required; use 3.4.28.

Every write performed by the workflow checks targeted a new temporary directory. No real working library or production config was published or modified by this audit.
