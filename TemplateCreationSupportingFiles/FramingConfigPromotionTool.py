"""
FramingConfigPromotionTool_PythonOnly.py

Python-only command-line tool for managing FramingAddin configuration files.

This replaces the older Python + PowerShell setup so the workflow is not blocked by
PowerShell execution policy or unsigned .ps1 files.

Workflows:
1. View environment status
2. Initiate new DEV version
3. Promote files DEV -> TST or TST -> PRD
4. Roll back FramingConfig.json from OldConfigs
5. Exit

DEV initiate behavior:
- Copies the current/latest DEV Excel file to a new DEV version.
- Copies the current/latest DEV FME workbench to a new DEV version.
- Moves the previous active DEV Excel/FME files into DEV\PreviousVersions.
- Copies active DEV FramingConfig.json into DEV\OldConfigs as an archive snapshot.
- Leaves active DEV FramingConfig.json in place.

Promotion behavior:
- Archives existing target Excel/FME files to Target\PreviousVersions.
- Archives existing target FramingConfig.json to Target\OldConfigs.
- Copies latest source Excel/FME to target using the requested target version.
- Copies source FramingConfig.json to target.
- Writes a promotion log.

Rollback behavior:
- Archives current active target FramingConfig.json.
- Restores a selected archived JSON from OldConfigs.
- Writes a rollback log.
"""

import hashlib
import json
import re
import shutil
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path
from typing import List, Optional, Tuple


# ============================================================
# Configuration
# ============================================================

ENVIRONMENT_PATHS = {
    "DEV": Path(r"\\cdcnap05\FME_USERS$\DI\dev\FramingAddin"),
    "TST": Path(r"\\cdcnap05\FME_USERS$\DI\tst\FramingAddin"),
    "PRD": Path(r"\\cdcnap05\FME_USERS$\DI\prd\FramingAddin"),
}

VALID_PROMOTIONS = {
    "DEV": ["TST"],
    "TST": ["PRD"],
}

EXCEL_DESCRIPTION = "FortisAlberta_CompatibleUnit_Templates"
WORKBENCH_DESCRIPTION = "Generate_CompatibleUnit_FramingConfig"
CONFIG_FILE_NAME = "FramingConfig.json"
MAX_FILES_TO_DISPLAY = 10


# ============================================================
# Data Classes
# ============================================================

@dataclass
class EnvironmentFiles:
    environment: str
    folder: Path
    excel_files: List[Path]
    workbench_files: List[Path]
    config_file: Optional[Path]
    old_configs: List[Path]
    previous_versions: List[Path]


# ============================================================
# Console Helpers
# ============================================================

def print_section(title: str) -> None:
    print()
    print("=" * 78)
    print(title)
    print("=" * 78)


def print_info(message: str) -> None:
    print(f"[INFO] {message}")


def print_warning(message: str) -> None:
    print(f"[WARNING] {message}")


def print_action(message: str, dry_run: bool = False) -> None:
    prefix = "[DRY RUN]" if dry_run else "[ACTION]"
    print(f"{prefix} {message}")


def prompt_yes_no(prompt_text: str, default: bool = False) -> bool:
    default_text = "Y/n" if default else "y/N"

    while True:
        response = input(f"{prompt_text} [{default_text}]: ").strip().lower()

        if not response:
            return default

        if response in {"y", "yes"}:
            return True

        if response in {"n", "no"}:
            return False

        print("Please enter Y or N.")


def prompt_environment(prompt_text: str, allowed_values: List[str]) -> str:
    while True:
        value = input(prompt_text).strip().upper()

        if value in allowed_values:
            return value

        print(f"Invalid selection: {value}")
        print(f"Allowed values: {', '.join(allowed_values)}")


def prompt_non_blank(prompt_text: str) -> str:
    while True:
        value = input(prompt_text).strip()

        if value:
            return value

        print("Value cannot be blank.")


def prompt_multiline_notes(
    required: bool = False,
    required_message: str = "Change notes are required.",
) -> str:
    print()
    print("Enter change notes. Press Enter on a blank line when finished.")

    lines = []

    while True:
        line = input("> ")

        if line == "":
            break

        lines.append(line)

    notes = " ".join(lines).strip()

    if required and not notes:
        print(required_message)
        return prompt_multiline_notes(required=True, required_message=required_message)

    return notes


