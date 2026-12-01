using System.Collections;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

// Counterfactual row evidence; source documents are never modified.
static class NoodleTrackScaleRowsChecks
{
    internal static object Run(Func<JObject,float,BeatmapData> load,string inventory)
    {
        var inputs=new List<(string Name,JObject Root,float Bpm,string Characteristic,string Difficulty)>();
        foreach(int direction in new[]{0,1,4,8})foreach(bool reverse in new[]{false,true})
        foreach(bool tempo in new[]{false,true})foreach(bool arrayTrack in new[]{false,true})foreach(int objectScale in new[]{0,1,2,3})
        {
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"size","coordinates":[-1.75,0.25]}},{"b":2,"x":1,"y":1,"c":0,"d":1},{"b":2.1,"x":2,"y":0,"c":1,"d":0},{"b":4,"x":3,"y":2,"c":0,"d":1}],"bombNotes":[],"sliders":[],"burstSliders":[],"obstacles":[],"customData":{"customEvents":[{"b":1,"t":"AnimateTrack","d":{"track":"size","duration":2,"scale":[[1,1,1,0],[0.5,0.5,0.5,1]]}}]}}""");
            root["colorNotes"]![0]!["d"]=direction;
            if(arrayTrack)
            {root["colorNotes"]![0]!["customData"]!["track"]=new JArray("size");root["customData"]!["customEvents"]![0]!["d"]!["track"]=new JArray("size");}
            if(objectScale>0)root["colorNotes"]![0]!["customData"]!["animation"]=new JObject{["scale"]=objectScale==1?new JArray(.2,.7,.7)
                :objectScale==2?new JArray{new JArray(.2,.7,.7,0)}:new JArray(new JArray(.2,.7,.7,0),new JArray(.7,.7,.7,.5))};
            if(reverse)root["colorNotes"]=new JArray(((JArray)root["colorNotes"]!).Reverse().Select(n=>n.DeepClone()));
            if(tempo)root["bpmEvents"]=JArray.Parse("""[{"b":3,"m":180}]""");
            inputs.Add(($"d{direction}-reverse{reverse}-tempo{tempo}-array{arrayTrack}-objectScale{objectScale}",root,120,"Standard","Expert"));
        }
        foreach(var input in inputs.ToArray())
        {
            var linked=(JObject)input.Root.DeepClone();var head=linked["colorNotes"]!.First(n=>(double)n["b"]! ==2&&(int)n["x"]! ==0);
            ((JObject)head["customData"]!).Remove("coordinates");head["customData"]!["disableNoteGravity"]=true;
            var tail=linked["colorNotes"]!.First(n=>(double)n["b"]! ==4);tail["customData"]=new JObject{["disableNoteGravity"]=true};
            linked["sliders"]=new JArray(new JObject{["b"]=2,["x"]=0,["y"]=0,["c"]=0,["d"]=(int)head["d"]!,["tb"]=4,["tx"]=3,["ty"]=2,["tc"]=1,["mu"]=1,["tmu"]=1,["m"]=0});
            inputs.Add((input.Name+"-linked-gravity",linked,input.Bpm,input.Characteristic,input.Difficulty));
            var junction=(JObject)linked.DeepClone();
            ((JArray)junction["colorNotes"]!).Add(JObject.Parse("""{"b":6,"x":2,"y":0,"c":0,"d":1,"customData":{"disableNoteGravity":true}}"""));
            ((JArray)junction["sliders"]!).Add(JObject.Parse("""{"b":4,"x":3,"y":2,"c":0,"d":1,"tb":6,"tx":2,"ty":0,"tc":1,"mu":1,"tmu":1,"m":0}"""));
            inputs.Add((input.Name+"-junction-gravity",junction,input.Bpm,input.Characteristic,input.Difficulty));
        }
        int real=0;var sources=new List<object>();
        foreach(var item in JArray.Parse(File.ReadAllText(inventory)))
        {
            var selected=item.ToObject<MapCase>()!;var info=LocalMap.Info(selected.Folder);
            sources.Add(new{selected.Characteristic,selected.Difficulty,selected.File,sha256=Comparison.HashFile(LocalMap.SafePath(selected.Folder,selected.File))});
            inputs.Add(("real-"+real++,JObject.Parse(File.ReadAllText(LocalMap.SafePath(selected.Folder,selected.File))),
                (float)(info["_beatsPerMinute"]??info["audio"]!["bpm"])!,selected.Characteristic,selected.Difficulty));
        }
        var results=new List<object>();int failed=0,productionAvailable=0;
        try
        {
            NoodleRowBridge.MappingFirst=true;
            foreach(var input in inputs)
            {
                string source=input.Root.ToString();var reduced=(JObject)input.Root.DeepClone();int removed=0,gravityFlags=0,objectScales=0;
                string[] Names(JToken? value)=>value is JArray array?array.Select(n=>(string)n!).ToArray():value?.Type==JTokenType.String?new[]{(string)value!}:Array.Empty<string>();
                var targets=input.Root["colorNotes"]!.SelectMany(n=>Names(n["customData"]?["track"])).ToHashSet(StringComparer.Ordinal);
                foreach(var note in reduced["colorNotes"]!)
                {
                    if(note["customData"] is JObject flags&&flags["disableNoteGravity"]?.Type==JTokenType.Boolean&&(bool)flags["disableNoteGravity"]!)
                    {flags.Remove("disableNoteGravity");gravityFlags++;}
                    if(note["customData"]?["animation"] is JObject animation&&animation.Property("scale") is {} scale)
                    {scale.Remove();objectScales++;if(animation.Count==0)animation.Parent!.Remove();}
                }
                foreach(var ev in reduced["customData"]!["customEvents"]!)
                    if((string?)ev["t"]=="AnimateTrack"&&ev["d"] is JObject data&&Names(data["track"]).Any(targets.Contains)&&data.Property("scale") is {} property)
                    {property.Remove();removed++;}
                foreach(string composition in new[]{"noodle","mapping-first/postfix-first","mapping-first/postfix-last"})foreach(bool mirror in new[]{false,true})
                {
                    NoodleRowBridge.CombinedMapping=composition!="noodle";NoodleRowBridge.MappingPostfixFirst=composition.EndsWith("postfix-first",StringComparison.Ordinal);
                    NoteData[] Rows(JObject root)
                    {var notes=OracleBridge.GetItems(load(root,input.Bpm)).OfType<NoteData>().ToArray();if(mirror)foreach(var n in notes)n.Mirror(4);return notes;}
                    var original=Rows(input.Root);var neutral=Rows(reduced);
                    JArray Snapshot(NoteData[] notes)=>JArray.FromObject(notes.Select(n=>new{n.time,n.lineIndex,n.noteLineLayer,n.colorType,n.cutDirection,n.cutDirectionAngleOffset,n.scoringType}));
                    AnalysisResult Analyze(NoteData[] notes)=>CompatibleAnalysis.Analyze(new MapInput{Duration=300,Notes=notes
                        .Where(n=>((IDictionary)n.GetType().GetProperty("customData")!.GetValue(n)!)["NE_fake"] is not true&&(int)n.scoringType>0&&(int)n.scoringType is not (4 or 7))
                        .Select(n=>new MapNote{Time=n.time,X=n.lineIndex,Y=(int)n.noteLineLayer,Color=(int)n.colorType,Direction=(int)n.cutDirection,ScoringType=(int)n.scoringType}).ToArray()},reproduceKnownDefects:false);
                    var expected=Analyze(original);bool rows=JToken.DeepEquals(Snapshot(original),Snapshot(neutral)),metrics=Comparison.Diff(expected,Analyze(neutral)).Count==0;
                    var docs=MapDocuments.Bundled(source,null,input.Bpm,300,input.Characteristic,input.Difficulty);
                    var info=JObject.Parse(docs.InfoJson);info["difficultyBeatmaps"]![0]!["customData"]=new JObject{["requirements"]=new JArray("Noodle Extensions")};
                    var own=SelectedMapAnalyzer.Load(new SelectedMapRequest("track-scale-native",input.Characteristic,input.Difficulty,
                        Array.IndexOf(new[]{"Easy","Normal","Hard","Expert","ExpertPlus"},input.Difficulty),"",features:new MenuVisibility().Features,documents:new MapDocuments(info.ToString(),source,file:docs.File)));
                    bool available=own.NoteError==null;bool? production=available&&!mirror?Comparison.Diff(expected,own.Corrected).Count==0:null;
                    if(available)productionAvailable++;
                    bool pass=removed>0&&rows&&metrics&&source==input.Root.ToString()&&available&&production!=false;
                    if(!pass)failed++;results.Add(new{input.Name,input.Characteristic,input.Difficulty,composition,mirror,removed,objectScales,gravityFlags,notes=original.Length,rows,metrics,available,own.NoteError,production,pass});
                }
            }
        }
        finally{NoodleRowBridge.CombinedMapping=false;}
        return new{cases=results.Count,realCases=real,failed,productionAvailable,sources,results,
            scope="Paired installed v3 saved loader, explicit row compositions and controlled mirror, original source versus removal of size-track scale and note gravity flags in a copy. Arc head/tail/junction roles included; native nominal counters compared with admitted production. No physical size/collider, track hierarchy, gravity trajectory or Unity lifecycle proof."};
    }
}
