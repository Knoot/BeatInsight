using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class NominalTrackScaleChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Lawless","difficulty":"ExpertPlus","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"version":"3.3.0","colorNotes":[{"b":2,"x":1,"y":0,"c":0,"d":1,"customData":{"track":"size","coordinates":[-0.5,0]}},{"b":3,"x":2,"y":0,"c":1,"d":0,"customData":{"track":"size"}}],"bombNotes":[],"sliders":[],"burstSliders":[],"obstacles":[],"customData":{"customEvents":[{"b":1,"t":"AnimateTrack","d":{"track":"size","duration":1,"scale":[[1,1,1,0],[0.5,0.5,0.5,1]]}},{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"parent","childrenTracks":"visual"}},{"b":0,"t":"AssignTrackParent","d":{}}]}}""";
        SelectedMapAnalysis Analyze(JObject root)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("track-scale","Lawless","ExpertPlus",4,"",features:new MenuVisibility().Features,documents:new MapDocuments(info,root.ToString(),file:"map.dat")));
        var root=JObject.Parse(raw);var own=Analyze(root);
        check(own.NoteError==null&&own.Corrected.LeftBins.Sum()==1&&own.Corrected.RightBins.Sum()==1,"Isolated positive linear track scale preserves nominal notes");
        var map=LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Lawless","ExpertPlus",AnalysisFeatures.Average|AnalysisFeatures.FirstNotes,includeSwingWindowWalls:false);
        check(map.HasNoodleGeometry&&map.Features.Contains("noodle-nominal-track-scale")&&map.Input.Notes.All(n=>n.CutDirectionAngleOffset==null),"Nominal track scale cannot supply physical first-note tilt");
        check(map.Json==raw&&own.BeatmapSha256==BeatmapFingerprint.Compute(root.ToString())&&own.LegacyHistoryStatus=="extension-positions-unverified","Track scale source and legacy boundaries preserved");
        var constant=JObject.Parse(raw);constant["customData"]!["customEvents"]![0]!["d"]!["scale"]=new JArray(.5,.5,.5);
        check(Analyze(constant).NoteError==null,"Isolated positive constant track scale admitted");
        var array=JObject.Parse(raw);array["customData"]!["customEvents"]![0]!["d"]!["track"]=new JArray("size");
        foreach(var note in array["colorNotes"]!)note["customData"]!["track"]=new JArray("size");
        check(Analyze(array).NoteError==null,"Array-of-one scale track retains native binding identity");
        foreach(string kind in new[]{"AnimateTrack","AssignPathAnimation"})
        {
            var empty=JObject.Parse(raw);((JArray)empty["customData"]!["customEvents"]!).Add(new JObject{["b"]=1,["t"]=kind,["d"]=new JObject()});
            check(Analyze(empty).NoteError==null,"Verified empty "+kind+" does not bind isolated note tracks");
        }
        void Refuse(string name,Action<JObject> change)
        {var copy=JObject.Parse(raw);change(copy);check(Analyze(copy).NoteError!=null,name);}
        Refuse("Parent child linkage stays outside isolated scale",r=>r["customData"]!["customEvents"]![1]!["d"]!["childrenTracks"]="size");
        Refuse("Parent identity stays outside isolated scale",r=>r["customData"]!["customEvents"]![1]!["d"]!["parentTrack"]="size");
        Refuse("Nonempty malformed parent remains rejected",r=>r["customData"]!["customEvents"]![2]!["d"]!["childrenTracks"]="visual");
        Refuse("Unknown parent metadata remains rejected",r=>r["customData"]!["customEvents"]![1]!["d"]!["unknown"]=true);
        Refuse("Unknown empty event remains rejected",r=>r["customData"]!["customEvents"]![2]!["t"]="UnverifiedEvent");
        Refuse("Shared walls cannot enter nominal track scale",r=>r["obstacles"]=JArray.Parse("""[{"b":1,"x":0,"y":2,"d":2,"w":4,"h":3,"customData":{"track":"size"}}]"""));
        Refuse("Shared bomb cannot enter nominal track scale",r=>r["bombNotes"]=JArray.Parse("""[{"b":1,"x":0,"y":0,"customData":{"track":"size"}}]"""));
        Refuse("Shared environment cannot enter nominal track scale",r=>r["customData"]!["environment"]=JArray.Parse("""[{"id":"fixture","lookupMethod":"Exact","track":"size"}]"""));
        Refuse("Shared material cannot enter nominal track scale",r=>r["customData"]!["materials"]=JObject.Parse("""{"fixture":{"track":"size"}}"""));
        Refuse("Zero scale remains rejected",r=>r["customData"]!["customEvents"]![0]!["d"]!["scale"]=new JArray(0,1,1));
        Refuse("Negative scale remains rejected",r=>r["customData"]!["customEvents"]![0]!["d"]!["scale"]=new JArray(-1,1,1));
        var project=(Func<JObject,int,string,CancellationToken,bool>)typeof(LocalMap).Assembly
            .GetType("BeatInsight.Formats.NoodleNominalTrackScale")!
            .GetMethod("Project",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!
            .CreateDelegate(typeof(Func<JObject,int,string,CancellationToken,bool>));
        var rejected=JObject.Parse(raw);var rejectedEvents=(JArray)rejected["customData"]!["customEvents"]!;
        rejectedEvents.Add(rejectedEvents[0].DeepClone());
        rejectedEvents[0]!["d"]!["scale"]=new JArray(0,1,1);
        string unchanged=rejected.ToString();
        check(!project(rejected,3,"Lawless",default)&&rejected.ToString()==unchanged,
            "Invalid scale after collecting valid proposals leaves the entire source unchanged");
        var isolation=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.NoodleIsolatedVisualTracks")!;
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
        var read=(Func<JObject,int,bool,bool,HashSet<string>>)isolation.GetMethod("Read",flags)!
            .CreateDelegate(typeof(Func<JObject,int,bool,bool,HashSet<string>>));
        var readProjected=(Func<JObject,int,bool,IEnumerable<JToken>,HashSet<string>>)isolation.GetMethod("ReadProjected",flags)!
            .CreateDelegate(typeof(Func<JObject,int,bool,IEnumerable<JToken>,HashSet<string>>));
        foreach(string variant in new[]{"base","environment","materials","wall","bomb","legacy","malformed-parent","retained-animation"})
        {
            var original=JObject.Parse(raw);
            switch(variant)
            {
                case "environment":original["customData"]!["environment"]=JArray.Parse("""[{"id":"fixture","lookupMethod":"Exact","track":"size"}]""");break;
                case "materials":original["customData"]!["materials"]=JObject.Parse("""{"fixture":{"track":"size"}}""");break;
                case "wall":original["obstacles"]=JArray.Parse("""[{"customData":{"track":"size"}}]""");break;
                case "bomb":original["bombNotes"]=JArray.Parse("""[{"customData":{"track":"size"}}]""");break;
                case "legacy":original["_environment"]=new JArray("unverified");break;
                case "malformed-parent":original["customData"]!["customEvents"]![1]!["d"]!["childrenTracks"]=new JObject();break;
                case "retained-animation":((JArray)original["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":4,"t":"AnimateTrack","d":{"track":"size","offsetPosition":[1,0,0]}}"""));break;
            }
            string snapshot=original.ToString();
            var cloned=(JObject)original.DeepClone();((JArray)cloned["customData"]!["customEvents"]!).RemoveAt(0);
            var candidates=readProjected(original,3,true,((JArray)original["customData"]!["customEvents"]!).Skip(1));
            check(candidates.SetEquals(read(cloned,3,true,false))&&original.ToString()==snapshot,
                "Projected isolation matches full-tree clone and preserves input: "+variant);
        }
        Refuse("Named scale remains rejected",r=>r["customData"]!["customEvents"]![0]!["d"]!["scale"]="unverified");
        Refuse("Multi-target scale remains outside verified scope",r=>r["customData"]!["customEvents"]![0]!["d"]!["track"]=new JArray("size","other"));
        Refuse("Scale with other geometry remains rejected",r=>r["customData"]!["customEvents"]![0]!["d"]!["offsetPosition"]=new JArray(0,2,0));
        Refuse("Unverified scale frame clock remains rejected",r=>r["customData"]!["customEvents"]![0]!["d"]!["scale"]![1]![3]=.5);
        Refuse("Unverified scale easing remains rejected",r=>((JArray)r["customData"]!["customEvents"]![0]!["d"]!["scale"]![1]!).Add("easeInBack"));
        bool refused=false;try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Lawless","ExpertPlus");}catch(NotSupportedException){refused=true;}
        check(refused,"Reference remains closed for nominal track scale");
    }
}