# ============================================================
# General File Helpers
# ============================================================

def now_stamp() -> str:
    return datetime.now().strftime("%Y%m%d_%H%M%S")


def display_stamp() -> str:
    return datetime.now().strftime("%Y-%m-%d %H:%M:%S")


def modified_time(path: Path) -> str:
    return datetime.fromtimestamp(path.stat().st_mtime).strftime("%Y-%m-%d %H:%M:%S")


def ensure_folder(path: Path, dry_run: bool = False) -> None:
    if path.exists():
        return

    print_action(f"Create folder: {path}", dry_run=dry_run)

    if not dry_run:
        path.mkdir(parents=True, exist_ok=True)


def file_sha256(path: Path) -> str:
    if not path.exists():
        return "File not found"

    sha = hashlib.sha256()

    with path.open("rb") as f:
        for block in iter(lambda: f.read(1024 * 1024), b""):
            sha.update(block)

    return sha.hexdigest().upper()


def copy_file_safe(source: Path, target: Path, dry_run: bool = False) -> None:
    if not source.exists():
        raise FileNotFoundError(f"Source file does not exist: {source}")

    ensure_folder(target.parent, dry_run=dry_run)
    print_action(f"Copy file: {source} -> {target}", dry_run=dry_run)

    if not dry_run:
        shutil.copy2(source, target)


def move_file_safe(source: Path, target: Path, dry_run: bool = False) -> None:
    if not source.exists():
        print_warning(f"File not found, skipping move: {source}")
        return

    ensure_folder(target.parent, dry_run=dry_run)
    print_action(f"Move file: {source} -> {target}", dry_run=dry_run)

    if not dry_run:
        shutil.move(str(source), str(target))


def write_text_file(path: Path, content: str, dry_run: bool = False) -> None:
    ensure_folder(path.parent, dry_run=dry_run)
    print_action(f"Write log: {path}", dry_run=dry_run)

    if not dry_run:
        path.write_text(content, encoding="utf-8")


def validate_json_file(path: Path) -> None:
    print_section("Validate JSON")

    if not path.exists():
        raise FileNotFoundError(f"JSON file does not exist: {path}")

    try:
        with path.open("r", encoding="utf-8-sig") as f:
            json.load(f)

        print_info(f"Valid JSON: {path}")

    except Exception as exc:
        raise ValueError(
            f"Invalid JSON file. Operation stopped. File: {path}. Error: {exc}"
        ) from exc


def unique_archive_path(folder: Path, base_file_name: str) -> Path:
    candidate = folder / base_file_name

    if not candidate.exists():
        return candidate

    name = candidate.stem
    suffix = candidate.suffix
    return folder / f"{name}_{now_stamp()}{suffix}"


# ============================================================
# Version Helpers
# ============================================================

def extract_version(file_name: str) -> Optional[Tuple[int, int]]:
    match = re.search(r"_v(\d+)\.(\d+)", file_name, flags=re.IGNORECASE)

    if not match:
        return None

    return int(match.group(1)), int(match.group(2))


def format_version(version: Tuple[int, int]) -> str:
    major, minor = version
    return f"{major}.{minor:02d}"


def parse_version_input(version: str) -> Optional[Tuple[int, int]]:
    match = re.fullmatch(r"(\d+)\.(\d+)", version.strip())

    if not match:
        return None

    return int(match.group(1)), int(match.group(2))


def get_highest_version(files: List[Path]) -> Optional[Tuple[int, int]]:
    versions = [extract_version(f.name) for f in files]
    versions = [v for v in versions if v is not None]

    if not versions:
        return None

    return max(versions)


def latest_versioned_file(files: List[Path]) -> Optional[Path]:
    return files[0] if files else None


# ============================================================
# Discovery Helpers
# ============================================================

