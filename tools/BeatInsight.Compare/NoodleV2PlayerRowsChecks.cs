using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

// v2 registry/row evidence only. A binding shell deliberately omits all geometry.
static class NoodleV2PlayerRowsChecks
{
    static string[] Names(JToken? value)=>value is JArray a?a.Select(n=>(string)n!).ToArray():value?.Type==JTokenType.String?new[]{(string)value!}:Array.Empty<string>();
    static HashSet<T> Descendants<T>(IEnumerable<T> roots,Dictionary<T,HashSet<T>> graph,IEqualityComparer<T> comparer) where T:notnull
    {
        var found=new HashSet<T>(roots,comparer);var pending=new Queue<T>(found);
        while(pending.Count>0)if(graph.TryGetValue(pending.Dequeue(),out var children))foreach(var child in children)if(found.Add(child))pending.Enqueue(child);
        return found;
    }
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Zenject.dll"));
        var inputs=new List<(string Name,JObject Root,float Bpm,bool Real)>();var sources=new List<object>();
        JObject Control()=>JObject.Parse("""{"_version":"2.6.0","_notes":[{"_time":2,"_lineIndex":0,"_lineLayer":0,"_type":0,"_cutDirection":1},{"_time":4,"_lineIndex":3,"_lineLayer":0,"_type":1,"_cutDirection":0}],"_obstacles":[],"_events":[],"_customData":{"_customEvents":[{"_time":0,"_type":"AssignPlayerToTrack","_data":{"_track":"player"}}]}}""");
        {
            var root=Control();root["_notes"]![0]!["_customData"]=JObject.Parse("""{"_track":" player","_animation":{"_position":[[0,12,0,0],[0,12,0,1]]}}""");
            inputs.Add(("disjoint-player-constant-vertical-offset",root,120,false));
        }
        foreach(string name in new[]{"player"," player","player ","Player","player\t"})foreach(bool array in new[]{false,true})
        {
            var root=Control();root["_notes"]![0]!["_customData"]=new JObject{["_track"]=array?new JArray(name):new JValue(name)};
            inputs.Add(($"name-{inputs.Count}",root,120,false));
        }
        foreach(string variant in new[]{"related","unrelated","cycle","missing"})
        {
            var root=Control();root["_notes"]![0]!["_customData"]=new JObject{["_track"]="notes"};
            var events=(JArray)root["_customData"]!["_customEvents"]!;
            events.Add(new JObject{["_time"]=0,["_type"]="AssignTrackParent",["_data"]=new JObject{["_parentTrack"]=variant is "unrelated" or "missing"?"scene":"player",["_childrenTracks"]=new JArray(variant=="missing"?"not-declared":"notes")}});
            if(variant=="cycle")events.Add(JObject.Parse("""{"_time":0,"_type":"AssignTrackParent","_data":{"_parentTrack":"notes","_childrenTracks":["player"]}}"""));
            inputs.Add(("parent-"+variant,root,120,false));
        }
        foreach(bool descendant in new[]{false,true})
        {
            var root=Control();
            root["_notes"]![0]!["_customData"]=new JObject{["_track"]=descendant?"notes":"player",["_fake"]=true};
            if(descendant)((JArray)root["_customData"]!["_customEvents"]!).Add(JObject.Parse("""{"_time":0,"_type":"AssignTrackParent","_data":{"_parentTrack":"player","_childrenTracks":["notes"]}}"""));
            inputs.Add((descendant?"fake-descendant":"fake-direct",root,120,false));
        }
        foreach(string variant in new[]{"reparent","same-time","reverse-same-time","subset"})
        {
            var root=Control();root["_notes"]![0]!["_customData"]=new JObject{["_track"]="notes"};
            if(variant=="subset")root["_notes"]![1]!["_customData"]=new JObject{["_track"]="other"};
            var list=(JArray)root["_customData"]!["_customEvents"]!;
            var first=new JObject{["_time"]=1,["_type"]="AssignTrackParent",["_data"]=new JObject{["_parentTrack"]="player",["_childrenTracks"]=variant=="subset"?new JArray("notes","other"):new JArray("notes")}};
            var next=JObject.Parse("""{"_time":3,"_type":"AssignTrackParent","_data":{"_parentTrack":"scene","_childrenTracks":["notes"]}}""");
            if(variant.Contains("same-time",StringComparison.Ordinal))next["_time"]=1;
            if(variant=="reverse-same-time"){list.Add(next);list.Add(first);}else{list.Add(first);list.Add(next);}
            inputs.Add(("timeline-"+variant,root,120,false));
        }
        foreach(bool reverse in new[]{false,true})
        {
            var root=Control();root["_notes"]![0]!["_customData"]=new JObject{["_track"]=reverse?new JArray("other","notes"):new JArray("notes","other")};
            var list=(JArray)root["_customData"]!["_customEvents"]!;
            list.Add(JObject.Parse("""{"_time":1,"_type":"AssignTrackParent","_data":{"_parentTrack":"player","_childrenTracks":["notes"],"_worldPositionStays":false}}"""));
            list.Add(JObject.Parse("""{"_time":1,"_type":"AssignTrackParent","_data":{"_parentTrack":"scene","_childrenTracks":["other"],"_worldPositionStays":true}}"""));
            inputs.Add((reverse?"object-reverse-multi-parent":"object-multi-parent",root,120,false));
        }
        foreach(var request in JArray.Parse(File.ReadAllText(inventory)).Select(j=>j.ToObject<MapCase>()!))
        {
            var path=LocalMap.SafePath(request.Folder,request.File);var info=LocalMap.Info(request.Folder);
            var root=JObject.Parse(File.ReadAllText(path));
            if(!Version.TryParse((string?)root["_version"],out var version)||version.Major!=2)throw new InvalidDataException("v2 player input required");
            string name=$"real-{inputs.Count}-{request.Characteristic}-{request.Difficulty}";
            inputs.Add((name,root,(float)info["_beatsPerMinute"]!,true));
            sources.Add(new{name,request.Characteristic,request.Difficulty,request.File,mapSha256=Comparison.HashFile(path),infoSha256=Comparison.Hash(info.ToString(Newtonsoft.Json.Formatting.None))});
        }
        int cases=0,failed=0;var results=new List<object>();
        foreach(var input in inputs)
        {
            string source=input.Root.ToString();var events=(JArray?)input.Root["_customData"]?["_customEvents"]??throw new InvalidDataException("Missing v2 events");
            var actors=events.Where(e=>(string?)e["_type"]=="AssignPlayerToTrack").SelectMany(e=>Names(e["_data"]?["_track"])).ToHashSet(StringComparer.Ordinal);
            if(actors.Count==0)throw new InvalidDataException("No player assignments");
            var without=(JObject)input.Root.DeepClone();int removed=0;
            foreach(var e in ((JArray)without["_customData"]!["_customEvents"]!).Where(e=>(string?)e["_type"]=="AssignPlayerToTrack").ToArray()){e.Remove();removed++;}
            var original=load(input.Root,input.Bpm);var reduced=load(without,input.Bpm);
            JArray Rows(BeatmapData map)=>JArray.FromObject(OracleBridge.GetItems(map).OfType<NoteData>().Select(n=>new{n.time,n.lineIndex,n.noteLineLayer,n.colorType,n.cutDirection,n.cutDirectionAngleOffset,n.scoringType,fake=CustomObjectFlags.IsFake(n)}));
            bool rows=JToken.DeepEquals(Rows(original),Rows(reduced));
            var nominal=(JObject)input.Root.DeepClone();
            ((JArray)nominal["_customData"]!["_customEvents"]!).RemoveAll();
            foreach(var note in (JArray)nominal["_notes"]!)
                if(note["_customData"]?["_animation"] is JObject animation)animation.Remove("_position");
            bool nominalRows=JToken.DeepEquals(Rows(original),Rows(load(nominal,input.Bpm)));
            var rawEdges=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
            foreach(var e in events.Where(e=>(string?)e["_type"]=="AssignTrackParent"))
            {
                string parent=(string)e["_data"]!["_parentTrack"]!;
                if(!rawEdges.TryGetValue(parent,out var children))rawEdges[parent]=children=new(StringComparer.Ordinal);
                children.UnionWith(Names(e["_data"]?["_childrenTracks"]));
            }
            var expectedDescendants=Descendants(actors,rawEdges,StringComparer.Ordinal);
            var declared=input.Root.Descendants().OfType<JProperty>().Where(p=>p.Name is "_track" or "_parentTrack")
                .SelectMany(p=>Names(p.Value)).ToHashSet(StringComparer.Ordinal);
            var sourceMissingReferences=rawEdges.Values.SelectMany(v=>v).Where(n=>!declared.Contains(n)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            bool RealNote(JToken n)=>(int?)n["_type"] is 0 or 1&&(bool?)n["_customData"]?["_fake"]!=true;
            var rawNotes=((JArray)input.Root["_notes"]!).Where(RealNote).ToArray();
            int expectedDirect=rawNotes.Count(n=>Names(n["_customData"]?["_track"]).Any(actors.Contains));
            int expectedDescendant=rawNotes.Count(n=>Names(n["_customData"]?["_track"]).Any(expectedDescendants.Contains));
            var shell=JObject.Parse("""{"_version":"2.6.0","_notes":[],"_obstacles":[],"_events":[],"_customData":{"_customEvents":[]}}""");
            var bindingSources=new List<int>();
            shell["_version"]=input.Root["_version"]!.DeepClone();
            foreach(var n in (JArray)input.Root["_notes"]!)
            {
                var clone=(JObject)n.DeepClone();var metadata=new JObject();
                foreach(string key in new[]{"_track","_fake"})if(n["_customData"]?[key] is {} value)metadata[key]=value.DeepClone();
                clone["_customData"]=metadata;((JArray)shell["_notes"]!).Add(clone);
            }
            foreach(var wall in input.Root["_obstacles"]??new JArray())
            {
                var clone=(JObject)wall.DeepClone();var metadata=new JObject();
                foreach(string key in new[]{"_track","_fake"})if(wall["_customData"]?[key] is {} value)metadata[key]=value.DeepClone();
                clone["_customData"]=metadata;((JArray)shell["_obstacles"]!).Add(clone);
            }
            foreach(string key in new[]{"_environment","_materials"})if(input.Root["_customData"]?[key] is {} declaration)
                shell["_customData"]![key]=declaration.DeepClone();
            foreach(var e in events.Where(e=>(string?)e["_type"] is "AssignPlayerToTrack" or "AssignTrackParent"))
            {
                var clone=(JObject)e.DeepClone();var data=new JObject();
                foreach(string key in new[]{"_track","_target","_parentTrack","_childrenTracks","_worldPositionStays"})if(e["_data"]?[key] is {} value)data[key]=value.DeepClone();
                clone["_data"]=data;((JArray)shell["_customData"]!["_customEvents"]!).Add(clone);
                bindingSources.Add(events.IndexOf(e));
            }
            IDictionary? registry=null;var actorObjects=new HashSet<object>(ReferenceEqualityComparer.Instance);
            var edges=new Dictionary<object,HashSet<object>>(ReferenceEqualityComparer.Instance);var noteTracks=new List<(NoteData Note,bool Fake,object[] Tracks)>();int assignments=0;
            var shellMap=load(shell,input.Bpm);
            var nativeEvents=((IEnumerable)shellMap.GetType().GetProperty("customEventDatas")!.GetValue(shellMap)!).Cast<object>().ToArray();
            var sourceOrder=bindingSources.OrderBy(i=>(float)events[i]!["_time"]!).ToArray();
            if(nativeEvents.Length!=sourceOrder.Length)throw new InvalidDataException("Parent/player binding event count changed");
            var timelineSteps=new List<NoodleParentBindingChecks.TimelineStep>();
            var binding=JObject.FromObject(HeckMapChecks.Run(gameRoot,shellMap,input.Bpm,captureTracks:t=>registry=t,capture:(id,data)=>
            {
                if(id!="NoodleExtensions")return;
                foreach(DictionaryEntry e in (IDictionary)data.GetType().GetProperty("CustomEventCustomDatas",flags)!.GetValue(data)!)
                {
                    if(e.Value!.GetType().Name is "NoodlePlayerTrackEventData" or "NoodleParentTrackEventData")
                    {
                        int index=Array.FindIndex(nativeEvents,n=>ReferenceEquals(n,e.Key));
                        if(index<0)throw new InvalidDataException("Parsed timeline event lost source identity");
                        timelineSteps.Add(new((float)e.Key.GetType().GetProperty("time")!.GetValue(e.Key)!,sourceOrder[index],(string)e.Key.GetType().GetProperty("eventType")!.GetValue(e.Key)!,e.Value));
                    }
                    if(e.Value!.GetType().Name=="NoodlePlayerTrackEventData"){actorObjects.Add(e.Value.GetType().GetProperty("Track",flags)!.GetValue(e.Value)!);assignments++;}
                    if(e.Value.GetType().Name=="NoodleParentTrackEventData")
                    {
                        var parent=e.Value.GetType().GetProperty("ParentTrack",flags)!.GetValue(e.Value)!;
                        if(!edges.TryGetValue(parent,out var children))edges[parent]=children=new(ReferenceEqualityComparer.Instance);
                        children.UnionWith(((IEnumerable)e.Value.GetType().GetProperty("ChildrenTracks",flags)!.GetValue(e.Value)!).Cast<object>());
                    }
                }
                foreach(DictionaryEntry e in (IDictionary)data.GetType().GetProperty("ObjectCustomDatas",flags)!.GetValue(data)!)
                    if(e.Key is NoteData note&&(int)note.colorType is 0 or 1)
                        noteTracks.Add((note,CustomObjectFlags.IsFake(note),((IEnumerable?)e.Value!.GetType().GetProperty("Track",flags)?.GetValue(e.Value))?.Cast<object>().ToArray()??Array.Empty<object>()));
            }));
            bool constantBpm=!input.Root["_events"]!.Any(e=>(int?)e["_type"]==100)&&input.Root["_BPMChanges"] is not JArray {Count:>0}&&input.Root["_customData"]?["_BPMChanges"] is not JArray {Count:>0};
            var probes=constantBpm?noteTracks.Where(n=>!n.Fake&&n.Tracks.Length>0).Select(n=>new NoodleParentBindingChecks.TimelineObject(n.Note.time,n.Tracks)).ToArray():Array.Empty<NoodleParentBindingChecks.TimelineObject>();
            var timeline=JObject.FromObject(NoodleParentBindingChecks.AuditTimeline(registry??throw new InvalidDataException("Missing timeline registry"),timelineSteps,true,probes));
            bool objectProbePass=true;
            if(input.Name.StartsWith("object-",StringComparison.Ordinal))
            {
                var probe=timeline["objectProbes"]!;objectProbePass=(int)probe["count"]! ==1&&(int)probe["multiTrack"]! ==1&&(int)probe["competingParents"]! ==1&&(int)probe["detachWithRemainingMembership"]! ==1
                    &&(string?)probe["samples"]![0]!["requestedParentTrack"]==(input.Name=="object-multi-parent"?"scene":"player");
            }
            var descendants=Descendants(actorObjects,edges,ReferenceEqualityComparer.Instance);
            object? nominalTimeReachability=null;
            bool reachabilityPass=true;
            if(constantBpm)
            {
                var names=registry.Keys.Cast<object>().ToDictionary(k=>registry[k]!,k=>k.ToString()!,ReferenceEqualityComparer.Instance);
                int staticReachable=0,timelineReachable=0,staticOnly=0,timelineOnly=0,multiTrack=0;var samples=new List<object>();
                foreach(var note in noteTracks.Where(n=>!n.Fake))
                {
                    if(note.Tracks.Length>1){multiTrack++;continue;}
                    bool union=note.Tracks.Any(descendants.Contains);
                    var state=((JArray)timeline["states"]!).LastOrDefault(s=>(float)s["Time"]!<=note.Note.time);
                    bool reachable=state!=null&&note.Tracks.Any(t=>state["reachableTracks"]!.Values<string>().Contains(names[t],StringComparer.Ordinal));
                    if(union)staticReachable++;if(reachable)timelineReachable++;
                    if(union&&!reachable){staticOnly++;if(samples.Count<16)samples.Add(new{note.Note.time,tracks=note.Tracks.Select(t=>names[t]).ToArray()});}
                    if(!union&&reachable)timelineOnly++;
                }
                nominalTimeReachability=new{staticReachable,timelineReachable,staticOnly,timelineOnly,multiTrack,samples,
                    scope="single-track real colored notes at nominal note time after all explicit same-time bindings; no spawn/lifetime or pose; ambiguous multi-track notes excluded, constant BPM only"};
                reachabilityPass=timelineOnly==0;
                if(input.Name.StartsWith("timeline-",StringComparison.Ordinal))reachabilityPass&=staticReachable==(input.Name=="timeline-subset"?2:1)
                    &&timelineReachable==(input.Name=="timeline-subset"?2:input.Name=="timeline-same-time"?0:1);
            }
            int direct=noteTracks.Count(n=>!n.Fake&&n.Tracks.Any(actorObjects.Contains)),indirect=noteTracks.Count(n=>!n.Fake&&n.Tracks.Any(descendants.Contains));
            bool identities=registry!=null&&actorObjects.Concat(edges.Keys).Concat(edges.Values.SelectMany(v=>v)).Concat(noteTracks.SelectMany(n=>n.Tracks))
                .All(t=>registry.Values.Cast<object>().Any(v=>ReferenceEquals(t,v)));
            bool unchanged=source==input.Root.ToString();
            var errors=(JArray)binding["errors"]!;
            bool sourceReferenceRejected=errors.Count>0&&(int)binding["structuralFailed"]! ==0&&(int)binding["failed"]! ==errors.Count
                &&errors.All(e=>sourceMissingReferences.Any(n=>(string?)e=="Could not find track ["+n+"]."));
            bool bindingExpected=(int)binding["failed"]! ==0||sourceReferenceRejected;
            if(input.Name=="parent-missing")bindingExpected=sourceReferenceRejected;
            bool pass=rows&&nominalRows&&unchanged&&bindingExpected&&assignments==removed&&identities&&direct==expectedDirect&&indirect==expectedDescendant&&noteTracks.Count(n=>!n.Fake)==rawNotes.Length&&(int)timeline["failed"]! ==0&&reachabilityPass&&objectProbePass;
            cases++;if(!pass)failed++;
            results.Add(new{input.Name,input.Real,rows,nominalRows,unchanged,assignments,removed,identities,realNotes=rawNotes.Length,direct,expectedDirect,descendant=indirect,expectedDescendant,
                sourceMissingReferences,sourceReferenceRejected,bindingsComplete=(int)binding["failed"]! ==0,trackNames=binding["trackNames"],pass,binding,timeline,nominalTimeReachability});
        }
        return new{schemaVersion=1,cases,failed,realCases=inputs.Count(i=>i.Real),sources,results,gameStarted=false,menuAdmissionChanged=false,
            scope="actual installed custom v2 loader/row bridge paired full sources with only AssignPlayerToTrack removed, plus nominalRows with custom events and animated position removed; separate note/wall track/fake plus player/parent-only binding shells execute native registries; environment/material declarations retained for early registration; expected missing-reference logs accepted only against independent raw declaration inventory and zero structural failures, with bindingsComplete=false explicitly reported; name/identity static descendants plus explicit host active child ownership and single-track nominal-time reachability; no admission, timing neutrality, Unity hierarchy/scene/player pose, native callback delivery or physical lifetime proof"};
    }
}
