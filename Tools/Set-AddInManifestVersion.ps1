param(
    [Parameter(Mandatory = $true)]
    [string]$PackagePath,

    [Parameter(Mandatory = $true)]
    [string]$Version,

    [switch]$IncludePlacementTestOptions
)

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$archive = [System.IO.Compression.ZipFile]::Open($PackagePath, [System.IO.Compression.ZipArchiveMode]::Update)
try {
    $entry = $archive.GetEntry('Config.daml')
    if ($null -eq $entry) {
        throw "Config.daml was not found in '$PackagePath'."
    }

    $reader = [System.IO.StreamReader]::new($entry.Open())
    try {
        [xml]$manifest = $reader.ReadToEnd()
    }
    finally {
        $reader.Dispose()
    }

    $manifest.ArcGIS.AddInInfo.version = $Version
    if ($IncludePlacementTestOptions) {
        $root = $manifest.DocumentElement
        $sheets = $root.SelectSingleNode("*[local-name()='propertySheets']")
        if ($null -eq $sheets) {
            $sheets = $manifest.CreateElement('propertySheets', $root.NamespaceURI)
            [void]$root.AppendChild($sheets)
        }
        if ($null -eq $sheets.SelectSingleNode(".//*[@id='TemplateEditor_PlacementTestOptions']")) {
            $fragment = $manifest.CreateDocumentFragment()
            $fragment.InnerXml = @"
<updateSheet xmlns="$($root.NamespaceURI)" refID="esri_core_optionsPropertySheet">
  <insertPage id="TemplateEditor_PlacementTestOptions" caption="Template Editor" className="TemplateEditor.PlacementTestOptionsPage" group="Application">
    <content className="TemplateEditor.PlacementTestOptionsView" />
  </insertPage>
</updateSheet>
"@
            [void]$sheets.AppendChild($fragment)
        }
    }
    $entry.Delete()

    $updatedEntry = $archive.CreateEntry('Config.daml')
    $writer = [System.IO.StreamWriter]::new($updatedEntry.Open(), [System.Text.UTF8Encoding]::new($false))
    try {
        $manifest.Save($writer)
    }
    finally {
        $writer.Dispose()
    }
}
finally {
    $archive.Dispose()
}