def find_environment_files(environment: str) -> EnvironmentFiles:
    folder = ENVIRONMENT_PATHS[environment]

    if not folder.exists():
        raise FileNotFoundError(f"Environment folder does not exist: {folder}")

    excel_pattern = f"{environment}_{EXCEL_DESCRIPTION}_v*.xlsx"
    workbench_pattern = f"{environment}_{WORKBENCH_DESCRIPTION}_v*.fmw"

    excel_files = sorted(
        folder.glob(excel_pattern),
        key=lambda p: p.stat().st_mtime,
        reverse=True,
    )

    workbench_files = sorted(
        folder.glob(workbench_pattern),
        key=lambda p: p.stat().st_mtime,
        reverse=True,
    )

    config_file = folder / CONFIG_FILE_NAME

    old_configs_folder = folder / "OldConfigs"
    old_configs = []
    if old_configs_folder.exists():
        old_configs = sorted(
            old_configs_folder.glob(f"{environment}_FramingConfig_*.json"),
            key=lambda p: p.stat().st_mtime,
            reverse=True,
        )

    previous_versions_folder = folder / "PreviousVersions"
    previous_versions = []
    if previous_versions_folder.exists():
        previous_versions = sorted(
            previous_versions_folder.glob(f"{environment}_*"),
            key=lambda p: p.stat().st_mtime,
            reverse=True,
        )

    return EnvironmentFiles(
        environment=environment,
        folder=folder,
        excel_files=excel_files,
        workbench_files=workbench_files,
        config_file=config_file if config_file.exists() else None,
        old_configs=old_configs,
        previous_versions=previous_versions,
    )


def get_all_environment_version_files(environment: str) -> List[Path]:
    files = find_environment_files(environment)
    return files.excel_files + files.workbench_files + files.previous_versions


def suggest_versions(environment: str) -> dict:
    highest = get_highest_version(get_all_environment_version_files(environment))

    if highest is None:
        return {
            "current": None,
            "minor": "0.01",
            "major": "1.00",
        }

    major, minor = highest

    return {
        "current": format_version(highest),
        "minor": f"{major}.{minor + 1:02d}",
        "major": f"{major + 1}.00",
    }


def version_exists_active_or_archive(environment: str, version: str) -> bool:
    folder = ENVIRONMENT_PATHS[environment]
    archive_folder = folder / "PreviousVersions"

    expected_names = [
        f"{environment}_{EXCEL_DESCRIPTION}_v{version}.xlsx",
        f"{environment}_{WORKBENCH_DESCRIPTION}_v{version}.fmw",
    ]

    for name in expected_names:
        if (folder / name).exists():
            return True

        if (archive_folder / name).exists():
            return True

    return False


def get_latest_excel_and_workbench(environment: str) -> Tuple[Path, Path]:
    files = find_environment_files(environment)

    excel = latest_versioned_file(files.excel_files)
    workbench = latest_versioned_file(files.workbench_files)

    if not excel:
        raise FileNotFoundError(f"No active {environment} Excel file found.")

    if not workbench:
        raise FileNotFoundError(f"No active {environment} FME workbench file found.")

    return excel, workbench


def get_config_file(environment: str) -> Path:
    path = ENVIRONMENT_PATHS[environment] / CONFIG_FILE_NAME

    if not path.exists():
        raise FileNotFoundError(
            f"No active {CONFIG_FILE_NAME} found in {environment}: {path}"
        )

    return path


# ============================================================
# Display Helpers
# ============================================================

def display_file_list(title: str, files: List[Path]) -> None:
    print(title)

    if not files:
        print("  No matching files found.")
        return

    for file in files[:MAX_FILES_TO_DISPLAY]:
        version = extract_version(file.name)
        version_text = f" | v{format_version(version)}" if version else ""
        print(f"  {file.name}{version_text}")
        print(f"    Modified: {modified_time(file)}")

    if len(files) > MAX_FILES_TO_DISPLAY:
        print(f"  ... {len(files) - MAX_FILES_TO_DISPLAY} additional file(s) not shown.")


