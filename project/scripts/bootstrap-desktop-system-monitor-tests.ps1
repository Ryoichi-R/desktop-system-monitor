[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$Version = '5.9.0',
    [string]$ModuleRoot = '.test-deps/modules'
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$modulePath = [IO.Path]::GetFullPath([IO.Path]::Combine($projectRoot, $ModuleRoot))
New-Item -ItemType Directory -Path $modulePath -Force | Out-Null

$existing = @(Get-ChildItem -LiteralPath $modulePath -Directory -Filter 'Pester' -ErrorAction SilentlyContinue | ForEach-Object {
        Get-ChildItem -LiteralPath $_.FullName -Directory -Filter $Version -ErrorAction SilentlyContinue
    })
if ($existing.Count -eq 0) {
    Write-Host "Saving Pester $Version to $modulePath" -ForegroundColor Cyan
    if ($PSVersionTable.PSVersion.Major -eq 5 -and $Version -eq '5.9.0' -and
        -not @(Get-PackageProvider -ListAvailable | Where-Object Name -eq 'NuGet').Count) {
        # Stock PowerShellGet prompts to install a machine/user-wide provider.
        # Stage the pinned Gallery package locally and publish only after verification.
        $stage = Join-Path $modulePath ('.pester-' + [guid]::NewGuid().ToString('N'))
        $archive = Join-Path $stage 'Pester.nupkg'
        $unpacked = Join-Path $stage 'module'
        [void][IO.Directory]::CreateDirectory($stage)
        $protocol = [Net.ServicePointManager]::SecurityProtocol
        try {
            [Net.ServicePointManager]::SecurityProtocol = $protocol -bor [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -UseBasicParsing -Uri 'https://www.powershellgallery.com/api/v2/package/Pester/5.9.0' -OutFile $archive
            $expected = '5A0FD80B361600BF4BBD4C307C1FD01B17F11668BAB19E657ADD41B00AD22AB9'
            if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expected) { throw 'Pinned Pester package hash mismatch.' }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::ExtractToDirectory($archive, $unpacked)
            $destination = Join-Path $modulePath 'Pester'
            [void][IO.Directory]::CreateDirectory($destination)
            [IO.Directory]::Move($unpacked, (Join-Path $destination $Version))
        }
        finally {
            [Net.ServicePointManager]::SecurityProtocol = $protocol
            [IO.Directory]::Delete($stage, $true)
        }
    }
    else { Save-Module -Name Pester -RequiredVersion $Version -Path $modulePath -Force }
}
$installed = @(Get-ChildItem -LiteralPath $modulePath -Directory -Filter 'Pester' | ForEach-Object {
        Get-ChildItem -LiteralPath $_.FullName -Directory -Filter $Version -ErrorAction SilentlyContinue
    })
if ($installed.Count -ne 1) { throw "Pinned Pester $Version was not installed exactly once under $modulePath." }
$projectUri = [Uri]::new($projectRoot + [IO.Path]::DirectorySeparatorChar)
$relativeModule = $projectUri.MakeRelativeUri([Uri]::new($installed[0].FullName))
$pinPath = if ($relativeModule.IsAbsoluteUri) { $installed[0].FullName } else { [Uri]::UnescapeDataString($relativeModule.OriginalString) }
$manifest = [ordered]@{
    module = 'Pester'
    version = $Version
    path = $pinPath.Replace('\', '/')
    files = @($installed[0].GetFiles('*', [IO.SearchOption]::AllDirectories) | ForEach-Object {
            [ordered]@{ path = $_.FullName.Substring($installed[0].FullName.Length + 1).Replace('\', '/'); bytes = $_.Length }
        })
}
$manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $modulePath 'pester-pin.json') -Encoding UTF8
Write-Host "Pester $Version is ready at $($installed[0].FullName)" -ForegroundColor Green
