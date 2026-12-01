using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;
using UnityEngine;

namespace BeatInsight.Compare;

public class ControlledWallTimeProxy:DispatchProxy
{
    public float Time;
    protected override object? Invoke(MethodInfo? method,object?[]? args)=>method?.Name=="get_songTime"?Time:throw new NotSupportedException("Unexpected wall clock access");
}
public class ControlledWallMovementProxy:DispatchProxy
{
    protected override object? Invoke(MethodInfo? method,object?[]? args)=>method?.Name switch
    {
        "get_moveDuration"=>.5f,"get_jumpDuration"=>2f,"get_halfJumpDuration"=>1f,
        _=>throw new NotSupportedException("Unexpected wall movement access: "+method?.Name)
    };
}

// Full native update prefix and position arithmetic, with explicit host edges.
sealed class NoodleWallMotionChecks
{
    const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    readonly object owner,controller,provider,clock,spawnManager;
    readonly Type helperType,spawnType,controllerType;
    readonly MethodInfo position,definite,adjust,length,spawn;
    readonly DynamicMethod prefix;
    readonly PropertyInfo startProperty;
    readonly Dictionary<object,ObstacleData> sources=new(ReferenceEqualityComparer.Instance);
    int prefixSamples,positionSamples,positiveControls,lengthControls,nonzeroOffsetChecks,failed;
    static FieldInfo Field(Type type,string name)
    {
        for(Type? t=type;t!=null;t=t.BaseType)if(t.GetField(name,flags|BindingFlags.DeclaredOnly) is FieldInfo field)return field;
        throw new MissingFieldException(type.FullName,name);
    }
    void Set(string name,object value)=>Field(controllerType,name).SetValue(controller,value);
    public static Transform? TransformRead(Component receiver)=>null;
    public static void RotationWrite(Transform receiver,Quaternion value)=>throw new InvalidDataException("Wall motion scope reached rotation write");
    public static void ScaleWrite(Transform receiver,Vector3 value)=>throw new InvalidDataException("Wall motion scope reached scale write");
    public static void Visibility(object receiver,bool hidden){if(hidden)throw new InvalidDataException("Unexpected wall hide request");}