def display_environment_summary(environment: str) -> None:
    files = find_environment_files(environment)

    print_section(f"{environment} Environment Summary")
    print(f"Location: {files.folder}")

    display_file_list("Excel template files:", files.excel_files)
    print()

    display_file_list("FME workbench files:", files.workbench_files)
    print()

    print("Active FramingConfig.json:")
    if files.config_file:
        print(f"  {files.config_file.name}")
        print(f"    Modified: {modified_time(files.config_file)}")
    else:
        print("  No active FramingConfig.json found.")

    print()
    display_file_list("Archived configs:", files.old_configs)

    print()
    display_file_list("Previous versioned Excel/FME files:", files.previous_versions)


def display_source_version_warning(source: str) -> bool:
    excel, workbench = get_latest_excel_and_workbench(source)

    excel_version = extract_version(excel.name)
    workbench_version = extract_version(workbench.name)

    if excel_version != workbench_version:
        print()
        print_warning("Latest source Excel and FME workbench versions do not match.")
        print(f"  Excel    : {excel.name}")
        print(f"  Workbench: {workbench.name}")
        return prompt_yes_no("Continue anyway?", default=False)

    return True


def prompt_version_with_suggestions(environment: str) -> str:
    suggestions = suggest_versions(environment)

    print_section("Version Suggestion")

    if suggestions["current"]:
        print(f"Current detected {environment} version: v{suggestions['current']}")
    else:
        print(f"No existing {environment} version detected.")

    print()
    print(f"1. Suggested minor version: v{suggestions['minor']}")
    print(f"2. Suggested major version: v{suggestions['major']}")
    print("3. Enter version manually")

    while True:
        choice = input("Select version option [1/2/3]: ").strip()

        if choice == "1":
            return suggestions["minor"]

        if choice == "2":
            return suggestions["major"]

        if choice == "3":
            return prompt_manual_version()

        print("Invalid selection. Please enter 1, 2, or 3.")


def prompt_manual_version() -> str:
    while True:
        value = input("Enter version number, for example 0.04 or 1.00: ").strip()
        parsed = parse_version_input(value)

        if parsed:
            return format_version(parsed)

        print("Version should use Major.Minor numeric format, for example 0.04 or 1.00.")


# ============================================================
# Workflow Operations
# ============================================================

def operation_initiate_dev_version(version: str, change_notes: str, dry_run: bool) -> None:
    environment = "DEV"
    env_path = ENVIRONMENT_PATHS[environment]

    previous_versions_path = env_path / "PreviousVersions"
    old_configs_path = env_path / "OldConfigs"
    logs_path = env_path / "Logs"

    ensure_folder(previous_versions_path, dry_run=dry_run)
    ensure_folder(old_configs_path, dry_run=dry_run)
    ensure_folder(logs_path, dry_run=dry_run)

    print_section("Locate Current DEV Files")
    source_excel, source_workbench = get_latest_excel_and_workbench(environment)
    source_config = get_config_file(environment)

    print_info(f"Current DEV Excel: {source_excel.name}")
    print_info(f"Current DEV FME workbench: {source_workbench.name}")
    print_info(f"Current DEV config: {source_config}")

    validate_json_file(source_config)

    source_excel_hash = file_sha256(source_excel)
    source_workbench_hash = file_sha256(source_workbench)
    source_config_hash = file_sha256(source_config)

    new_excel_name = f"DEV_{EXCEL_DESCRIPTION}_v{version}.xlsx"
    new_workbench_name = f"DEV_{WORKBENCH_DESCRIPTION}_v{version}.fmw"

    new_excel_path = env_path / new_excel_name
    new_workbench_path = env_path / new_workbench_name

    if new_excel_path.exists() or new_workbench_path.exists():
        raise FileExistsError(
            f"New DEV version already exists in active DEV folder: v{version}. "
            "Choose a different version or move/archive the existing files first."
        )

    print_section("Create New DEV Versioned Files")
    copy_file_safe(source_excel, new_excel_path, dry_run=dry_run)
    copy_file_safe(source_workbench, new_workbench_path, dry_run=dry_run)

    print_section("Archive Previous Active DEV Excel/FME Files")
    archive_excel_path = unique_archive_path(previous_versions_path, source_excel.name)
    archive_workbench_path = unique_archive_path(previous_versions_path, source_workbench.name)

    move_file_safe(source_excel, archive_excel_path, dry_run=dry_run)
    move_file_safe(source_workbench, archive_workbench_path, dry_run=dry_run)

    print_section("Archive DEV Config Snapshot")
    archive_config_name = f"DEV_FramingConfig_{now_stamp()}.json"
    archive_config_path = unique_archive_path(old_configs_path, archive_config_name)
    copy_file_safe(source_config, archive_config_path, dry_run=dry_run)

    print_section("Write DEV Initiation Log")
    log_name = f"DEV_InitiateVersionLog_{now_stamp()}.md"
    log_path = logs_path / log_name

    log_content = f"""# DEV Version Initiation Log

Timestamp: {display_stamp()}
Action: InitiateDevVersion
Environment: DEV
Version: {version}
Dry Run: {dry_run}

## Source Files

Previous Active Excel File: {source_excel.name}
Previous Active Excel SHA256: {source_excel_hash}

Previous Active FME Workbench: {source_workbench.name}
Previous Active FME Workbench SHA256: {source_workbench_hash}

Active Config File: {CONFIG_FILE_NAME}
Active Config SHA256: {source_config_hash}

## New Active Files

New DEV Excel File: {new_excel_name}
New DEV FME Workbench: {new_workbench_name}
Active Config File: {CONFIG_FILE_NAME}

## Archives

Archived Previous Excel: {archive_excel_path}
Archived Previous FME Workbench: {archive_workbench_path}
Archived Config Snapshot: {archive_config_path}

## Change Notes

{change_notes if change_notes else "(none)"}
"""

    write_text_file(log_path, log_content, dry_run=dry_run)

    print_section("DEV Version Initiation Complete")

    if dry_run:
        print_warning("Dry run completed. No files were changed.")
    else:
        print_info("DEV version initiation completed successfully.")
        print_info(f"New Excel file: {new_excel_name}")
        print_info(f"New FME workbench: {new_workbench_name}")
        print_info(f"Archived config snapshot: {archive_config_path}")
        print_info(f"Log file: {log_path}")


