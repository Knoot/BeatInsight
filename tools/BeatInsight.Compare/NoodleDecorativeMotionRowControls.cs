using System.Collections;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleDecorativeMotionRowControls
{
    internal static object Run(Func<JObject,float,BeatmapData> load)
    {
        const AnalysisFeatures features=AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median|AnalysisFeatures.FirstNotes|AnalysisFeatures.Density;
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        int cases=0,failed=0;var failures=new List<object>();
        try
        {
            foreach(int direction in new[]{0,4,8})foreach(int motion in new[]{0,1,2,3})
            foreach(bool fakeBomb in new[]{false,true})foreach(bool array in new[]{false,true})foreach(bool arc in new[]{false,true})
            foreach(bool sameBeat in new[]{false,true})foreach(bool reverse in new[]{false,true})foreach(bool shared in new[]{false,true})
            {
                var notes=JArray.Parse("""[{"b":2,"x":0,"y":0,"c":0,"d":1},{"b":2.1,"x":1,"y":1,"c":0,"d":1},{"b":4,"x":2,"y":0,"c":1,"d":8}]""");notes[0]["d"]=direction;
                if(shared)notes[0]["customData"]=new JObject{["track"]="decorative"};
                var fake=JObject.Parse("""{"b":2,"x":2,"y":2,"c":0,"d":8,"customData":{"NE_fake":true}}""");
                fake["b"]=sameBeat?2:6;
                var metadata=(JObject)fake["customData"]!;
                if(motion==0)metadata["animation"]=JObject.Parse("""{"definitePosition":[[0,10,500,0]],"scale":[[20,20,20,0],[20,20,20,0.49]]}""");
                if(motion==1){metadata["worldRotation"]=new JArray(30,45,90);metadata["disableNoteLook"]=true;metadata["disableNoteGravity"]=true;}
                if(motion==2)metadata["track"]="decorative";
                if(motion==3){metadata["_disableNoteGravity"]=false;metadata["uninteractable"]=true;}
                if(!array)notes.Insert(1,fake);
                if(reverse)notes=new JArray(notes.Reverse().Select(n=>n.DeepClone()));
                var root=new JObject {["version"]="3.3.0",["colorNotes"]=notes,["customData"]=JObject.Parse("""{"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"decorative","localRotation":[90,0,0]}}]}""")};
                if(array){metadata["NE_fake"]=false;root["customData"]!["fakeColorNotes"]=new JArray(fake);}
                if(fakeBomb)root["customData"]!["fakeBombNotes"]=JArray.Parse("""[{"b":4,"x":2,"y":0,"customData":{"track":"decorative","animation":{"definitePosition":[[0,10,500,0]],"scale":[[50,50,50,0]]},"disableNoteGravity":true}}]""");
                if(arc)root["sliders"]=JArray.Parse("""[{"b":2,"x":0,"y":0,"c":0,"d":1,"tb":4,"tx":2,"ty":0,"tc":8}]""");
                string json=root.ToString();
                var own=LocalMap.LoadDocuments(new MapDocuments(info,json,file:"map.dat"),"Standard","Expert",features,includeSwingWindowWalls:false);
                var expected=CompatibleAnalysis.Analyze(own.Input,reproduceKnownDefects:false,features:features);
                var real=own.Input.Notes.Where(n=>!n.IsFake).ToArray();
                foreach(string composition in new[]{"noodle","mapping-first/postfix-first","mapping-first/postfix-last"})
                {
                    NoodleRowBridge.CombinedMapping=composition!="noodle";NoodleRowBridge.MappingFirst=true;NoodleRowBridge.MappingPostfixFirst=composition.EndsWith("postfix-first",StringComparison.Ordinal);
                    var native=OracleBridge.GetItems(load(root,120)).OfType<NoteData>().Where(n=>(int)n.scoringType>0
                        &&((IDictionary)n.GetType().GetProperty("customData")!.GetValue(n)!)["NE_fake"] is not true).ToArray();
                    var actual=CompatibleAnalysis.Analyze(new MapInput{Duration=12,Notes=native.Select(n=>new MapNote{Time=n.time,Color=(int)n.colorType,Direction=(int)n.cutDirection,ScoringType=(int)n.scoringType}).ToArray()},reproduceKnownDefects:false,features:features);
                    bool inputs=native.Length==3&&real.Length==3&&native.Zip(real,(a,b)=>Math.Abs(a.time-b.Time)<1e-4&&(int)a.colorType==b.Color&&(int)a.cutDirection==b.Direction).All(x=>x);
                    bool bins=actual.LeftBins.SequenceEqual(expected.LeftBins)&&actual.RightBins.SequenceEqual(expected.RightBins),graph=actual.Segments.SequenceEqual(expected.Segments);
                    bool immutable=own.Json==json&&root.ToString()==json,unknown=own.HasNoodleGeometry&&real.All(n=>n.CutDirectionAngleOffset==null);
                    cases++;if(!inputs||!bins||!graph||!immutable||!unknown){failed++;if(failures.Count<12)failures.Add(new{direction,motion,fakeBomb,array,arc,sameBeat,reverse,composition,inputs,bins,graph,immutable,unknown});}
                }
            }
        }
        finally{NoodleRowBridge.CombinedMapping=false;}
        return new{cases,failed,failures,scope="Original fake visual/motion metadata through actual saved-data/custom converters and row compositions versus projected nominal metrics. Fake exclusion, source identity, bins/graph and unknown tilt only; no fake Transform simulation or real geometry admission"};
    }
}
