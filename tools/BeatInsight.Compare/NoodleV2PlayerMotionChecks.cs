using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

// Isolated v2 position iterators, with explicit host replacement; never scene admission.
static class NoodleV2PlayerMotionChecks
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static string[] Names(JToken? value)=>value is JArray a?a.Select(n=>(string)n!).ToArray():value?.Type==JTokenType.String?new[]{(string)value!}:Array.Empty<string>();
    sealed record Motion(int Index,float Beat,float Start,float Duration,int Repeat,object Easing,object[] Infos,NoodleVectorCurve Points,NoodleVectorCurve Ease,float Last,JToken Raw);
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        var inputs=new List<(string Name,JObject Root,float Bpm,bool Real)>();var sources=new List<object>();
        foreach(string version in new[]{"2.2.0","2.6.0"})foreach(float bpm in new[]{90f,180f})
        foreach(bool named in new[]{false,true})foreach(bool multiple in new[]{false,true})foreach(int repeat in new[]{0,1})
        {
            var first=JArray.Parse("[[0,0,0,0],[4,8,-2,1,\"easeInSine\"]]");var next=JArray.Parse("[[100,0,5,0],[101,0,6,1]]");
            JToken target=multiple?new JArray("actor","scene"):new JValue("actor");
            JObject Event(float beat,float duration,JToken points)=>new(){["_time"]=beat,["_type"]="AnimateTrack",["_data"]=new JObject{
                ["_track"]=target.DeepClone(),["_duration"]=duration,["repeat"]=repeat,["_easing"]="easeInOutCubic",["_position"]=points.DeepClone()}};
            var reset=Event(13,0,new JArray(0,0,0));if(named)((JObject)reset["_data"]!).Remove("_duration");
            var root=new JObject{["_version"]=version,["_notes"]=new JArray(),["_obstacles"]=new JArray(),["_events"]=new JArray(),["_customData"]=new JObject{
                ["_pointDefinitions"]=new JArray(new JObject{["_name"]="first",["_points"]=first},new JObject{["_name"]="next",["_points"]=next}),
                ["_customEvents"]=new JArray(Event(10,4,named?new JValue("first"):first),Event(12,2,named?new JValue("next"):next),reset,
                    JObject.Parse("""{"_time":0,"_type":"AssignPlayerToTrack","_data":{"_track":"actor"}}"""))}};
            inputs.Add(($"control-{version}-{bpm}-{named}-{multiple}-{repeat}",root,bpm,false));
        }
        foreach(var request in JArray.Parse(File.ReadAllText(inventory)).Select(j=>j.ToObject<MapCase>()!))
        {
            var info=LocalMap.Info(request.Folder);var path=LocalMap.SafePath(request.Folder,request.File);var root=JObject.Parse(File.ReadAllText(path));
            string name=$"real-{inputs.Count}-{request.Difficulty}";inputs.Add((name,root,(float)info["_beatsPerMinute"]!,true));
            sources.Add(new{name,request.Characteristic,request.Difficulty,request.File,mapSha256=Comparison.HashFile(path),infoSha256=Comparison.Hash(info.ToString())});
        }
        var results=new List<object>();int cases=0,failed=0;
        foreach(var input in inputs)
        {
            string before=input.Root.ToString();var evidence=JObject.FromObject(Evaluate(gameRoot,load,input.Root,input.Bpm));
            bool unchanged=before==input.Root.ToString();cases+=(int)evidence["cases"]!+1;failed+=(int)evidence["failed"]!+(unchanged?0:1);
            results.Add(new{input.Name,input.Real,unchanged,evidence});
        }
        return new{schemaVersion=1,cases,failed,realCases=inputs.Count(i=>i.Real),sources,results,gameStarted=false,menuAdmissionChanged=false,
            scope="native custom v2 loader and Heck aliases/point definitions on position-only shells; positive iterators plus mixed timedDispatch with controlled coroutine endpoints; actual AnimateTrackCoroutine stepped by host versus existing independent track clock/vector model; raw keyframe-adjacent native song times and explicit Dispose/replacement; no Unity StartCoroutine/StopCoroutine, callback-controller delivery, parent/scene/player pose or physical admission"};
    }

    static object Evaluate(string gameRoot,Func<JObject,float,BeatmapData> load,JObject root,float bpm)
    {
        if(!Version.TryParse((string?)root["_version"],out var version)||version.Major!=2||!float.IsFinite(bpm)||bpm<=0)throw new InvalidDataException("Valid v2/BPM input required");
        if(root["_events"]!.Any(e=>(int?)e["_type"]==100)||root["_BPMChanges"] is JArray {Count:>0}||root["_customData"]?["_BPMChanges"] is JArray {Count:>0})throw new InvalidDataException("Position iterator audit requires constant BPM");
        var source=(JArray)root["_customData"]!["_customEvents"]!;
        var actors=source.Where(e=>(string?)e["_type"]=="AssignPlayerToTrack").SelectMany(e=>Names(e["_data"]?["_track"])).ToHashSet(StringComparer.Ordinal);
        var selected=source.Select((e,index)=>new{Event=e,Index=index}).Where(e=>(string?)e.Event["_type"]=="AnimateTrack"&&((float?)e.Event["_data"]?["_duration"]??0)>=0
            &&e.Event["_data"]?["_position"]!=null&&Names(e.Event["_data"]?["_track"]).Any(actors.Contains)).OrderBy(e=>(float)e.Event["_time"]!).ToArray();
        var shell=JObject.Parse("""{"_version":"2.6.0","_notes":[],"_obstacles":[],"_events":[],"_customData":{"_customEvents":[]}}""");
        shell["_version"]=root["_version"]!.DeepClone();if(root["_customData"]?["_pointDefinitions"] is {} definitions)shell["_customData"]!["_pointDefinitions"]=definitions.DeepClone();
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
        if((int)binding["failed"]! !=0||parsedData==null||tracks==null)throw new InvalidDataException("Position iterator shell registration failed: "+binding["errors"]);
        var registered=(IDictionary)parsedData.GetType().GetProperty("CustomEventCustomDatas",Flags)!.GetValue(parsedData)!;
        var events=((IEnumerable)map.GetType().GetProperty("customEventDatas")!.GetValue(map)!).Cast<object>().ToArray();
        if(events.Length!=selected.Length||registered.Count!=selected.Length)throw new InvalidDataException("Position event count changed");
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");var main=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Main.dll"));
        var ownerType=heck.GetType("Heck.Animation.Events.CoroutineEvent",true)!;var owner=RuntimeHelpers.GetUninitializedObject(ownerType);
        var callbacks=RuntimeHelpers.GetUninitializedObject(main.GetType("BeatmapCallbacksController",true)!);var songTime=callbacks.GetType().GetField("_songTime",Flags)!;
        ownerType.GetField("_beatmapCallbacksController",Flags)!.SetValue(owner,callbacks);var coroutine=ownerType.GetMethod("AnimateTrackCoroutine",Flags)!;
        var profile=Comparison.HashFile(heck.Location)=="B34D376D364D0F94ED4B53147C9DEDE1E4A9FE77880EA76B2EB0BA72B2A91DE4"?NoodleEasingProfile.Normalized:NoodleEasingProfile.Classic;
        object Property(object info)=>info.GetType().GetProperty("Property",Flags)!.GetValue(info)!;
        object Track(object info)=>info.GetType().GetProperty("Track",Flags)!.GetValue(info)!;
        object Points(object info)=>info.GetType().GetProperty("PointDefinition",Flags)!.GetValue(info)!;
        Vector3 Value(object property)=>(Vector3)property.GetType().GetProperty("Value",Flags)!.GetValue(property)!;
        IEnumerator Iterator(Motion m,object info)=>(IEnumerator)coroutine.Invoke(owner,new[]{Points(info),Property(info),Track(info),m.Duration,m.Start,m.Easing,m.Repeat,false})!;
        NoodleTrackClockChecks.Clock Model(Motion m)=>new(m.Start,m.Duration,m.Repeat,false,m.Points,m.Ease,profile);
        int cases=0,failed=0,samples=0,replacements=0;float maxError=0;var failures=new List<object>();var replacementPairs=new List<object>();var motions=new List<Motion>();
        void Check(string kind,bool pass,object detail){cases++;if(!pass){failed++;if(failures.Count<16)failures.Add(new{kind,detail});}}
        void Compare(string kind,Vector3 actual,NoodleVectorCurve.Value expected,object detail)
        {
            float error=Math.Max(Math.Abs(actual.x-expected.X),Math.Max(Math.Abs(actual.y-expected.Y),Math.Abs(actual.z-expected.Z)));maxError=Math.Max(maxError,error);
            Check(kind,error<=.0002f,new{detail,error,actual=new[]{actual.x,actual.y,actual.z},expected=new[]{expected.X,expected.Y,expected.Z}});
        }
        for(int index=0;index<events.Length;index++)
        {
            var ev=events[index];var parsed=registered[ev]!;var raw=selected[index].Event;float start=(float)ev.GetType().GetProperty("time")!.GetValue(ev)!;
            float duration=(float)parsed.GetType().GetProperty("Duration",Flags)!.GetValue(parsed)!;int repeat=(int)parsed.GetType().GetProperty("Repeat",Flags)!.GetValue(parsed)!;
            var easing=parsed.GetType().GetProperty("Easing",Flags)!.GetValue(parsed)!;
            var infos=((IEnumerable)parsed.GetType().GetProperty("CoroutineInfos",Flags)!.GetValue(parsed)!).Cast<object>().ToArray();
            string easingName=(string?)raw["_data"]?["_easing"]??"easeLinear";
            Check("native-event-time-duration-repeat-easing",Math.Abs(start-(float)raw["_time"]!*60/bpm)<.0002f&&duration==((float?)raw["_data"]?["_duration"]??0)&&repeat==0&&easing.ToString()==easingName,new{sourceIndex=selected[index].Index,requestedRepeat=(int?)raw["_data"]?["repeat"],nativeRepeat=repeat});
            JToken points=raw["_data"]!["_position"]!;if(points.Type==JTokenType.String)points=((JArray)root["_customData"]!["_pointDefinitions"]!).Single(p=>(string?)p["_name"]==(string?)points)["_points"]!;
            if(!NoodleVectorCurve.TryRead(points,out var own)||!NoodleVectorCurve.TryRead(new JArray(new JArray(0,0,0,0),new JArray(1,0,0,1,easingName)),out var ownEasing))throw new InvalidDataException("No independent vector/easing model for selected player curve");
            float last=points[0] is JArray?(float)points.Last![3]!:0;
            var m=new Motion(selected[index].Index,(float)raw["_time"]!,start,duration*60/bpm,repeat,easing,infos,own!,ownEasing!,last,points);motions.Add(m);
            var expectedTracks=Names(raw["_data"]?["_track"]).Distinct(StringComparer.Ordinal).Select(n=>tracks[n]).ToArray();
            var groups=infos.GroupBy(Track,ReferenceEqualityComparer.Instance).ToArray();
            Check("native-position-alias-track-identities",groups.Length==expectedTracks.Length&&groups.All(g=>expectedTracks.Any(t=>ReferenceEquals(t,g.Key))&&g.Count()==2&&g.Select(Property).Distinct(ReferenceEqualityComparer.Instance).Count()==2),m.Index);
            foreach(var info in infos)
            {
                var property=Property(info);var properties=(IDictionary)Track(info).GetType().GetField("_properties",Flags)!.GetValue(Track(info))!;
                Check("native-position-property-identity",new[]{"position","offsetPosition"}.Any(n=>ReferenceEquals(properties[n],property)),m.Index);
                if((bool)Points(info).GetType().GetProperty("HasBaseProvider",Flags)!.GetValue(Points(info))!)throw new InvalidDataException("Dynamic base providers require separate motion audit");
                if(m.Duration==0)continue;
                var times=new SortedSet<float>();
                for(int cycle=0;cycle<=m.Repeat;cycle++)
                {
                    var fractions=new List<float>{0,.1f,.5f,.9f,1,1.1f};if(points[0] is JArray)fractions.AddRange(points.Select(p=>(float)p[3]!));
                    foreach(float fraction in fractions)
                    {
                        float time=m.Start+(cycle+fraction)*m.Duration;
                        foreach(float sample in new[]{MathF.BitDecrement(time),time,MathF.BitIncrement(time)})if(sample>=m.Start)times.Add(sample);
                    }
                }
                var iterator=Iterator(m,info);var clock=Model(m);
                try{foreach(float time in times)
                {
                    songTime.SetValue(callbacks,time);bool running=iterator.MoveNext(),expectedRunning=clock.Step(time,m.Last);
                    Check("native-iterator-running",running==expectedRunning,new{m.Index,time});Compare("native-iterator-position",Value(property),clock.Value,new{m.Index,time});samples++;
                }}finally{((IDisposable)iterator).Dispose();}
            }
        }
        var positiveMotions=motions.Where(m=>m.Duration>0).ToArray();
        for(int i=0;i<positiveMotions.Length;i++)foreach(var oldInfo in positiveMotions[i].Infos)
        {
            var old=positiveMotions[i];var next=positiveMotions.Skip(i+1).FirstOrDefault(m=>m.Infos.Any(n=>ReferenceEquals(Property(n),Property(oldInfo))));
            if(next==null||next.Start>=old.Start+old.Duration*(old.Repeat+1))continue;
            var nextInfo=next.Infos.Single(n=>ReferenceEquals(Property(n),Property(oldInfo)));var iterator=Iterator(old,oldInfo);
            try
            {
                songTime.SetValue(callbacks,old.Start);iterator.MoveNext();songTime.SetValue(callbacks,MathF.BitDecrement(next.Start));iterator.MoveNext();
                ((IDisposable)iterator).Dispose();var replacement=Iterator(next,nextInfo);var clock=Model(next);
                try{foreach(float time in new[]{next.Start,next.Start+next.Duration*.5f,next.Start+next.Duration*(next.Repeat+1)+1})
                {
                    songTime.SetValue(callbacks,time);replacement.MoveNext();clock.Step(time,next.Last);var value=Value(Property(nextInfo));
                    Compare("explicit-replacement-position",value,clock.Value,new{old=old.Index,next=next.Index,time});
                    Check("disposed-old-iterator-does-not-overwrite",!iterator.MoveNext()&&Value(Property(nextInfo)).Equals(value),new{old=old.Index,next=next.Index,time});
                }}finally{((IDisposable)replacement).Dispose();}
                replacements++;
                replacementPairs.Add(new{oldSourceIndex=old.Index,newSourceIndex=next.Index,oldStart=old.Start,newStart=next.Start,oldNominalEnd=old.Start+old.Duration*(old.Repeat+1)});
            }
            finally{((IDisposable)iterator).Dispose();}
        }
        var timedResults=new List<object>();int timedChecksBefore=cases;
        if(motions.Count>0)
        {
            var bpmProxy=DispatchProxy.Create(ownerType.GetField("_bpmController",Flags)!.FieldType,typeof(ControlledBpmProxy));((ControlledBpmProxy)bpmProxy).Bpm=bpm;
            ownerType.GetField("_bpmController",Flags)!.SetValue(owner,bpmProxy);ownerType.GetField("_deserializedData",Flags)!.SetValue(owner,parsedData);
            var dispatchMethod=ownerType.GetMethod("StartEventCoroutine",Flags)!;var dispatch=ControlledCoroutineScheduler.CompileDispatch(dispatchMethod);
            var nativeBySource=selected.Select((s,i)=>(s.Index,Event:events[i])).ToDictionary(e=>e.Index,e=>e.Event);
            var allProperties=motions.SelectMany(m=>m.Infos).Select(Property).Distinct(ReferenceEqualityComparer.Instance).ToArray();
            object? ReadProperty(object property,string name)=>property.GetType().GetProperty(name,Flags)!.GetValue(property);
            void ClearProperties(){foreach(var property in allProperties)property.GetType().GetProperty("Coroutine",Flags)!.SetValue(property,null);}
            foreach(bool tickBeforeDispatch in new[]{false,true})
            {
                var scheduler=new ControlledCoroutineScheduler();var previous=ControlledCoroutineScheduler.Current;ControlledCoroutineScheduler.Current=scheduler;
                var models=new Dictionary<object,(NoodleTrackClockChecks.Clock? Clock,float Last,NoodleVectorCurve.Value Constant)>(ReferenceEqualityComparer.Instance);
                int deliveries=0,activeReplacements=0,staleHandleStops=0;
                try
                {
                    ClearProperties();foreach(var property in allProperties)property.GetType().GetProperty("Value",Flags)!.SetValue(property,null);
                    var checkpoints=new SortedSet<float>();
                    foreach(var m in motions)
                    {
                        checkpoints.Add(m.Start);checkpoints.Add(m.Start+m.Duration*.5f);checkpoints.Add(m.Start+m.Duration);
                        checkpoints.Add(MathF.BitIncrement(m.Start+m.Duration));
                    }
                    checkpoints.Add(checkpoints.Max+1);
                    void Tick(float time)
                    {
                        scheduler.Tick();
                        foreach(var entry in models)
                        {
                            entry.Value.Clock?.Step(time,entry.Value.Last);
                            Compare("timed-native-dispatch-position",Value(entry.Key),entry.Value.Clock?.Value??entry.Value.Constant,new{tickBeforeDispatch,time});
                        }
                    }
                    foreach(float time in checkpoints)
                    {
                        songTime.SetValue(callbacks,time);if(tickBeforeDispatch)Tick(time);
                        foreach(var m in motions.Where(m=>m.Start==time))
                        {
                            var prior=m.Infos.Select(info=>new{Property=Property(info),Token=ReadProperty(Property(info),"Coroutine") as Coroutine,Points=Points(info)}).ToArray();
                            int activeOld=prior.Count(p=>p.Token!=null&&scheduler.Contains(p.Token));
                            int oldHandles=prior.Count(p=>p.Token!=null);int stops=scheduler.Stops,requests=scheduler.StopRequests,starts=scheduler.Starts;
                            dispatch.Invoke(null,new[]{owner,nativeBySource[m.Index],Enum.ToObject(dispatchMethod.GetParameters()[1].ParameterType,0)});deliveries++;
                            Check("timed-dispatch-stops-active-old-iterators",scheduler.Stops-stops==activeOld&&prior.All(p=>p.Token==null||!scheduler.Contains(p.Token)),new{m.Index,tickBeforeDispatch,time});
                            Check("timed-dispatch-stop-requests-include-stale-handles",scheduler.StopRequests-requests==oldHandles,new{m.Index,tickBeforeDispatch,time});
                            int expectedStarts=m.Duration>0?prior.Count(p=>(int)p.Points.GetType().GetProperty("Count",Flags)!.GetValue(p.Points)!>1):0;
                            Check("timed-dispatch-launches-only-multi-point-curves",scheduler.Starts-starts==expectedStarts,new{m.Index,tickBeforeDispatch,time});
                            foreach(var p in prior)
                            {
                                bool launches=m.Duration>0&&(int)p.Points.GetType().GetProperty("Count",Flags)!.GetValue(p.Points)!>1;
                                var next=ReadProperty(p.Property,"Coroutine") as Coroutine;
                                Check("timed-dispatch-property-handle-contract",launches?next!=null&&!ReferenceEquals(next,p.Token)&&scheduler.Contains(next):ReferenceEquals(next,p.Token),new{m.Index,tickBeforeDispatch,time});
                                models[p.Property]=m.Duration>0?(Model(m),m.Last,default):(null,m.Last,m.Points.At(1,profile));
                                if(!launches)Compare("timed-native-fast-value-before-tick",Value(p.Property),m.Points.At(1,profile),new{m.Index,tickBeforeDispatch,time});
                            }
                            activeReplacements+=activeOld;staleHandleStops+=oldHandles-activeOld;
                        }
                        Tick(time);
                    }
                    Check("timed-dispatch-iterators-drained",scheduler.Count==0,new{tickBeforeDispatch});
                    timedResults.Add(new{tickBeforeDispatch,deliveries,scheduler.Starts,scheduler.Stops,scheduler.StopRequests,activeReplacements,staleHandleStops,pending=scheduler.Count});
                }
                finally
                {
                    try{scheduler.Dispose();ClearProperties();}
                    finally{ControlledCoroutineScheduler.Current=previous;}
                }
                Check("timed-dispatch-scheduler-context-restored",ReferenceEquals(ControlledCoroutineScheduler.Current,previous)&&scheduler.Count==0,new{tickBeforeDispatch});
            }
        }
        return new{cases,failed,events=positiveMotions.Length,projectedPositionEvents=motions.Count,samples,replacements,replacementPairs,maxError,failures,eventsSummary=motions.Select(m=>new{sourceIndex=m.Index,beat=m.Beat,m.Start,m.Duration,m.Repeat,m.Last}),
            timedDispatch=new{checks=cases-timedChecksBefore,results=timedResults,
                scope="full actual StartEventCoroutine with only StartCoroutine/StopCoroutine endpoints replaced by existing controlled scheduler; mixed positive/zero/default-duration position-only projected sequence; two explicit tick/callback phase orders, native handle lifecycle and native IEnumerator/instant values versus independent clocks/curves; not Unity scheduling/cancellation or full original multi-property event sequence"},
            scope="positive-duration iterators plus separate mixed timedDispatch evidence, native property/Track identities, no dynamic base providers; native IEnumerator versus independent clock/curve values within absolute 0.0002 raw vector units; explicit Dispose/replace on shared properties, no native StartCoroutine/StopCoroutine or active parent/player composition"};
    }
}