def operation_promote(
    source: str,
    target: str,
    version: str,
    change_notes: str,
    approved_by: str,
    dry_run: bool,
) -> None:
    if source not in VALID_PROMOTIONS:
        raise ValueError(f"Invalid source environment for promotion: {source}")

    if target not in VALID_PROMOTIONS[source]:
        raise ValueError(f"Invalid promotion path: {source} -> {target}")

    if target == "PRD":
        if not change_notes.strip():
            raise ValueError("Change notes are required for PRD promotion.")

        if not approved_by.strip():
            raise ValueError("Approved By is required for PRD promotion.")

    target_path = ENVIRONMENT_PATHS[target]

    target_previous_versions_path = target_path / "PreviousVersions"
    target_old_configs_path = target_path / "OldConfigs"
    target_logs_path = target_path / "Logs"

    ensure_folder(target_previous_versions_path, dry_run=dry_run)
    ensure_folder(target_old_configs_path, dry_run=dry_run)
    ensure_folder(target_logs_path, dry_run=dry_run)

    print_section("Locate Source Files")
    source_excel, source_workbench = get_latest_excel_and_workbench(source)
    source_config = get_config_file(source)

    print_info(f"Source Excel file: {source_excel.name}")
    print_info(f"Source FME workbench: {source_workbench.name}")
    print_info(f"Source config file: {source_config}")

    validate_json_file(source_config)

    source_excel_hash = file_sha256(source_excel)
    source_workbench_hash = file_sha256(source_workbench)
    source_config_hash = file_sha256(source_config)

    print_section("Archive Existing Target Files")

    target_excel_name = f"{target}_{EXCEL_DESCRIPTION}_v{version}.xlsx"
    target_workbench_name = f"{target}_{WORKBENCH_DESCRIPTION}_v{version}.fmw"

    target_excel_path = target_path / target_excel_name
    target_workbench_path = target_path / target_workbench_name
    target_config_path = target_path / CONFIG_FILE_NAME

    existing_target_excel_files = sorted(
        target_path.glob(f"{target}_{EXCEL_DESCRIPTION}_v*.xlsx"),
        key=lambda p: p.stat().st_mtime,
        reverse=True,
    )

    existing_target_workbench_files = sorted(
        target_path.glob(f"{target}_{WORKBENCH_DESCRIPTION}_v*.fmw"),
        key=lambda p: p.stat().st_mtime,
        reverse=True,
    )

    for file in existing_target_excel_files:
        archive_path = unique_archive_path(target_previous_versions_path, file.name)
        move_file_safe(file, archive_path, dry_run=dry_run)

    for file in existing_target_workbench_files:
        archive_path = unique_archive_path(target_previous_versions_path, file.name)
        move_file_safe(file, archive_path, dry_run=dry_run)

    archived_config_path = ""

    if target_config_path.exists():
        archive_config_name = f"{target}_FramingConfig_{now_stamp()}.json"
        archived_config = unique_archive_path(target_old_configs_path, archive_config_name)
        move_file_safe(target_config_path, archived_config, dry_run=dry_run)
        archived_config_path = str(archived_config)
    else:
        print_warning(f"No existing target {CONFIG_FILE_NAME} found to archive.")

    print_section("Promote Files")
    copy_file_safe(source_excel, target_excel_path, dry_run=dry_run)
    copy_file_safe(source_workbench, target_workbench_path, dry_run=dry_run)
    copy_file_safe(source_config, target_config_path, dry_run=dry_run)

    print_section("Write Promotion Log")
    log_path = target_logs_path / f"{target}_PromotionLog_{now_stamp()}.md"

    log_content = f"""# Framing Config Promotion Log

Timestamp: {display_stamp()}
Action: Promote
Source Environment: {source}
Target Environment: {target}
Version: {version}
Dry Run: {dry_run}
Approved By: {approved_by if approved_by else "(not required)"}

## Source Files

Source Excel File: {source_excel.name}
Source Excel SHA256: {source_excel_hash}

Source FME Workbench: {source_workbench.name}
Source FME Workbench SHA256: {source_workbench_hash}

Source Config File: {CONFIG_FILE_NAME}
Source Config SHA256: {source_config_hash}

## Target Files

Target Excel File: {target_excel_name}
Target FME Workbench: {target_workbench_name}
Target Config File: {CONFIG_FILE_NAME}
Archived Previous Config: {archived_config_path if archived_config_path else "(none)"}

## Change Notes

{change_notes if change_notes else "(none)"}
"""

    write_text_file(log_path, log_content, dry_run=dry_run)

    print_section("Promotion Complete")

    if dry_run:
        print_warning("Dry run completed. No files were changed.")
    else:
        print_info("Promotion completed successfully.")
        print_info(f"Target Excel file: {target_excel_name}")
        print_info(f"Target FME workbench: {target_workbench_name}")
        print_info(f"Target config file: {target_config_path}")
        print_info(f"Promotion log: {log_path}")


