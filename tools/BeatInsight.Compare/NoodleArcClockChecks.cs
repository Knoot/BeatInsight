using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

public class ControlledArcMovementProxy:DispatchProxy
{
    public float Jump;
    protected override object? Invoke(MethodInfo? method,object?[]? args)=>method?.Name=="get_jumpDuration"?Jump:throw new InvalidDataException("Unexpected arc provider read: "+method?.Name);
}

// Run the original clock prefix until AnimationHelper receives its normalized
// time. Stop there: downstream Transform writes and arc geometry are not run.
static class NoodleArcClockChecks
{
    sealed class Captured:Exception {}
    static float normalized;
    static MethodInfo? evaluator;
    // Keep the entry type loadable before the game assembly resolver is wired.
    static object? sampledOffset;
    static bool completePose;
    static object? writtenPose;
    static int positionWrites;
    public static Transform? TransformRead(Component receiver)=>null;
    public static void PositionWrite(Transform? receiver,Vector3 value){positionWrites++;writtenPose=value;}
    public static void Capture(object? helper,object? animation,object? tracks,float time,
        ref Vector3? position,ref Quaternion? rotation,ref Vector3? scale,ref Quaternion? local,
        ref float? cutout,ref float? arrow,ref float? interactable)
    {
        normalized=time;
        if(evaluator!=null)
        {
            object?[] args={animation,tracks,time,null,null,null,null,null,null,null};
            evaluator.Invoke(helper,args);
            sampledOffset=(Vector3?)args[3];
            if(args.Skip(4).Any(v=>v!=null))throw new InvalidDataException("Arc fixture produced additional animation outputs");
            position=(Vector3?)args[3];
            if(completePose)return;
        }
        throw new Captured();
    }

