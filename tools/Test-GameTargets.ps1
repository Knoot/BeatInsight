#requires -Version 7.0
[CmdletBinding()]
param([string]$GameRoot,[string]$OutputDirectory)
$ErrorActionPreference='Stop'
$workspace=Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'LocalSettings.ps1')
$GameRoot=Get-BeatInsightSetting GameRoot $GameRoot
$version=Get-BeatInsightGameVersion $GameRoot
if(!$OutputDirectory){$OutputDirectory=Join-Path (Get-BeatInsightLocalRoot) ("game-targets/$version-"+(Get-Date -Format 'yyyyMMdd-HHmmss'))}
$OutputDirectory=Resolve-BeatInsightOutputDirectory $OutputDirectory
if(Test-Path -LiteralPath $OutputDirectory){throw 'Choose a new output directory.'}
New-Item -ItemType Directory -Path $OutputDirectory|Out-Null
$previousRoot=$env:BEATINSIGHT_LOCAL_ROOT
try {
    $env:BEATINSIGHT_LOCAL_ROOT=Join-Path $OutputDirectory 'local'
    $cache=Get-BeatInsightSetting NuGetPackageRoot
    $checksPath=New-BeatInsightBuildPath "game-checks-$version" (Join-Path $OutputDirectory '.checks')
    foreach($name in @('BeatInsight.Checks','BeatInsight.MenuChecks','BeatInsight.MemoryChecks','BeatInsight.GameChecks')){
        $extra=if($name -eq 'BeatInsight.GameChecks'){@('--',$GameRoot)}else{@()}
        & dotnet run --project (Join-Path $workspace "tests/$name") --artifacts-path (Join-Path $checksPath $name) "-p:RestoreSources=$cache" -p:NuGetAudit=false -p:UseAppHost=false "-p:GameRoot=$GameRoot" "-p:GameVersion=$version" @extra | Tee-Object -FilePath (Join-Path $OutputDirectory "$name.txt")
        if($LASTEXITCODE){throw "Game target checks failed: $name / $version"}
    }
    $packagePath=New-BeatInsightBuildPath "verified-mod-$version" (Join-Path $OutputDirectory 'mod')
    & (Join-Path $PSScriptRoot 'Build-Mod.ps1') -GameRoot $GameRoot -OutputDirectory $packagePath
    @{gameVersion=$version;status='pass';gameStarted=$false;packageCheck=(Get-Content -LiteralPath (Join-Path $packagePath 'package-check.json') -Raw|ConvertFrom-Json);
        scope='Core/menu/managed memory, installed NoteData role transitions and synthetic prepared arc/chain cases; package metadata, runtime guards and Harmony APIs. No full-library run or Unity lifecycle proof.'}|ConvertTo-Json -Depth 10|Set-Content -LiteralPath (Join-Path $OutputDirectory 'verified.json')
} finally { $env:BEATINSIGHT_LOCAL_ROOT=$previousRoot }
