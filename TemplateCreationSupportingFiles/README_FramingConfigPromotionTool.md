# Framing Config Promotion Tool

This toolset provides a simple command-line workflow for promoting FramingAddin files between environments and rolling back `FramingConfig.json` if required.

## Files

- `FramingConfigPromotionTool.py` — Python command-line front end with prompts, file summaries, version suggestions, and rollback selection.
- `Promote-FramingConfig.ps1` — PowerShell script that performs file promotion, archiving, JSON validation, file hash logging, and rollback.

## Recommended Installation Location

```text
C:\FramingAddinTools
```

Place both files in that folder:

```text
C:\FramingAddinTools\FramingConfigPromotionTool.py
C:\FramingAddinTools\Promote-FramingConfig.ps1
```

If you place the PowerShell script somewhere else, update this line in the Python file:

```python
POWERSHELL_SCRIPT = Path(r"C:\FramingAddinTools\Promote-FramingConfig.ps1")
```

## Environment Folders

The scripts are configured for:

```text
\\cdcnap05\FME_USERS$\DI\dev\FramingAddin
\\cdcnap05\FME_USERS$\DI\tst\FramingAddin
\\cdcnap05\FME_USERS$\DI\prd\FramingAddin
```

Each environment uses:

```text
PreviousVersions
OldConfigs
Logs
```

The PowerShell script will create these folders in the target environment if they do not already exist.

## Run the Tool

Open Command Prompt and run:

```cmd
python C:\FramingAddinTools\FramingConfigPromotionTool.py
```

## Recommended Workflow

1. Choose **View environment status** to confirm current files.
2. Choose **Promote files**.
3. Select `DEV -> TST` or `TST -> PRD`.
4. Review the displayed source and target files.
5. Accept the suggested version number or enter one manually.
6. Run a dry run first.
7. Re-run with dry run disabled after reviewing the output.

## Production Safeguards

For promotion to `PRD`, the Python tool requires:

- Change notes.
- Approver name.

The PowerShell script also validates those values before processing a production promotion or rollback.

## Rollback

Rollback restores an archived config from the target environment's `OldConfigs` folder and copies it back as:

```text
FramingConfig.json
```

Before rollback, the current active `FramingConfig.json` is archived as:

```text
<ENV>_FramingConfig_PreRollback_<YYYYMMDD_HHMMSS>.json
```

## Logs

Promotion and rollback logs are written to:

```text
<EnvironmentFolder>\Logs
```

Logs include:

- Timestamp.
- Source and target environments.
- Version.
- Dry-run status.
- Approver.
- Change notes.
- Source file names.
- SHA256 file hashes.
- Archived config path.
