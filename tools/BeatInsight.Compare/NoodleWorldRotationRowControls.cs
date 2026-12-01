using System.Collections;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleWorldRotationRowControls
{
    internal static object Run(Func<JObject,float,BeatmapData> load)
    {
        const AnalysisFeatures features=AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median|AnalysisFeatures.FirstNotes|AnalysisFeatures.Density;
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        int cases=0,failed=0;var failures=new List<object>();
        try
        {
            foreach(var rotation in new[]{new JArray(0,0,0),new JArray(0,30,0),new JArray(-15,0,0),new JArray(0,0,90),new JArray(12,23,34)})
            foreach(int direction in new[]{0,1,4,8})foreach(bool arc in new[]{false,true})
            foreach(bool sceneRotation in new[]{false,true})foreach(bool fake in new[]{false,true})foreach(bool change in new[]{false,true})foreach(bool reverse in new[]{false,true})foreach(bool trackRotation in new[]{false,true})
            {
                var notes=JArray.Parse("""[{"b":2,"x":0,"y":0,"c":0,"d":1},{"b":2,"x":1,"y":1,"c":0,"d":1},{"b":2.1,"x":2,"y":0,"c":1,"d":0},{"b":2.2,"x":3,"y":2,"c":0,"d":0},{"b":4,"x":1,"y":0,"c":0,"d":1}]""");
                notes[0]["d"]=direction;
                notes[0]["customData"]=new JObject {["worldRotation"]=rotation.DeepClone(),["coordinates"]=new JArray(-1.75,.25)};
                if(trackRotation)notes[0]["customData"]!["track"]="orientation";
                if(fake)notes.Insert(1,JObject.Parse("""{"b":2,"x":2,"y":2,"c":0,"d":8,"customData":{"NE_fake":true}}"""));
                if(reverse)notes=new JArray(notes.Reverse().Select(n=>n.DeepClone()));
                var root=new JObject {["version"]="3.3.0",["colorNotes"]=notes,["obstacles"]=new JArray(),
                    ["bpmEvents"]=change?JArray.Parse("""[{"b":3,"m":180}]"""):new JArray()};
                if(sceneRotation)root["rotationEvents"]=JArray.Parse("""[{"b":1,"r":30},{"b":3,"e":1,"r":-15}]""");
                if(trackRotation)root["customData"]=new JObject{["customEvents"]=new JArray(new JObject{["b"]=0,["t"]="AnimateTrack",["d"]=new JObject{["track"]="orientation",["localRotation"]=rotation.DeepClone(),["repeat"]=2}})};
                if(arc)root["sliders"]=JArray.Parse("""[{"b":2,"c":0,"x":0,"y":0,"d":1,"tb":4,"tx":1,"ty":0,"tc":1,"customData":{"coordinates":[-1.75,0.25],"worldRotation":[0,-30,0]}}]""");
                if(direction==4&&reverse&&fake)root["_version"]="2.6.0"; // Inactive alias cannot reroute a canonical v3 map.
                string json=root.ToString();
                var own=LocalMap.LoadDocuments(new MapDocuments(info,json,file:"map.dat"),"Standard","Expert",features,includeSwingWindowWalls:false);
                var expected=CompatibleAnalysis.Analyze(own.Input,reproduceKnownDefects:false,features:features);
                var ownNotes=own.Input.Notes.Where(n=>!n.IsFake).ToArray();
                foreach(string composition in new[]{"noodle","mapping-first/postfix-first","mapping-first/postfix-last"})
                {
                    NoodleRowBridge.CombinedMapping=composition!="noodle";NoodleRowBridge.MappingFirst=true;NoodleRowBridge.MappingPostfixFirst=composition.EndsWith("postfix-first",StringComparison.Ordinal);
                    var native=OracleBridge.GetItems(load(root,120)).OfType<NoteData>()
                        .Where(n=>((IDictionary)n.GetType().GetProperty("customData")!.GetValue(n)!)["NE_fake"] is not true&&(int)n.scoringType>0&&(int)n.scoringType!=4&&(int)n.scoringType!=7).ToArray();
                    var input=new MapInput {Duration=own.Input.Duration,Notes=native.Select(n=>new MapNote {Time=n.time,X=n.lineIndex,Y=(int)n.noteLineLayer,
                        Color=(int)n.colorType,Direction=(int)n.cutDirection,ScoringType=(int)n.scoringType}).ToArray()};
                    var actual=CompatibleAnalysis.Analyze(input,reproduceKnownDefects:false,features:features);
                    bool inputs=native.Length==ownNotes.Length&&native.Zip(ownNotes,(a,b)=>Math.Abs(a.time-b.Time)<1e-4
                        &&(int)a.colorType==b.Color&&(int)a.cutDirection==b.Direction).All(x=>x);
                    bool bins=actual.LeftBins.SequenceEqual(expected.LeftBins)&&actual.RightBins.SequenceEqual(expected.RightBins),graph=actual.Segments.SequenceEqual(expected.Segments);
                    bool source=root.ToString()==json&&own.Json==json;
                    bool expectedUnknown=trackRotation||sceneRotation||rotation.Any(v=>(double)v!=0);
                    bool unknown=!expectedUnknown||own.HasNoodleGeometry&&own.Input.Notes.All(n=>n.CutDirectionAngleOffset==null);
                    cases++;
                    if(!inputs||!bins||!graph||!source||!unknown)
                    {
                        failed++;if(failures.Count<12)failures.Add(new{rotation,direction,arc,sceneRotation,fake,change,reverse,trackRotation,composition,inputs,bins,graph,source,unknown});
                    }
                }
            }
        }
        finally{NoodleRowBridge.CombinedMapping=false;}
        return new{cases,failed,failures,scope="Native saved-data/custom conversion and explicit row composition retain nominal time/color/direction bins and graph with worldRotation. No Quaternion/Transform/world first-note orientation proof"};
    }
}
