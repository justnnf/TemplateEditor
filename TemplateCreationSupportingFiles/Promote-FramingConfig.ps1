<#
Promote-FramingConfig.ps1

Performs FramingAddin promotion and rollback operations.

Actions:
- Promote: Archive target files, validate source JSON, copy/rename Excel and FME files, copy FramingConfig.json, write release log with file hashes.
- Rollback: Archive current target FramingConfig.json, restore selected archived config from OldConfigs, write rollback log with file hashes.
- InitiateDevVersion: Create a new DEV working version by copying the current DEV Excel and FME files to a new version, moving the previous DEV Excel/FME files to PreviousVersions, and archiving a copy of the active DEV JSON.

Intended to be called from FramingConfigPromotionTool.py, but can also be run manually.
#>

param (
    [Parameter(Mandatory = $true)]
    [ValidateSet("Promote", "Rollback", "InitiateDevVersion")]
    [string]$Action,

    [Parameter(Mandatory = $false)]
    [ValidateSet("DEV", "TST")]
    [string]$Source,

    [Parameter(Mandatory = $true)]
    [ValidateSet("DEV", "TST", "PRD")]
    [string]$Target,

    [Parameter(Mandatory = $false)]
    [string]$Version,

    [Parameter(Mandatory = $false)]
    [string]$ChangeNotes = "",

    [Parameter(Mandatory = $false)]
    [string]$ApprovedBy = "",

    [Parameter(Mandatory = $false)]
    [string]$RollbackConfigFile = "",

    [Parameter(Mandatory = $false)]
    [switch]$DryRun
)

# ============================================================
# Configuration
# ============================================================

$ErrorActionPreference = "Stop"

$EnvironmentPaths = @{
    "DEV" = "\\cdcnap05\FME_USERS$\DI\dev\FramingAddin"
    "TST" = "\\cdcnap05\FME_USERS$\DI\tst\FramingAddin"
    "PRD" = "\\cdcnap05\FME_USERS$\DI\prd\FramingAddin"
}

$AllowedPromotions = @{
    "DEV" = "TST"
    "TST" = "PRD"
}

$ExcelDescription = "FortisAlberta_CompatibleUnit_Templates"
$WorkbenchDescription = "Generate_CompatibleUnit_FramingConfig"
$ConfigFileName = "FramingConfig.json"

$DateStamp = Get-Date -Format "yyyyMMdd"
$LogDateStamp = Get-Date -Format "yyyyMMdd_HHmmss"
$TimeStamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"

# ============================================================
# General Helpers
# ============================================================

function Write-Section {
    param ([string]$Message)
    Write-Host ""
    Write-Host ("=" * 70)
    Write-Host $Message
    Write-Host ("=" * 70)
}

function Write-Info {
    param ([string]$Message)
    Write-Host "[INFO] $Message"
}

function Write-WarningMessage {
    param ([string]$Message)
    Write-Host "[WARNING] $Message" -ForegroundColor Yellow
}

function Write-Action {
    param ([string]$Message)
    if ($DryRun) {
        Write-Host "[DRY RUN] $Message" -ForegroundColor Cyan
    }
    else {
        Write-Host "[ACTION] $Message"
    }
}

function Ensure-Folder {
    param ([string]$Path)
    if (-not (Test-Path $Path)) {
        Write-Action "Create folder: $Path"
        if (-not $DryRun) {
            New-Item -ItemType Directory -Path $Path -Force | Out-Null
        }
    }
}

function Get-HashText {
    param ([string]$Path)
    if (-not (Test-Path $Path)) {
        return "File not found"
    }
    return (Get-FileHash -Path $Path -Algorithm SHA256).Hash
}

function Copy-FileSafe {
    param (
        [string]$SourcePath,
        [string]$TargetPath
    )
    if (-not (Test-Path $SourcePath)) {
        throw "Source file does not exist: $SourcePath"
    }
    Write-Action "Copy file: $SourcePath -> $TargetPath"
    if (-not $DryRun) {
        Copy-Item -Path $SourcePath -Destination $TargetPath -Force
    }
}

