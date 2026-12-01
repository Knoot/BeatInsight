using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class NominalArcGravityChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"disableNoteGravity":true}},{"b":4,"x":1,"y":1,"c":0,"d":0,"customData":{"disableNoteGravity":true}},{"b":6,"x":2,"y":0,"c":0,"d":1,"customData":{"disableNoteGravity":true}}],"bombNotes":[],"sliders":[{"b":2,"x":0,"y":0,"c":0,"d":1,"tb":4,"tx":1,"ty":1,"tc":0},{"b":4,"x":1,"y":1,"c":0,"d":0,"tb":6,"tx":2,"ty":0,"tc":1}],"burstSliders":[],"obstacles":[]}""";
        SelectedMapAnalysis Analyze(JObject root)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("arc-gravity","Standard","Expert",3,"",features:new MenuVisibility().Features,documents:new MapDocuments(info,root.ToString(),file:"map.dat")));
        var root=JObject.Parse(raw);var result=Analyze(root);
        check(result.NoteError==null&&result.SquatCount==0&&result.FirstLeftNote?.CutDirectionAngleOffset==null,"Arc head/tail/junction gravity flags expose nominal metrics without physical tilt");
        var map=LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert",AnalysisFeatures.Average|AnalysisFeatures.FirstNotes,false);
        check(map.Features.Contains("noodle-nominal-arc-gravity")&&map.HasNoodleGeometry&&map.Input.Notes.Select(n=>n.ScoringType).Order().SequenceEqual(new[]{2,3,6}),"Nominal arc gravity retains all prepared arc scoring roles");
        check(map.Json==raw&&result.BeatmapSha256==BeatmapFingerprint.Compute(root.ToString())&&result.LegacyHistoryStatus=="extension-positions-unverified","Arc gravity source and legacy boundaries retained");
        void Refuse(string name,Action<JObject> change)
        {var changed=JObject.Parse(raw);change(changed);check(Analyze(changed).NoteError!=null,name);}
        Refuse("Active look remains outside nominal arc gravity",r=>r["colorNotes"]![0]!["customData"]!["disableNoteLook"]=true);
        Refuse("Position animation cannot enter flag-only arc scope",r=>r["colorNotes"]![0]!["customData"]!["animation"]=JObject.Parse("""{"offsetPosition":[[0,2,0,0],[0,0,0,0.3]]}"""));
        Refuse("Local rotation cannot enter flag-only arc scope",r=>r["colorNotes"]![0]!["customData"]!["animation"]=JObject.Parse("""{"localRotation":[0,0,90]}"""));
        Refuse("Chains remain outside arc gravity scope",r=>r["burstSliders"]=JArray.Parse("""[{"b":8,"x":0,"y":0,"c":1,"d":1,"tb":9,"tx":1,"ty":0,"sc":3,"s":1}]"""));
        Refuse("Invalid gravity value remains rejected",r=>r["colorNotes"]![0]!["customData"]!["disableNoteGravity"]="true");
        bool refused=false;try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert");}catch(NotSupportedException){refused=true;}
        check(refused,"Arc gravity reference admission unchanged");
    }
}
