#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaselineGameRoot,
    [string]$GameRoot,
    [Parameter(Mandatory)][string]$OutputFile
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'LocalSettings.ps1')
Add-Type -Path (Get-BeatInsightSetting CecilPath)
$GameRoot=Get-BeatInsightSetting GameRoot $GameRoot
$outputFolder=Resolve-BeatInsightOutputDirectory (Split-Path ([IO.Path]::GetFullPath($OutputFile)) -Parent)
$OutputFile=Join-Path $outputFolder (Split-Path $OutputFile -Leaf)
New-Item -ItemType Directory -Path $outputFolder -Force|Out-Null

# An audit inventory, not an equivalence certificate or permission to replace pins.
function Get-MethodSnapshot($Method){
    @{
        attributes=[string]$Method.Attributes
        implementation=[string]$Method.ImplAttributes
        body=if($Method.HasBody){
            @{
                initLocals=$Method.Body.InitLocals
                locals=@($Method.Body.Variables|ForEach-Object {$_.VariableType.FullName})
                instructions=@($Method.Body.Instructions|ForEach-Object ToString)
                handlers=@($Method.Body.ExceptionHandlers|ForEach-Object {
                    "$($_.HandlerType)|$($_.CatchType)|$($_.TryStart)|$($_.TryEnd)|$($_.HandlerStart)|$($_.HandlerEnd)|$($_.FilterStart)"
                })
            }
        }else{$null}
    }|ConvertTo-Json -Depth 12 -Compress
}
function Get-Index($Module){
    $methods=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $fields=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach($type in $Module.GetTypes()){
        foreach($method in $type.Methods){$methods.Add($method.FullName,(Get-MethodSnapshot $method))}
        foreach($field in $type.Fields){$fields.Add($field.FullName,"$($field.Attributes)|$($field.Offset)|$($field.Constant)")}
    }
    @{methods=$methods;fields=$fields}
}
function Compare-Index($Before,$After){
    @{
        added=@($After.Keys|Where-Object {!$Before.ContainsKey($_)}|Sort-Object)
        removed=@($Before.Keys|Where-Object {!$After.ContainsKey($_)}|Sort-Object)
        changed=@($After.Keys|Where-Object {$Before.ContainsKey($_) -and $Before[$_] -cne $After[$_]}|Sort-Object)
    }
}
$results=@(foreach($name in @('CustomJSONData','NoodleExtensions','Heck','Chroma','MappingExtensions')){
    $baseline=Join-Path $BaselineGameRoot "Plugins/$name.dll"
    $current=Join-Path $GameRoot "Plugins/$name.dll"
    $before=[Mono.Cecil.ModuleDefinition]::ReadModule($baseline)
    try{
        $after=[Mono.Cecil.ModuleDefinition]::ReadModule($current)
        try{
            $beforeIndex=Get-Index $before
            $afterIndex=Get-Index $after
            @{
                name=$name
                baseline=@{version=[string]$before.Assembly.Name.Version;sha256=(Get-FileHash -LiteralPath $baseline).Hash}
                current=@{version=[string]$after.Assembly.Name.Version;sha256=(Get-FileHash -LiteralPath $current).Hash}
                methods=Compare-Index $beforeIndex.methods $afterIndex.methods
                fields=Compare-Index $beforeIndex.fields $afterIndex.fields
                references=@{baseline=@($before.AssemblyReferences|ForEach-Object FullName);current=@($after.AssemblyReferences|ForEach-Object FullName)}
            }
        }finally{$after.Dispose()}
    }finally{$before.Dispose()}
})
@{
    schemaVersion=1
    scope='Cecil method signatures, bodies, locals, exception handlers, field inventory and assembly references. Attributes/resources and transitive runtime behavior require separate review. Never admits a new dependency hash automatically.'
    assemblies=$results
}|ConvertTo-Json -Depth 16|Set-Content -LiteralPath $OutputFile -Encoding utf8
$results|ForEach-Object {
    "$($_.name): $($_.baseline.version) -> $($_.current.version); methods +$($_.methods.added.Count) -$($_.methods.removed.Count) ~$($_.methods.changed.Count)"
}
