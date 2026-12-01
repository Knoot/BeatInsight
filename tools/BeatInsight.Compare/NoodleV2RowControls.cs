using System.Collections;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleV2RowControls
{
    internal static object Run(Func<JObject,float,BeatmapData> load)
    {
        const AnalysisFeatures features=AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median|AnalysisFeatures.FirstNotes|AnalysisFeatures.Density;
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":16},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        int cases=0,failed=0;var failures=new List<object>();
        JToken?[] positions={null,new JArray(),new JArray(-1.5,0),new JArray(-1.25,.25),new JArray(JValue.CreateNull(),1),new JArray(-5,4)};
        try
        {
            foreach(string version in new[]{"2.2.0","2.6.0"})foreach(int direction in new[]{0,1,4,8})
            for(int position=0;position<positions.Length;position++)foreach(int fakeMode in new[]{0,1,2})
            foreach(bool change in new[]{false,true})foreach(bool reverse in new[]{false,true})foreach(bool entry in new[]{false,true})
            {
                JObject Note(float beat,int x,int y,int color)=>new(){["_time"]=beat,["_lineIndex"]=x,["_lineLayer"]=y,["_type"]=color,["_cutDirection"]=direction};
                var first=Note(2,0,0,0);var second=Note(2,2,2,0);
                if(positions[position]!=null)first["_customData"]=new JObject {["_position"]=positions[position]!.DeepClone()};
                if(entry)
                {
                    if(first["_customData"] is not JObject)first["_customData"]=new JObject();
                    first["_customData"]!["_animation"]=new JObject{["_position"]=new JArray(new JArray(-1.5,-.5,0,-.99f),new JArray(0,0,0,.3f,"easeInOutCirc"))};
                }
                var notes=new JArray(first,second,Note(2,1,1,1),Note(4,2,1,1),Note(6,0,0,0));
                if(fakeMode!=0)
                {
                    var fake=Note(fakeMode==1?2:1,1,1,0);fake["_customData"]=new JObject {["_fake"]=true,["_position"]=new JArray(.5,1.25)};
                    notes.Insert(fakeMode==1?1:0,fake);
                }
                if(reverse)notes=new JArray(notes.Reverse().Select(n=>n.DeepClone()));
                var root=new JObject {["_version"]=version,["_notes"]=notes,["_obstacles"]=new JArray(),["_sliders"]=new JArray(),
                    ["_events"]=change?new JArray(new JObject {["_time"]=3,["_type"]=100,["_value"]=180,["_floatValue"]=180}):new JArray()};
                string json=root.ToString();
                var own=LocalMap.LoadDocuments(new MapDocuments(info,json,file:"map.dat"),"Standard","Expert",features,includeSwingWindowWalls:false);
                var expected=CompatibleAnalysis.Analyze(own.Input,reproduceKnownDefects:false,features:features);
                var ownNotes=own.Input.Notes.Where(n=>!n.IsFake).ToArray();
                foreach(string composition in new[]{"noodle","mapping-first/postfix-first","mapping-first/postfix-last"})
                {
                    NoodleRowBridge.CombinedMapping=composition!="noodle";NoodleRowBridge.MappingFirst=true;NoodleRowBridge.MappingPostfixFirst=composition.EndsWith("postfix-first",StringComparison.Ordinal);
                    var native=OracleBridge.GetItems(load(root,120)).OfType<NoteData>()
                        .Where(n=>((IDictionary)n.GetType().GetProperty("customData")!.GetValue(n)!)["_fake"] is not true&&(int)n.scoringType>0).ToArray();
                    var input=new MapInput {Duration=own.Input.Duration,Notes=native.Select(n=>new MapNote {Time=n.time,X=n.lineIndex,Y=(int)n.noteLineLayer,
                        Color=(int)n.colorType,Direction=(int)n.cutDirection,ScoringType=(int)n.scoringType}).ToArray()};
                    var actual=CompatibleAnalysis.Analyze(input,reproduceKnownDefects:false,features:features);
                    bool inputs=native.Length==ownNotes.Length&&native.Zip(ownNotes,(a,b)=>Math.Abs(a.time-b.Time)<1e-4
                        &&a.lineIndex==b.X&&(int)a.noteLineLayer==b.Y&&(int)a.colorType==b.Color&&(int)a.cutDirection==b.Direction
                        &&(int)a.scoringType==b.ScoringType).All(x=>x);
                    bool angles=native.Length==ownNotes.Length&&native.Zip(ownNotes,(a,b)=>!b.CutDirectionAngleOffset.HasValue||Math.Abs(a.cutDirectionAngleOffset-b.CutDirectionAngleOffset.Value)<1e-4).All(x=>x);
                    bool bins=actual.LeftBins.SequenceEqual(expected.LeftBins)&&actual.RightBins.SequenceEqual(expected.RightBins),graph=actual.Segments.SequenceEqual(expected.Segments);
                    bool source=root.ToString()==json&&own.Json==json;
                    cases++;
                    if(!inputs||!angles||!bins||!graph||!source)
                    {
                        failed++;if(failures.Count<12)failures.Add(new{version,direction,position,fakeMode,change,reverse,entry,composition,inputs,angles,bins,graph,source});
                    }
                }
            }
        }
        finally{NoodleRowBridge.CombinedMapping=false;}
        return new{cases,failed,failures,scope="Installed custom v2 preconversion/converters and explicit Noodle/Mapping row compositions. Notes-only, no arcs; fake placement, coordinates, BPM and unsorted inputs. No Unity Transform or live execution trace"};
    }
}