    internal NoodleWallMotionChecks(object data)
    {
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        if(Comparison.HashFile(main.Location)!="A276C8A50ACFAD69A3DD3A82CDE08571C3262344702B9B014C89756771B4495E")throw new InvalidDataException("Wall position assembly changed");
        using(var module=ModuleDefinition.ReadModule(main.Location))
        {
            var body=module.Types.Single(t=>t.Name=="ObstacleController").Methods.Single(m=>m.Name=="GetPosForTime").Body.Instructions;
            var componentWrites=body.Where(i=>i.OpCode.Code==Code.Stfld).ToArray();
            if(componentWrites.Length!=1||componentWrites[0].Operand is not FieldReference field||field.DeclaringType.FullName!="UnityEngine.Vector3"||field.Name!="z"
                ||body.Count(i=>i.OpCode.Code==Code.Stind_R4)!=1||body.Any(i=>i.OpCode.Code==Code.Stobj))throw new InvalidDataException("Wall component writes changed");
            var calls=body.Where(i=>i.Operand is MethodReference).Select(i=>(MethodReference)i.Operand).ToArray();
            if(calls.Count(m=>m.DeclaringType.FullName=="UnityEngine.Vector3"&&m.Name=="LerpUnclamped")!=1
                ||calls.Count(m=>m.DeclaringType.FullName=="UnityEngine.Mathf"&&m.Name=="LerpUnclamped")!=2
                ||calls.Any(m=>!(m.DeclaringType.FullName=="IVariableMovementDataProvider"&&m.Name is "get_moveDuration" or "get_jumpDuration"
                    ||m.Name=="LerpUnclamped"&&m.DeclaringType.FullName is "UnityEngine.Vector3" or "UnityEngine.Mathf")))throw new InvalidDataException("Wall position arithmetic changed");
        }
        var rolled=new Quaternion(0,0,.70710677f,.70710677f)*new Vector3(1,.25f,0);
        if(Math.Abs(rolled.y-.25f)<.1f)throw new InvalidDataException("Nonidentity world-frame control lost sensitivity");
        var type=noodle.GetType("NoodleExtensions.HarmonyPatches.Objects.ObstacleUpdateNoodlifier",true)!;
        owner=RuntimeHelpers.GetUninitializedObject(type);
        type.GetField("_deserializedData",flags)!.SetValue(owner,data);
        helperType=noodle.GetType("NoodleExtensions.Animation.AnimationHelper",true)!;
        clock=DispatchProxy.Create(type.GetField("_audioTimeSource",flags)!.FieldType,typeof(ControlledWallTimeProxy));
        type.GetField("_audioTimeSource",flags)!.SetValue(owner,clock);
        controllerType=main.GetType("ObstacleController",true)!;
        controller=RuntimeHelpers.GetUninitializedObject(controllerType);
        provider=DispatchProxy.Create(Field(controllerType,"_variableMovementDataProvider").FieldType,typeof(ControlledWallMovementProxy));
        Set("_variableMovementDataProvider",provider);
        position=controllerType.GetMethod("GetPosForTime",flags)!;
        definite=type.GetMethod("DefinitePosForTime",flags)!;adjust=type.GetMethod("ObstacleTimeAdjust",flags)!;length=type.GetMethod("UseCustomLength",flags)!;
        startProperty=noodle.GetType("NoodleExtensions.NoodleObjectData",true)!.GetProperty("InternalStartPos",flags)!;
        var objects=(IDictionary)data.GetType().GetProperty("ObjectCustomDatas",flags)!.GetValue(data)!;
        foreach(DictionaryEntry entry in objects)if(entry.Key is ObstacleData wall)sources.Add(entry.Value!,wall);
        var managerType=noodle.GetType("NoodleExtensions.Managers.SpawnDataManager",true)!;
        spawnManager=RuntimeHelpers.GetUninitializedObject(managerType);
        var movementType=main.GetType("BeatmapObjectSpawnMovementData",true)!;
        var movement=RuntimeHelpers.GetUninitializedObject(movementType);
        movementType.GetField("_noteLinesCount",flags)!.SetValue(movement,4);
        movementType.GetField("_rightVec",flags)!.SetValue(movement,new Vector3(1,0,0));
        movementType.GetField("_jumpOffsetYProvider",flags)!.SetValue(movement,RuntimeHelpers.GetUninitializedObject(main.GetType("PlayerHeightToJumpOffsetYProvider",true)!));
        managerType.GetField("_movementData",flags)!.SetValue(spawnManager,movement);managerType.GetField("_deserializedData",flags)!.SetValue(spawnManager,data);
        spawn=managerType.GetMethod("GetObstacleSpawnData",flags)!;spawnType=spawn.GetParameters()[1].ParameterType.GetElementType()!;
        int reads=0,writes=0,visibility=0;
        prefix=InstalledTranspilerCompiler.Compile(type.GetMethod("Prefix",flags)!,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,(code,operand)=>
        {
            if(operand is not MethodInfo call)return(code,operand);
            string? target=null;
            if(call.DeclaringType==typeof(Component)&&call.Name=="get_transform"){reads++;target=nameof(TransformRead);}
            if(call.DeclaringType==typeof(Transform))
            {
                writes++;target=call.Name switch {"set_localRotation"=>nameof(RotationWrite),"set_localScale"=>nameof(ScaleWrite),_=>throw new InvalidDataException("Unknown wall Transform edge")};
            }
            if(call.DeclaringType==controllerType&&call.Name=="Hide"){visibility++;target=nameof(Visibility);}
            return target==null?(code,operand):(System.Reflection.Emit.OpCodes.Call,typeof(NoodleWallMotionChecks).GetMethod(target)!);
        }).Method;
        if(reads!=1||writes!=2||visibility!=1)throw new InvalidDataException("Wall prefix host edges changed");
    }
    internal void Check(object parsed,bool left,float songTime,Vector3 trackOffset)
    {
        var wall=sources[parsed];
        owner.GetType().GetField("_animationHelper",flags)!.SetValue(owner,Activator.CreateInstance(helperType,flags,null,new object[]{left},null));
        ((ControlledWallTimeProxy)clock).Time=songTime;
        object?[] spawnArgs={wall,Activator.CreateInstance(spawnType)};
        if((bool)spawn.Invoke(spawnManager,spawnArgs)!)throw new InvalidDataException("Custom wall spawn fallback");
        var initial=spawnArgs[1]!;var offsetField=spawnType.GetField("moveOffset",flags)!;
        var initialOffset=(Vector3)offsetField.GetValue(initial)!;
        var savedStart=startProperty.GetValue(parsed);
        try
        {
            startProperty.SetValue(parsed,initialOffset);
            Set("_obstacleData",wall);
            object?[] args={owner,controller,wall,wall.time-1.5f,provider,initial,Quaternion.identity,new Bounds(Vector3.zero,Vector3.one)};
            prefix.Invoke(null,args);prefixSamples++;
            var moved=(Vector3)offsetField.GetValue(args[5])!;
            if(!moved.Equals(initialOffset+trackOffset)||moved.y!=initialOffset.y||moved.z!=initialOffset.z)failed++;
            if(trackOffset.x!=0)nonzeroOffsetChecks++;
            var world=(Quaternion)args[6]!;if(world.x!=0||world.y!=0||world.z!=0||world.w!=1)failed++;
            Set("_startPos",moved+new Vector3(0,0,10));Set("_midPos",moved);Set("_endPos",moved+new Vector3(0,0,-10));
            // Native ManualUpdate adds the fixed avoided-mark delay after the
            // move + half-jump + obstacle-duration sum.
            float mark=1.5f+wall.duration+.15f,finish=2.5f+wall.duration;
            Set("_passedAvoidedMarkTime",mark);Set("_finishMovementTime",finish);Set("_endDistanceOffset",5f);
            object?[] lengthArgs={wall,-1f};length.Invoke(owner,lengthArgs);lengthControls++;
            float? customLength=(float?)parsed.GetType().GetProperty("Length",flags)!.GetValue(parsed);
            if(!customLength.HasValue||(float)lengthArgs[1]! !=customLength.Value*.6f)failed++;
            foreach(float time in new[]{-.1f,0f,.4999f,.5f,1.5f,mark-.0001f,mark,mark+.0001f,finish-.0001f,finish,finish+.0001f})
            {
                if((float)adjust.Invoke(owner,new object[]{time,wall,provider,finish})! !=time)failed++;
                object?[] definiteArgs={new Vector3(99,101,103),wall,moved+new Vector3(0,0,10),moved,provider,time};
                if(!(bool)definite.Invoke(owner,definiteArgs)!||!((Vector3)definiteArgs[0]!).Equals(new Vector3(99,101,103)))failed++;
                foreach(bool avoided in new[]{false,true})
                {
                    Set("_passedAvoidedMarkReported",avoided);
                    var actual=(Vector3)position.Invoke(controller,new object[]{time})!;positionSamples++;
                    if(!float.IsFinite(actual.x)||!float.IsFinite(actual.z)||actual.y!=initialOffset.y||(world*actual).y!=initialOffset.y)failed++;
                }
            }
            Set("_midPos",moved+new Vector3(0,1,0));
            if(((Vector3)position.Invoke(controller,new object[]{.25f})!).y==initialOffset.y)failed++;
            positiveControls++;
        }
        finally{startProperty.SetValue(parsed,savedStart);}
    }
    internal object Report()=>new{prefixSamples,positionSamples,positiveControls,lengthControls,nonzeroOffsetChecks,failed,nonidentityWorldControls=1,
        positionAudit="Pinned native GetPosForTime: one start/mid vector lerp; later scalar lerps and component writes affect Z only. Equal input Y is invariant for finite bounded clocks; world identity remains a separate premise",
        scope="Actual native update prefix, DefinitePosForTime, ObstacleTimeAdjust, UseCustomLength and GetPosForTime on controlled movement/controller state. Native spawn supplies InternalStartPos; setter input restored. One Transform getter and visibility edge adapted; rotation/scale setters throw. Constant vertical movement plane and identity world frame are explicit premises. No ManualUpdate events, real Transform, collider or scene lifecycle execution"};
}