def operation_rollback(
    environment: str,
    rollback_config_file: str,
    reason: str,
    approved_by: str,
    dry_run: bool,
) -> None:
    if environment == "PRD" and not approved_by.strip():
        raise ValueError("Approved By is required for PRD rollback.")

    if not reason.strip():
        raise ValueError("Rollback reason/change notes are required.")

    target_path = ENVIRONMENT_PATHS[environment]
    old_configs_path = target_path / "OldConfigs"
    logs_path = target_path / "Logs"

    ensure_folder(old_configs_path, dry_run=dry_run)
    ensure_folder(logs_path, dry_run=dry_run)

    selected_archive_path = old_configs_path / rollback_config_file
    target_config_path = target_path / CONFIG_FILE_NAME

    if not selected_archive_path.exists():
        raise FileNotFoundError(f"Selected archived config does not exist: {selected_archive_path}")

    validate_json_file(selected_archive_path)

    selected_archive_hash = file_sha256(selected_archive_path)
    current_config_hash = file_sha256(target_config_path) if target_config_path.exists() else "No current config"

    print_section("Archive Current Active Config")

    archived_current_config_path = ""

    if target_config_path.exists():
        archive_name = f"{environment}_FramingConfig_PreRollback_{now_stamp()}.json"
        archive_path = old_configs_path / archive_name
        move_file_safe(target_config_path, archive_path, dry_run=dry_run)
        archived_current_config_path = str(archive_path)
    else:
        print_warning(f"No active {CONFIG_FILE_NAME} found to archive before rollback.")

    print_section("Restore Archived Config")
    copy_file_safe(selected_archive_path, target_config_path, dry_run=dry_run)

    print_section("Write Rollback Log")
    log_path = logs_path / f"{environment}_RollbackLog_{now_stamp()}.md"

    log_content = f"""# Framing Config Rollback Log

Timestamp: {display_stamp()}
Action: Rollback
Target Environment: {environment}
Dry Run: {dry_run}
Approved By: {approved_by if approved_by else "(not required)"}

## Rollback Files

Restored Archived Config: {rollback_config_file}
Restored Config SHA256: {selected_archive_hash}
Previous Active Config SHA256: {current_config_hash}
Archived Previous Active Config: {archived_current_config_path if archived_current_config_path else "(none)"}

## Rollback Reason / Notes

{reason}
"""

    write_text_file(log_path, log_content, dry_run=dry_run)

    print_section("Rollback Complete")

    if dry_run:
        print_warning("Dry run completed. No files were changed.")
    else:
        print_info("Rollback completed successfully.")
        print_info(f"Restored config: {rollback_config_file}")
        print_info(f"Active config: {target_config_path}")
        print_info(f"Rollback log: {log_path}")


