using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class NominalUnitScaleChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"_version":"2.6.0","_notes":[{"_time":2,"_lineIndex":0,"_lineLayer":0,"_type":0,"_cutDirection":1,"_customData":{"_animation":{"_scale":[1,1,1]}}},{"_time":4,"_lineIndex":3,"_lineLayer":0,"_type":1,"_cutDirection":8}],"_events":[],"_obstacles":[]}""";
        var features=AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median|AnalysisFeatures.FirstNotes|AnalysisFeatures.Density|AnalysisFeatures.OwnDeaths;
        SelectedMapAnalysis Analyze(string json,AnalysisFeatures? selected=null)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("unit-scale","Standard","Expert",3,"",
            features:selected??features,documents:new MapDocuments(info,json,file:"map.dat")));
        var result=Analyze(raw);
        check(result.NoteError==null&&result.FirstLeftNote!=null&&result.FirstRightNote!=null,"Constant unit v2 scale admits nominal note metrics");
        var map=LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert",features);
        check(map.HasNoodleGeometry&&map.Features.Contains("noodle-nominal-unit-scale")&&map.Input.Notes.All(n=>n.CutDirectionAngleOffset==null),"Unit scale projection does not supply physical tilt or legacy index geometry");
        check(map.Json==raw&&result.BeatmapSha256==BeatmapFingerprint.Compute(raw),"Unit scale projection preserves the source document and fingerprint");
        foreach(string variant in new[]{"[0,1,1]","[-1,1,1]","[1,1]","[[1,1,1,0],[1,1,1,1]]","\"named\"","null"})
        {
            var changed=JObject.Parse(raw);changed["_notes"]![0]!["_customData"]!["_animation"]!["_scale"]=JToken.Parse(variant);
            check(Analyze(changed.ToString()).NoteError!=null,"Unvalidated scale remains rejected: "+variant);
        }
        foreach(string scale in new[]{"[0.1,0.2,0.3]","[[0.1,0.1,0.1,0]]"})
        {
            var positive=JObject.Parse(raw);positive["_notes"]![0]!["_customData"]!["_animation"]!["_scale"]=JToken.Parse(scale);
            var measured=Analyze(positive.ToString());
            check(measured.NoteError==null&&measured.BeatmapSha256==BeatmapFingerprint.Compute(positive.ToString()),"Positive constant v2 scale supplies nominal metrics without source changes");
            var loaded=LocalMap.LoadDocuments(new MapDocuments(info,positive.ToString(),file:"map.dat"),"Standard","Expert",features);
            check(loaded.HasNoodleGeometry&&loaded.Input.Notes.All(n=>n.CutDirectionAngleOffset==null),"Constant positive scale does not imply physical tilt");
        }
        var late=JObject.Parse(raw);late["_notes"]![0]!["_customData"]!["_animation"]!["_scale"]=JToken.Parse("[[0.1,0.1,0.1,0.5]]");
        check(Analyze(late.ToString()).NoteError!=null,"Nonzero single frame time remains outside constant scale scope");
        var mixed=JObject.Parse(raw);mixed["_notes"]![0]!["_customData"]!["_animation"]!["_position"]=new JArray(1,0,0);
        check(Analyze(mixed.ToString()).NoteError!=null,"Removing unit scale cannot bypass other unvalidated animation");
        bool refused=false;
        try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert",AnalysisFeatures.All);}catch(NotSupportedException){refused=true;}
        check(refused,"Nominal unit scale does not promote full reference admission");
        check(Analyze("invalid-json",AnalysisFeatures.None).BeatmapSha256=="","Hidden metrics do not parse scale metadata");
    }
}