function Move-FileSafe {
    param (
        [string]$SourcePath,
        [string]$TargetPath
    )
    if (-not (Test-Path $SourcePath)) {
        Write-WarningMessage "File not found, skipping move: $SourcePath"
        return
    }
    Write-Action "Move file: $SourcePath -> $TargetPath"
    if (-not $DryRun) {
        Move-Item -Path $SourcePath -Destination $TargetPath -Force
    }
}

function Validate-JsonFile {
    param ([string]$Path)
    Write-Section "Validate JSON"
    if (-not (Test-Path $Path)) {
        throw "JSON file does not exist: $Path"
    }
    try {
        Get-Content $Path -Raw | ConvertFrom-Json | Out-Null
        Write-Info "Valid JSON: $Path"
    }
    catch {
        throw "Invalid JSON file. Operation stopped. File: $Path. Error: $($_.Exception.Message)"
    }
}

function Get-SingleMatchingFile {
    param (
        [string]$FolderPath,
        [string]$Pattern,
        [string]$FileTypeDescription
    )
    $matches = @(Get-ChildItem -Path $FolderPath -File -Filter $Pattern | Sort-Object LastWriteTime -Descending)
    if ($matches.Count -eq 0) {
        throw "No $FileTypeDescription file found in $FolderPath matching pattern: $Pattern"
    }
    if ($matches.Count -gt 1) {
        Write-WarningMessage "Multiple $FileTypeDescription files found. Using most recently modified file: $($matches[0].Name)"
    }
    return $matches[0]
}

function Validate-PromotionParameters {
    if ([string]::IsNullOrWhiteSpace($Source)) {
        throw "Source is required for Promote action."
    }
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Version is required for Promote action."
    }
    if (-not $AllowedPromotions.ContainsKey($Source)) {
        throw "Invalid source environment: $Source"
    }
    $expectedTarget = $AllowedPromotions[$Source]
    if ($Target -ne $expectedTarget) {
        throw "Invalid promotion path: $Source -> $Target. Allowed path is $Source -> $expectedTarget."
    }
    if ($Target -eq "PRD") {
        if ([string]::IsNullOrWhiteSpace($ChangeNotes)) {
            throw "ChangeNotes are required for PRD promotion."
        }
        if ([string]::IsNullOrWhiteSpace($ApprovedBy)) {
            throw "ApprovedBy is required for PRD promotion."
        }
    }
}


function Validate-InitiateDevVersionParameters {
    if ($Target -ne "DEV") {
        throw "InitiateDevVersion can only target DEV. Received target: $Target"
    }
    if (-not [string]::IsNullOrWhiteSpace($Source)) {
        throw "Source should not be supplied for InitiateDevVersion. This workflow uses the current DEV files."
    }
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Version is required for InitiateDevVersion."
    }
}

function New-UniqueArchivePath {
    param (
        [string]$FolderPath,
        [string]$BaseFileName
    )
    $candidate = Join-Path $FolderPath $BaseFileName
    if (-not (Test-Path $candidate)) {
        return $candidate
    }
    $name = [System.IO.Path]::GetFileNameWithoutExtension($BaseFileName)
    $ext = [System.IO.Path]::GetExtension($BaseFileName)
    return (Join-Path $FolderPath "$name`_$LogDateStamp$ext")
}

function Write-LogFile {
    param (
        [string]$LogPath,
        [string]$LogContent
    )
    Write-Action "Write log: $LogPath"
    if (-not $DryRun) {
        $LogContent | Out-File -FilePath $LogPath -Encoding UTF8
    }
}

# ============================================================
# Promotion Workflow
# ============================================================

