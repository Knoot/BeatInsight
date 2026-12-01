using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

// Compare native preparation with/without object-local arc position animation.
// This is not an admission rule: downstream pose and scoring remain separate.
static class NoodleArcAnimationRowsChecks
{
    internal static object Run(Func<JObject,float,BeatmapData> load,string inventory)
    {
        int cases=0,failed=0,realCases=0,arcParseChecks=0,negativeControls=0,ownCases=0,combinedRefusals=0;var failures=new List<object>();var real=new List<object>();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var ctor=noodle.GetType("NoodleExtensions.NoodleSliderData",true)!.GetConstructors(flags).Single();
        var helperType=noodle.GetType("NoodleExtensions.Animation.AnimationHelper",true)!;
        var helper=Activator.CreateInstance(helperType,flags,null,new object[]{false},null)!;
        var offset=helperType.GetMethod("GetObjectOffset",flags)!;
        var curves=new[]{JArray.Parse("[0,2,1]"),JArray.Parse("[[0,2,1,0],[0,0,0,0.3]]"),
            JArray.Parse("[[0,2,1,0],[0,0,0,0.8]]"),JArray.Parse("[[0,4,3,-1],[0,0,0,0.39,\"easeOutCirc\"]]")};
        (JArray Snapshot,AnalysisResult Result,int Curves) Prepare(JObject root,float bpm)
        {
            var items=OracleBridge.GetItems(load(root,bpm)).ToArray();var notes=items.OfType<NoteData>().ToArray();int consumed=0;
            foreach(var slider in items.OfType<SliderData>())
            {
                var metadata=(IDictionary)slider.GetType().GetProperty("customData")!.GetValue(slider)!;
                if(metadata["animation"] is not IDictionary animation||animation["offsetPosition"]==null)continue;
                var p=ctor.GetParameters();var parsed=ctor.Invoke(new object[]{slider,metadata,bpm,Activator.CreateInstance(p[3].ParameterType)!,Activator.CreateInstance(p[4].ParameterType)!,false,false});
                object?[] args={parsed.GetType().GetProperty("AnimationObject",flags)!.GetValue(parsed),null,.25f,null,null,null,null,null,null,null};
                offset.Invoke(helper,args);
                if(args[3]==null||args.Skip(4).Any(v=>v!=null))throw new InvalidDataException("Arc fixture does not parse to position-only animation");
                consumed++;arcParseChecks++;
            }
            var snapshot=JArray.FromObject(notes.Select(n=>new{n.time,n.beat,n.lineIndex,n.noteLineLayer,n.colorType,n.cutDirection,n.cutDirectionAngleOffset,n.scoringType,n.rotation}));
            var realNotes=notes.Where(n=>((IDictionary)n.GetType().GetProperty("customData")!.GetValue(n)!)["NE_fake"] is not true&&(int)n.scoringType>0&&(int)n.scoringType!=4&&(int)n.scoringType!=7).ToArray();
            var input=new MapInput{Duration=realNotes.Length==0?0:realNotes.Max(n=>n.time)+1,
                Notes=realNotes.Select(n=>new MapNote{Time=n.time,X=n.lineIndex,Y=(int)n.noteLineLayer,Color=(int)n.colorType,Direction=(int)n.cutDirection,ScoringType=(int)n.scoringType}).ToArray()};
            return(snapshot,CompatibleAnalysis.Analyze(input,reproduceKnownDefects:false),consumed);
        }
        (bool Pass,int Notes,bool Bins,bool Graph,int Removed,bool Own) Compare(JObject root,float bpm,bool compareOwn=false,bool combinedBoundary=false)
        {
            string before=root.ToString();var plain=(JObject)root.DeepClone();int removed=0;
            foreach(var slider in plain["sliders"]??new JArray())
            {
                if(slider["customData"]?["animation"] is not JObject animation||animation["offsetPosition"]==null)continue;
                animation.Remove("offsetPosition");removed++;
                if(animation.Count==0)((JObject)slider["customData"]!).Remove("animation");
                if((bool?)slider["customData"]?["disableNoteGravity"]==true)((JObject)slider["customData"]!).Remove("disableNoteGravity");
            }
            foreach(var note in plain["colorNotes"]??new JArray())
                if(note["customData"] is JObject data&&data["animation"] is JObject animation&&animation["offsetPosition"] is JToken points
                    &&NoodleVectorCurve.TryRead(points,out var curve)&&curve!.RestoredBeforeNote)
                {animation.Remove("offsetPosition");if((bool?)data["disableNoteGravity"]==true)data.Remove("disableNoteGravity");}
            if(removed==0)throw new InvalidDataException("No object-local arc position animation in fixture");
            var animated=Prepare(root,bpm);var neutral=Prepare(plain,bpm);
            bool bins=animated.Result.LeftBins.SequenceEqual(neutral.Result.LeftBins)&&animated.Result.RightBins.SequenceEqual(neutral.Result.RightBins);
            bool graph=animated.Result.Segments.SequenceEqual(neutral.Result.Segments);
            bool ownPass=true;
            if(compareOwn||combinedBoundary)
            {
                float duration=animated.Snapshot.Count==0?0:animated.Snapshot.Max(n=>(float)n["time"]!)+1;
                var info=JObject.Parse("""{"version":"4.0.1","audio":{"bpm":120,"songDuration":4},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""");
                info["audio"]!["bpm"]=bpm;info["audio"]!["songDuration"]=duration;
                const AnalysisFeatures features=AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median|AnalysisFeatures.FirstNotes|AnalysisFeatures.Density;
                if(combinedBoundary)
                {
                    ((JArray)info["difficultyBeatmaps"]![0]!["customData"]!["requirements"]!).Add("Mapping Extensions");
                    bool blocked=false;
                    try{LocalMap.LoadDocuments(new MapDocuments(info.ToString(),before,file:"map.dat"),"Standard","Expert",features,includeSwingWindowWalls:false);}
                    catch(NotSupportedException){blocked=true;}
                    ownPass=blocked;combinedRefusals++;
                }
                else
                {
                ownCases++;
                var own=LocalMap.LoadDocuments(new MapDocuments(info.ToString(),before,file:"map.dat"),"Standard","Expert",features,includeSwingWindowWalls:false);
                var actual=CompatibleAnalysis.Analyze(own.Input,reproduceKnownDefects:false);
                ownPass=own.Input.Notes.Length==animated.Snapshot.Count&&own.Input.Notes.Zip(animated.Snapshot,(a,b)=>
                    Math.Abs(a.Time-(float)b["time"]!)<1e-5&&a.X==(int)b["lineIndex"]!&&a.Y==(int)b["noteLineLayer"]!
                    &&a.Color==(int)b["colorType"]!&&a.Direction==(int)b["cutDirection"]!&&a.ScoringType==(int)b["scoringType"]!).All(p=>p)
                    &&actual.LeftBins.SequenceEqual(animated.Result.LeftBins)&&actual.RightBins.SequenceEqual(animated.Result.RightBins)
                    &&actual.Segments.SequenceEqual(animated.Result.Segments)&&own.HasNoodleGeometry&&own.Input.Notes.All(n=>n.CutDirectionAngleOffset==null);
                }
            }
            return(JToken.DeepEquals(animated.Snapshot,neutral.Snapshot)&&bins&&graph&&before==root.ToString()&&animated.Curves==removed&&neutral.Curves==0&&ownPass,animated.Snapshot.Count,bins,graph,removed,ownPass);
        }
        try
        {
            Set("noodle");
            var sensitivity=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1},{"b":4,"x":1,"y":1,"c":0,"d":0}],"sliders":[{"b":2,"x":0,"y":0,"c":0,"d":1,"tb":4,"tx":1,"ty":1,"tc":0}]}""");
            var original=Prepare(sensitivity,120).Snapshot;
            foreach(bool changeArc in new[]{false,true})
            {
                var changed=(JObject)sensitivity.DeepClone();
                if(changeArc)changed["sliders"]![0]!["b"]=3;else changed["colorNotes"]![0]!["d"]=8;
                if(JToken.DeepEquals(original,Prepare(changed,120).Snapshot))throw new InvalidDataException("Arc/note row snapshot missed a sensitivity control");
                negativeControls++;
            }
            foreach(int curve in Enumerable.Range(0,curves.Length))foreach(int color in new[]{0,1})foreach(bool coordinates in new[]{false,true})
            foreach(bool overlap in new[]{false,true})foreach(bool head in new[]{false,true})foreach(bool tail in new[]{false,true})foreach(bool reverse in new[]{false,true})foreach(bool entry in new[]{false,true})foreach(bool gravity in new[]{false,true})foreach(bool opacitySibling in new[]{false,true})
            {
                if(opacitySibling&&!overlap)continue;
                var notes=JArray.Parse("""[{"b":2,"x":0,"y":0,"c":0,"d":1},{"b":2,"x":1,"y":1,"c":0,"d":1},{"b":3,"x":2,"y":1,"c":1,"d":8},{"b":4,"x":1,"y":1,"c":0,"d":0},{"b":6,"x":0,"y":0,"c":1,"d":1}]""");
                notes[0]["c"]=color;notes[3]["c"]=color;
                if(entry)foreach(var note in notes.Where(n=>(float)n["b"]! is 2 or 4))
                    note["customData"]=new JObject{["animation"]=JObject.Parse("""{"offsetPosition":[[2,3,4,-0.99],[0,0,0,0.3]]}"""),["disableNoteGravity"]=gravity};
                if(!head)notes.RemoveAt(0);if(!tail)notes.Remove(notes.Single(n=>(float)n["b"]! ==4));
                if(reverse)notes=new JArray(notes.Reverse().Select(n=>n.DeepClone()));
                var slider=JObject.Parse("""{"b":2,"x":0,"y":0,"c":0,"d":1,"tb":4,"tx":1,"ty":1,"tc":0,"customData":{}}""");
                slider["c"]=color;slider["customData"]!["animation"]=new JObject{["offsetPosition"]=curves[curve].DeepClone()};
                slider["customData"]!["disableNoteGravity"]=gravity;
                if(coordinates)slider["customData"]!["coordinates"]=new JArray(-1.25f,.25f);
                var arcs=new JArray(slider);if(overlap){var second=(JObject)slider.DeepClone();second["b"]=3;second["tb"]=6;
                    if(opacitySibling){second["customData"]!["animation"]=JObject.Parse("""{"dissolve":[[0,0],[1,1]]}""");((JObject)second["customData"]!).Remove("disableNoteGravity");}
                    arcs.Add(second);}
                var root=new JObject{["version"]="3.3.0",["colorNotes"]=notes,["sliders"]=arcs};
                foreach(string composition in new[]{"noodle","mapping-first/postfix-first","mapping-first/postfix-last"})
                {
                    Set(composition);var result=Compare(root,120,compareOwn:composition=="noodle",combinedBoundary:composition!="noodle");cases++;
                    if(!result.Pass){failed++;if(failures.Count<12)failures.Add(new{curve,color,coordinates,overlap,head,tail,reverse,entry,gravity,composition,result});}
                }
            }
            foreach(var item in JArray.Parse(File.ReadAllText(inventory)))
            {
                var selected=item.ToObject<MapCase>()!;string file=Path.Combine(selected.Folder,selected.File),json=File.ReadAllText(file);
                var root=JObject.Parse(json);var info=BeatInsight.Formats.LocalMap.Info(selected.Folder);
                float bpm=(float)(info["_beatsPerMinute"]??info["audio"]!["bpm"]!);
                if(root["version"]?.ToString().StartsWith("3.",StringComparison.Ordinal)!=true)throw new InvalidDataException("Arc row fixture requires v3");
                foreach(string composition in new[]{"noodle","mapping-first/postfix-first","mapping-first/postfix-last"})
                {
                    Set(composition);var result=Compare(root,bpm);bool source=json==File.ReadAllText(file);
                    realCases++;if(!result.Pass||!source)failed++;
                    real.Add(new{name=Path.GetFileName(selected.Folder),selected.Characteristic,selected.Difficulty,mapSha256=Comparison.Hash(json),composition,
                        notes=result.Notes,removed=result.Removed,bins=result.Bins,graph=result.Graph,sourceUnchanged=source,pass=result.Pass&&source});
                }
            }
        }
        finally{NoodleRowBridge.CombinedMapping=false;}
        return new{profileVersion=LocalMap.AnalysisProfileVersion,cases,ownProjectionCases=ownCases,combinedRefusalCases=combinedRefusals,realCases,arcParseChecks,negativeControls,failed,failures,real,menuAdmissionChanged=false,
            scope="Native animation invariance checked independently within all three row compositions. Own nominal projection compared only to native Noodle-only inputs; combined requirements must remain unsupported by this new profile. Comparison copy removes arc local position/gravity and settled note entry/gravity; constructor/helper verify arc curves are consumed. Exact prepared fields/roles, bins/graph, source identity; physical tilt unknown. No physical arc/collider admission or live ordering."};
        static void Set(string composition)
        {NoodleRowBridge.CombinedMapping=composition!="noodle";NoodleRowBridge.MappingFirst=true;NoodleRowBridge.MappingPostfixFirst=composition.EndsWith("postfix-first",StringComparison.Ordinal);}
    }
}
