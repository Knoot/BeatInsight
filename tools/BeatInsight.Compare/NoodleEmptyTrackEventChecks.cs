using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleEmptyTrackEventChecks
{
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Zenject.dll"));
        int failed=0;var results=new List<object>();
        foreach(string kind in new[]{"AnimateTrack","AssignPathAnimation","AssignTrackParent"})foreach(float beat in new[]{0f,135.25f})
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"c":0,"d":1}],"customData":{"customEvents":[]}}""");
            ((JArray)root["customData"]!["customEvents"]!).Add(new JObject{["b"]=beat,["t"]=kind,["d"]=new JObject()});
            var map=load(root,120);
            var captured=new Dictionary<string,object>();
            var evidence=JObject.FromObject(HeckMapChecks.Run(gameRoot,map,120,capture:(id,data)=>captured.Add(id,data)));
            var events=((IEnumerable)map.GetType().GetProperty("customEventDatas",flags)!.GetValue(map)!).Cast<object>().ToArray();
            var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
            bool parent=kind=="AssignTrackParent";
            var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
            var type=parent?noodle.GetType("NoodleExtensions.Animation.AssignTrackParent",true)!:heck.GetType("Heck.Animation.Events.CoroutineEvent",true)!;
            var owner=RuntimeHelpers.GetUninitializedObject(type);
            type.GetField("_deserializedData",flags)!.SetValue(owner,captured[parent?"NoodleExtensions":"Heck"]);
            var method=type.GetMethod(parent?"Callback":"StartEventCoroutine",flags)!;
            var compiled=parent?null:ControlledCoroutineScheduler.CompileDispatch(method);
            using var scheduler=new ControlledCoroutineScheduler();var previous=ControlledCoroutineScheduler.Current;
            ControlledCoroutineScheduler.Current=scheduler;
            try
            {
                foreach(var ev in events)
                    if(parent)method.Invoke(owner,new[]{ev});
                    else compiled!.Invoke(null,new[]{owner,ev,Enum.ToObject(method.GetParameters()[1].ParameterType,0)});
                scheduler.Tick();
            }
            finally{ControlledCoroutineScheduler.Current=previous;}
            bool pass=events.Length==1&&(int)evidence["structuralFailed"]! ==0
                &&evidence["bindings"]!.All(b=>(int)b["events"]! ==0)&&scheduler.Starts==0&&scheduler.Stops==0
                &&evidence["errors"] is JArray errors&&errors.Count==(parent?4:2)
                &&errors.Count(e=>e.ToString().StartsWith($"CustomJSONData.JsonNotDefinedException: [{(parent?"parentTrack":"track")}] required but was not defined.",StringComparison.Ordinal))==(parent?2:1)
                &&errors.Count(e=>e.ToString()==$"Could not parse custom data for custom event [{kind}] at [{beat}]")==(parent?2:1);
            if(!pass)failed++;
            results.Add(new{kind,beat,events=events.Length,starts=scheduler.Starts,stops=scheduler.Stops,pass,evidence});
        }
        return new{cases=results.Count,failed,results,menuAdmissionChanged=false,
            scope="Actual v3 saved loader, Heck/Noodle/Chroma manager deserialization and native dispatch with controlled scheduler. Only canonical events with exactly empty data; expected missing-track errors retained. No runtime scene or malformed nonempty event admission."};
    }
}
