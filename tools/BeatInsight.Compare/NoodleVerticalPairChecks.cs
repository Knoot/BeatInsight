using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

// Counterfactual evidence only. Never used by production map admission.
static class NoodleVerticalPairChecks
{
    static bool Number(JToken? v,double min,double max)=>v!=null&&v.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)v)&&(double)v>=min&&(double)v<=max;
    static bool Vertical(JToken? v)
        =>NoodleVectorCurve.TryRead(v,out _)&&v is JArray frames&&frames.All(f=>f is JArray {Count:4 or 5} a
            &&(double)a[0]==0&&(double)a[2]==0);
    static JObject? Project(JObject root,out int pairs)
    {
        pairs=0;
        if((string?)root["version"]!="3.3.0"||root["customData"]?["customEvents"] is not JArray events
            ||root["colorNotes"] is not JArray notes)return null;
        var assignments=events.OfType<JObject>().Where(e=>(string?)e["t"]=="AssignPlayerToTrack").ToArray();
        if(assignments.Length!=1||!Number(assignments[0]["b"],0,0)||assignments[0]["d"] is not JObject {Count:1} assigned
            ||assigned["track"]?.Type!=JTokenType.String)return null;
        string player=(string)assigned["track"]!;
        var tracks=notes.Select(n=>n["customData"]?["track"]).Where(t=>t!=null).ToArray();
        if(tracks.Any(t=>t!.Type!=JTokenType.String))return null;
        var targets=tracks.Select(t=>(string)t!).Distinct(StringComparer.Ordinal).ToArray();
        if(targets.Length!=1||targets[0]==player)return null;
        string target=targets[0];
        var playerEvents=new List<(int Index,JObject Event)>();var noteEvents=new List<(int Index,JObject Event)>();
        for(int i=0;i<events.Count;i++)
        {
            if(events[i] is not JObject ev||ev.Properties().Any(p=>p.Name is not ("b" or "t" or "d"))
                ||!Number(ev["b"],0,1000000)||ev["d"] is not JObject data)return null;
            string? type=(string?)ev["t"];
            if(type=="AssignPlayerToTrack")continue;
            if(type!="AnimateTrack"||data["track"]?.Type!=JTokenType.String)return null;
            string name=(string)data["track"]!;
            if(name!=player&&name!=target)continue;
            // Keep the explicit initial zero offset for the existing production
            // guard. Everything else must be one of the paired Y translations.
            if(name==player&&Number(ev["b"],0,0)&&data["offsetPosition"]!=null
                &&NoodleVectorCurve.TryRead(data["offsetPosition"],out var zero)&&zero!.AlwaysZero)continue;
            string field=name==player?"position":"offsetPosition";
            if(data.Properties().Any(p=>p.Name!="track"&&p.Name!="duration"&&p.Name!=field)
                ||!Number(data["duration"],.000001,1000000)||!Vertical(data[field]))return null;
            (name==player?playerEvents:noteEvents).Add((i,ev));
        }
        if(playerEvents.Count==0||playerEvents.Count!=noteEvents.Count)return null;
        playerEvents.Sort((a,b)=>((double)a.Event["b"]!).CompareTo((double)b.Event["b"]!));
        noteEvents.Sort((a,b)=>((double)a.Event["b"]!).CompareTo((double)b.Event["b"]!));
        for(int i=0;i<playerEvents.Count;i++)
        {
            var p=playerEvents[i].Event;var n=noteEvents[i].Event;double delta=(double)n["b"]!-(double)p["b"]!;
            if(delta<0||delta>.01||(double)p["d"]!["duration"]! !=(double)n["d"]!["duration"]!)return null;
            var a=(JArray)p["d"]!["position"]!;var b=(JArray)n["d"]!["offsetPosition"]!;
            if(a.Count!=b.Count)return null;
            for(int j=0;j<a.Count;j++)
                if(!JToken.DeepEquals(new JArray(a[j].Skip(3)),new JArray(b[j].Skip(3))))return null;
        }
        var copy=(JObject)root.DeepClone();var reduced=(JArray)copy["customData"]!["customEvents"]!;
        foreach(int index in playerEvents.Concat(noteEvents).Select(e=>e.Index).OrderDescending())reduced.RemoveAt(index);
        pairs=playerEvents.Count;return copy;
    }
    internal static object Run(string gameRoot,Func<JObject,float,BeatmapData> load,string inventory)
    {
        var inputs=new List<(string Name,JObject Root,float Bpm,bool Expected,MapCase? Selection)>();
        var baseRoot=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"notes"}},{"b":4,"x":3,"y":0,"c":1,"d":0}],"customData":{"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"person","duration":0.05,"offsetPosition":[[0,0,0,0],[0,0,0,1]]}},{"b":0,"t":"AssignPlayerToTrack","d":{"track":"person"}},{"b":1,"t":"AnimateTrack","d":{"track":"person","duration":2,"position":[[0,0,0,0],[0,10,0,1,"easeInSine"]]}},{"b":1.001,"t":"AnimateTrack","d":{"track":"notes","duration":2,"offsetPosition":[[0,0,0,0],[0,16.6,0,1,"easeInSine"]]}}]}}""");
        foreach(string variant in new[]{"valid","shared-wall","x","z","late","duration","clock","repeat","named","parent"})
        {
            var root=(JObject)baseRoot.DeepClone();var events=(JArray)root["customData"]!["customEvents"]!;
            if(variant=="shared-wall")root["obstacles"]=JArray.Parse("""[{"b":2,"x":0,"y":0,"d":1,"w":1,"h":4,"customData":{"track":"notes","coordinates":[-2,0.5],"size":[1,4,0.2],"localRotation":[0,0,25]}}]""");
            if(variant=="x")events[3]["d"]!["offsetPosition"]![1]![0]=1;
            if(variant=="z")events[2]["d"]!["position"]![1]![2]=1;
            if(variant=="late")events[3]["b"]=1.1;
            if(variant=="duration")events[3]["d"]!["duration"]=3;
            if(variant=="clock")events[3]["d"]!["offsetPosition"]![1]![4]="easeOutSine";
            if(variant=="repeat")events[2]["d"]!["repeat"]=1;
            if(variant=="named")events[3]["d"]!["offsetPosition"]="curve";
            if(variant=="parent")events.Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"person","childrenTracks":["notes"]}}"""));
            inputs.Add((variant,root,120,variant is "valid" or "shared-wall",null));
        }
        var sources=new List<object>();int real=0;
        foreach(var item in JArray.Parse(File.ReadAllText(inventory)))
        {
            var selected=item.ToObject<MapCase>()!;var info=LocalMap.Info(selected.Folder);string file=LocalMap.SafePath(selected.Folder,selected.File);
            string name=$"real-{real++}-{selected.Characteristic}-{selected.Difficulty}";
            inputs.Add((name,JObject.Parse(File.ReadAllText(file)),(float)(info["_beatsPerMinute"]??info["audio"]!["bpm"])!,true,selected));
            sources.Add(new{name,selected.Characteristic,selected.Difficulty,selected.File,sourceFileSha256=Comparison.HashFile(file),infoSha256=Comparison.Hash(info.ToString(Newtonsoft.Json.Formatting.None))});
        }
        int failed=0,accepted=0,projectedNotesAvailable=0,projectedRealNotesAvailable=0,productionRealAvailable=0;var results=new List<object>();
        foreach(var input in inputs)
        {
            string source=input.Root.ToString();var projected=Project(input.Root,out int pairs);
            bool pass=(projected!=null)==input.Expected;bool? rows=null,metrics=null;string? nextError=null;bool ownAvailable=false,productionAvailable=false;bool? wallDetachedAvailable=null,wallDetachedRows=null,wallDetachedMetrics=null;
            if(projected!=null)
            {
                accepted++;
                JArray Snapshot(BeatmapData map)=>JArray.FromObject(OracleBridge.GetItems(map).OfType<NoteData>().Select(n=>new{n.time,n.lineIndex,n.noteLineLayer,n.colorType,n.cutDirection,n.cutDirectionAngleOffset,n.scoringType}));
                MapNote[] Prepared(BeatmapData map)=>input.Root["burstSliders"] is JArray {Count:>0}
                    ?NoodleBurstProjection.Prepare(gameRoot,map,input.Bpm,densityOnly:true).Notes
                    :OracleBridge.GetItems(map).OfType<NoteData>().Where(n=>(int)n.scoringType>0&&(int)n.scoringType is not (4 or 7)).Select(n=>new MapNote{Time=n.time,X=n.lineIndex,Y=(int)n.noteLineLayer,Color=(int)n.colorType,Direction=(int)n.cutDirection,ScoringType=(int)n.scoringType}).ToArray();
                var original=load(input.Root,input.Bpm);var reduced=load(projected,input.Bpm);
                rows=JToken.DeepEquals(Snapshot(original),Snapshot(reduced));
                var expected=CompatibleAnalysis.Analyze(new MapInput{Duration=300,Notes=Prepared(original)},reproduceKnownDefects:false);
                var other=CompatibleAnalysis.Analyze(new MapInput{Duration=300,Notes=Prepared(reduced)},reproduceKnownDefects:false);
                metrics=Comparison.Diff(expected,other).Count==0;
                var selected=input.Selection??new MapCase{Characteristic="Standard",Difficulty="Expert",File="map.dat"};
                var docs=MapDocuments.Bundled(projected.ToString(),null,input.Bpm,300,selected.Characteristic,selected.Difficulty);
                var info=JObject.Parse(docs.InfoJson);info["difficultyBeatmaps"]![0]!["customData"]=new JObject{["requirements"]=new JArray("Noodle Extensions")};
                var own=SelectedMapAnalyzer.Load(new SelectedMapRequest("vertical-probe",selected.Characteristic,selected.Difficulty,Array.IndexOf(new[]{"Easy","Normal","Hard","Expert","ExpertPlus"},selected.Difficulty),"",features:new MenuVisibility().Features,
                    documents:new MapDocuments(info.ToString(),projected.ToString(),file:docs.File)));
                ownAvailable=own.NoteError==null;nextError=own.NoteError;
                if(!ownAvailable)
                {
                    var detached=(JObject)projected.DeepClone();
                    var actorNames=input.Root["colorNotes"]!.Select(n=>(string?)n["customData"]?["track"]).Where(n=>n!=null).Distinct().ToHashSet();
                    foreach(var wall in detached["obstacles"]??new JArray())
                        if(wall["customData"] is JObject wallData&&actorNames.Contains((string?)wallData["track"]))wallData.Remove("track");
                    var detachedNative=load(detached,input.Bpm);
                    wallDetachedRows=JToken.DeepEquals(Snapshot(original),Snapshot(detachedNative));
                    var detachedOwn=SelectedMapAnalyzer.Load(new SelectedMapRequest("vertical-wall-probe",selected.Characteristic,selected.Difficulty,Array.IndexOf(new[]{"Easy","Normal","Hard","Expert","ExpertPlus"},selected.Difficulty),"",features:new MenuVisibility().Features,
                        documents:new MapDocuments(info.ToString(),detached.ToString(),file:docs.File)));
                    wallDetachedAvailable=detachedOwn.NoteError==null;
                    wallDetachedMetrics=wallDetachedAvailable==true&&Comparison.Diff(expected,detachedOwn.Corrected).Count==0;
                    pass&=wallDetachedRows==true;
                    if(wallDetachedAvailable==true)pass&=wallDetachedMetrics==true;
                }

                var production=SelectedMapAnalyzer.Load(new SelectedMapRequest("vertical-production",selected.Characteristic,selected.Difficulty,Array.IndexOf(new[]{"Easy","Normal","Hard","Expert","ExpertPlus"},selected.Difficulty),"",features:new MenuVisibility().Features,
                    documents:new MapDocuments(info.ToString(),source,file:docs.File)));
                productionAvailable=production.NoteError==null;
                if(productionAvailable){pass&=Comparison.Diff(expected,production.Corrected).Count==0;if(input.Selection!=null)productionRealAvailable++;}
                if(input.Selection==null)pass&=productionAvailable;

                if(ownAvailable){projectedNotesAvailable++;if(input.Selection!=null)projectedRealNotesAvailable++;pass&=Comparison.Diff(expected,own.Corrected).Count==0;}
                pass&=rows==true&&metrics==true;
            }
            pass&=input.Root.ToString()==source;if(!pass)failed++;
            results.Add(new{input.Name,input.Expected,pairs,accepted=projected!=null,rows,metrics,ownAvailable,productionAvailable,nextError,wallDetachedAvailable,wallDetachedRows,wallDetachedMetrics,pass});
        }
        return new{schemaVersion=1,profileVersion=LocalMap.AnalysisProfileVersion,cases=inputs.Count,realCases=real,accepted,projectedNotesAvailable,projectedRealNotesAvailable,productionRealAvailable,failed,sources,results,
            toolSha256=Comparison.HashFile(typeof(NoodleVerticalPairChecks).Assembly.Location),formatsSha256=Comparison.HashFile(typeof(LocalMap).Assembly.Location),
            dependencies=new[]{"Plugins/CustomJSONData.dll","Plugins/NoodleExtensions.dll","Plugins/Heck.dll","Plugins/Chroma.dll","Plugins/MappingExtensions.dll","Beat Saber_Data/Managed/DataModels.dll"}.Select(file=>new{file,sha256=Comparison.HashFile(Path.Combine(gameRoot,file))}).ToArray(),
            scope="Counterfactual paired vertical-event removal only, original files untouched. Native loader/rows and nominal stream; Current production analyzer applied to the altered copy to expose later barriers and to original sources for guarded nominal comparison. Production original-source nominal metrics compared when admitted; no physical compensation, Unity player pose or runtime proof."};
    }
}