function Invoke-Promote {
    Validate-PromotionParameters

    $SourcePath = $EnvironmentPaths[$Source]
    $TargetPath = $EnvironmentPaths[$Target]

    if (-not (Test-Path $SourcePath)) { throw "Source environment folder does not exist: $SourcePath" }
    if (-not (Test-Path $TargetPath)) { throw "Target environment folder does not exist: $TargetPath" }

    $TargetPreviousVersionsPath = Join-Path $TargetPath "PreviousVersions"
    $TargetOldConfigsPath = Join-Path $TargetPath "OldConfigs"
    $TargetLogsPath = Join-Path $TargetPath "Logs"

    Ensure-Folder -Path $TargetPreviousVersionsPath
    Ensure-Folder -Path $TargetOldConfigsPath
    Ensure-Folder -Path $TargetLogsPath

    Write-Section "Locate Source Files"
    $SourceExcelPattern = "$Source`_$ExcelDescription`_v*.xlsx"
    $SourceWorkbenchPattern = "$Source`_$WorkbenchDescription`_v*.fmw"
    $SourceConfigPath = Join-Path $SourcePath $ConfigFileName

    $SourceExcelFile = Get-SingleMatchingFile -FolderPath $SourcePath -Pattern $SourceExcelPattern -FileTypeDescription "Excel template"
    $SourceWorkbenchFile = Get-SingleMatchingFile -FolderPath $SourcePath -Pattern $SourceWorkbenchPattern -FileTypeDescription "FME workbench"

    if (-not (Test-Path $SourceConfigPath)) {
        throw "Source FramingConfig.json file does not exist: $SourceConfigPath"
    }

    Write-Info "Source Excel file: $($SourceExcelFile.Name)"
    Write-Info "Source FME workbench: $($SourceWorkbenchFile.Name)"
    Write-Info "Source config file: $SourceConfigPath"

    Validate-JsonFile -Path $SourceConfigPath

    $SourceExcelHash = Get-HashText -Path $SourceExcelFile.FullName
    $SourceWorkbenchHash = Get-HashText -Path $SourceWorkbenchFile.FullName
    $SourceConfigHash = Get-HashText -Path $SourceConfigPath

    Write-Section "Archive Existing Target Files"
    $TargetExcelName = "$Target`_$ExcelDescription`_v$Version.xlsx"
    $TargetWorkbenchName = "$Target`_$WorkbenchDescription`_v$Version.fmw"
    $TargetExcelPath = Join-Path $TargetPath $TargetExcelName
    $TargetWorkbenchPath = Join-Path $TargetPath $TargetWorkbenchName
    $TargetConfigPath = Join-Path $TargetPath $ConfigFileName

    $ExistingTargetExcelFiles = @(Get-ChildItem -Path $TargetPath -File -Filter "$Target`_$ExcelDescription`_v*.xlsx" -ErrorAction SilentlyContinue)
    foreach ($file in $ExistingTargetExcelFiles) {
        $archivePath = New-UniqueArchivePath -FolderPath $TargetPreviousVersionsPath -BaseFileName $file.Name
        Move-FileSafe -SourcePath $file.FullName -TargetPath $archivePath
    }

    $ExistingTargetWorkbenchFiles = @(Get-ChildItem -Path $TargetPath -File -Filter "$Target`_$WorkbenchDescription`_v*.fmw" -ErrorAction SilentlyContinue)
    foreach ($file in $ExistingTargetWorkbenchFiles) {
        $archivePath = New-UniqueArchivePath -FolderPath $TargetPreviousVersionsPath -BaseFileName $file.Name
        Move-FileSafe -SourcePath $file.FullName -TargetPath $archivePath
    }

    $ArchivedConfigPath = ""
    if (Test-Path $TargetConfigPath) {
        $ArchivedConfigName = "$Target`_FramingConfig_$DateStamp.json"
        $ArchivedConfigPath = New-UniqueArchivePath -FolderPath $TargetOldConfigsPath -BaseFileName $ArchivedConfigName
        Move-FileSafe -SourcePath $TargetConfigPath -TargetPath $ArchivedConfigPath
    }
    else {
        Write-WarningMessage "No existing target FramingConfig.json found to archive."
    }

    Write-Section "Promote Files"
    Copy-FileSafe -SourcePath $SourceExcelFile.FullName -TargetPath $TargetExcelPath
    Copy-FileSafe -SourcePath $SourceWorkbenchFile.FullName -TargetPath $TargetWorkbenchPath
    Copy-FileSafe -SourcePath $SourceConfigPath -TargetPath $TargetConfigPath

    Write-Section "Write Promotion Log"
    $LogFileName = "$Target`_PromotionLog_$LogDateStamp.md"
    $LogPath = Join-Path $TargetLogsPath $LogFileName

    $LogContent = @"
# Framing Config Promotion Log

Timestamp: $TimeStamp
Action: Promote
Source Environment: $Source
Target Environment: $Target
Version: $Version
Dry Run: $DryRun
Approved By: $ApprovedBy

## Source Files

Source Excel File: $($SourceExcelFile.Name)
Source Excel SHA256: $SourceExcelHash

Source FME Workbench: $($SourceWorkbenchFile.Name)
Source FME Workbench SHA256: $SourceWorkbenchHash

Source Config File: $ConfigFileName
Source Config SHA256: $SourceConfigHash

## Target Files

Target Excel File: $TargetExcelName
Target FME Workbench: $TargetWorkbenchName
Target Config File: $ConfigFileName
Archived Previous Config: $ArchivedConfigPath

## Change Notes

$ChangeNotes
"@

    Write-LogFile -LogPath $LogPath -LogContent $LogContent

    Write-Section "Promotion Complete"
    if ($DryRun) {
        Write-WarningMessage "Dry run completed. No files were changed."
    }
    else {
        Write-Info "Promotion completed successfully."
        Write-Info "Target Excel file: $TargetExcelName"
        Write-Info "Target FME workbench: $TargetWorkbenchName"
        Write-Info "Target config file: $ConfigFileName"
        Write-Info "Release log: $LogPath"
    }
}


