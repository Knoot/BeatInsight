using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

// Whole saved wall collection, controlled base shape, genuine flag consumers.
// Transform/animation geometry is deliberately outside this zero-collision proof.
sealed class NativeWallInteractionProbe
{
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    readonly string gameRoot;
    readonly Type metadataType;
    readonly ConstructorInfo obstacleCtor,parsedCtor;
    readonly object controller,manager;
    readonly IDictionary objects;
    readonly FieldInfo boundsField,obstacleField;
    readonly MethodInfo ignored;
    readonly NoodleWallInteractionChecks.SelectWall select;
    internal NativeWallInteractionProbe(string gameRoot)
    {
        this.gameRoot=gameRoot;
        if(Comparison.HashFile(Path.Combine(gameRoot,"Plugins/Heck.dll")) is not ("9E5163F09E122713543FB69F89799D1121FB712820E6B4350F7A30C5D790793C" or "B34D376D364D0F94ED4B53147C9DEDE1E4A9FE77880EA76B2EB0BA72B2A91DE4"))throw new InvalidDataException("Reinspect changed wall data resolver");
        GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[]}""",120,noodleExtensions:true);
        var custom=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("CustomJSONData"));
        var noodle=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("NoodleExtensions"));
        var heck=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Heck"));
        var main=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Main"));
        metadataType=custom.GetType("CustomJSONData.CustomBeatmap.CustomData",true)!;
        obstacleCtor=custom.GetType("CustomJSONData.CustomBeatmap.CustomObstacleData",true)!.GetConstructors().Single();
        parsedCtor=noodle.GetType("NoodleExtensions.NoodleObstacleData",true)!.GetConstructors(flags).Single();
        var controllerType=main.GetType("ObstacleController",true)!;
        controller=RuntimeHelpers.GetUninitializedObject(controllerType);
        boundsField=controllerType.GetField("_bounds",flags)!;obstacleField=controllerType.GetField("_obstacleData",flags)!;
        var dataType=heck.GetType("Heck.Deserialize.DeserializedData",true)!;
        var dataCtor=dataType.GetConstructors(flags).Single();
        var dictionaries=dataCtor.GetParameters().Select(p=>Activator.CreateInstance(p.ParameterType)).ToArray();
        var data=dataCtor.Invoke(dictionaries);
        objects=(IDictionary)dataType.GetProperty("ObjectCustomDatas",flags)!.GetValue(data)!;
        var managerType=noodle.GetType("NoodleExtensions.Managers.FakePatchesManager",true)!;
        // Do not run its delegate-registration constructor or patch game methods.
        manager=RuntimeHelpers.GetUninitializedObject(managerType);
        managerType.GetField("_deserializedData",flags)!.SetValue(manager,data);
        ignored=managerType.GetMethod("BoundsNullCheck",flags)!;
        select=NoodleWallInteractionChecks.CreateSelector(gameRoot);
        using var module=Mono.Cecil.ModuleDefinition.ReadModule(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        IEnumerable<Mono.Cecil.TypeDefinition> All(Mono.Cecil.TypeDefinition type)=>new[]{type}.Concat(type.NestedTypes.SelectMany(All));
        var callers=module.Types.SelectMany(All).SelectMany(t=>t.Methods).Where(m=>m.HasBody&&m.Body.Instructions.Any(i=>
            i.Operand is Mono.Cecil.MethodReference target&&target.DeclaringType.Name=="ManagedActiveObstacleTracker"&&target.Name=="AddActive")).ToArray();
        if(callers.Length!=1||callers[0].DeclaringType.Name!="ObstacleInitNoodlifier"||callers[0].Name!="Postfix")
            throw new InvalidDataException("Active wall registration can now occur outside the validated init gate");
        var objectData=module.Types.Single(t=>t.Name=="NoodleObjectData");
        foreach(string property in new[]{"Fake","Uninteractable"})
            if(objectData.Properties.Single(p=>p.Name==property).SetMethod!=null
                ||!objectData.Fields.Single(f=>f.Name=="<"+property+">k__BackingField").IsInitOnly)
                throw new InvalidDataException("Wall exclusion flags are no longer immutable");

    }
    internal (int Total,int Fake,int NonInteractive,int Damaging) Classify(JObject root,int major)
    {
        var saved=NoodleNativeData.Deserialize(gameRoot,root,major.ToString());
        var collection=saved.GetType().GetProperty("obstacles")?.GetValue(saved)??saved.GetType().GetField("obstacles")?.GetValue(saved)
            ??throw new InvalidDataException("Native obstacle collection changed");
        int total=0,fakes=0,nonInteractive=0,damaging=0;
        foreach(var item in (IEnumerable)collection)
        {
            var original=(IDictionary)item!.GetType().GetProperty("customData")!.GetValue(item)!;
            var metadata=(IDictionary)Activator.CreateInstance(metadataType)!;
            foreach(string key in major==2?new[]{"_fake","_interactable"}:new[]{"NE_fake","uninteractable"})
                if(original.Contains(key))metadata[key]=original[key];
            var obstacle=obstacleCtor.Invoke(new object[]{1f,2f,4f,0,0,Enum.ToObject(obstacleCtor.GetParameters()[5].ParameterType,2),1f,4,3,metadata,new Version(major,0)});
            var parameters=parsedCtor.GetParameters();
            var parsed=parsedCtor.Invoke(new object[]{obstacle,metadata,120f,Activator.CreateInstance(parameters[3].ParameterType)!,Activator.CreateInstance(parameters[4].ParameterType)!,major==2,false});
            var bounds=new Bounds(Vector3.zero,new Vector3(4,3,10));
            bool active=select(parsed,ref bounds);
            objects.Clear();objects.Add(obstacle,parsed);
            obstacleField.SetValue(controller,obstacle);boundsField.SetValue(controller,bounds);
            bool skip=(bool)ignored.Invoke(manager,new[]{controller})!;
            bool fake=(bool?)parsed.GetType().GetProperty("Fake",flags)!.GetValue(parsed)==true;
            total++;if(fake)fakes++;if(!active)nonInteractive++;if(!skip)damaging++;
        }
        objects.Clear();
        return(total,fakes,nonInteractive,damaging);
    }
}
