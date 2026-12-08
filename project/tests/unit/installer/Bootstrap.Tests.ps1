Describe 'installer test bootstrap on Windows PowerShell 5.1' -Tag 'WindowsOnly' {
    It 'starts with an empty module directory and records the pinned files' {
        $project = Join-Path $TestDrive 'project with spaces'
        $scripts = Join-Path $project 'scripts'
        [void][IO.Directory]::CreateDirectory($scripts)
        $source = Join-Path $PSScriptRoot '../../../scripts'
        foreach ($name in 'bootstrap-desktop-system-monitor-tests.ps1', 'test-desktop-system-monitor-installer.ps1') {
            Copy-Item (Join-Path $source $name) $scripts
        }
        $entry = Join-Path $project 'run.ps1'
        @'
param($Project)
$ErrorActionPreference = 'Stop'
function Get-PackageProvider([switch]$ListAvailable) { [pscustomobject]@{ Name='NuGet' } }
function Save-Module($Name, $RequiredVersion, $Path, [switch]$Force) {
    $module = Join-Path $Path "$Name/$RequiredVersion"
    [void][IO.Directory]::CreateDirectory($module)
    $implementation = Join-Path $module 'Pester.psm1'
    @(
        'function New-PesterConfiguration { @{ Run=@{}; Output=@{}; Filter=@{} } }'
        'function Invoke-Pester($Configuration) { [pscustomobject]@{FailedCount=0} }'
    ) | Set-Content $implementation
    New-ModuleManifest -Path (Join-Path $module 'Pester.psd1') -RootModule 'Pester.psm1' -ModuleVersion $RequiredVersion
}
$global:LASTEXITCODE = 37
& (Join-Path $Project 'scripts/test-desktop-system-monitor-installer.ps1') -HostContract WindowsPowerShell51
exit $LASTEXITCODE
'@ | Set-Content $entry -Encoding UTF8
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $entry $project
        $LASTEXITCODE | Should -Be 0
        $pin = Get-Content (Join-Path $project '.test-deps/modules/pester-pin.json') -Raw | ConvertFrom-Json
        $pin.version | Should -Be '5.9.0'
        $pin.path | Should -Be '.test-deps/modules/Pester/5.9.0'
        @($pin.files.path | Sort-Object) -join ',' | Should -Be 'Pester.psd1,Pester.psm1'
    }

    It 'rejects an incorrect download without a provider or a partially installed module' {
        $modules = Join-Path $TestDrive 'modules'
        $entry = Join-Path $TestDrive 'download.ps1'
        @'
param($Bootstrap, $Modules)
function Get-PackageProvider([switch]$ListAvailable) {}
function Invoke-WebRequest([switch]$UseBasicParsing, $Uri, $OutFile) { [IO.File]::WriteAllText($OutFile, 'invalid package') }
try { & $Bootstrap -ModuleRoot $Modules; exit 2 }
catch { if ($_.Exception.Message -eq 'Pinned Pester package hash mismatch.') { exit 0 }; throw }
'@ | Set-Content $entry -Encoding UTF8
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $entry (Join-Path $PSScriptRoot '../../../scripts/bootstrap-desktop-system-monitor-tests.ps1') $modules
        $LASTEXITCODE | Should -Be 0
        @(Get-ChildItem -LiteralPath $modules -Force).Count | Should -Be 0
    }
}