# ============================================================
# Initiate DEV Version Workflow
# ============================================================

function Invoke-InitiateDevVersion {
    Validate-InitiateDevVersionParameters

    $DevPath = $EnvironmentPaths["DEV"]

    if (-not (Test-Path $DevPath)) {
        throw "DEV environment folder does not exist: $DevPath"
    }

    $DevPreviousVersionsPath = Join-Path $DevPath "PreviousVersions"
    $DevOldConfigsPath = Join-Path $DevPath "OldConfigs"
    $DevLogsPath = Join-Path $DevPath "Logs"

    Ensure-Folder -Path $DevPreviousVersionsPath
    Ensure-Folder -Path $DevOldConfigsPath
    Ensure-Folder -Path $DevLogsPath

    Write-Section "Locate Current DEV Files"

    $CurrentExcelPattern = "DEV_$ExcelDescription`_v*.xlsx"
    $CurrentWorkbenchPattern = "DEV_$WorkbenchDescription`_v*.fmw"
    $CurrentConfigPath = Join-Path $DevPath $ConfigFileName

    $CurrentExcelFile = Get-SingleMatchingFile -FolderPath $DevPath -Pattern $CurrentExcelPattern -FileTypeDescription "DEV Excel template"
    $CurrentWorkbenchFile = Get-SingleMatchingFile -FolderPath $DevPath -Pattern $CurrentWorkbenchPattern -FileTypeDescription "DEV FME workbench"

    Write-Info "Current DEV Excel file: $($CurrentExcelFile.Name)"
    Write-Info "Current DEV FME workbench: $($CurrentWorkbenchFile.Name)"
    if (Test-Path $CurrentConfigPath) {
        Write-Info "Current DEV config file: $CurrentConfigPath"
        Validate-JsonFile -Path $CurrentConfigPath
    }
    else {
        Write-WarningMessage "No active DEV FramingConfig.json found to archive."
    }

    $NewExcelName = "DEV_$ExcelDescription`_v$Version.xlsx"
    $NewWorkbenchName = "DEV_$WorkbenchDescription`_v$Version.fmw"
    $NewExcelPath = Join-Path $DevPath $NewExcelName
    $NewWorkbenchPath = Join-Path $DevPath $NewWorkbenchName

    if (Test-Path $NewExcelPath) {
        throw "Requested DEV Excel version already exists: $NewExcelPath"
    }
    if (Test-Path $NewWorkbenchPath) {
        throw "Requested DEV FME workbench version already exists: $NewWorkbenchPath"
    }

    $CurrentExcelHash = Get-HashText -Path $CurrentExcelFile.FullName
    $CurrentWorkbenchHash = Get-HashText -Path $CurrentWorkbenchFile.FullName
    $CurrentConfigHash = if (Test-Path $CurrentConfigPath) { Get-HashText -Path $CurrentConfigPath } else { "No current config" }

    Write-Section "Create New DEV Working Version"
    Copy-FileSafe -SourcePath $CurrentExcelFile.FullName -TargetPath $NewExcelPath
    Copy-FileSafe -SourcePath $CurrentWorkbenchFile.FullName -TargetPath $NewWorkbenchPath

    Write-Section "Move Previous DEV Versioned Files"
    $ArchivedExcelPath = New-UniqueArchivePath -FolderPath $DevPreviousVersionsPath -BaseFileName $CurrentExcelFile.Name
    Move-FileSafe -SourcePath $CurrentExcelFile.FullName -TargetPath $ArchivedExcelPath

    $ArchivedWorkbenchPath = New-UniqueArchivePath -FolderPath $DevPreviousVersionsPath -BaseFileName $CurrentWorkbenchFile.Name
    Move-FileSafe -SourcePath $CurrentWorkbenchFile.FullName -TargetPath $ArchivedWorkbenchPath

    Write-Section "Archive DEV JSON Snapshot"
    $ArchivedConfigPath = ""
    if (Test-Path $CurrentConfigPath) {
        $ArchivedConfigName = "DEV_FramingConfig_PreDevVersion_v$Version`_$LogDateStamp.json"
        $ArchivedConfigPath = New-UniqueArchivePath -FolderPath $DevOldConfigsPath -BaseFileName $ArchivedConfigName
        Copy-FileSafe -SourcePath $CurrentConfigPath -TargetPath $ArchivedConfigPath
    }

    Write-Section "Write DEV Initiation Log"
    $LogFileName = "DEV_InitiateVersionLog_$LogDateStamp.md"
    $LogPath = Join-Path $DevLogsPath $LogFileName

    $LogContent = @"
# Framing Config DEV Version Initiation Log

Timestamp: $TimeStamp
Action: InitiateDevVersion
Target Environment: DEV
New Version: $Version
Dry Run: $DryRun
Approved By: $ApprovedBy

## Previous DEV Files

Previous DEV Excel File: $($CurrentExcelFile.Name)
Previous DEV Excel SHA256: $CurrentExcelHash
Archived Previous DEV Excel: $ArchivedExcelPath

Previous DEV FME Workbench: $($CurrentWorkbenchFile.Name)
Previous DEV FME Workbench SHA256: $CurrentWorkbenchHash
Archived Previous DEV FME Workbench: $ArchivedWorkbenchPath

Previous DEV Config File: $ConfigFileName
Previous DEV Config SHA256: $CurrentConfigHash
Archived DEV Config Snapshot: $ArchivedConfigPath

## New DEV Files

New DEV Excel File: $NewExcelName
New DEV FME Workbench: $NewWorkbenchName
Active DEV Config File: $ConfigFileName

## Change Notes

$ChangeNotes
"@

    Write-LogFile -LogPath $LogPath -LogContent $LogContent

    Write-Section "DEV Version Initiation Complete"
    if ($DryRun) {
        Write-WarningMessage "Dry run completed. No files were changed."
    }
    else {
        Write-Info "DEV version initiation completed successfully."
        Write-Info "New DEV Excel file: $NewExcelName"
        Write-Info "New DEV FME workbench: $NewWorkbenchName"
        Write-Info "Archived JSON snapshot: $ArchivedConfigPath"
        Write-Info "Initiation log: $LogPath"
    }
}

