using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

// Version-preserving v3 inventory. No canonical-version rewrite and no physical admission.
static class NoodleV3PlayerInventoryChecks
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    static string[] Names(JToken? value)=>value is JArray a?a.Select(n=>(string)n!).ToArray():value?.Type==JTokenType.String?new[]{(string)value!}:Array.Empty<string>();
    static string Rows(BeatmapData map)=>Comparison.Hash(new JArray(OracleBridge.GetItems(map).OfType<NoteData>().Select(n=>new JObject{
        ["time"]=n.time,["lineIndex"]=n.lineIndex,["layer"]=(int)n.noteLineLayer,["color"]=(int)n.colorType,["direction"]=(int)n.cutDirection,
        ["angle"]=n.cutDirectionAngleOffset,["scoringType"]=(int)n.scoringType,["fake"]=CustomObjectFlags.IsFake(n)})).ToString());
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,"Beat Saber_Data/Managed/Zenject.dll"));
        var inputs=new List<(string Name,JObject Root,float Bpm,bool Real)>();var sources=new List<object>();
        foreach(string version in new[]{"3.2.0","3.3.0"})foreach(string variant in new[]{"linked","unrelated","fake","missing","world-stays"})
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"notes"}},{"b":4,"x":3,"y":0,"c":1,"d":0}],"bombNotes":[],"obstacles":[],"customData":{"customEvents":[{"b":0,"t":"AssignPlayerToTrack","d":{"track":"player"}},{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"player","childrenTracks":["notes"]}}]}}""");
            root["version"]=version;var parent=root["customData"]!["customEvents"]![1]!["d"]!;
            if(variant=="unrelated")parent["parentTrack"]="scene";
            if(variant=="missing")parent["childrenTracks"]=new JArray("not-declared");
            if(variant=="fake")root["colorNotes"]![0]!["customData"]!["NE_fake"]=true;
            if(variant=="world-stays")parent["worldPositionStays"]=true;
            inputs.Add(($"control-{version}-{variant}",root,120,false));
        }
        foreach(var request in JArray.Parse(File.ReadAllText(inventory)).Select(j=>j.ToObject<MapCase>()!))
        {
            var info=LocalMap.Info(request.Folder);var path=LocalMap.SafePath(request.Folder,request.File);string name=$"real-{inputs.Count}-{request.Difficulty}";
            inputs.Add((name,JObject.Parse(File.ReadAllText(path)),(float)(info["_beatsPerMinute"]??info["audio"]!["bpm"])!,true));
            sources.Add(new{name,request.Characteristic,request.Difficulty,request.File,mapSha256=Comparison.HashFile(path),infoSha256=Comparison.Hash(info.ToString())});
        }
        int cases=0,failed=0;var results=new List<object>();
        foreach(var input in inputs)
        {
            if(!Version.TryParse((string?)input.Root["version"],out var version)||version.Major!=3||version.Minor is not (2 or 3))throw new InvalidDataException("v3.2/v3.3 player inventory required");
            string before=input.Root.ToString();var rawEvents=(JArray)input.Root["customData"]!["customEvents"]!;
            var without=(JObject)input.Root.DeepClone();var remove=((JArray)without["customData"]!["customEvents"]!).Where(e=>(string?)e["t"]=="AssignPlayerToTrack").ToArray();
            foreach(var ev in remove)ev.Remove();if(remove.Length==0)throw new InvalidDataException("No player assignments");
            var original=load(input.Root,input.Bpm);string originalRows=Rows(original);var reduced=load(without,input.Bpm);
            bool rows=originalRows==Rows(reduced);
            var shell=(JObject)input.Root.DeepClone();
            foreach(string field in new[]{"colorNotes","bombNotes","obstacles","sliders","burstSliders"})
                foreach(var item in shell[field]??new JArray())Sanitize(item);
            foreach(string field in new[]{"fakeColorNotes","fakeBombNotes","fakeObstacles","fakeBurstSliders"})
                foreach(var item in shell["customData"]?[field]??new JArray())Sanitize(item);
            static void Sanitize(JToken item)
            {
                if(item["customData"] is JObject data)foreach(var p in data.Properties().Where(p=>p.Name is not ("track" or "NE_fake" or "fake" or "_fake")).ToArray())p.Remove();
            }
            shell["basicBeatmapEvents"]=new JArray();shell["colorBoostBeatmapEvents"]=new JArray();
            foreach(string field in new[]{"lightColorEventBoxGroups","lightRotationEventBoxGroups","lightTranslationEventBoxGroups"})shell[field]=new JArray();
            var bindings=(JArray)shell["customData"]!["customEvents"]!;
            foreach(var ev in bindings.Where(e=>(string?)e["t"] is not ("AssignPlayerToTrack" or "AssignTrackParent")).ToArray())ev.Remove();
            foreach(var ev in bindings)if(ev["d"] is JObject data)
                foreach(var p in data.Properties().Where(p=>p.Name is not ("track" or "target" or "parentTrack" or "childrenTracks" or "worldPositionStays")).ToArray())p.Remove();
            var actors=new HashSet<object>(ReferenceEqualityComparer.Instance);var edges=new Dictionary<object,HashSet<object>>(ReferenceEqualityComparer.Instance);
            IDictionary? registry=null;int assignments=0,parents=0,worldStays=0,realNotes=0,fakeNotes=0,directNotes=0;var noteTracks=new List<object[]>();
            var roles=new Dictionary<string,int>(StringComparer.Ordinal);
            var bindingMap=load(shell,input.Bpm);
            var report=JObject.FromObject(HeckMapChecks.Run(gameRoot,bindingMap,input.Bpm,captureTracks:t=>registry=t,capture:(id,data)=>
            {
                if(id!="NoodleExtensions")return;
                var eventData=(IDictionary)data.GetType().GetProperty("CustomEventCustomDatas",Flags)!.GetValue(data)!;
                foreach(DictionaryEntry e in eventData)
                {
                    var type=e.Value!.GetType();
                    if(type.Name=="NoodlePlayerTrackEventData"){actors.Add(type.GetProperty("Track",Flags)!.GetValue(e.Value)!);assignments++;}
                    if(type.Name=="NoodleParentTrackEventData")
                    {
                        var parent=type.GetProperty("ParentTrack",Flags)!.GetValue(e.Value)!;
                        if(!edges.TryGetValue(parent,out var children))edges[parent]=children=new(ReferenceEqualityComparer.Instance);
                        children.UnionWith(((IEnumerable)type.GetProperty("ChildrenTracks",Flags)!.GetValue(e.Value)!).Cast<object>());parents++;
                        if((bool)type.GetProperty("WorldPositionStays",Flags)!.GetValue(e.Value)!)worldStays++;
                    }
                }
                foreach(DictionaryEntry e in (IDictionary)data.GetType().GetProperty("ObjectCustomDatas",Flags)!.GetValue(data)!)
                {
                    string role=e.Key.GetType().Name;roles[role]=roles.GetValueOrDefault(role)+1;
                    if(e.Key is not NoteData note||(int)note.colorType is not (0 or 1))continue;
                    var tracks=((IEnumerable?)e.Value!.GetType().GetProperty("Track",Flags)?.GetValue(e.Value))?.Cast<object>().ToArray()??Array.Empty<object>();
                    if(CustomObjectFlags.IsFake(note)){fakeNotes++;continue;}realNotes++;noteTracks.Add(tracks);if(tracks.Any(actors.Contains))directNotes++;
                }
            }));
            var descendants=new HashSet<object>(actors,ReferenceEqualityComparer.Instance);var pending=new Queue<object>(actors);
            while(pending.TryDequeue(out var parent))if(edges.TryGetValue(parent,out var children))foreach(var child in children)if(descendants.Add(child))pending.Enqueue(child);
            bool identities=registry!=null&&actors.Concat(edges.Keys).Concat(edges.Values.SelectMany(v=>v)).Concat(noteTracks.SelectMany(v=>v))
                .All(t=>registry.Values.Cast<object>().Any(v=>ReferenceEquals(t,v)));
            var declared=input.Root.Descendants().OfType<JProperty>().Where(p=>p.Name is "track" or "parentTrack").SelectMany(p=>Names(p.Value)).ToHashSet(StringComparer.Ordinal);
            var missing=rawEvents.Where(e=>(string?)e["t"]=="AssignTrackParent").SelectMany(e=>Names(e["d"]?["childrenTracks"])).Where(n=>!declared.Contains(n)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var errors=(JArray)report["errors"]!;
            bool expectedReferenceErrors=errors.Count>0&&(int)report["structuralFailed"]! ==0&&(int)report["failed"]! ==errors.Count&&errors.All(e=>missing.Any(n=>(string?)e=="Could not find track ["+n+"]."));
            bool validBinding=(int)report["failed"]! ==0||expectedReferenceErrors;
            int descendantNotes=noteTracks.Count(t=>t.Any(descendants.Contains));
            bool controls=true;
            if(!input.Real)
            {
                bool fake=input.Name.EndsWith("-fake",StringComparison.Ordinal),unrelated=input.Name.EndsWith("-unrelated",StringComparison.Ordinal),rejected=input.Name.EndsWith("-missing",StringComparison.Ordinal);
                controls=realNotes==(fake?1:2)&&fakeNotes==(fake?1:0)&&descendantNotes==(fake||unrelated||rejected?0:1)&&worldStays==(input.Name.EndsWith("-world-stays",StringComparison.Ordinal)?1:0)
                    &&(!rejected||expectedReferenceErrors);
            }
            bool unchanged=before==input.Root.ToString()&&originalRows==Rows(original);
            bool pass=rows&&unchanged&&validBinding&&identities&&assignments==remove.Length&&controls;cases++;if(!pass)failed++;
            results.Add(new{input.Name,input.Real,version=version.ToString(),rows,unchanged,assignments,parents,worldStays,realNotes,fakeNotes,directNotes,descendantNotes,multiTrackRealNotes=noteTracks.Count(t=>t.Length>1),
                roles,identities,missing,expectedReferenceErrors,bindingsComplete=(int)report["failed"]! ==0,pass,binding=report});
        }
        return new{schemaVersion=1,cases,failed,realCases=inputs.Count(i=>i.Real),sources,results,gameStarted=false,menuAdmissionChanged=false,
            scope="installed custom v3 loader/rows paired original versions with only AssignPlayerToTrack removed; separate track/fake plus player/parent-only binding copies preserve environment/material declarations for native registry identities; custom object geometry and other events removed only in binding copies; expected missing references explicit; no canonical version rewrite, component/scene construction, animations, clocks, Unity poses or physical admission"};
    }
}
