using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Mono.Cecil;
using UnityEngine;

namespace BeatInsight.Compare;

// Full managed custom-event callback chain; no detours and no Unity coroutine scheduling.
static class NoodleV2PlayerCallbackChecks
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static MethodInfo? update;
    static int stackLoadAdapters;
    static readonly Dictionary<string,string> compilerHashes=new(StringComparer.Ordinal);
    static FieldInfo Field(Type type,string name)=>type.GetField(name,Flags)??(type.BaseType is {} parent?Field(parent,name):throw new MissingFieldException(type.FullName,name));
    static MethodInfo Compile(Type callbacks,Assembly custom)
    {
        if(update!=null)return update;
        var harmony=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony"));
        var utils=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("MonoMod.Utils"));
        foreach(var pin in new[]{(harmony,"9846EB9EDF64A5E2473342C75B8C5AB37293FB4C27418BC7A5B9A156AA0D7214"),(utils,"B712EC7781C5BFC9F8A1B65527A43478BCBD0F022A7ED2D2B1823923DC2C1DE8")})
            if(Comparison.HashFile(pin.Item1.Location)!=pin.Item2)throw new InvalidDataException("Reinspect changed callback copy generator");
        var original=callbacks.GetMethod("ManualUpdate",Flags)!;
        var patch=custom.GetType("CustomJSONData.HarmonyPatches.CustomEventValidator",true)!.GetMethod("Transpiler",Flags)!;
        var infoType=harmony.GetType("HarmonyLib.PatchInfo",true)!;var info=Activator.CreateInstance(infoType)!;
        infoType.GetMethod("AddTranspiler",Flags)!.Invoke(info,new object[]{patch,"beatinsight.controlled.callback",400,Array.Empty<string>(),Array.Empty<string>(),false});
        var dmdType=utils.GetType("MonoMod.Utils.DynamicMethodDefinition",true)!;
        using var dmd=(IDisposable)Activator.CreateInstance(dmdType,new object[]{original})!;
        var definition=(MethodDefinition)dmdType.GetProperty("Definition")!.GetValue(dmd)!;
        void Dump(string name)
        {
            var path=BeatInsight.Tooling.LocalArtifacts.PathFor("callback-compiler",name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var indices=definition.Body.Instructions.Select((i,n)=>(i,n)).ToDictionary(p=>p.i,p=>p.n);
            File.WriteAllLines(path,definition.Body.Instructions.Select((i,n)=>$"{n}: {i.OpCode} "+(i.Operand is Mono.Cecil.Cil.Instruction target?"->"+indices[target]:i.Operand))
                .Concat(definition.Body.ExceptionHandlers.Select(h=>$"EH {h.HandlerType}: try {indices[h.TryStart]}..{(h.TryEnd==null?indices.Count:indices[h.TryEnd])}; handler {indices[h.HandlerStart]}..{(h.HandlerEnd==null?indices.Count:indices[h.HandlerEnd])}")));
            compilerHashes[name]=Comparison.HashFile(path);
        }
        Dump("original.txt");
        var contextType=AssemblyLoadContext.Default.Assemblies.Select(a=>a.GetType("MonoMod.Cil.ILContext")).First(t=>t!=null)!;
        using var context=(IDisposable)Activator.CreateInstance(contextType,new object[]{definition})!;
        string? previous=Environment.GetEnvironmentVariable("MONOMOD_DMD_TYPE");
        var generator=utils.GetType("MonoMod.Utils.Cil.CecilILGenerator",true)!;
        var constructorCache=generator.GetField("c_LocalBuilder",Flags)!;var countCache=generator.GetField("c_LocalBuilder_params",Flags)!;
        var oldConstructor=(ConstructorInfo)constructorCache.GetValue(null)!;int oldCount=(int)countCache.GetValue(null)!;
        var localType=new DynamicMethod("CallbackLocalProbe",typeof(void),Type.EmptyTypes).GetILGenerator().DeclareLocal(typeof(int)).GetType();
        var runtimeConstructor=localType.GetConstructor(Flags,null,new[]{typeof(int),typeof(Type),typeof(MethodInfo),typeof(bool)},null)
            ??throw new InvalidDataException("Reinspect runtime LocalBuilder constructor");
        var setter=new DynamicMethod("ControlledLocalBuilderConstructor",typeof(void),new[]{typeof(ConstructorInfo)},typeof(NoodleV2PlayerCallbackChecks).Module,true);
        var il=setter.GetILGenerator();il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Stsfld,constructorCache);il.Emit(OpCodes.Ret);
        FieldInfo? harmonyConstructorCache=null,harmonyCountCache=null;ConstructorInfo? oldHarmonyConstructor=null;int oldHarmonyCount=0;DynamicMethod? harmonySetter=null;
        try
        {
            Environment.SetEnvironmentVariable("MONOMOD_DMD_TYPE","cecil");
            setter.Invoke(null,new object[]{runtimeConstructor});countCache.SetValue(null,4);
            var emitter=harmony.GetType("HarmonyLib.Internal.Util.EmitterExtensions",true)!;
            harmonyConstructorCache=emitter.GetField("c_LocalBuilder",Flags)!;harmonyCountCache=emitter.GetField("c_LocalBuilder_params",Flags)!;
            oldHarmonyConstructor=(ConstructorInfo)harmonyConstructorCache.GetValue(null)!;oldHarmonyCount=(int)harmonyCountCache.GetValue(null)!;
            harmonySetter=new DynamicMethod("ControlledHarmonyLocalBuilderConstructor",typeof(void),new[]{typeof(ConstructorInfo)},typeof(NoodleV2PlayerCallbackChecks).Module,true);
            var helperIl=harmonySetter.GetILGenerator();helperIl.Emit(OpCodes.Ldarg_0);helperIl.Emit(OpCodes.Stsfld,harmonyConstructorCache);helperIl.Emit(OpCodes.Ret);
            harmonySetter.Invoke(null,new object[]{runtimeConstructor});harmonyCountCache.SetValue(null,4);
            harmony.GetType("HarmonyLib.Public.Patching.HarmonyManipulator",true)!.GetMethods(Flags)
                .Single(m=>m.Name=="Manipulate"&&m.IsStatic&&m.GetParameters().Length==3).Invoke(null,new[]{original,info,context});
            Dump("patched.txt");
            // The pinned transpiler clones one trailing load as well as its
            // custom-type condition. CoreCLR rejects the unmatched stack value
            // on the ordinary-item fallthrough. The custom-event branch bypasses
            // this load; repair only this host copy, with exact structural guards.
            var instructions=definition.Body.Instructions;
            var extras=instructions.Where(i=>i.OpCode.Code==Mono.Cecil.Cil.Code.Ldloc_S&&i.Next?.OpCode.Code==Mono.Cecil.Cil.Code.Ldloc_S&&ReferenceEquals(i.Operand,i.Next.Operand)
                &&i.Previous?.OpCode.Code is Mono.Cecil.Cil.Code.Beq or Mono.Cecil.Cil.Code.Beq_S&&i.Previous.Previous?.OpCode.Code==Mono.Cecil.Cil.Code.Ldc_I4_2
                &&i.Next.Next?.Operand is MethodReference m&&m.DeclaringType.Name=="BeatmapDataItem"&&m.Name=="get_type").ToArray();
            if(extras.Length!=1)throw new InvalidDataException("Reinspect callback custom-type stack-load adapter");
            var extra=extras[0];
            var customBranch=extra.Previous;var ordinaryBranch=extra.Next.Next.Next?.Next;
            if(customBranch.Previous.Previous?.Operand is not MethodReference customGet||customGet.Name!="get_type"||customGet.DeclaringType.Name!="BeatmapDataItem"
                ||!ReferenceEquals(customBranch.Previous.Previous.Previous?.Operand,extra.Operand)
                ||extra.Next.Next.Next?.OpCode.Code!=Mono.Cecil.Cil.Code.Ldc_I4_1||ordinaryBranch==null||ordinaryBranch.OpCode.Code is not (Mono.Cecil.Cil.Code.Beq or Mono.Cecil.Cil.Code.Beq_S)
                ||!ReferenceEquals(customBranch.Operand,ordinaryBranch.Operand))throw new InvalidDataException("Callback adapter must preserve the custom-event dispatch target and input local");
            if(instructions.Any(i=>ReferenceEquals(i.Operand,extra)||i.Operand is Mono.Cecil.Cil.Instruction[] targets&&targets.Contains(extra))
                ||definition.Body.ExceptionHandlers.Any(h=>ReferenceEquals(h.TryStart,extra)||ReferenceEquals(h.TryEnd,extra)||ReferenceEquals(h.HandlerStart,extra)||ReferenceEquals(h.HandlerEnd,extra)))throw new InvalidDataException("Callback stack-load adapter intersects a branch/EH boundary");
            definition.Body.GetILProcessor().Remove(extra);stackLoadAdapters=1;Dump("host-copy.txt");
            var generated=(MethodInfo)dmdType.GetMethod("Generate",Type.EmptyTypes)!.Invoke(dmd,null)!;
            if(generated.GetMethodBody()?.ExceptionHandlingClauses.Count!=original.GetMethodBody()!.ExceptionHandlingClauses.Count
                ||generated.ReturnType!=typeof(void)||!generated.GetParameters().Select(p=>p.ParameterType).SequenceEqual(new[]{callbacks,typeof(float)}))
                throw new InvalidDataException("Callback host copy signature or exception regions changed");
            update=generated;return update;
        }
        finally
        {
            try
            {
                if(harmonySetter!=null)
                {
                    harmonySetter.Invoke(null,new object[]{oldHarmonyConstructor!});harmonyCountCache!.SetValue(null,oldHarmonyCount);
                    if(!ReferenceEquals(harmonyConstructorCache!.GetValue(null),oldHarmonyConstructor)||(int)harmonyCountCache.GetValue(null)! !=oldHarmonyCount)throw new InvalidDataException("Harmony callback compiler constructor caches not restored");
                }
            }
            finally
            {
                try
                {
                    setter.Invoke(null,new object[]{oldConstructor});countCache.SetValue(null,oldCount);
                    if(!ReferenceEquals(constructorCache.GetValue(null),oldConstructor)||(int)countCache.GetValue(null)! !=oldCount)throw new InvalidDataException("Callback compiler constructor caches not restored");
                }
                finally{Environment.SetEnvironmentVariable("MONOMOD_DMD_TYPE",previous);}
            }
        }
    }

    internal static object Run(BeatmapData map,object owner,object[] events,IReadOnlyDictionary<object,float[]> expectedFinal)
    {
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var custom=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="CustomJSONData");
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
        var type=main.GetType("BeatmapCallbacksController",true)!;var method=Compile(type,custom);
        var register=type.GetMethods(Flags).Single(m=>m.Name=="AddBeatmapCallback"&&m.IsGenericMethod&&m.GetParameters().Length==2&&m.GetParameters()[0].ParameterType==typeof(float)).MakeGenericMethod(events[0].GetType());
        var ownerCallbacks=owner.GetType().GetField("_beatmapCallbacksController",Flags)!;var previous=ownerCallbacks.GetValue(owner);
        var controllerType=heck.GetType("Heck.Event.CustomEventController",true)!;var ctor=controllerType.GetConstructors(Flags).Single();
        var handlers=(IList)Activator.CreateInstance(ctor.GetParameters()[2].ParameterType)!;handlers.Add(owner);
        string[] mapEvents={"beatmapEventDataWasInsertedEvent","beatmapEventDataWillBeRemovedEvent","beatmapEventDataWasRemovedEvent"};
        int Subscribers(string name)=>((Delegate?)Field(map.GetType(),name).GetValue(map))?.GetInvocationList().Length??0;
        var results=new List<object>();int cases=0,failed=0;
        void Check(string name,bool pass){cases++;if(!pass)failed++;results.Add(new{name,pass});}
        try
        {
            foreach(bool catchUp in new[]{false,true})
            {
                var baseline=mapEvents.Select(Subscribers).ToArray();
                var init=Activator.CreateInstance(type.GetNestedType("InitData",Flags)!,new object[]{map,0f,false})!;
                var callbacks=Activator.CreateInstance(type,new[]{init})!;object? controller=null,observerWrapper=null;
                try
                {
                    ownerCallbacks.SetValue(owner,callbacks);
                    foreach(var property in expectedFinal.Keys)property.GetType().GetProperty("Value",Flags)!.SetValue(property,new Vector3(-999,-999,-999));
                    controller=ctor.Invoke(new object?[]{null,callbacks,handlers});
                    var seen=new List<object>();Action<object> observe=seen.Add;var parameter=Expression.Parameter(events[0].GetType(),"item");
                    var observer=Expression.Lambda(register.GetParameters()[1].ParameterType,
                        Expression.Invoke(Expression.Constant(observe),Expression.Convert(parameter,typeof(object))),parameter).Compile();
                    observerWrapper=register.Invoke(callbacks,new object[]{0f,observer});
                    var times=events.Select(e=>(float)e.GetType().GetProperty("time")!.GetValue(e)!).Distinct().Order().ToArray();
                    method.Invoke(null,new object[]{callbacks,MathF.BitDecrement(times[0])});Check("before-first-custom-event",seen.Count==0);
                    foreach(float time in catchUp?new[]{times.Last()}:times)method.Invoke(null,new object[]{callbacks,time});
                    Check("native-custom-event-identity-source-order",seen.SequenceEqual(events,ReferenceEqualityComparer.Instance));
                    method.Invoke(null,new object[]{callbacks,times.Last()});method.Invoke(null,new object[]{callbacks,times.Last()+1});
                    Check("native-custom-events-not-repeated",seen.Count==events.Length);
                    foreach(var pair in expectedFinal)
                    {
                        var value=pair.Key.GetType().GetProperty("Value",Flags)!.GetValue(pair.Key);
                        Check("native-callback-chain-final-position",value is Vector3 v&&Math.Abs(v.x-pair.Value[0])<1e-5&&Math.Abs(v.y-pair.Value[1])<1e-5&&Math.Abs(v.z-pair.Value[2])<1e-5);
                    }
                    results.Add(new{catchUp,delivered=seen.Count});
                }
                finally
                {
                    try
                    {
                        if(observerWrapper!=null)type.GetMethod("RemoveBeatmapCallback",Flags)!.Invoke(callbacks,new[]{observerWrapper});
                        if(controller!=null)controllerType.GetMethod("Dispose",Flags)!.Invoke(controller,null);
                        var groups=(IDictionary)type.GetField("_callbacksInTimes",Flags)!.GetValue(callbacks)!;
                        Check("custom-controller-and-observer-unsubscribed",groups.Values.Cast<object>().All(g=>
                            ((IDictionary)Field(g.GetType(),"_callbacks").GetValue(g)!).Values.Cast<IEnumerable>().All(v=>!v.Cast<object>().Any())));
                    }
                    finally{type.GetMethod("Dispose",Flags)!.Invoke(callbacks,null);}
                    Check("native-callback-map-subscriptions-restored",mapEvents.Select(Subscribers).SequenceEqual(baseline));
                }
            }
        }
        finally{ownerCallbacks.SetValue(owner,previous);}
        return new{cases,failed,results,stackLoadAdapters,localBuilderConstructorAdapters=2,compilerCachesRestored=true,compilerHashes,
            scope="full copied BeatmapCallbacksController.ManualUpdate composed by installed HarmonyManipulator/CustomEventValidator and MonoMod Cecil backend, one unmatched ordinary-fallthrough load removed only from host copy (custom-event branch unchanged), temporary runtime LocalBuilder constructor caches restored; actual native constructors/wrappers, Heck CustomEventController and CoroutineEvent.Callback; exact/coarse host song times, source identities and Dispose checked; zero-duration position-only shells, no game DLL writes/detours, active old coroutines, Unity scheduling/cancellation or all-mod patch order"};
    }
}
