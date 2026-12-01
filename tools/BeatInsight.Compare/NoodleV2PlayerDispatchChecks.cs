using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

// Explicit host callback order, not Unity scheduling. Only zero-duration position writes.
static class NoodleV2PlayerDispatchChecks
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static string[] Names(JToken? value)=>value is JArray a?a.Select(n=>(string)n!).ToArray():value?.Type==JTokenType.String?new[]{(string)value!}:Array.Empty<string>();
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,JObject root,float bpm)
    {
        var source=(JArray)root["_customData"]!["_customEvents"]!;
        var actors=source.Where(e=>(string?)e["_type"]=="AssignPlayerToTrack").SelectMany(e=>Names(e["_data"]?["_track"])).ToHashSet(StringComparer.Ordinal);
        var selected=source.Select((e,index)=>new{Event=e,Index=index}).Where(e=>(string?)e.Event["_type"]=="AnimateTrack"
            &&((float?)e.Event["_data"]?["_duration"]??0)==0&&e.Event["_data"]?["_position"]!=null&&Names(e.Event["_data"]?["_track"]).Any(actors.Contains))
            .OrderBy(e=>(float)e.Event["_time"]!).ToArray();
        if(selected.Length==0)return new{cases=0,failed=0,events=0,scope="No zero-duration player position events in this input"};
        var shell=JObject.Parse("""{"_version":"2.6.0","_notes":[],"_obstacles":[],"_events":[],"_customData":{"_customEvents":[]}}""");
        shell["_version"]=root["_version"]!.DeepClone();
        if(root["_customData"]?["_pointDefinitions"] is {} definitions)shell["_customData"]!["_pointDefinitions"]=definitions.DeepClone();
        foreach(string track in selected.SelectMany(e=>Names(e.Event["_data"]?["_track"])).Distinct(StringComparer.Ordinal))
            ((JArray)shell["_notes"]!).Add(new JObject{["_time"]=1,["_lineIndex"]=0,["_lineLayer"]=0,["_type"]=0,["_cutDirection"]=1,["_customData"]=new JObject{["_track"]=track}});
        foreach(var input in selected)
        {
            var data=new JObject();foreach(string key in new[]{"_track","_duration","_position","_easing","repeat"})if(input.Event["_data"]?[key] is {} value)data[key]=value.DeepClone();
            ((JArray)shell["_customData"]!["_customEvents"]!).Add(new JObject{["_time"]=input.Event["_time"]!.DeepClone(),["_type"]="AnimateTrack",["_data"]=data});
        }
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Zenject.dll"));
        var map=load(shell,bpm);object? parsedData=null;IDictionary? tracks=null;
        var binding=JObject.FromObject(HeckMapChecks.Run(gameRoot,map,bpm,capture:(id,data)=>{if(id=="Heck")parsedData=data;},captureTracks:t=>tracks=t));
        if((int)binding["failed"]! !=0||parsedData==null||tracks==null)throw new InvalidDataException("Zero-duration v2 position shell failed native registration: "+binding["errors"]);
        var registered=(IDictionary)parsedData.GetType().GetProperty("CustomEventCustomDatas",Flags)!.GetValue(parsedData)!;
        var events=((IEnumerable)map.GetType().GetProperty("customEventDatas")!.GetValue(map)!).Cast<object>().ToArray();
        if(events.Length!=selected.Length||registered.Count!=selected.Length)throw new InvalidDataException("Zero-duration event count changed");
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
        var main=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"));
        var ownerType=heck.GetType("Heck.Animation.Events.CoroutineEvent",true)!;var owner=RuntimeHelpers.GetUninitializedObject(ownerType);
        var callbacksType=main.GetType("BeatmapCallbacksController",true)!;var callbacks=RuntimeHelpers.GetUninitializedObject(callbacksType);
        var songTime=callbacksType.GetField("_songTime",Flags)!;ownerType.GetField("_beatmapCallbacksController",Flags)!.SetValue(owner,callbacks);
        var proxy=DispatchProxy.Create(ownerType.GetField("_bpmController",Flags)!.FieldType,typeof(ControlledBpmProxy));((ControlledBpmProxy)proxy).Bpm=bpm;
        ownerType.GetField("_bpmController",Flags)!.SetValue(owner,proxy);ownerType.GetField("_deserializedData",Flags)!.SetValue(owner,parsedData);
        var dispatch=ownerType.GetMethod("StartEventCoroutine",Flags)!;var results=new List<object>();int cases=0,failed=0;
        var expectedFinal=new Dictionary<object,float[]>(ReferenceEqualityComparer.Instance);
        foreach(bool reverseEqualTime in new[]{false,true})
        {
            var ordered=Enumerable.Range(0,events.Length).GroupBy(i=>(float)events[i].GetType().GetProperty("time")!.GetValue(events[i])!)
                .SelectMany(g=>reverseEqualTime?g.Reverse():g);
            foreach(int index in ordered)
            {
                var ev=events[index];var parsed=registered[ev]!;
                if((float)parsed.GetType().GetProperty("Duration",Flags)!.GetValue(parsed)! !=0)throw new InvalidDataException("Fast path requires zero duration");
                var infos=((IEnumerable)parsed.GetType().GetProperty("CoroutineInfos",Flags)!.GetValue(parsed)!).Cast<object>().ToArray();
                string PropertyName(object info)
                {
                    var track=info.GetType().GetProperty("Track",Flags)!.GetValue(info)!;
                    var property=info.GetType().GetProperty("Property",Flags)!.GetValue(info)!;
                    var properties=(IDictionary)track.GetType().GetField("_properties",Flags)!.GetValue(track)!;
                    return properties.Keys.Cast<object>().Single(k=>ReferenceEquals(properties[k],property)).ToString()!;
                }
                int targets=Names(selected[index].Event["_data"]?["_track"]).Distinct(StringComparer.Ordinal).Count();
                var groups=infos.GroupBy(i=>i.GetType().GetProperty("Track",Flags)!.GetValue(i)!,ReferenceEqualityComparer.Instance).ToArray();
                var expectedTracks=Names(selected[index].Event["_data"]?["_track"]).Distinct(StringComparer.Ordinal).Select(n=>tracks[n]).ToArray();
                if(groups.Length!=targets||groups.Any(g=>!expectedTracks.Any(t=>ReferenceEquals(t,g.Key))||!g.Select(PropertyName).Order(StringComparer.Ordinal).SequenceEqual(new[]{"offsetPosition","position"})))
                    throw new InvalidDataException("Reinspect native v2 position aliases: "+string.Join(",",infos.Select(PropertyName)));
                JToken points=selected[index].Event["_data"]!["_position"]!;
                if(points.Type==JTokenType.String)points=((JArray)root["_customData"]!["_pointDefinitions"]!).Single(p=>(string?)p["_name"]==(string?)points)["_points"]!;
                var coordinates=points[0] is JArray?points.Last!:points;
                float x=(float)coordinates[0]!,y=(float)coordinates[1]!,z=(float)coordinates[2]!;
                float time=(float)ev.GetType().GetProperty("time")!.GetValue(ev)!;songTime.SetValue(callbacks,time);
                dispatch.Invoke(owner,new[]{ev,Enum.ToObject(dispatch.GetParameters()[1].ParameterType,0)});
                foreach(var info in infos)
                {
                    var property=info.GetType().GetProperty("Property",Flags)!.GetValue(info)!;
                    var value=property.GetType().GetProperty("Value",Flags)!.GetValue(property);
                    if(!reverseEqualTime)expectedFinal[property]=new[]{x,y,z};
                    bool pass=value is Vector3 v&&Math.Abs(v.x-x)<1e-5&&Math.Abs(v.y-y)<1e-5&&Math.Abs(v.z-z)<1e-5
                        &&property.GetType().GetProperty("Coroutine",Flags)!.GetValue(property)==null;
                    cases++;if(!pass)failed++;
                    results.Add(new{sourceIndex=selected[index].Index,time,reverseEqualTime,property=PropertyName(info),expected=new[]{x,y,z},actual=value is Vector3 a?new[]{a.x,a.y,a.z}:null,pass});
                }
            }
        }
        var nativeCallbacks=JObject.FromObject(NoodleV2PlayerCallbackChecks.Run(map,owner,events,expectedFinal));
        cases+=(int)nativeCallbacks["cases"]!;failed+=(int)nativeCallbacks["failed"]!;
        return new{cases,failed,events=events.Length,results,nativeCallbacks,
            scope="actual v2 converter/native aliases and Heck StartEventCoroutine fast path on position-only shells; source order and reversed equal-time callbacks explicitly invoked in host; final raw keyframe expectation, no active old coroutine, Unity scheduling/cancellation, other event properties, parent/scene/player pose or admission proof"};
    }
}