    internal static object Run(string gameRoot,string? inventory=null,bool pose=false)
    {
        string hash=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        if(hash is not ("FE50124E33631EED7ECB78EA1A19BB7EA64CC12974B0298DAD991672C2ABDA95" or "27AEA38F44F70D3E0EC4A1893E958BCC2FE3F5E4C6247FE780B331CB4C1F8B89"))throw new InvalidDataException("Arc clock provider changed");
        GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[]}""",120,noodleExtensions:true);
        const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var main=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"));
        var type=noodle.GetType("NoodleExtensions.HarmonyPatches.Objects.SliderUpdateNoodlifier",true)!;
        var method=type.GetMethod("SliderUpdate",flags)!;
        int transforms=0,captures=0,positionSites=0;
        var compiled=InstalledTranspilerCompiler.Compile(method,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,(code,operand)=>
        {
            if(operand is not MethodInfo call)return(code,operand);
            if(call.DeclaringType==typeof(Component)&&call.Name=="get_transform")
            {transforms++;return(OpCodes.Call,typeof(NoodleArcClockChecks).GetMethod(nameof(TransformRead))!);}
            if(call.DeclaringType==typeof(Transform)&&call.Name=="set_localPosition")
            {positionSites++;return(OpCodes.Call,typeof(NoodleArcClockChecks).GetMethod(nameof(PositionWrite))!);}
            if(call.DeclaringType?.Name=="AnimationHelper"&&call.Name=="GetObjectOffset")
            {captures++;return(OpCodes.Call,typeof(NoodleArcClockChecks).GetMethod(nameof(Capture))!);}
            return(code,operand);
        }).Method;
        if(transforms!=1||captures!=1||positionSites!=2)throw new InvalidDataException("Arc clock capture edges changed");
        // Catch only our capture marker inside the generated method. Returning
        // normally lets reflection copy ref head/tail outputs back to the caller;
        // an exception escaping Invoke would lose those observable values.
        var probe=new DynamicMethod("CapturedArcClock",typeof(void),compiled.GetParameters().Select(p=>p.ParameterType).ToArray(),typeof(NoodleArcClockChecks).Module,true);
        var probeIl=probe.GetILGenerator();
        probeIl.BeginExceptionBlock();
        for(int i=0;i<compiled.GetParameters().Length;i++)probeIl.Emit(OpCodes.Ldarg,(short)i);
        probeIl.Emit(OpCodes.Call,compiled);
        probeIl.BeginCatchBlock(typeof(Captured));probeIl.Emit(OpCodes.Pop);
        probeIl.EndExceptionBlock();probeIl.Emit(OpCodes.Ret);
        var owner=RuntimeHelpers.GetUninitializedObject(type);
        var parsed=RuntimeHelpers.GetUninitializedObject(noodle.GetType("NoodleExtensions.NoodleSliderData",true)!);
        var objectType=noodle.GetType("NoodleExtensions.NoodleObjectData",true)!;
        var animation=RuntimeHelpers.GetUninitializedObject(noodle.GetType("NoodleExtensions.NoodleObjectData+AnimationObjectData",true)!);
        objectType.GetField("<AnimationObject>k__BackingField",flags)!.SetValue(parsed,animation);
        type.GetField("_noodleData",flags)!.SetValue(owner,parsed);
        var timeField=type.GetField("_audioTimeSource",flags)!;
        var clock=DispatchProxy.Create(timeField.FieldType,typeof(ControlledWallTimeProxy));
        timeField.SetValue(owner,clock);
        var movementType=main.GetType("SliderMovement",true)!;
        var controller=RuntimeHelpers.GetUninitializedObject(movementType);
        var providerField=movementType.GetField("_variableMovementDataProvider",flags)!;
        var provider=DispatchProxy.Create(providerField.FieldType,typeof(ControlledArcMovementProxy));
        providerField.SetValue(controller,provider);
        int cases=0,failed=0;float maxError=0;var failures=new List<object>();var headControls=new List<object>();
        foreach(float head in new[]{0f,1f,100f,1000f})foreach(float duration in new[]{0f,.01f,.5f,3f,12f,60f})
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[],"sliders":[{"b":0,"c":0,"d":1,"tb":0,"tc":1}]}""");
            root["sliders"]![0]!["b"]=head*2;root["sliders"]![0]!["tb"]=(head+duration)*2;
            var slider=OracleBridge.GetItems(GameLoader.Load(gameRoot,root.ToString(),120)).OfType<SliderData>().Single();
            movementType.GetField("_sliderData",flags)!.SetValue(controller,slider);
            foreach(float jump in new[]{.25f,.5f,1f,2f,4f,8f})
            foreach(float delta in new[]{-jump,-jump*.5f,0f,.1f,jump*.5f,duration,duration+jump})
            {
                ((ControlledArcMovementProxy)provider).Jump=jump;
                float song=slider.time+delta;((ControlledWallTimeProxy)clock).Time=song;normalized=float.NaN;
                object?[] args={owner,controller,0f,0f,0f,new Quaternion(0,0,0,1),Vector3.zero};
                probe.Invoke(null,args);
                float expected=Math.Max((song-(slider.time-jump*.5f))/(jump*.75f+slider.tailTime-slider.time),0);
                float error=Math.Abs(normalized-expected);maxError=Math.Max(maxError,error);cases++;
                float expectedSince=song-(slider.time-jump*.5f);
                float expectedTail=(song-(slider.tailTime-jump*.5f))/jump;
                bool pass=float.IsFinite(error)&&error<=1e-6f&&(float)args[2]! ==expectedSince
                    &&(float)args[3]! ==expectedSince/jump&&(float)args[4]! ==expectedTail;
                if(!pass){failed++;if(failures.Count<10)failures.Add(new{head,duration,jump,delta,expected,normalized,error,refs=args.Skip(2).Take(3).ToArray()});}
                if(head==1&&delta==0)headControls.Add(new{duration,jump,normalized});
            }
        }
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
        var trackType=heck.GetType("Heck.Animation.Track",true)!;
        var propertyType=heck.GetType("Heck.Animation.Property`1",true)!.MakeGenericType(typeof(float));
        var trackField=objectType.GetField("<Track>k__BackingField",flags)!;
        int timeOverrideCases=0,timeFallbackCases=0;float maxTimeOverrideError=0;
        foreach(float head in new[]{0f,1000f})foreach(float duration in new[]{0f,.5f,3f})foreach(float jump in new[]{.25f,2f,8f})
        foreach(float value in new[]{-1f,0f,.25f,.5f,1f,2f})foreach(int layout in Enumerable.Range(0,7))
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[],"sliders":[{"b":0,"c":0,"d":1,"tb":0,"tc":1}]}""");
            root["sliders"]![0]!["b"]=head*2;root["sliders"]![0]!["tb"]=(head+duration)*2;
            var slider=OracleBridge.GetItems(GameLoader.Load(gameRoot,root.ToString(),120)).OfType<SliderData>().Single();
            movementType.GetField("_sliderData",flags)!.SetValue(controller,slider);
            ((ControlledArcMovementProxy)provider).Jump=jump;
            var tracks=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(trackType))!;
            void Add(float? time,bool emptyProperty=false)
            {
                var track=Activator.CreateInstance(trackType,true)!;
                if(time.HasValue||emptyProperty)
                {
                    var property=Activator.CreateInstance(propertyType,true)!;
                    if(time.HasValue)propertyType.GetProperty("Value",flags)!.SetValue(property,time.Value);
                    ((IDictionary)trackType.GetField("_properties",flags)!.GetValue(track)!)["time"]=property;
                }
                tracks.Add(track);
            }
            switch(layout)
            {
                case 0:break;
                case 1:Add(value);break;
                case 2:Add(null);Add(value);break;
                case 3:Add(value);Add(value+.75f);break;
                case 4:Add(value+.75f);Add(value);break;
                case 5:Add(null,true);Add(value);break;
                case 6:Add(null);Add(null,true);break;
            }
            trackField.SetValue(parsed,tracks);
            float? selected=layout is 0 or 6?null:layout==4?value+.75f:value;
            foreach(float delta in new[]{-jump,0f,duration+jump})
            {
                float song=slider.time+delta;((ControlledWallTimeProxy)clock).Time=song;normalized=float.NaN;
                object?[] args={owner,controller,0f,0f,0f,new Quaternion(0,0,0,1),Vector3.zero};probe.Invoke(null,args);
                float total=jump*.75f+(slider.tailTime-slider.time),half=jump*.5f;
                float since=selected.HasValue?selected.Value*total:song-(slider.time-half);
                float tailSeconds=selected.HasValue?(since+(slider.time-half))-(slider.tailTime-half):song-(slider.tailTime-half);
                float expectedClock=Math.Max(selected??since/total,0);
                float error=Math.Abs(normalized-expectedClock);maxTimeOverrideError=Math.Max(maxTimeOverrideError,error);
                bool pass=float.IsFinite(error)&&error<=1e-6f&&(float)args[2]! ==since
                    &&(float)args[3]! ==since/jump&&(float)args[4]! ==tailSeconds/jump;
                timeOverrideCases++;if(!selected.HasValue)timeFallbackCases++;
                if(!pass){failed++;if(failures.Count<10)failures.Add(new{kind="track-time",head,duration,jump,value,layout,song,selected,expectedClock,normalized,since,tailSeconds,refs=args.Skip(2).Take(3).ToArray()});}
            }
        }
        trackField.SetValue(parsed,null);
        object? realMaps=null;int poseCases=0,poseFailed=0;var poseResults=new List<object>();
        if(inventory!=null)
        {
            var helperType=noodle.GetType("NoodleExtensions.Animation.AnimationHelper",true)!;
            evaluator=helperType.GetMethod("GetObjectOffset",flags)!;
            completePose=pose;
            try
            {
                realMaps=NoodleArcMapClockChecks.Run(gameRoot,inventory,(slider,parsedData,actualProvider,song,mirror)=>
                {
                    movementType.GetField("_sliderData",flags)!.SetValue(controller,slider);
                    providerField.SetValue(controller,actualProvider);
                    type.GetField("_noodleData",flags)!.SetValue(owner,parsedData);
                    type.GetField("_animationHelper",flags)!.SetValue(owner,Activator.CreateInstance(helperType,flags,null,new object[]{mirror},null));
                    ((ControlledWallTimeProxy)clock).Time=song;normalized=float.NaN;sampledOffset=null;writtenPose=null;positionWrites=0;
                    if(pose)
                    {
                        if(slider.rotation!=0)throw new InvalidDataException("Real arc pose fixture requires zero base world rotation");
                        var spawnField=movementType.GetField("_sliderSpawnData",flags)!;var spawn=Activator.CreateInstance(spawnField.FieldType)!;
                        spawnField.FieldType.GetField("headNoteOffset",flags)!.SetValue(spawn,new Vector3(0,0,.375f));spawnField.SetValue(controller,spawn);
                    }
                    object?[] args={owner,controller,0f,0f,0f,new Quaternion(0,0,0,1),Vector3.zero};probe.Invoke(null,args);
                    if(pose)
                    {
                        float jump=(float)actualProvider.GetType().GetProperty("jumpDuration",flags)!.GetValue(actualProvider)!;
                        var move=(Vector3)actualProvider.GetType().GetProperty("moveEndPosition",flags)!.GetValue(actualProvider)!;
                        var end=(Vector3)actualProvider.GetType().GetProperty("jumpEndPosition",flags)!.GetValue(actualProvider)!;
                        float head=(song-(slider.time-jump*.5f))/jump,a=move.z+.375f,b=end.z+.375f;
                        var offset=(Vector3?)sampledOffset;
                        var expected=offset.GetValueOrDefault()+new Vector3(0,0,a+(b-a)*head);
                        bool pass=offset.HasValue&&positionWrites==1&&writtenPose is Vector3 actual
                            &&Math.Abs(actual.x-expected.x)<1e-5&&Math.Abs(actual.y-expected.y)<1e-5&&Math.Abs(actual.z-expected.z)<1e-5;
                        poseCases++;if(!pass)poseFailed++;
                        poseResults.Add(new{song,slider.time,slider.tailTime,jump,mirror,clock=normalized,head,
                            actual=writtenPose is Vector3 value?new[]{value.x,value.y,value.z}:null,expected=new[]{expected.x,expected.y,expected.z},positionWrites,pass});
                    }
                    return(normalized,(Vector3?)sampledOffset);
                });
                failed+=JObject.FromObject(realMaps)["failed"]!.Value<int>();
            }
            finally{evaluator=null;sampledOffset=null;completePose=false;writtenPose=null;}
        }
        failed+=poseFailed;
        return new{cases,timeOverrideCases,timeFallbackCases,failed,maxError,maxTimeOverrideError,headControls,failures,realMaps,
            realPose=pose?new{cases=poseCases,failed=poseFailed,results=poseResults,scope="Complete original SliderUpdate plus actual AnimationHelper, actual initialized shared provider and explicit zero-world-rotation host frame/head offset; Transform getter/position setters replaced. Independent offset+Z composition controls only; no Unity scene, mesh, collision or physical admission."}:null,
            extensionSha256=hash,transforms,captures,positionSites,menuAdmissionChanged=false,
            scope="Actual SliderUpdate clock/ref head-tail outputs with controlled song/jump providers and ordered Track time properties. Default captures before pose writes; optional real pose completes the position-only body into host state. No event dispatch, mesh/collision or scene lifecycle proof."};
    }
}