# ============================================================
# Rollback Workflow
# ============================================================

function Invoke-Rollback {
    if ([string]::IsNullOrWhiteSpace($RollbackConfigFile)) {
        throw "RollbackConfigFile is required for Rollback action."
    }
    if ([string]::IsNullOrWhiteSpace($ChangeNotes)) {
        throw "ChangeNotes are required for rollback."
    }
    if ($Target -eq "PRD" -and [string]::IsNullOrWhiteSpace($ApprovedBy)) {
        throw "ApprovedBy is required for PRD rollback."
    }

    $TargetPath = $EnvironmentPaths[$Target]
    if (-not (Test-Path $TargetPath)) { throw "Target environment folder does not exist: $TargetPath" }

    $TargetOldConfigsPath = Join-Path $TargetPath "OldConfigs"
    $TargetLogsPath = Join-Path $TargetPath "Logs"
    Ensure-Folder -Path $TargetOldConfigsPath
    Ensure-Folder -Path $TargetLogsPath

    $SelectedArchivePath = Join-Path $TargetOldConfigsPath $RollbackConfigFile
    $TargetConfigPath = Join-Path $TargetPath $ConfigFileName

    if (-not (Test-Path $SelectedArchivePath)) {
        throw "Selected archived config does not exist: $SelectedArchivePath"
    }

    Validate-JsonFile -Path $SelectedArchivePath

    $SelectedArchiveHash = Get-HashText -Path $SelectedArchivePath
    $CurrentConfigHash = if (Test-Path $TargetConfigPath) { Get-HashText -Path $TargetConfigPath } else { "No current config" }

    Write-Section "Archive Current Active Config"
    $ArchivedCurrentConfigPath = ""
    if (Test-Path $TargetConfigPath) {
        $ArchivedCurrentConfigName = "$Target`_FramingConfig_PreRollback_$LogDateStamp.json"
        $ArchivedCurrentConfigPath = Join-Path $TargetOldConfigsPath $ArchivedCurrentConfigName
        Move-FileSafe -SourcePath $TargetConfigPath -TargetPath $ArchivedCurrentConfigPath
    }
    else {
        Write-WarningMessage "No active FramingConfig.json found to archive before rollback."
    }

    Write-Section "Restore Archived Config"
    Copy-FileSafe -SourcePath $SelectedArchivePath -TargetPath $TargetConfigPath

    Write-Section "Write Rollback Log"
    $LogFileName = "$Target`_RollbackLog_$LogDateStamp.md"
    $LogPath = Join-Path $TargetLogsPath $LogFileName

    $LogContent = @"
# Framing Config Rollback Log

Timestamp: $TimeStamp
Action: Rollback
Target Environment: $Target
Dry Run: $DryRun
Approved By: $ApprovedBy

## Rollback Files

Restored Archived Config: $RollbackConfigFile
Restored Config SHA256: $SelectedArchiveHash
Previous Active Config SHA256: $CurrentConfigHash
Archived Previous Active Config: $ArchivedCurrentConfigPath

## Rollback Reason / Notes

$ChangeNotes
"@

    Write-LogFile -LogPath $LogPath -LogContent $LogContent

    Write-Section "Rollback Complete"
    if ($DryRun) {
        Write-WarningMessage "Dry run completed. No files were changed."
    }
    else {
        Write-Info "Rollback completed successfully."
        Write-Info "Restored config: $RollbackConfigFile"
        Write-Info "Active config: $TargetConfigPath"
        Write-Info "Rollback log: $LogPath"
    }
}

# ============================================================
# Main
# ============================================================

try {
    Write-Section "Framing Config Tool"
    Write-Info "Timestamp: $TimeStamp"
    Write-Info "Action: $Action"
    Write-Info "Source: $Source"
    Write-Info "Target: $Target"
    Write-Info "Version: $Version"
    Write-Info "Dry Run: $DryRun"

    switch ($Action) {
        "Promote" { Invoke-Promote }
        "Rollback" { Invoke-Rollback }
        "InitiateDevVersion" { Invoke-InitiateDevVersion }
        default { throw "Unsupported action: $Action" }
    }

    exit 0
}
catch {
    Write-Section "Operation Failed"
    Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