# ============================================================
# Interactive Workflows
# ============================================================

def workflow_status() -> None:
    for env in ["DEV", "TST", "PRD"]:
        try:
            display_environment_summary(env)
        except Exception as exc:
            print(f"ERROR reading {env}: {exc}")


def workflow_initiate_dev_version() -> None:
    print_section("Initiate New DEV Version")
    display_environment_summary("DEV")

    if not display_source_version_warning("DEV"):
        print("DEV version initiation cancelled.")
        return

    version = prompt_version_with_suggestions("DEV")

    if version_exists_active_or_archive("DEV", version):
        print()
        print_warning(f"DEV version v{version} already exists in active DEV or PreviousVersions.")
        if not prompt_yes_no("Continue anyway?", default=False):
            print("DEV version initiation cancelled.")
            return

    dry_run = prompt_yes_no(
        "Run as dry run only? This previews actions without changing files",
        default=True,
    )

    change_notes = prompt_multiline_notes(required=False)

    print_section("DEV Version Initiation Summary")
    print(f"Target Environment : DEV")
    print(f"New Version        : {version}")
    print(f"Dry Run            : {'Yes' if dry_run else 'No'}")
    print(f"Change Notes       : {change_notes if change_notes else '(none)'}")
    print(f"Timestamp          : {display_stamp()}")

    print()
    print("This will:")
    print("  1. Copy the current DEV Excel file to the new DEV version.")
    print("  2. Copy the current DEV FME workbench to the new DEV version.")
    print("  3. Move the previous active DEV Excel/FME files to PreviousVersions.")
    print("  4. Copy the active DEV FramingConfig.json into OldConfigs as an archive snapshot.")
    print("  5. Leave the active DEV FramingConfig.json in place.")

    if not prompt_yes_no("Do you want to continue?", default=False):
        print("DEV version initiation cancelled.")
        return

    operation_initiate_dev_version(
        version=version,
        change_notes=change_notes,
        dry_run=dry_run,
    )


