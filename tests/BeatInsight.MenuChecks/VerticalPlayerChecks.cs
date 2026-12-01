using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class VerticalPlayerChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"notes"}},{"b":4,"x":3,"y":0,"c":1,"d":0}],"customData":{"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"person","duration":0.05,"offsetPosition":[[0,0,0,0],[0,0,0,1]]}},{"b":0,"t":"AssignPlayerToTrack","d":{"track":"person"}},{"b":1,"t":"AnimateTrack","d":{"track":"person","duration":2,"position":[[0,0,0,0],[0,10,0,1,"easeInSine"]]}},{"b":1.001,"t":"AnimateTrack","d":{"track":"notes","duration":2,"offsetPosition":[[0,0,0,0],[0,16.6,0,1,"easeInSine"]]}}]},"obstacles":[{"b":2,"x":0,"y":2,"d":1,"w":4,"h":3}]}""";
        SelectedMapAnalysis Analyze(JObject root)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("vertical","Standard","Expert",3,"",features:new MenuVisibility().Features,documents:new MapDocuments(info,root.ToString(),file:"map.dat")));
        var source=JObject.Parse(raw);var result=Analyze(source);
        check(result.NoteError==null&&result.SquatError!=null&&result.SquatCount==null,"Vertical projection admits nominal notes while retaining physical wall refusal");
        var map=LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert",AnalysisFeatures.Average|AnalysisFeatures.FirstNotes,includeSwingWindowWalls:false);
        check(map.HasNoodleGeometry&&map.Features.Contains("noodle-nominal-vertical-player")&&map.Input.Notes.All(n=>n.CutDirectionAngleOffset==null),"Vertical projection never supplies physical first-note tilt");
        check(map.Json==raw&&source.ToString()==JObject.Parse(raw).ToString()&&result.BeatmapSha256==BeatmapFingerprint.Compute(source.ToString()),"Vertical projection preserves source and fingerprint");
        check(result.LegacyHistoryStatus=="extension-positions-unverified","Vertical projection keeps legacy indices closed");
        var empty=JObject.Parse(raw);empty["obstacles"]=new JArray();var zero=Analyze(empty);
        check(zero.NoteError==null&&zero.SquatCount==0&&zero.SquatError==null,"Vertical projection preserves proven zero obstacles");
        void Refuse(string name,Action<JObject> change)
        {
            var root=JObject.Parse(raw);change(root);check(Analyze(root).NoteError!=null,name);
        }
        var shared=JObject.Parse(raw);shared["obstacles"]![0]!["customData"]=new JObject{["track"]="notes",["coordinates"]=new JArray(-2,.5),["size"]=new JArray(1,4,.2),["localRotation"]=new JArray(0,0,25)};
        var sharedResult=Analyze(shared);
        check(sharedResult.NoteError==null&&sharedResult.SquatCount==null&&sharedResult.SquatError!=null,"Shared walls do not mask nominal notes or promote wall physics");
        var sharedMap=LocalMap.LoadDocuments(new MapDocuments(info,shared.ToString(),file:"map.dat"),"Standard","Expert",AnalysisFeatures.Average|AnalysisFeatures.FirstNotes,includeSwingWindowWalls:false);
        check(sharedMap.Features.Contains("noodle-nominal-shared-wall-track")&&sharedMap.Json==shared.ToString(),"Shared-wall projection records its scope without rewriting source");
        Refuse("Unknown shared wall metadata remains closed",r=>r["obstacles"]![0]!["customData"]=new JObject{["track"]="notes",["unknown"]=true});
        Refuse("Animated shared wall remains closed",r=>r["obstacles"]![0]!["customData"]=JObject.Parse("""{"track":"notes","animation":{"offsetPosition":[0,1,0]}}"""));
        Refuse("Shared-wall aliases remain closed",r=>r["obstacles"]![0]!["_customData"]=new JObject{["_track"]="notes"});
        Refuse("Nonpositive shared wall size remains closed",r=>r["obstacles"]![0]!["customData"]=JObject.Parse("""{"track":"notes","size":[1,0,1]}"""));
        Refuse("Moving actor cannot share environment",r=>r["customData"]!["environment"]=JArray.Parse("""[{"id":"x","lookupMethod":"Exact","track":"notes"}]"""));
        Refuse("Moving actor cannot share materials",r=>r["customData"]!["materials"]=JObject.Parse("""{"x":{"track":"notes"}}"""));
        Refuse("Unknown external binding shape is closed",r=>r["customData"]!["environment"]=JArray.Parse("""[{"id":"x","track":{"unknown":"notes"}}]"""));
        Refuse("Player/note shared name is closed",r=>r["colorNotes"]![0]!["customData"]!["track"]="person");
        Refuse("Parent remains outside vertical scope",r=>((JArray)r["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"other","childrenTracks":["notes"]}}""")));
        Refuse("X motion is closed",r=>r["customData"]!["customEvents"]![3]!["d"]!["offsetPosition"]![1]![0]=1);
        Refuse("Z motion is closed",r=>r["customData"]!["customEvents"]![2]!["d"]!["position"]![1]![2]=1);
        Refuse("Unpaired event start is closed",r=>r["customData"]!["customEvents"]![3]!["b"]=1.1);
        Refuse("Unpaired duration is closed",r=>r["customData"]!["customEvents"]![3]!["d"]!["duration"]=3);
        Refuse("Unpaired frame clock is closed",r=>r["customData"]!["customEvents"]![3]!["d"]!["offsetPosition"]![1]![4]="easeOutSine");
        Refuse("Repeated movement is closed",r=>r["customData"]!["customEvents"]![2]!["d"]!["repeat"]=1);
        Refuse("Named movement curves remain closed",r=>r["customData"]!["customEvents"]![3]!["d"]!["offsetPosition"]="curve");
        Refuse("Unknown movement property remains closed",r=>r["customData"]!["customEvents"]![2]!["d"]!["unverified"]=1);
        Refuse("Target arrays remain outside vertical scope",r=>r["customData"]!["customEvents"]![3]!["d"]!["track"]=new JArray("notes"));
        Refuse("Missing counterpart remains closed",r=>r["customData"]!["customEvents"]![3]!.Remove());
        Refuse("Multiple actor tracks remain closed",r=>r["colorNotes"]![1]!["customData"]=new JObject{["track"]="other"});
        Refuse("Rotation cannot join a translation pair",r=>r["customData"]!["customEvents"]![3]!["d"]!["rotation"]=new JArray(0,0,0));
        Refuse("Overlapping paired writes remain closed",r=> {
            var events=(JArray)r["customData"]!["customEvents"]!;
            var player=(JObject)events[2].DeepClone();var actor=(JObject)events[3].DeepClone();
            player["b"]=2;actor["b"]=2.001;events.Add(player);events.Add(actor);
        });
        bool reference=false;
        try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert");}catch(NotSupportedException){reference=true;}
        check(reference,"Vertical projection does not promote full reference admission");
        var hidden=SelectedMapAnalyzer.Load(new SelectedMapRequest("vertical","Standard","Expert",3,"",features:AnalysisFeatures.None,documents:new MapDocuments(info,"invalid-json",file:"map.dat")));
        check(hidden.BeatmapSha256=="","Hidden metrics do not evaluate vertical movement metadata");
    }
}
