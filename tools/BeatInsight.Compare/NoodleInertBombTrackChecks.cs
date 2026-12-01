using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleInertBombTrackChecks
{
    internal static object Run(Func<JObject,float,BeatmapData> load)
    {
        int cases=0,failed=0;var failures=new List<object>();
        try
        {
            NoodleRowBridge.MappingFirst=true;
            foreach(int direction in new[]{0,1,4,8})foreach(bool sameTime in new[]{false,true})
            foreach(bool coordinates in new[]{false,true})foreach(bool parentContext in new[]{false,true})foreach(float speed in new[]{14f,16f})foreach(float offset in new[]{-.78f,-.782f,0f})
            {
                var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1},{"b":2.04,"x":1,"y":1,"c":0,"d":1},{"b":4,"x":3,"y":0,"c":1,"d":8}],"bombNotes":[{"b":2,"x":1,"y":0,"customData":{"track":"bombs"}}],"sliders":[],"burstSliders":[],"obstacles":[],"customData":{"environment":[{"id":"fixture","lookupMethod":"Exact","track":"scene"}],"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"scene","duration":1,"offsetPosition":[[0,1,0,0],[0,2,0,1]]}}]}}""");
                root["colorNotes"]![0]!["d"]=direction;root["bombNotes"]![0]!["b"]=sameTime?2:2.02;
                var data=(JObject)root["bombNotes"]![0]!["customData"]!;data["noteJumpMovementSpeed"]=speed;data["noteJumpStartBeatOffset"]=offset;
                if(parentContext)
                {
                    root["customData"]!["environment"]=new JArray();
                    ((JArray)root["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"scene-root","childrenTracks":["scene"]}}"""));
                }
                if(coordinates)data["coordinates"]=new JArray(-.5,0);
                string source=root.ToString();var neutral=(JObject)root.DeepClone();((JObject)neutral["bombNotes"]![0]!["customData"]!).Remove("track");
                var docs=MapDocuments.Bundled(source,null,120,12,"Standard","Expert");var info=JObject.Parse(docs.InfoJson);
                info["difficultyBeatmaps"]![0]!["customData"]=new JObject{["requirements"]=new JArray("Noodle Extensions")};
                var own=SelectedMapAnalyzer.Load(new SelectedMapRequest("inert-bomb-native","Standard","Expert",3,"",features:new MenuVisibility().Features,documents:new MapDocuments(info.ToString(),source,file:docs.File)));
                foreach(string composition in new[]{"noodle","mapping-first/postfix-first","mapping-first/postfix-last"})foreach(bool mirror in new[]{false,true})
                {
                    NoodleRowBridge.CombinedMapping=composition!="noodle";NoodleRowBridge.MappingPostfixFirst=composition.EndsWith("postfix-first",StringComparison.Ordinal);
                    NoteData[] Rows(JObject value)
                    {var notes=OracleBridge.GetItems(load(value,120)).OfType<NoteData>().ToArray();if(mirror)foreach(var n in notes)n.Mirror(4);return notes;}
                    var original=Rows(root);var reduced=Rows(neutral);
                    JArray Snapshot(NoteData[] notes)=>JArray.FromObject(notes.Select(n=>new{n.time,n.lineIndex,n.noteLineLayer,n.colorType,n.cutDirection,n.cutDirectionAngleOffset,n.scoringType}));
                    AnalysisResult Analyze(NoteData[] notes)=>CompatibleAnalysis.Analyze(new MapInput{Duration=12,Notes=notes.Where(n=>(int)n.scoringType>0).Select(n=>new MapNote{
                        Time=n.time,X=n.lineIndex,Y=(int)n.noteLineLayer,Color=(int)n.colorType,Direction=(int)n.cutDirection,ScoringType=(int)n.scoringType}).ToArray()},reproduceKnownDefects:false);
                    var expected=Analyze(original);bool rows=JToken.DeepEquals(Snapshot(original),Snapshot(reduced));
                    bool metrics=Comparison.Diff(expected,Analyze(reduced)).Count==0;
                    bool production=own.NoteError==null&&(mirror||Comparison.Diff(expected,own.Corrected).Count==0);
                    bool pass=rows&&metrics&&production&&source==root.ToString();cases++;
                    if(!pass){failed++;failures.Add(new{direction,sameTime,coordinates,parentContext,speed,offset,composition,mirror,rows,metrics,production,error=own.NoteError});}
                }
            }
        }
        finally{NoodleRowBridge.CombinedMapping=false;}
        return new{cases,failed,failures,scope="Actual custom v3 loader/rows, three explicit Noodle/Mapping compositions and controlled mirror. Original inert bomb track versus track-only removal, including same-row neighbors, coordinates and source NJS/offset variants. Admitted production nominal counters compared; no bomb omission, Unity pose, active event, parent or physical collider proof."};
    }
}