def workflow_promote() -> None:
    print_section("Promote FramingAddin Files")

    source = prompt_environment(
        "Enter source environment [DEV/TST]: ",
        list(VALID_PROMOTIONS.keys()),
    )

    target = prompt_environment(
        f"Enter target environment [{'/'.join(VALID_PROMOTIONS[source])}]: ",
        VALID_PROMOTIONS[source],
    )

    display_environment_summary(source)
    display_environment_summary(target)

    if not display_source_version_warning(source):
        print("Promotion cancelled.")
        return

    version = prompt_version_with_suggestions(target)

    if version_exists_active_or_archive(target, version):
        print()
        print_warning(f"Target version v{version} already exists in active {target} or PreviousVersions.")
        print("Promotion will archive active target files, but it will not overwrite archived files without adding a timestamp.")
        if not prompt_yes_no("Continue with this version?", default=False):
            print("Promotion cancelled.")
            return

    dry_run = prompt_yes_no(
        "Run as dry run only? This previews actions without changing files",
        default=True,
    )

    notes_required = target == "PRD"
    change_notes = prompt_multiline_notes(
        required=notes_required,
        required_message="Change notes are required for PRD promotion.",
    )

    approved_by = ""
    if target == "PRD":
        approved_by = prompt_non_blank("Enter approver name for PRD promotion: ")

    print_section("Promotion Summary")
    print(f"Source Environment : {source}")
    print(f"Target Environment : {target}")
    print(f"Version            : {version}")
    print(f"Dry Run            : {'Yes' if dry_run else 'No'}")
    print(f"Change Notes       : {change_notes if change_notes else '(none)'}")
    print(f"Approved By        : {approved_by if approved_by else '(not required)'}")
    print(f"Timestamp          : {display_stamp()}")

    if target == "PRD":
        print()
        print_warning("You are promoting files to PRD.")
        print("Confirm testing is complete and stakeholders have been notified.")

    if not prompt_yes_no("Do you want to continue?", default=False):
        print("Promotion cancelled.")
        return

    operation_promote(
        source=source,
        target=target,
        version=version,
        change_notes=change_notes,
        approved_by=approved_by,
        dry_run=dry_run,
    )


def workflow_rollback() -> None:
    print_section("Rollback FramingConfig.json")

    environment = prompt_environment(
        "Enter environment to roll back [DEV/TST/PRD]: ",
        ["DEV", "TST", "PRD"],
    )

    files = find_environment_files(environment)

    if not files.old_configs:
        print(f"No archived configs found for {environment}.")
        return

    print()
    print(f"Available archived configs in {environment}:")

    for idx, config in enumerate(files.old_configs, start=1):
        print(f"{idx}. {config.name} | Modified: {modified_time(config)}")

    while True:
        choice = input("Select archived config number to restore: ").strip()

        if choice.isdigit() and 1 <= int(choice) <= len(files.old_configs):
            selected = files.old_configs[int(choice) - 1]
            break

        print("Invalid selection.")

    dry_run = prompt_yes_no("Run rollback as dry run only?", default=True)

    reason = prompt_multiline_notes(
        required=True,
        required_message="Rollback reason/change notes are required.",
    )

    approved_by = ""
    if environment == "PRD":
        approved_by = prompt_non_blank("Enter approver name for PRD rollback: ")

    print_section("Rollback Summary")
    print(f"Environment        : {environment}")
    print(f"Restore Config     : {selected.name}")
    print(f"Dry Run            : {'Yes' if dry_run else 'No'}")
    print(f"Reason             : {reason}")
    print(f"Approved By        : {approved_by if approved_by else '(not required)'}")

    if not prompt_yes_no("Do you want to continue?", default=False):
        print("Rollback cancelled.")
        return

    operation_rollback(
        environment=environment,
        rollback_config_file=selected.name,
        reason=reason,
        approved_by=approved_by,
        dry_run=dry_run,
    )


# ============================================================
# Main
# ============================================================

def main() -> None:
    print_section("Framing Config Promotion Tool - Python Only")
    print("Use this tool to view status, initiate a new DEV version, promote files, or roll back FramingConfig.json.")
    print("This version does not call PowerShell.")

    while True:
        print()
        print("Menu:")
        print("1. View environment status")
        print("2. Initiate new DEV version")
        print("3. Promote files")
        print("4. Roll back FramingConfig.json")
        print("5. Exit")

        choice = input("Select an option [1/2/3/4/5]: ").strip()

        try:
            if choice == "1":
                workflow_status()

            elif choice == "2":
                workflow_initiate_dev_version()

            elif choice == "3":
                workflow_promote()

            elif choice == "4":
                workflow_rollback()

            elif choice == "5":
                print("Exiting.")
                return

            else:
                print("Invalid selection.")

        except KeyboardInterrupt:
            print("\nOperation cancelled by user.")

        except Exception as exc:
            print_section("Error")
            print(str(exc))


if __name__ == "__main__":
    main()
