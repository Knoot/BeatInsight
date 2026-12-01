using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class NominalV2PlayerChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"_version":"2.2.0","_notes":[{"_time":2,"_lineIndex":0,"_lineLayer":0,"_type":0,"_cutDirection":1},{"_time":6,"_lineIndex":1,"_lineLayer":1,"_type":1,"_cutDirection":0,"_customData":{"_track":" up","_animation":{"_position":[[0,12,0,0],[0,12,0,1]]}}},{"_time":10,"_lineIndex":2,"_lineLayer":0,"_type":0,"_cutDirection":8},{"_time":4,"_lineIndex":1,"_lineLayer":0,"_type":3,"_cutDirection":8}],"_obstacles":[],"_customData":{"_customEvents":[{"_time":4,"_type":"AnimateTrack","_data":{"_track":"up","_duration":0.1,"_position":[[0,0,0,0],[0,12,0,1]]}},{"_time":4,"_type":"AssignPlayerToTrack","_data":{"_track":"up","_duration":2}},{"_time":8,"_type":"AssignPlayerToTrack","_data":{"_track":"down"}}]}}""";
        SelectedMapAnalysis Analyze(JObject root)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("v2-player","Standard","Expert",3,"",
            features:new MenuVisibility().Features,documents:new MapDocuments(info,root.ToString(),file:"map.dat")));
        var source=JObject.Parse(raw);string before=source.ToString();var actual=Analyze(source);
        var neutral=(JObject)source.DeepClone();((JArray)neutral["_customData"]!["_customEvents"]!).RemoveAll();
        ((JObject)neutral["_notes"]![1]!["_customData"]!["_animation"]!).Remove("_position");
        var expected=Analyze(neutral);
        check(actual.NoteError==null&&actual.SquatCount==0&&expected.NoteError==null,"Disjoint v2 player tracks admit nominal notes with constant vertical offsets");
        check(JToken.DeepEquals(JToken.FromObject(actual.Corrected),JToken.FromObject(expected.Corrected))
            &&actual.MedianLeft==expected.MedianLeft&&actual.MedianRight==expected.MedianRight,"V2 projection retains nominal metrics and density");
        check(actual.FirstRightNote!=null&&actual.FirstRightNote.Direction==0&&actual.FirstRightNote.CutDirectionAngleOffset==null,
            "V2 projection keeps raw first direction and unknown physical tilt");
        check(actual.LegacyHistoryStatus=="extension-positions-unverified"&&actual.BeatmapSha256==BeatmapFingerprint.Compute(before)&&source.ToString()==before,
            "V2 projection closes legacy indices and preserves source identity");
        var nullMetadata=(JObject)source.DeepClone();nullMetadata["_notes"]![0]!["_customData"]=JValue.CreateNull();
        check(Analyze(nullMetadata).NoteError==null,"V2 player projection accepts null metadata on an ordinary note");
        var walls=(JObject)source.DeepClone();walls["_obstacles"]=JArray.Parse("""[{"_time":3,"_lineIndex":1,"_type":1,"_duration":1,"_width":2}]""");
        var partial=Analyze(walls);check(partial.NoteError==null&&partial.SquatError!=null&&partial.SquatCount==null,"V2 nominal notes do not admit physical player walls");
        void Refuse(string name,Action<JObject> mutate)
        {
            var root=(JObject)source.DeepClone();mutate(root);string original=root.ToString();
            check(Analyze(root).NoteError!=null&&root.ToString()==original,"V2 isolated player scope rejects "+name);
        }
        Refuse("trimmed note name",r=>r["_notes"]![1]!["_customData"]!["_track"]="up");
        Refuse("player membership in array",r=>r["_notes"]![1]!["_customData"]!["_track"]=new JArray(" up","up"));
        Refuse("shared bomb",r=>r["_notes"]![3]!["_customData"]=new JObject{["_track"]="up"});
        Refuse("target",r=>r["_customData"]!["_customEvents"]![1]!["_data"]!["_target"]="Head");
        Refuse("TIME",r=>r["_customData"]!["_customEvents"]![0]!["_data"]!["_time"]=new JArray(new JArray(0,0),new JArray(1,1)));
        Refuse("unassigned animation target",r=>r["_customData"]!["_customEvents"]![0]!["_data"]!["_track"]="other");
        Refuse("parent event",r=>((JArray)r["_customData"]!["_customEvents"]!).Add(JObject.Parse("""{"_time":0,"_type":"AssignTrackParent","_data":{"_parentTrack":"up","_childrenTracks":[" up"]}}""")));
        Refuse("shared environment",r=>r["_customData"]!["_environment"]=JArray.Parse("""[{"_id":"x","_lookupMethod":"Exact","_track":"up"}]"""));
        Refuse("fake note animation",r=>r["_notes"]![1]!["_customData"]!["_fake"]=true);
        Refuse("moving vertical offset",r=>r["_notes"]![1]!["_customData"]!["_animation"]!["_position"]![1]![1]=13);
        Refuse("horizontal offset",r=>r["_notes"]![1]!["_customData"]!["_animation"]!["_position"]![0]![0]=1);
        Refuse("depth offset",r=>r["_notes"]![1]!["_customData"]!["_animation"]!["_position"]![0]![2]=1);
        Refuse("unknown note animation",r=>r["_notes"]![1]!["_customData"]!["_animation"]!["_definitePosition"]=new JArray(0,0,0));
        Refuse("invalid player curve",r=>r["_customData"]!["_customEvents"]![0]!["_data"]!["_position"]=new JArray(0,0));
        bool fullRefused=false;
        try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert");}catch(NotSupportedException){fullRefused=true;}
        check(fullRefused,"V2 nominal player projection cannot open Reference admission");
    }
}
