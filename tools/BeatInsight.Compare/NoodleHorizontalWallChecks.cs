using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

// Evidence only: no new production counter or wall timeline admission.
static class NoodleHorizontalWallChecks
{
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        int failed=0;var results=new List<object>();
        foreach(var request in JArray.Parse(File.ReadAllText(inventory)).Select(t=>t.ToObject<MapCase>()!))
        {
            string file=LocalMap.SafePath(request.Folder,request.File),json=File.ReadAllText(file);
            var source=JObject.Parse(json);var root=(JObject)source.DeepClone();
            var info=LocalMap.Info(request.Folder);float bpm=(float)(info["_beatsPerMinute"]??info["audio"]!["bpm"]!);
            if(!float.IsFinite(bpm)||bpm<=0||(string?)root["version"] is not string version||!version.StartsWith("3.",StringComparison.Ordinal))throw new InvalidDataException("Horizontal wall probe requires v3 and positive BPM");
            foreach(string key in new[]{"rotationEvents","njsEvents","bpmEvents"})
                if(root[key]!=null&&root[key] is not JArray {Count:0})throw new NotSupportedException("Horizontal wall probe needs a fixed scene/tempo");
            var walls=root["obstacles"] as JArray??throw new InvalidDataException("Missing wall array");
            var names=new HashSet<string>(StringComparer.Ordinal);int stripped=0;
            foreach(var wall in walls)
            {
                if(wall["customData"] is not JObject data||data["track"]?.Type!=JTokenType.String)throw new NotSupportedException("Probe requires one canonical wall track");
                names.Add((string)data["track"]!);
                if(data["localRotation"] is not JArray {Count:3} rotation||rotation.Any(v=>v.Type is not (JTokenType.Integer or JTokenType.Float)||(double)v!=0))throw new NotSupportedException("Probe can strip only explicit zero local rotation");
                data.Remove("localRotation");stripped++;
            }
            var custom=(JObject)root["customData"]!;var events=(JArray)custom["customEvents"]!;
            var sceneNames=new HashSet<string>(StringComparer.Ordinal);
            foreach(var value in new JToken?[]{custom["environment"],custom["materials"]})
                if(value is JContainer container)foreach(var p in container.Descendants().OfType<JProperty>().Where(p=>p.Name is "track" or "_track"))
                    foreach(var name in p.Value is JArray a?a:new JArray(p.Value.DeepClone()))sceneNames.Add((string)name!);
            if(names.Overlaps(sceneNames))throw new NotSupportedException("Wall and scene bindings overlap");
            foreach(var ev in events)
            {
                if((string?)ev["t"]!="AnimateTrack"||ev["d"] is not JObject data||data.Properties().Any(p=>p.Name is not ("track" or "offsetPosition" or "duration" or "easing"))
                    ||data["track"]?.Type!=JTokenType.String||!names.Contains((string)data["track"]!)
                    ||data["duration"]?.Type is not (JTokenType.Integer or JTokenType.Float)||(float)data["duration"]!<=0
                    ||!NoodleVectorCurve.TryRead(data["offsetPosition"],out var curve)||!curve!.HasZeroZ)
                    throw new NotSupportedException("Probe requires horizontal literal vector events with positive duration");
                var points=(JArray)data["offsetPosition"]!;
                bool zeroY=points.Count==3&&points.All(p=>p.Type is JTokenType.Integer or JTokenType.Float)?(double)points[1]==0:points.All(p=>(double)p[1]! ==0);
                if(!zeroY)throw new NotSupportedException("Probe cannot admit vertical motion");
            }
            var captured=new Dictionary<string,object>();IDictionary? tracks=null;
            var native=load(root,bpm);
            var deserialized=JObject.FromObject(HeckMapChecks.Run(gameRoot,native,bpm,capture:(id,data)=>captured.Add(id,data),captureTracks:data=>tracks=data));
            if((int)deserialized["failed"]! !=0)throw new InvalidDataException("Whole map deserialization failed: "+deserialized.ToString());
            var noodleData=captured["NoodleExtensions"];var heckData=captured["Heck"];
            var objects=(IDictionary)noodleData.GetType().GetProperty("ObjectCustomDatas",flags)!.GetValue(noodleData)!;
            var representatives=new Dictionary<object,object>(ReferenceEqualityComparer.Instance);int bound=0;bool baseY=true;
            foreach(DictionaryEntry entry in objects)
            {
                if(entry.Key is not ObstacleData)continue;
                var metadata=(IDictionary)entry.Key.GetType().GetProperty("customData")!.GetValue(entry.Key)!;
                string name=(string)metadata["track"]!;
                var assigned=((IEnumerable)entry.Value!.GetType().GetProperty("Track",flags)!.GetValue(entry.Value)!).Cast<object>().ToArray();
                if(assigned.Length!=1||!ReferenceEquals(assigned[0],tracks![name]))throw new InvalidDataException("Wall track identity differs");
                representatives[assigned[0]]=entry.Value;bound++;
                baseY&=(float?)entry.Value.GetType().GetProperty("StartY",flags)!.GetValue(entry.Value)==-.5f;
            }
            int nominalCandidates=walls.Count(w=>BeatInsight.WallAlert.NoodleWallAnalysis.Read(w,3,allowLength:true).Y>0);
            var vertical=JObject.FromObject(NoodleWallVerticalChecks.Run(noodleData,tracks!,bpm));
            var motionChecks=new NoodleWallMotionChecks(noodleData);
            var sampled=Sample(heckData,representatives,bpm,events,motionChecks);
            var motion=JObject.FromObject(motionChecks.Report());
            bool pass=bound==walls.Count&&representatives.Count==names.Count&&baseY&&(int)vertical["failed"]! ==0&&(int)motion["failed"]! ==0&&sampled.Failed==0&&sampled.NonZeroX>0&&json==File.ReadAllText(file);
            if(!pass)failed++;
            results.Add(new{name=Path.GetFileName(request.Folder),request.Difficulty,mapSha256=Comparison.Hash(json),walls=walls.Count,bound,wallTracks=names.Count,sceneTracks=sceneNames.Count,
                strippedZeroRotations=stripped,baseY,nominalCandidates,vertical,motion,sampled.Samples,sampled.NonZeroX,sampled.Failed,pass});
        }
        var dependencies=new[]{"CustomJSONData","NoodleExtensions","Heck","Chroma"}.Select(name=>new{
            name,sha256=Comparison.HashFile(Path.Combine(gameRoot,"Plugins",name+".dll")),
            version=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name==name).GetName().Version?.ToString()}).ToArray();
        return new{cases=results.Count,failed,menuAdmissionChanged=false,dependencies,results,
            scope="Real saved data, full Heck/Noodle/Chroma registration and track identity; only zero Euler properties removed for offline loading. Actual timed iterators and AnimationHelper sampled with controlled clock/scheduler. No Unity Transform/collider proof or production counter admission"};
    }
    static (int Samples,int NonZeroX,int Failed) Sample(object heckData,Dictionary<object,object> representatives,float bpm,JArray sourceEvents,NoodleWallMotionChecks motion)
    {
        var heck=heckData.GetType().Assembly;var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var type=heck.GetType("Heck.Animation.Events.CoroutineEvent",true)!;var owner=RuntimeHelpers.GetUninitializedObject(type);
        var callbacksType=main.GetType("BeatmapCallbacksController",true)!;var callbacks=RuntimeHelpers.GetUninitializedObject(callbacksType);var clock=callbacksType.GetField("_songTime",flags)!;
        type.GetField("_beatmapCallbacksController",flags)!.SetValue(owner,callbacks);type.GetField("_deserializedData",flags)!.SetValue(owner,heckData);
        var proxy=DispatchProxy.Create(type.GetField("_bpmController",flags)!.FieldType,typeof(ControlledBpmProxy));((ControlledBpmProxy)proxy).Bpm=bpm;type.GetField("_bpmController",flags)!.SetValue(owner,proxy);
        var dispatch=type.GetMethod("StartEventCoroutine",flags)!;var compiled=ControlledCoroutineScheduler.CompileDispatch(dispatch);
        var events=((IDictionary)heckData.GetType().GetProperty("CustomEventCustomDatas",flags)!.GetValue(heckData)!).Keys.Cast<BeatmapDataItem>().OrderBy(e=>e.time).ToArray();
        var helperType=noodle.GetType("NoodleExtensions.Animation.AnimationHelper",true)!;var offset=helperType.GetMethod("GetObjectOffset",flags)!;
        if(events.Length!=sourceEvents.Count)throw new InvalidDataException("Native event count differs");
        sourceEvents=new JArray(sourceEvents.OrderBy(e=>(float)e["b"]!).Select(e=>e.DeepClone()));
        var times=new SortedSet<float>{0};
        for(int e=0;e<events.Length;e++)for(int i=0;i<=40;i++)times.Add(events[e].time+(float)sourceEvents[e]["d"]!["duration"]!*60/bpm*i/40);
        int next=0,samples=0,nonzero=0,failed=0;
        using var scheduler=new ControlledCoroutineScheduler();var previous=ControlledCoroutineScheduler.Current;ControlledCoroutineScheduler.Current=scheduler;
        try
        {
            foreach(float time in times)
            {
                while(next<events.Length&&events[next].time<=time){clock.SetValue(callbacks,events[next].time);compiled.Invoke(null,new[]{owner,events[next],Enum.ToObject(dispatch.GetParameters()[1].ParameterType,0)});scheduler.Tick();next++;}
                clock.SetValue(callbacks,time);scheduler.Tick();
                foreach(bool left in new[]{false,true})
                {
                    var helper=Activator.CreateInstance(helperType,flags,null,new object[]{left},null)!;
                    foreach(var data in representatives.Values)
                    {
                        object?[] args=new object?[10];args[0]=data.GetType().GetProperty("AnimationObject",flags)!.GetValue(data);args[1]=data.GetType().GetProperty("Track",flags)!.GetValue(data);args[2]=.5f;
                        offset.Invoke(helper,args);samples++;
                        if(args[3] is Vector3 v){if(v.y!=0||v.z!=0||!float.IsFinite(v.x))failed++;if(v.x!=0)nonzero++;}
                        if(args.Skip(4).Any(v=>v!=null))failed++;
                        motion.Check(data,left,time,args[3] is Vector3 trackOffset?trackOffset:Vector3.zero);
                    }
                }
            }
        }
        finally{scheduler.Dispose();ControlledCoroutineScheduler.Current=previous;}
        return(samples,nonzero,failed);
    }
}
