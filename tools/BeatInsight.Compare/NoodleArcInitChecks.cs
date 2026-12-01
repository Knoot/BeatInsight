using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

public class ControlledArcInitProviderProxy:DispatchProxy
{
    public float Half;public int Reads;
    protected override object? Invoke(MethodInfo? method,object?[]? args)
    {if(method?.Name!="get_halfJumpDuration")throw new InvalidDataException("Unexpected arc Init provider read");Reads++;return Half;}
}

// Consumer composition only. Transform accessors below are explicit host state,
// not live Unity objects. No scene, collider or pool lifecycle claim is made.
static class NoodleArcInitChecks
{
    static object? rotation,scale,capture;
    static int transformReads,rotationReads,rotationWrites,scaleWrites,eulerReads;
    public static Transform? TransformRead(Component unused){transformReads++;return null;}
    public static Quaternion RotationRead(Transform? unused){rotationReads++;return (Quaternion)rotation!;}
    public static void RotationWrite(Transform? unused,Quaternion value){rotationWrites++;rotation=value;}
    public static void ScaleWrite(Transform? unused,Vector3 value){scaleWrites++;scale=value;}
    public static Quaternion EulerReplay(float x,float y,float z)
    {
        eulerReads++;
        return ((RotationMathCapture)capture!).Samples.Single(s=>s.Degrees.x==x&&s.Degrees.y==y&&s.Degrees.z==z).Value;
    }
    static System.Numerics.Quaternion Q(Quaternion q)=>new(q.x,q.y,q.z,q.w);
    static bool Same(Quaternion actual,System.Numerics.Quaternion expected)
        =>Math.Abs(actual.x-expected.X)<1e-6&&Math.Abs(actual.y-expected.Y)<1e-6&&Math.Abs(actual.z-expected.Z)<1e-6&&Math.Abs(actual.w-expected.W)<1e-6;
    internal static object Run(string gameRoot)
    {
        string hash=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        if(hash is not ("FE50124E33631EED7ECB78EA1A19BB7EA64CC12974B0298DAD991672C2ABDA95" or "27AEA38F44F70D3E0EC4A1893E958BCC2FE3F5E4C6247FE780B331CB4C1F8B89"))throw new InvalidDataException("Arc Init consumer changed");
        GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[],"sliders":[{"b":2,"c":0,"d":1,"tb":4,"tc":1}]}""",120,noodleExtensions:true);
        if(Comparison.HashFile(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"))!="A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E")throw new InvalidDataException("Arc movement Init changed");
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var custom=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="CustomJSONData");
        var heck=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Plugins/Heck.dll"));
        var main=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"));
        var objectType=noodle.GetType("NoodleExtensions.NoodleObjectData",true)!;
        var metadataType=custom.GetType("CustomJSONData.CustomBeatmap.CustomData",true)!;
        var patchType=noodle.GetType("NoodleExtensions.HarmonyPatches.Objects.SliderInitNoodlifier",true)!;
        var original=patchType.GetMethod("Postfix",flags)!;
        var counts=new Dictionary<string,int>(StringComparer.Ordinal);
        var replacements=new Dictionary<string,string>{{"get_transform",nameof(TransformRead)},{"get_localRotation",nameof(RotationRead)},{"set_localRotation",nameof(RotationWrite)},{"set_localScale",nameof(ScaleWrite)}};
        var compiled=InstalledTranspilerCompiler.Compile(original,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,(code,operand)=>
        {
            if(operand is MethodInfo method&&replacements.TryGetValue(method.Name,out string? name)
                &&(method.DeclaringType==typeof(Component)||method.DeclaringType==typeof(Transform)))
            {counts[method.Name]=counts.GetValueOrDefault(method.Name)+1;return(OpCodes.Call,typeof(NoodleArcInitChecks).GetMethod(name)!);}
            return(code,operand);
        }).Method;
        if(counts.GetValueOrDefault("get_transform")!=1||counts.GetValueOrDefault("get_localRotation")!=1
            ||counts.GetValueOrDefault("set_localRotation")!=2||counts.GetValueOrDefault("set_localScale")!=1)throw new InvalidDataException("Arc Init Transform edges changed");
        var owner=RuntimeHelpers.GetUninitializedObject(patchType);
        var movementType=main.GetType("SliderMovement",true)!;var worldField=movementType.GetField("_worldRotation",flags)!;
        var movement=RuntimeHelpers.GetUninitializedObject(movementType);
        var providerField=movementType.GetField("_variableMovementDataProvider",flags)!;
        var provider=(ControlledArcInitProviderProxy)DispatchProxy.Create(providerField.FieldType,typeof(ControlledArcInitProviderProxy));
        providerField.SetValue(movement,provider);
        int baseTransformSites=0,baseEulerSites=0,startSites=0;
        var baseInit=InstalledTranspilerCompiler.Compile(movementType.GetMethod("Init",flags)!,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,(code,operand)=>
        {
            if(operand is MethodInfo method&&method.DeclaringType==typeof(Component)&&method.Name=="get_transform")
            {baseTransformSites++;return(OpCodes.Call,typeof(NoodleArcInitChecks).GetMethod(nameof(TransformRead))!);}
            if(operand is MethodInfo euler&&euler.DeclaringType==typeof(Quaternion)&&euler.Name=="Euler"&&euler.GetParameters().Length==3)
            {baseEulerSites++;return(OpCodes.Call,typeof(NoodleArcInitChecks).GetMethod(nameof(EulerReplay))!);}
            return(code,operand);
        }).Method;
        var start=InstalledTranspilerCompiler.Compile(movementType.GetMethod("StartMovement",flags)!,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,(code,operand)=>
        {
            if(operand is MethodInfo method&&method.DeclaringType==typeof(Transform)&&method.Name=="set_localRotation")
            {startSites++;return(OpCodes.Call,typeof(NoodleArcInitChecks).GetMethod(nameof(RotationWrite))!);}
            return(code,operand);
        }).Method;
        if(baseTransformSites!=1||baseEulerSites!=1||startSites!=1)throw new InvalidDataException("Base arc Init/Start edges changed");
        var controller=RuntimeHelpers.GetUninitializedObject(main.GetType("SliderController",true)!);
        var ctor=noodle.GetType("NoodleExtensions.NoodleSliderData",true)!.GetConstructors(flags).Single();
        var contextCtor=heck.GetType("Heck.Deserialize.DeserializedData",true)!.GetConstructors(flags).Single();
        var map=GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[],"sliders":[{"b":2,"c":0,"d":1,"tb":4,"tc":1}]}""",120);
        var slider=OracleBridge.GetItems(map).OfType<SliderData>().Single();
        var quaternions=new[]{new Quaternion(0,0,0,1),new Quaternion(0,0,.70710677f,.70710677f),new Quaternion(.5f,.5f,.5f,.5f)};
        var rotationCapture=RotationMathCapture.Load(gameRoot);
        var baseRotations=rotationCapture.Samples.Where(s=>s.Degrees.x==0&&s.Degrees.z==0&&s.Degrees.y==MathF.Round(s.Degrees.y)).ToArray();
        var spawnType=movementType.GetMethod("Init",flags)!.GetParameters()[1].ParameterType.GetElementType()!;
        JArray?[] sizes={null,new JArray(),new JArray(1,1,1),new JArray(2,.5f,3),new JArray(JValue.CreateNull(),2,JValue.CreateNull())};
        int cases=0,failed=0;var failures=new List<object>();
        try
        {
            capture=rotationCapture;
            foreach(int major in new[]{2,3})foreach(bool bound in new[]{false,true})foreach(int world in new[]{-1,0,1,2})foreach(int local in new[]{-1,0,1,2})
            foreach(var baseRotation in baseRotations)foreach(int sizeIndex in Enumerable.Range(0,sizes.Length))foreach(bool canonical in new[]{false,true})
            {
                var initial=baseRotation.Value;
                slider.GetType().GetProperty("rotation",flags)!.SetValue(slider,(int)baseRotation.Degrees.y);
                var metadata=(IDictionary)Activator.CreateInstance(metadataType)!;
                string scaleKey=major==2?canonical?"_scale":"scale":canonical?"scale":"size";
                if(sizes[sizeIndex] is JArray size)metadata[scaleKey]=size.Select(t=>t.Type==JTokenType.Null?null:(object)(float)t).ToList();
                var p=ctor.GetParameters();var data=ctor.Invoke(new object[]{slider,metadata,120f,Activator.CreateInstance(p[3].ParameterType)!,Activator.CreateInstance(p[4].ParameterType)!,major==2,false});
                void Set(string property,object? value)=>objectType.GetField("<"+property+">k__BackingField",flags)!.SetValue(data,value);
                Set("WorldRotationQuaternion",world<0?null:quaternions[world]);Set("LocalRotationQuaternion",local<0?null:quaternions[local]);
                var sentinel=new Vector3(7,8,9);var oldInternal=new Quaternion(.5f,-.5f,.5f,-.5f);
                objectType.GetProperty("InternalScale",flags)!.SetValue(data,sentinel);
                objectType.GetProperty("InternalWorldRotation",flags)!.SetValue(data,oldInternal);
                objectType.GetProperty("InternalLocalRotation",flags)!.SetValue(data,oldInternal);
                var args=contextCtor.GetParameters().Select(t=>Activator.CreateInstance(t.ParameterType)!).ToArray();
                if(bound)((IDictionary)args[2])[slider]=data;
                patchType.GetField("_deserializedData",flags)!.SetValue(owner,contextCtor.Invoke(args));
                foreach(string name in new[]{"_movementEndReported","_headDidMovePastCutMarkReported","_tailDidMovePastCutMarkReported"})movementType.GetField(name,flags)!.SetValue(movement,true);
                var spawn=Activator.CreateInstance(spawnType)!;
                spawnType.GetField("headNoteOffset",flags)!.SetValue(spawn,new Vector3(.25f,1.5f,sizeIndex));
                spawnType.GetField("tailNoteOffset",flags)!.SetValue(spawn,new Vector3(-.5f,2,-sizeIndex));
                provider.Half=new[]{.125f,.5f,1f,2f,4f}[sizeIndex];provider.Reads=0;
                rotation=oldInternal;scale=sentinel;eulerReads=0;transformReads=rotationWrites=0;
                baseInit.Invoke(null,new[]{movement,slider,spawn});start.Invoke(null,new[]{movement});
                bool initialized=ReferenceEquals(movementType.GetField("_sliderData",flags)!.GetValue(movement),slider)
                    &&spawn.Equals(movementType.GetField("_sliderSpawnData",flags)!.GetValue(movement))
                    &&(float)movementType.GetField("_timeSinceHeadNoteJump",flags)!.GetValue(movement)! ==-provider.Half
                    &&Same((Quaternion)worldField.GetValue(movement)!,Q(initial))&&Same((Quaternion)rotation!,Q(initial))
                    &&provider.Reads==1&&eulerReads==1&&transformReads==1&&rotationWrites==1
                    &&new[]{"_movementEndReported","_headDidMovePastCutMarkReported","_tailDidMovePastCutMarkReported"}.All(name=>!(bool)movementType.GetField(name,flags)!.GetValue(movement)!);
                transformReads=rotationReads=rotationWrites=scaleWrites=0;
                compiled.Invoke(null,new object?[]{owner,controller,movement,null,slider});
                var expectedWorld=bound&&world>=0?quaternions[world]:initial;
                var expectedLocal=local>=0?quaternions[local]:quaternions[0];
                var expectedRotation=bound&&(world>=0||local>=0)?Q(expectedWorld)*Q(expectedLocal):Q(initial);
                bool scaled=major==3&&canonical;
                var expectedScale=bound?new Vector3(scaled&&sizeIndex==3?2:1,scaled&&sizeIndex==3?.5f:scaled&&sizeIndex==4?2:1,scaled&&sizeIndex==3?3:1):sentinel;
                bool pass=initialized&&Same((Quaternion)worldField.GetValue(movement)!,Q(expectedWorld))&&Same((Quaternion)rotation!,expectedRotation)
                    &&((Vector3)scale!).Equals(expectedScale)&&transformReads==(bound?1:0)&&scaleWrites==(bound?1:0)
                    &&rotationReads==(bound&&world<0&&local>=0?1:0)&&rotationWrites==(bound&&(world>=0||local>=0)?1:0)
                    &&((Vector3)objectType.GetProperty("InternalScale",flags)!.GetValue(data)!).Equals(expectedScale)
                    &&Same((Quaternion)objectType.GetProperty("InternalWorldRotation",flags)!.GetValue(data)!,Q(bound?expectedWorld:oldInternal))
                    &&Same((Quaternion)objectType.GetProperty("InternalLocalRotation",flags)!.GetValue(data)!,Q(bound?expectedLocal:oldInternal));
                cases++;if(!pass){failed++;if(failures.Count<12)failures.Add(new{major,bound,world,local,sizeIndex,scaleKey,initial=new[]{initial.x,initial.y,initial.z,initial.w},transformReads,rotationReads,rotationWrites,scaleWrites});}
            }
        }
        finally{rotation=null;scale=null;capture=null;}
        return new{cases,failed,failures,baseRotationSamples=baseRotations.Length,extensionSha256=hash,transformEdges=counts,menuAdmissionChanged=false,
            scope="Actual SliderMovement.Init/StartMovement and complete SliderInitNoodlifier.Postfix with real metadata/context. Base Euler replays pinned game captures; custom Quaternion consumer inputs explicit. Transform accessors redirected to host state. Reset flags, copied spawn/data, provider half jump, independent products, cached internal fields and defaults checked. Full SliderController.Init, custom Euler parsing, mirror and live Transform/pool/collider lifecycle not executed."};
    }
}
