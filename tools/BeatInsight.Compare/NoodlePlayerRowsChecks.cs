using System.Collections;
using System.Reflection;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BeatInsight.Compare;

// Native binding and row evidence. Does not authorize player/world geometry.
static class NoodlePlayerRowsChecks
{
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var inputs=new List<(string Name,JObject Root,float Bpm,bool Shared)>();
        var sources=new List<object>();
        var selections=new Dictionary<string,MapCase>(StringComparer.Ordinal);
        var sourceInfos=new Dictionary<string,JObject>(StringComparer.Ordinal);
        var controlAvailability=new Dictionary<string,bool>(StringComparer.Ordinal);
        var bombSharing=new Dictionary<string,bool>(StringComparer.Ordinal);
        var chainSharing=new Dictionary<string,bool>(StringComparer.Ordinal);
        var parentSharing=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(bool shared in new[]{false,true})foreach(bool array in new[]{false,true})
        foreach(int direction in new[]{0,1,4,8})
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1},{"b":2,"x":1,"y":1,"c":0,"d":1},{"b":4,"x":3,"y":0,"c":1,"d":0}],"customData":{"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"person","offsetPosition":[[0,0,0,0],[0,0,0,1]],"duration":0.05}},{"b":0,"t":"AssignPlayerToTrack","d":{"track":"person"}}]}}""");
            root["colorNotes"]![0]!["d"]=direction;
            string name=shared?"person":"notes";
            root["colorNotes"]![0]!["customData"]=new JObject{["track"]=array?new JArray(name):new JValue(name)};
            string id=$"control-shared{shared}-array{array}-direction{direction}";
            inputs.Add((id,root,120,shared));controlAvailability[id]=!shared;
        }
        foreach(bool playerLink in new[]{false,true})foreach(bool array in new[]{false,true})
        foreach(bool moving in new[]{false,true})foreach(bool fake in new[]{false,true})
        {
            var root=(JObject)inputs[0].Root.DeepClone();
            root["colorNotes"]![0]!["customData"]!["track"]="notes";
            string target=playerLink?"person":"notes";
            var data=new JObject{["track"]=array?new JArray(target):new JValue(target),["color"]=new JArray(.7,.7,.7,1)};
            if(moving)data["animation"]=new JObject{["offsetPosition"]=new JArray(1,0,0)};
            if(fake)data["NE_fake"]=true;
            root["bombNotes"]=new JArray(new JObject{["b"]=3,["x"]=2,["y"]=0,["customData"]=data});
            string id=$"bomb-control-player{playerLink}-array{array}-moving{moving}-fake{fake}";
            inputs.Add((id,root,120,playerLink));controlAvailability[id]=!playerLink&&!moving&&!fake;
            bombSharing[id]=!playerLink;
        }
        foreach(bool playerLink in new[]{false,true})foreach(bool moving in new[]{false,true})
        {
            var root=(JObject)inputs[0].Root.DeepClone();root["colorNotes"]![0]!["customData"]!["track"]="notes";
            root["colorNotes"]![0]!["d"]=1;
            var data=new JObject{["track"]=playerLink?"person":"notes"};
            if(moving)data["animation"]=new JObject{["offsetPosition"]=new JArray(1,0,0)};
            root["burstSliders"]=new JArray(new JObject{["b"]=2,["c"]=0,["x"]=0,["y"]=0,["d"]=1,["tb"]=4,["tx"]=3,["ty"]=0,["sc"]=4,["s"]=1,["customData"]=data});
            string id=$"chain-control-player{playerLink}-moving{moving}";
            inputs.Add((id,root,120,playerLink));controlAvailability[id]=!playerLink&&!moving;chainSharing[id]=!playerLink;
        }
        foreach(string variant in new[]{"related","unrelated","cycle"})
        {
            var root=(JObject)inputs[0].Root.DeepClone();root["colorNotes"]![0]!["customData"]!["track"]="notes";
            var events=(JArray)root["customData"]!["customEvents"]!;
            events.Add(new JObject{["b"]=0,["t"]="AssignTrackParent",["d"]=new JObject{["parentTrack"]=variant=="unrelated"?"scene":"person",["childrenTracks"]=new JArray("notes")}});
            if(variant=="cycle")events.Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"notes","childrenTracks":["person"]}}"""));
            string id="parent-registry-"+variant;inputs.Add((id,root,120,false));controlAvailability[id]=false;parentSharing[id]=variant=="unrelated"?0:1;
        }
        int real=0;
        foreach(var item in JArray.Parse(File.ReadAllText(inventory)))
        {
            var selected=item.ToObject<MapCase>()!;var info=LocalMap.Info(selected.Folder);
            string name=$"real-{real++}-{selected.Characteristic}-{selected.Difficulty}";
            string file=LocalMap.SafePath(selected.Folder,selected.File);
            selections.Add(name,selected);
            sourceInfos.Add(name,info);
            sources.Add(new{name,sourceFileSha256=Comparison.HashFile(file),infoSha256=Comparison.Hash(info.ToString(Newtonsoft.Json.Formatting.None)),
                selected.Characteristic,selected.Difficulty,selected.File});
            inputs.Add((name,JObject.Parse(File.ReadAllText(file)),
                (float)(info["_beatsPerMinute"]??info["audio"]!["bpm"])!,false));
        }
        int cases=0,failed=0,negativeControls=0,productionRealAvailable=0;var results=new List<object>();
        foreach(var input in inputs)
        {
            string source=input.Root.ToString();var plain=(JObject)input.Root.DeepClone();
            if((string?)plain["version"]!="3.3.0"||plain["customData"]?["customEvents"] is not JArray events)
                throw new InvalidDataException("Player row evidence requires canonical v3.3 events");
            int removed=0;
            foreach(var ev in events.Where(e=>(string?)e["t"]=="AssignPlayerToTrack").ToArray()){ev.Remove();removed++;}
            if(removed==0)throw new InvalidDataException("No player event in native audit input");
            var original=load(input.Root,input.Bpm);var reduced=load(plain,input.Bpm);
            NoteData[] Notes(BeatmapData map)=>OracleBridge.GetItems(map).OfType<NoteData>().ToArray();
            JArray Snapshot(BeatmapData map)=>JArray.FromObject(Notes(map).Select(n=>new{n.time,n.lineIndex,n.noteLineLayer,n.colorType,n.cutDirection,n.cutDirectionAngleOffset,n.scoringType}));
            AnalysisResult Analyze(BeatmapData map)
            {
                var prepared=input.Root["burstSliders"] is JArray {Count:>0}
                    ?NoodleBurstProjection.Prepare(gameRoot,map,input.Bpm,densityOnly:true).Notes
                    :Notes(map).Where(n=>(int)n.scoringType>0&&(int)n.scoringType is not (4 or 7)).Select(n=>new MapNote{
                        Time=n.time,X=n.lineIndex,Y=(int)n.noteLineLayer,Color=(int)n.colorType,Direction=(int)n.cutDirection,
                        CutDirectionAngleOffset=n.cutDirectionAngleOffset,ScoringType=(int)n.scoringType}).ToArray();
                return CompatibleAnalysis.Analyze(new MapInput{Duration=300,Notes=prepared},reproduceKnownDefects:false);
            }
            var colorTracks=new HashSet<object>(ReferenceEqualityComparer.Instance);
            var bombTracks=new HashSet<object>(ReferenceEqualityComparer.Instance);
            var chainTracks=new HashSet<object>(ReferenceEqualityComparer.Instance);
            var wallTracks=new HashSet<object>(ReferenceEqualityComparer.Instance);
            int sharedGameplayObjects=0;
            int playerBindings=0,sharedNotes=0;var players=new HashSet<object>(ReferenceEqualityComparer.Instance);
            int parentEvents=0;
            var parentEdges=new Dictionary<object,HashSet<object>>(ReferenceEqualityComparer.Instance);
            IDictionary? nativeTracks=null;
            // Walls stay unchanged in paired row preparation. For note-only
            // binding, keep wall track assignments but omit other wall metadata
            // whose Quaternion consumers require Unity.
            var bindingRoot=(JObject)input.Root.DeepClone();
            bool parentRegistryOnly=events.Any(e=>(string?)e["t"]=="AssignTrackParent");
            int bindingEventsRemoved=0;
            if(parentRegistryOnly)
                foreach(var ev in ((JArray)bindingRoot["customData"]!["customEvents"]!).Where(e=>(string?)e["t"] is not ("AssignPlayerToTrack" or "AssignTrackParent")).ToArray())
                {ev.Remove();bindingEventsRemoved++;}
            int sanitizedWalls=0;
            foreach(var wall in (bindingRoot["obstacles"]??new JArray()).Concat(bindingRoot["customData"]?["fakeObstacles"]??new JArray()))
                if(wall["customData"] is JObject metadata)
                {
                    foreach(var property in metadata.Properties().Where(p=>p.Name is not ("track" or "_track" or "NE_fake")).ToArray())property.Remove();
                    sanitizedWalls++;
                }
            var bindingMap=load(bindingRoot,input.Bpm);
            bool bindingRows=JToken.DeepEquals(Snapshot(original),Snapshot(bindingMap));
            var bindingReport=JObject.FromObject(HeckMapChecks.Run(gameRoot,bindingMap,input.Bpm,
                captureTracks:tracks=>nativeTracks=tracks,capture:(id,data)=> {
                    if(id!="NoodleExtensions")return;
                    var boundEvents=(IDictionary)data.GetType().GetProperty("CustomEventCustomDatas",flags)!.GetValue(data)!;
                    foreach(DictionaryEntry entry in boundEvents)
                    {
                        if(entry.Value!.GetType().Name.Contains("PlayerTrack",StringComparison.Ordinal))
                        {
                            var track=entry.Value.GetType().GetProperty("Track",flags)!.GetValue(entry.Value)!;
                            if(nativeTracks==null||!nativeTracks.Values.Cast<object>().Any(t=>ReferenceEquals(t,track)))throw new InvalidDataException("Player event track is not registry-owned");
                            players.Add(track);playerBindings++;
                        }
                        if(entry.Value!.GetType().Name=="NoodleParentTrackEventData")
                        {
                            var parent=entry.Value.GetType().GetProperty("ParentTrack",flags)!.GetValue(entry.Value)!;
                            var children=((IEnumerable)entry.Value.GetType().GetProperty("ChildrenTracks",flags)!.GetValue(entry.Value)!).Cast<object>().ToArray();
                            if(nativeTracks==null||new[]{parent}.Concat(children).Any(t=>!nativeTracks.Values.Cast<object>().Any(v=>ReferenceEquals(v,t))))
                                throw new InvalidDataException("Parent event references are not registry-owned");
                            if(!parentEdges.TryGetValue(parent,out var links))parentEdges[parent]=links=new HashSet<object>(ReferenceEqualityComparer.Instance);
                            links.UnionWith(children);parentEvents++;
                        }
                    }
                    var objects=(IDictionary)data.GetType().GetProperty("ObjectCustomDatas",flags)!.GetValue(data)!;
                    foreach(DictionaryEntry entry in objects)
                        if(entry.Value!.GetType().GetProperty("Track",flags)?.GetValue(entry.Value) is IEnumerable assigned)
                        {
                            var references=assigned.Cast<object>().ToArray();
                            if(references.Any(players.Contains))sharedGameplayObjects++;
                            if(entry.Key is NoteData note)
                            {
                                if(references.Any(players.Contains))sharedNotes++;
                                ((int)note.colorType is 0 or 1?colorTracks:bombTracks).UnionWith(references);
                            }
                            else if(entry.Key is SliderData)chainTracks.UnionWith(references);
                            else if(entry.Key is ObstacleData)wallTracks.UnionWith(references);
                        }
                }));
            bool bindings=(int)bindingReport["failed"]! ==0&&playerBindings==removed&&(sharedGameplayObjects>0)==input.Shared;
            bool rows=JToken.DeepEquals(Snapshot(original),Snapshot(reduced));
            bool metrics=Comparison.Diff(Analyze(original),Analyze(reduced)).Count==0;
            var selection=selections.TryGetValue(input.Name,out var found)?found:new MapCase{Characteristic="Standard",Difficulty="Expert",File="map.dat"};
            int rank=Array.IndexOf(new[]{"Easy","Normal","Hard","Expert","ExpertPlus"},selection.Difficulty);
            var info=JObject.Parse("""{"version":"4.0.1","audio":{"songDuration":300},"difficultyBeatmaps":[]}""");
            info["audio"]!["bpm"]=input.Bpm;
            info["difficultyBeatmaps"]=new JArray(new JObject{["characteristic"]=selection.Characteristic,["difficulty"]=selection.Difficulty,
                ["beatmapDataFilename"]=selection.File,["customData"]=new JObject{["requirements"]=new JArray("Noodle Extensions")}});
            var own=SelectedMapAnalyzer.Load(new SelectedMapRequest("player-rows",selection.Characteristic,selection.Difficulty,rank,"",
                features:new MenuVisibility().Features,documents:new MapDocuments(info.ToString(),source,file:selection.File)));
            bool ownAvailable=own.NoteError==null;
            var productionDifferences=ownAvailable?Comparison.Diff(Analyze(original),own.Corrected):new Dictionary<string,object>();
            bool production=!ownAvailable||productionDifferences.Count==0;
            if(controlAvailability.TryGetValue(input.Name,out bool expectedOwn))production&=ownAvailable==expectedOwn;
            else if(ownAvailable)productionRealAvailable++;
            int sharedBombNoteReferences=colorTracks.Count(bombTracks.Contains);
            bool bombBindings=!bombSharing.TryGetValue(input.Name,out bool expectedShared)||(sharedBombNoteReferences>0)==expectedShared;
            int sharedChainNoteReferences=colorTracks.Count(chainTracks.Contains);
            int sharedWallNoteReferences=colorTracks.Count(wallTracks.Contains);
            var descendants=new HashSet<object>(ReferenceEqualityComparer.Instance);var pending=new Queue<object>(players);
            while(pending.Count>0)
                if(parentEdges.TryGetValue(pending.Dequeue(),out var children))foreach(var child in children)if(descendants.Add(child))pending.Enqueue(child);
            descendants.ExceptWith(players);
            int descendantNoteTracks=colorTracks.Count(descendants.Contains),descendantBombTracks=bombTracks.Count(descendants.Contains),descendantWallTracks=wallTracks.Count(descendants.Contains);
            bool parentBindings=!parentSharing.TryGetValue(input.Name,out int expectedDescendants)||descendantNoteTracks==expectedDescendants;
            bool chainBindings=!chainSharing.TryGetValue(input.Name,out bool expectedChain)||(sharedChainNoteReferences>0)==expectedChain;
            bool unchanged=input.Root.ToString()==source;bool pass=bindings&&bindingRows&&rows&&metrics&&unchanged&&production&&bombBindings&&chainBindings&&parentBindings;
            bool? parentProbeAvailable=null,parentProbeRows=null,parentProbeMetrics=null;string? parentProbeError=null;
            bool? bombProbeAvailable=null,bombProbeRows=null,bombProbeMetrics=null;string? bombProbeError=null;
            int detachedBombs=0;var bombFields=new HashSet<string>(StringComparer.Ordinal);
            if(parentRegistryOnly&&selections.ContainsKey(input.Name))
            {
                var probe=(JObject)input.Root.DeepClone();var probeEvents=(JArray)probe["customData"]!["customEvents"]!;
                var playerNames=probeEvents.Where(e=>(string?)e["t"]=="AssignPlayerToTrack").Select(e=>(string?)e["d"]?["track"]).Where(n=>n!=null).ToHashSet(StringComparer.Ordinal);
                foreach(var ev in probeEvents.Where(e=>(string?)e["t"]=="AssignPlayerToTrack"
                    ||(string?)e["t"]=="AssignTrackParent"&&playerNames.Contains((string?)e["d"]?["parentTrack"])
                    ||(string?)e["t"]=="AnimateTrack"&&e["d"]?["track"]?.Type==JTokenType.String&&playerNames.Contains((string?)e["d"]?["track"])).ToArray())ev.Remove();
                parentProbeRows=JToken.DeepEquals(Snapshot(original),Snapshot(load(probe,input.Bpm)));
                var nominalProbe=SelectedMapAnalyzer.Load(new SelectedMapRequest("player-parent-probe",selection.Characteristic,selection.Difficulty,rank,"",features:new MenuVisibility().Features,
                    documents:new MapDocuments(info.ToString(),probe.ToString(),file:selection.File)));
                parentProbeAvailable=nominalProbe.NoteError==null;parentProbeError=nominalProbe.NoteError;
                if(parentProbeAvailable==true)parentProbeMetrics=Comparison.Diff(Analyze(original),nominalProbe.Corrected).Count==0;
                pass&=parentProbeRows==true&&parentProbeMetrics!=false;
                var bombProbe=(JObject)probe.DeepClone();
                foreach(var bomb in bombProbe["bombNotes"]??new JArray())
                    if(bomb["customData"] is JObject data&&data.Property("track") is {} track)
                    {
                        foreach(var property in data.Properties())bombFields.Add(property.Name);
                        track.Remove();detachedBombs++;
                    }
                bombProbeRows=JToken.DeepEquals(Snapshot(original),Snapshot(load(bombProbe,input.Bpm)));
                var bombResult=SelectedMapAnalyzer.Load(new SelectedMapRequest("player-parent-bomb-probe",selection.Characteristic,selection.Difficulty,rank,"",features:new MenuVisibility().Features,
                    documents:new MapDocuments(info.ToString(),bombProbe.ToString(),file:selection.File)));
                bombProbeAvailable=bombResult.NoteError==null;bombProbeError=bombResult.NoteError;
                if(bombProbeAvailable==true)bombProbeMetrics=Comparison.Diff(Analyze(original),bombResult.Corrected).Count==0;
                pass&=bombProbeRows==true&&bombProbeMetrics!=false;
            }
            object? clockEvidence=null;bool? clockObjectsUnchanged=null;
            if(parentRegistryOnly&&selections.ContainsKey(input.Name))
            {
                string ClockObjectHash()
                {
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    foreach(var item in OracleBridge.GetItems(original).OfType<BeatmapObjectData>())
                    {
                        var fields=new JObject();
                        foreach(var property in item.GetType().GetProperties(BindingFlags.Instance|BindingFlags.Public).Where(p=>p.GetIndexParameters().Length==0).OrderBy(p=>p.Name,StringComparer.Ordinal))
                        {
                            var type=Nullable.GetUnderlyingType(property.PropertyType)??property.PropertyType;
                            if(type.IsPrimitive||type.IsEnum||type==typeof(string))fields[property.Name]=property.GetValue(item) is {} value?JToken.FromObject(value):JValue.CreateNull();
                        }
                        var metadata=item.GetType().GetProperty("customData")?.GetValue(item);
                        var row=new JObject{["type"]=item.GetType().FullName,["fields"]=fields,["metadata"]=metadata==null?JValue.CreateNull():JToken.FromObject(metadata)};
                        hash.AppendData(Encoding.UTF8.GetBytes(row.ToString(Newtonsoft.Json.Formatting.None)+"\n"));
                    }
                    return Convert.ToHexString(hash.GetHashAndReset());
                }
                string beforeClock=ClockObjectHash();
                clockEvidence=NoodlePlayerClockChecks.Run(gameRoot,input.Root,sourceInfos[input.Name],original,selection,input.Bpm);
                clockObjectsUnchanged=beforeClock==ClockObjectHash();
                pass&=(int)JObject.FromObject(clockEvidence)["failed"]! ==0&&clockObjectsUnchanged==true;
            }
            cases++;if(input.Shared)negativeControls++;if(!pass)failed++;
            results.Add(new{input.Name,input.Shared,removed,playerBindings,parentRegistryOnly,bindingEventsRemoved,parentEvents,playerDescendantTracks=descendants.Count,descendantNoteTracks,descendantBombTracks,descendantWallTracks,parentBindings,sharedNotes,sanitizedWalls,bindingRows,bindings,rows,metrics,unchanged,sharedGameplayObjects,sharedBombNoteReferences,bombBindings,sharedChainNoteReferences,chainBindings,sharedWallNoteReferences,ownAvailable,ownError=own.NoteError,production,productionDifferences,parentProbeAvailable,parentProbeRows,parentProbeMetrics,parentProbeError,detachedBombs,bombFields=bombFields.Order(StringComparer.Ordinal).ToArray(),bombProbeAvailable,bombProbeRows,bombProbeMetrics,bombProbeError,clockEvidence,clockObjectsUnchanged,pass,bindingReport});
        }
        var dependencies=new[]{"Plugins/CustomJSONData.dll","Plugins/NoodleExtensions.dll","Plugins/Heck.dll","Plugins/Chroma.dll",
            "Plugins/MappingExtensions.dll","Beat Saber_Data/Managed/DataModels.dll","Beat Saber_Data/Managed/Main.dll","Beat Saber_Data/Managed/Core.dll"}.Select(file=>new{file,sha256=Comparison.HashFile(Path.Combine(gameRoot,file))}).ToArray();
        return new{cases,realCases=real,negativeControls,productionRealAvailable,failed,sources,dependencies,results,
            scope="Actual custom loader/rows and note-only Heck/Noodle/Chroma binding registries. Real and fake wall metadata restricted to track/fake assignments for binding; parent inputs retain only player/parent events for registry evidence, with removal counts and note-row parity. Paired full-source rows omit only AssignPlayerToTrack. Additional counterfactual parent/player removal and bomb-track detachment compare altered copies against original native rows/metrics; their availability is not original-source admission. Parent inputs include colored-note/bomb spawn-jump envelopes under six isolated jump policies, controlled base no-cut jump and arc phase callbacks, with individual host boundaries; not full cut/collision/despawn lifetime. Registry-owned parent/child identities and cycle-bounded descendants checked; no Unity parenting, animation/physical neutrality, dispatch ordering or wall admission."};
    }
}
