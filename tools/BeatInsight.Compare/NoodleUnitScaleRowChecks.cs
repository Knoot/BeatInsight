using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

// Paired native row evidence only. No production scale admission or physical pose.
static class NoodleUnitScaleRowChecks
{
    internal static object Run(Func<JObject,float,BeatmapData> load,string inventory)
    {
        var inputs=new List<(string Name,JObject Root,float Bpm,bool Control)>();
        foreach(string version in new[]{"2.0.0","2.6.0"})
        foreach(int direction in new[]{0,1,4,8})foreach(bool reverse in new[]{false,true})
        foreach(bool tempo in new[]{false,true})foreach(int form in new[]{0,1,2,3,4,5,6})
        {
            var root=JObject.Parse("""{"_notes":[{"_time":2,"_lineIndex":0,"_lineLayer":0,"_type":0,"_cutDirection":1},{"_time":2,"_lineIndex":1,"_lineLayer":1,"_type":0,"_cutDirection":1},{"_time":2.1,"_lineIndex":2,"_lineLayer":0,"_type":1,"_cutDirection":0},{"_time":4,"_lineIndex":3,"_lineLayer":2,"_type":0,"_cutDirection":1}],"_events":[],"_obstacles":[]}""");
            root["_version"]=version;root["_notes"]![0]!["_cutDirection"]=direction;
            root["_notes"]![0]!["_customData"]=new JObject{["_position"]=new JArray(-1.75,.25),["_animation"]=new JObject{
                ["_scale"]=form==0?new JArray(1,1,1):form==1?new JArray(new JArray(1,1,1,0),new JArray(1,1,1,1)):form==2?new JArray(.5,2,-1):form==3?new JArray(.1,.2,.3):form==4?new JArray{new JArray(.1,.1,.1,0)}:
                    form==5?new JArray{new JArray(.1,.1,.1,.5)}:new JArray(0,1,1)}};
            if(tempo)root["_events"]=JArray.Parse("""[{"_time":3,"_type":100,"_value":180,"_floatValue":180}]""");
            if(reverse)root["_notes"]=new JArray(((JArray)root["_notes"]!).Reverse().Select(n=>n.DeepClone()));
            inputs.Add(($"v{version}-d{direction}-reverse{reverse}-tempo{tempo}-form{form}",root,120,form>=2));
        }
        int real=0;
        foreach(var item in JArray.Parse(File.ReadAllText(inventory)))
        {
            var selected=item.ToObject<MapCase>()!;var info=LocalMap.Info(selected.Folder);
            inputs.Add(("real-"+real++,JObject.Parse(File.ReadAllText(LocalMap.SafePath(selected.Folder,selected.File))),
                (float)(info["_beatsPerMinute"]??info["audio"]!["bpm"])!,false));
        }
        int cases=0,failed=0,nonunitControls=0;var results=new List<object>();
        try
        {
            NoodleRowBridge.MappingFirst=true;
            foreach(var input in inputs)
            {
                string source=input.Root.ToString();var projected=(JObject)input.Root.DeepClone();int removed=0;bool constantOnly=true;
                if(projected["version"]!=null||projected["_notes"] is not JArray notes
                    ||notes.Any(n=>(int?)n["_type"] is not (0 or 1))||projected["_sliders"] is JArray {Count:>0})
                    throw new InvalidDataException("Scale row audit requires canonical v2 real colored notes without sliders");
                foreach(var note in notes)
                    if(note["_customData"]?["_animation"] is JObject animation&&animation.Property("_scale") is { } scale)
                    {
                        bool Positive(IEnumerable<JToken> values)=>values.Count()==3&&values.All(v=>v.Type is (JTokenType.Integer or JTokenType.Float)
                            &&double.IsFinite((double)v)&&(double)v>=.000001&&(double)v<=1000000);
                        bool constant=scale.Value is JArray values&&(Positive(values)||values.Count==1&&values[0] is JArray {Count:4} frame
                            &&Positive(frame.Take(3))&&frame[3].Type is (JTokenType.Integer or JTokenType.Float)&&(double)frame[3]==0);
                        constantOnly&=constant;
                        scale.Remove();removed++;if(animation.Count==0)animation.Parent!.Remove();
                    }
                if(removed==0)throw new InvalidDataException("Scale row audit input has no scale");
                var info=JObject.Parse("""{"version":"4.0.1","audio":{"songDuration":300},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""");
                info["audio"]!["bpm"]=input.Bpm;
                var own=SelectedMapAnalyzer.Load(new SelectedMapRequest("unit-scale-audit","Standard","Expert",3,"",
                    features:AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median|AnalysisFeatures.FirstNotes|AnalysisFeatures.Density,
                    documents:new MapDocuments(info.ToString(),source,file:"map.dat")));
                bool admission=(own.NoteError==null)==constantOnly;
                foreach(string composition in new[]{"noodle","mapping-first/postfix-first","mapping-first/postfix-last"})
                foreach(bool mirror in new[]{false,true})
                {
                    NoodleRowBridge.CombinedMapping=composition!="noodle";
                    NoodleRowBridge.MappingPostfixFirst=composition.EndsWith("postfix-first",StringComparison.Ordinal);
                    NoteData[] Rows(JObject root)
                    {
                        var native=OracleBridge.GetItems(load(root,input.Bpm)).OfType<NoteData>().ToArray();
                        if(mirror)foreach(var note in native)note.Mirror(4);
                        return native;
                    }
                    var original=Rows(input.Root);var reduced=Rows(projected);
                    JArray Snapshot(NoteData[] rows)=>JArray.FromObject(rows.Select(n=>new{n.time,n.lineIndex,n.noteLineLayer,n.colorType,n.cutDirection,n.cutDirectionAngleOffset,n.scoringType}));
                    AnalysisResult Analyze(NoteData[] rows)=>CompatibleAnalysis.Analyze(new MapInput{Duration=300,Notes=rows.Select(n=>new MapNote{
                        Time=n.time,X=n.lineIndex,Y=(int)n.noteLineLayer,Color=(int)n.colorType,Direction=(int)n.cutDirection,
                        CutDirectionAngleOffset=n.cutDirectionAngleOffset,ScoringType=(int)n.scoringType}).ToArray()},reproduceKnownDefects:false);
                    bool rowsEqual=JToken.DeepEquals(Snapshot(original),Snapshot(reduced));
                    bool metricsEqual=Comparison.Diff(Analyze(original),Analyze(reduced)).Count==0;
                    bool unchanged=input.Root.ToString()==source;
                    bool production=!constantOnly||mirror||Comparison.Diff(Analyze(original),own.Corrected).Count==0;
                    cases++;if(input.Control)nonunitControls++;
                    bool pass=rowsEqual&&metricsEqual&&unchanged&&admission&&production;
                    if(!pass)failed++;
                    results.Add(new{input.Name,input.Control,composition,mirror,removed,notes=original.Length,rowsEqual,metricsEqual,unchanged,admission,production,pass});
                }
            }
        }
        finally {NoodleRowBridge.CombinedMapping=false;}
        return new{cases,realCases=real,nonunitControls,failed,results,
            scope="Paired installed v2 custom loader and explicit row compositions, then controlled NoteData mirror. Production nominal metrics compared for positive constant scale; multi-frame, nonzero frame-time and nonpositive scales remain rejected. Row invariance is not scale neutrality, animation sampling, Unity Transform/collider or runtime lifecycle proof."};
    }
}
