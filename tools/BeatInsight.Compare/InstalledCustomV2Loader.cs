using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

// CLI-only execution of installed custom v2 converters and row processors.
// No Unity objects, file rewriting or simulation of Transform callbacks.
static class InstalledCustomV2Loader
{
    const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    internal static Func<JObject,float,BeatmapData> Create(string gameRoot,bool noodleRows=true)
    {
        var custom=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="CustomJSONData");
        var game=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="DataModels");
        var loader=game.GetType("BeatmapDataLoaderVersion2_6_0AndEarlier.BeatmapDataLoader",true)!;
        var converters=custom.GetType("CustomJSONData.HarmonyPatches.ConvertersCustomify",true)!;
        var patchType=custom.GetType("CustomJSONData.HarmonyPatches.BeatmapDataLoaderV2_6_0AndEarlierCustomify",true)!;
        var replacements=new Dictionary<MethodInfo,DynamicMethod>();
        foreach(string name in new[]{"ColorNote","Slider","Waypoint","BasicEvent"})
        {
            var original=loader.GetNestedType(name+"Converter",flags)!.GetMethod("Convert",flags)!;
            replacements[original]=InstalledTranspilerCompiler.Compile(original,
                converters.GetMethod(name+"ConvertV2_6_0AndEarlier",flags)!).Method;
        }
        var obstacle=loader.GetNestedType("ObstacleConverter",flags)!.GetMethod("Convert",flags)!;
        var obstaclePrefix=converters.GetMethod("ObstacleConvertV2_6_0AndEarlier",flags)!;
        var obstacleWrapper=new DynamicMethod("InstalledV2ObstaclePrefix",obstacle.ReturnType,
            new[]{obstacle.DeclaringType!,obstacle.GetParameters()[0].ParameterType},typeof(InstalledCustomV2Loader).Module,true);
        var il=obstacleWrapper.GetILGenerator();var result=il.DeclareLocal(obstacle.ReturnType);var fallback=il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Ldarg_1);il.Emit(OpCodes.Ldloca,result);il.Emit(OpCodes.Call,obstaclePrefix);
        il.Emit(OpCodes.Brtrue,fallback);il.Emit(OpCodes.Ldloc,result);il.Emit(OpCodes.Ret);il.MarkLabel(fallback);
        il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Ldarg_1);il.Emit(OpCodes.Call,obstacle);il.Emit(OpCodes.Ret);
        replacements[obstacle]=obstacleWrapper;

        var preConvert=loader.GetMethod("ConvertBeatmapSaveDataPreV2_5_0Inline",flags)!;
        var preWrapper=new DynamicMethod("InstalledV2PreConversion",typeof(void),new[]{preConvert.GetParameters()[0].ParameterType},typeof(InstalledCustomV2Loader).Module,true);
        il=preWrapper.GetILGenerator();var done=il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Call,patchType.GetMethod("CustomConvertPreV2_5_0",flags)!);
        il.Emit(OpCodes.Brfalse,done);il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Call,preConvert);il.MarkLabel(done);il.Emit(OpCodes.Ret);

        var factory=patchType.GetMethod("CreateCustomBeatmapData",flags)!;
        var factoryWrapper=new DynamicMethod("InstalledV2CustomRows",factory.ReturnType,factory.GetParameters().Select(p=>p.ParameterType).ToArray(),typeof(InstalledCustomV2Loader).Module,true);
        il=factoryWrapper.GetILGenerator();var map=il.DeclareLocal(typeof(BeatmapData));
        il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Ldarg_1);il.Emit(OpCodes.Call,factory);il.Emit(OpCodes.Stloc,map);
        il.Emit(OpCodes.Ldloc,map);il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Call,typeof(NoodleRowBridge).GetMethod(nameof(NoodleRowBridge.Install))!);
        il.Emit(OpCodes.Ldloc,map);il.Emit(OpCodes.Ret);

        var originalLoad=loader.GetMethod("GetBeatmapDataFromSaveData",flags)!;
        int forwarded=0,preSites=0,factorySites=0,defaultSites=0;
        var compiled=InstalledTranspilerCompiler.Compile(originalLoad,patchType.GetMethod("Customify",flags)!,
            (code,operand)=>
            {
                if(operand is MethodInfo method&&replacements.TryGetValue(method,out var replacement))
                {forwarded++;return(OpCodes.Call,replacement);}
                if(Equals(operand,preConvert)){preSites++;return(OpCodes.Call,preWrapper);}
                if(Equals(operand,factory)){factorySites++;return(OpCodes.Call,factoryWrapper);}
                if(operand is MethodInfo defaults&&defaults.Name=="InsertDefaultEvents"&&defaults.DeclaringType?.Name=="DefaultEnvironmentEventsFactory")
                {defaultSites++;return(OpCodes.Call,typeof(NoodleCustomLoaderChecks).GetMethod(nameof(NoodleCustomLoaderChecks.CustomDefaultEvents))!);}
                return(code,operand);
            },exceptionBlocks:true);
        if(forwarded!=5||preSites!=2||factorySites!=1||defaultSites!=1)throw new InvalidDataException("Installed v2 custom loader call sites changed");
        return(root,bpm)=>
        {
            var saved=noodleRows?NoodleNativeData.Deserialize(gameRoot,root,"2"):
                custom.GetType("CustomJSONData.CustomBeatmap.Version2_6_0AndEarlierCustomBeatmapSaveData",true)!
                    .GetMethod("Deserialize",flags)!.Invoke(null,new object[]{root.ToString()})!;
            var args=originalLoad.GetParameters().Select(p=>p.ParameterType.IsValueType?Activator.CreateInstance(p.ParameterType):null).ToArray();
            var parameters=originalLoad.GetParameters();
            for(int i=0;i<args.Length;i++)
            {
                if(parameters[i].ParameterType.Name=="BeatmapSaveData")args[i]=saved;
                if(parameters[i].ParameterType==typeof(float))args[i]=bpm;
                if(parameters[i].ParameterType.Name=="EnvironmentKeywords")args[i]=Activator.CreateInstance(parameters[i].ParameterType,new object?[]{null});
            }
            bool previous=NoodleRowBridge.Enabled;NoodleRowBridge.Enabled=noodleRows;
            try{return(BeatmapData)compiled.Method.Invoke(null,args)!;}
            finally{NoodleRowBridge.Enabled=previous;}
        };
    }
}
