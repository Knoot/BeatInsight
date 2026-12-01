param(
    [string]$GameRoot,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$CecilPath
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'LocalSettings.ps1')
$GameRoot=Get-BeatInsightSetting GameRoot $GameRoot
Add-Type -Path (Get-BeatInsightSetting CecilPath $CecilPath)
$modules=@{}
$assemblies=@()
$evidence=@()
$checks=0
function Read-Module([string]$relative) {
    $path=Join-Path $GameRoot $relative
    $module=[Mono.Cecil.ModuleDefinition]::ReadModule($path)
    $script:modules[$relative]=$module
    $script:assemblies+=@{name=$relative;sha256=(Get-FileHash -LiteralPath $path).Hash}
    return $module
}
function All-Types($types) {
    foreach($type in $types){$type; All-Types $type.NestedTypes}
}
function Method-Body($module,[string]$type,[string]$name) {
    $methods=@((All-Types $module.Types)|Where-Object FullName -eq $type|
        ForEach-Object {$_.Methods}|Where-Object Name -eq $name)
    if($methods.Count -ne 1){throw "Ambiguous method: $type.$name"}
    $body=($methods[0].Body.Instructions|ForEach-Object ToString)-join "`n"
    $script:evidence+=@{method=$methods[0].FullName;body=$body}
    return $body
}
function Require([bool]$condition,[string]$message) {
    if(!$condition){throw $message}; $script:checks++
}
try {
    $zen=Read-Module 'Beat Saber_Data/Managed/Zenject.dll'
    $main=Read-Module 'Beat Saber_Data/Managed/Main.dll'
    $unity=Read-Module 'Beat Saber_Data/Managed/UnityEngine.CoreModule.dll'
    $chroma=Read-Module 'Plugins/Chroma.dll'
    $scene=Method-Body $zen 'Zenject.SceneContext' 'Install'
    Require ($scene -match 'ldfld System.Boolean Zenject.SceneContext::_parentNewObjectsUnderSceneContext\nIL_\w+: brfalse.s (?<target>IL_\w+)') 'Scene parenting branch changed'
    $target=$Matches.target
    Require ($scene -match "$target`: ldarg.0\nIL_\w+: ldfld Zenject.DiContainer Zenject.SceneContext::_container\nIL_\w+: ldnull\nIL_\w+: callvirt System.Void Zenject.DiContainer::set_DefaultParent") 'False branch no longer explicitly clears parent'
    Require ($scene -match 'ldarg.0\nIL_\w+: ldfld Zenject.DiContainer Zenject.SceneContext::_container\nIL_\w+: callvirt System.Void Zenject.SceneDecoratorContext::Initialize') 'Decorator container changed'
    $decorator=Method-Body $zen 'Zenject.SceneDecoratorContext' 'Initialize'
    Require ($decorator -match 'ldarg.0\nIL_\w+: ldarg.1\nIL_\w+: stfld Zenject.DiContainer Zenject.SceneDecoratorContext::_container') 'Decorator does not retain provided container'
    $setter=Method-Body $zen 'Zenject.DiContainer' 'set_DefaultParent'
    Require ($setter -match 'ldarg.1\nIL_\w+: stfld UnityEngine.Transform Zenject.DiContainer::_explicitDefaultParent' -and
        $setter -match 'ldc.i4.1\nIL_\w+: stfld System.Boolean Zenject.DiContainer::_hasExplicitDefaultParent') 'Explicit parent flag changed'
    $group=Method-Body $zen 'Zenject.DiContainer' 'GetTransformGroup'
    Require ($group -match '_hasExplicitDefaultParent\nIL_\w+: brtrue.s (?<target>IL_\w+)') 'Explicit parent selection changed'
    Require ($group -match "$($Matches.target)`: ldarg.0\nIL_\w+: ldfld UnityEngine.Transform Zenject.DiContainer::_explicitDefaultParent") 'Explicit null could inherit parent'
    Require ($group -match 'ldloc.0\nIL_\w+: brtrue.s IL_\w+\nIL_\w+: ldnull\nIL_\w+: ret') 'No-group null-parent result changed'
    $create=Method-Body $zen 'Zenject.DiContainer' 'CreateAndParentPrefab'
    Require ($create -match 'Instantiate<UnityEngine.GameObject>\(!!0,UnityEngine.Transform\)\nIL_\w+: stloc.s V_5\nIL_\w+: ldc.i4.0\nIL_\w+: stloc.s V_4') 'Prefab local-space creation changed'
    Require ($create -match 'ldloc.2\nIL_\w+: ldloc.s V_4\nIL_\w+: callvirt System.Void UnityEngine.Transform::SetParent\(UnityEngine.Transform,System.Boolean\)') 'Final reparenting changed'
    $instantiate=@(($unity.Types|Where-Object FullName -eq 'UnityEngine.Object').Methods|
        Where-Object {$_.Name -eq 'Instantiate' -and $_.HasGenericParameters -and $_.Parameters.Count -eq 2})
    Require ($instantiate.Count -eq 1) 'Ambiguous Unity Instantiate overload'
    $body=($instantiate[0].Body.Instructions|ForEach-Object ToString)-join "`n"
    $evidence+=@{method=$instantiate[0].FullName;body=$body}
    Require ($body -match 'ldarg.1\nIL_\w+: ldc.i4.0\nIL_\w+: call T UnityEngine.Object::Instantiate<T>\(T,UnityEngine.Transform,System.Boolean\)') 'Unity Instantiate local-space default changed'
    $installer=Method-Body $main 'BeatmapObjectsInstaller' 'InstallBindings'
    Require ($installer -match 'BeatmapObjectsInstaller::_obstaclePrefab\nIL_\w+: callvirt [^\n]+::FromComponentInNewPrefab\(UnityEngine.Object\)\nIL_\w+: pop') 'Obstacle prefab binder has additional configuration'
    $predicateType=(All-Types $chroma.Types)|Where-Object {$_.FullName -like '*/<>c' -and $_.DeclaringType.Name -eq 'EnvironmentEnhancementManager'}
    $predicate=@($predicateType.Methods|Where-Object {$_.Name -like '<GetAllGameObjects>b*'})
    Require ($predicate.Count -eq 1) 'Ambiguous environment predicate'
    $filter=Method-Body $chroma $predicateType.FullName $predicate[0].Name
    Require ($filter -match 'ldstr "Environment"' -and $filter -match 'ldstr "Menu"' -and
        $filter -match 'GetComponent<TrackLaneRing>') 'Environment lookup scope changed'
    $extensions=@('Plugins/NoodleExtensions.dll','Plugins/Heck.dll','Plugins/Chroma.dll')
    foreach($relative in $extensions){
        $module=if($modules.ContainsKey($relative)){$modules[$relative]}else{Read-Module $relative}
        $writes=@((All-Types $module.Types)|ForEach-Object {$_.Methods}|Where-Object HasBody|
            ForEach-Object {$_.Body.Instructions}|Where-Object {
                $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -in @('set_DefaultParent','UnderTransform','UnderTransformGroup')})
        Require ($writes.Count -eq 0) "Extension configures DI prefab parent: $relative"
    }
    # Pin complete inspected bodies as well as individual semantic checks. In
    # particular, matching predicate tokens alone would not prove branch order.
    $bodyText=($evidence|ForEach-Object {$_.method+"`n"+$_.body})-join "`n"
    $bodyHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($bodyText)))
    Require ($bodyHash -eq 'E802BCC47A77229E48520DF95484577AC6D6D6122D45D837A271333E98CEFF69') 'Inspected method bodies changed; review complete control flow'
    $report=@{schemaVersion=1;checks=$checks;failed=0;assemblies=$assemblies;evidence=$evidence;bodySha256=$bodyHash;
        gameStarted=$false;menuAdmissionChanged=$false;
        scope='Managed creation path inspection. Unity native calls and scene ownership are not executed; pair with serialized hierarchy evidence.'}
    $report|ConvertTo-Json -Depth 12|Set-Content -LiteralPath $Output -Encoding utf8
    Write-Output "Obstacle creation inspection: $checks checks, failed=0"
} finally {foreach($module in $modules.Values){$module.Dispose()}}
