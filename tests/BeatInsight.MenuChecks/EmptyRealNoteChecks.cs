using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class EmptyRealNoteChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"version":"3.3.0","colorNotes":[],"bombNotes":[],"sliders":[],"burstSliders":[],"obstacles":[],"customData":{"fakeColorNotes":[{"b":2,"x":1,"y":0,"c":0,"d":1,"customData":{"track":"visual","animation":{"definitePosition":"unknown"}}}],"customEvents":[{"b":0,"t":"AssignPlayerToTrack","d":{"track":"visual"}}]}}""";
        SelectedMapAnalysis Analyze(JObject root)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("empty-notes","Standard","Expert",3,"",features:new MenuVisibility().Features,documents:new MapDocuments(info,root.ToString(),file:"map.dat")));
        var root=JObject.Parse(raw);var result=Analyze(root);
        check(result.NoteError==null&&result.SquatCount==0&&result.Corrected.LeftBins.Length==0&&result.Corrected.RightBins.Length==0,"Fake-only map exposes proven zero real note metrics");
        check(!result.HasLeftNote&&!result.HasRightNote&&result.MedianLeft==0&&result.MedianRight==0,"Fake-only visual directions do not become first real notes");
        var lightshowInfo=info.Replace("Standard","Lightshow");
        var lightshow=SelectedMapAnalyzer.Load(new SelectedMapRequest("empty-lightshow","Lightshow","Expert",3,"",features:new MenuVisibility().Features,documents:new MapDocuments(lightshowInfo,raw,file:"map.dat")));
        check(lightshow.NoteError==null&&!lightshow.HasLeftNote&&!lightshow.HasRightNote,"Actual fake-only Lightshow characteristic exposes zero notes");
        check(result.LegacyHistoryStatus=="extension-positions-unverified"&&result.BeatmapSha256==BeatmapFingerprint.Compute(root.ToString()),"Fake-only source fingerprint and legacy boundary preserved");
        var overrideFalse=JObject.Parse(raw);overrideFalse["customData"]!["fakeColorNotes"]![0]!["customData"]!["NE_fake"]=false;
        check(Analyze(overrideFalse).NoteError==null,"Fake-array identity overrides an object false flag as native loader does");
        var walls=JObject.Parse(raw);walls["obstacles"]=JArray.Parse("""[{"b":1,"x":0,"y":2,"d":2,"w":4,"h":3}]""");var withWalls=Analyze(walls);
        check(withWalls.NoteError==null&&withWalls.SquatError!=null&&withWalls.SquatCount==null,"Zero notes cannot validate real player-track walls");
        void Refuse(string name,Action<JObject> change)
        {
            var changed=JObject.Parse(raw);change(changed);check(Analyze(changed).NoteError!=null,name);
        }
        Refuse("Noninteractive real note is not fake",r=>r["colorNotes"]=JArray.Parse("""[{"b":3,"x":1,"y":0,"c":1,"d":1,"customData":{"uninteractable":true}}]"""));
        Refuse("Real bomb remains outside zero scope",r=>r["bombNotes"]=JArray.Parse("""[{"b":3,"x":1,"y":0}]"""));
        Refuse("Chain cannot disappear into fake-only scope",r=>r["burstSliders"]=JArray.Parse("""[{"b":2,"x":1,"y":0,"c":0,"d":1,"tb":3,"tx":2,"ty":0,"sc":4,"s":1}]"""));
        var unknown=JObject.Parse(raw);unknown["customData"]!["customEvents"]![0]!["t"]="UnverifiedEvent";
        var unknownMap=LocalMap.LoadDocuments(new MapDocuments(info,unknown.ToString(),file:"map.dat"),"Standard","Expert",AnalysisFeatures.Average,includeSwingWindowWalls:false);
        check(!unknownMap.Features.Contains("noodle-empty-real-notes"),"Unknown event does not enter the proven empty stream projection");
        Refuse("Invalid fake cue remains rejected",r=>r["customData"]!["fakeColorNotes"]![0]!["d"]=9);
        bool refused=false;
        try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert");}catch(NotSupportedException){refused=true;}
        check(refused,"Fake-only nominal zero does not promote reference admission");
    }
}
