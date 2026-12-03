# Shared path resolution. Explicit arguments take priority over environment and local settings.
function Get-BeatInsightGameVersion([string]$GameRoot) {
    $versionFile=Join-Path $GameRoot 'BeatSaberVersion.txt'
    $version=((Get-Content -LiteralPath $versionFile -Raw).Trim() -split '_')[0]
    if($version -notin @('1.40.8','1.44.1')){throw "Unsupported game version: $version"}
    return $version
}
function Get-BeatInsightSetting([string]$Name, [string]$ExplicitValue, [string]$ResolvedGameRoot) {
    if ($ExplicitValue) { return $ExplicitValue }
    $environmentName = @{ LocalArtifactsRoot='BEATINSIGHT_LOCAL_ROOT'; LocalBuildRoot='BEATINSIGHT_BUILD_ROOT'; GameRoot='BEATINSIGHT_GAME_ROOT'; MapsRoot='BEATINSIGHT_MAPS_ROOT'; CecilPath='BEATINSIGHT_CECIL_PATH'; NuGetPackageRoot='NUGET_PACKAGES'; ReferenceAnalysisAssembly='BEATINSIGHT_REFERENCE_ANALYSIS_ASSEMBLY'; ReferencePreviewAssembly='BEATINSIGHT_REFERENCE_PREVIEW_ASSEMBLY'; ReferenceUtilityAssembly='BEATINSIGHT_REFERENCE_UTILITY_ASSEMBLY' }[$Name]
    if ($environmentName) {
        $value = [Environment]::GetEnvironmentVariable($environmentName)
        if ($value) { return $value }
    }
    $file = Join-Path (Split-Path $PSScriptRoot -Parent) 'paths.props'
    if (Test-Path -LiteralPath $file) {
        [xml]$settings = Get-Content -LiteralPath $file -Raw
        $node = $settings.SelectSingleNode("/Project/PropertyGroup/$Name")
        if ($node -and $node.InnerText) { return $node.InnerText }
    }
    if ($Name -eq 'LocalBuildRoot') { return }
    if ($Name -eq 'LocalArtifactsRoot') { return Join-Path (Split-Path $PSScriptRoot -Parent) '.local' }
    if ($Name -eq 'NuGetPackageRoot') { return Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget/packages' }
    if ($Name -eq 'CecilPath') { return Join-Path (Get-BeatInsightSetting 'NuGetPackageRoot') 'mono.cecil/0.11.6/lib/netstandard2.0/Mono.Cecil.dll' }
    if ($Name -eq 'MapsRoot') {
        $game = $ResolvedGameRoot
        if (!$game) { $game = Get-BeatInsightSetting 'GameRoot' }
        return Join-Path $game 'Beat Saber_Data/CustomLevels'
    }
    throw "Set $Name using an argument, $environmentName or paths.props in the project root. See README.md."
}

function Get-BeatInsightReferenceAssembly([string]$Role,[string]$GameRoot) {
    $value=Get-BeatInsightSetting ('Reference'+$Role+'Assembly')
    if([IO.Path]::IsPathRooted($value)){return $value}
    return Join-Path $GameRoot $value
}

# Only scripts and test tools use this location; it is not a game data path.
function Get-BeatInsightLocalRoot {
    $workspaceRoot=Split-Path $PSScriptRoot -Parent
    $resolved=[IO.Path]::GetFullPath((Get-BeatInsightSetting LocalArtifactsRoot),$workspaceRoot)
    return $resolved
}

function Get-BeatInsightBuildRoot {
    $configured=Get-BeatInsightSetting LocalBuildRoot
    if($configured){
        return [IO.Path]::GetFullPath($configured,(Split-Path $PSScriptRoot -Parent))
    }
}

function New-BeatInsightBuildPath([string]$Name,[string]$Fallback){
    $root=Get-BeatInsightBuildRoot
    if(!$root){return $Fallback}
    $stamp=Get-Date -Format 'yyyyMMdd-HHmmss'
    $suffix=[Guid]::NewGuid().ToString('N').Substring(0,8)
    return Join-Path $root "$Name-$stamp-$suffix"
}

function Resolve-BeatInsightOutputDirectory([string]$Path) {
    $workspaceRoot=[IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
    $localRoot=Get-BeatInsightLocalRoot
    $resolved=[IO.Path]::GetFullPath($Path,$workspaceRoot)
    foreach($allowed in @($workspaceRoot,$localRoot,(Get-BeatInsightBuildRoot))){
        if(!$allowed){continue}
        $prefix=$allowed.TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
        if($resolved.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){return $resolved}
    }
    throw 'OutputDirectory must stay inside the workspace or a configured local artifact/build root.'
}
