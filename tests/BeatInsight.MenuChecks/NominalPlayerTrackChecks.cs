using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class NominalPlayerTrackChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"notes"}},{"b":4,"x":3,"y":0,"c":1,"d":8}],"customData":{"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"person","duration":0.05,"offsetPosition":[[0,0,0,0],[0,0,0,1]]}},{"b":0,"t":"AssignPlayerToTrack","d":{"track":"person"}}]},"obstacles":[{"b":2,"x":0,"y":2,"d":1,"w":4,"h":3}]}""";
        var features=new MenuVisibility().Features;
        SelectedMapAnalysis Analyze(JObject root)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("player","Standard","Expert",3,"",features:features,documents:new MapDocuments(info,root.ToString(),file:"map.dat")));
        var source=JObject.Parse(raw);var result=Analyze(source);
        check(result.NoteError==null&&result.SquatError!=null&&result.SquatCount==null,"Nominal player notes do not promote a physical wall timeline");
        check(result.LegacyHistoryStatus=="extension-positions-unverified"&&result.FirstLeftNote!=null&&result.FirstRightNote!=null,"Player projection closes legacy indices but retains raw first directions");
        var map=LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert",AnalysisFeatures.Average|AnalysisFeatures.FirstNotes,includeSwingWindowWalls:false);
        check(map.HasNoodleGeometry&&map.Input.Notes.All(n=>n.CutDirectionAngleOffset==null)&&map.Json==raw,"Player projection preserves source and never supplies physical tilt");
        check(source.ToString()==JObject.Parse(raw).ToString()&&result.BeatmapSha256==BeatmapFingerprint.Compute(source.ToString()),"Player source and fingerprint survive fallback");
        var empty=JObject.Parse(raw);empty["obstacles"]=new JArray();var emptyResult=Analyze(empty);
        check(emptyResult.NoteError==null&&emptyResult.SquatError==null&&emptyResult.SquatCount==0,"Player context preserves a proven empty wall set");
        void Refuse(string name,Action<JObject> change)
        {
            var root=JObject.Parse(raw);change(root);
            check(Analyze(root).NoteError!=null,name);
        }
        Refuse("Shared player/note track remains closed",r=>r["colorNotes"]![0]!["customData"]!["track"]="person");
        Refuse("Shared player/environment track remains closed",r=>r["customData"]!["environment"]=new JArray(new JObject{["id"]="x",["lookupMethod"]="Exact",["track"]="person"}));
        Refuse("Unknown environment binding shape remains closed",r=>r["customData"]!["environment"]=new JArray(new JObject{["id"]="x",["lookupMethod"]="Exact",["track"]=new JObject{["unknown"]="person"}}));
        Refuse("Shared player/wall track remains closed",r=>r["obstacles"]![0]!["customData"]=new JObject{["track"]="person"});
        Refuse("Parent events remain closed",r=>((JArray)r["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"unrelated","childrenTracks":["notes"]}}""")));
        Refuse("Explicit target needs its own scope",r=>r["customData"]!["customEvents"]![1]!["d"]!["target"]="Head");
        Refuse("Late assignment remains closed",r=>r["customData"]!["customEvents"]![1]!["b"]=1);
        var bare=JObject.Parse(raw);bare["customData"]!["customEvents"]![0]!.Remove();
        var bareResult=Analyze(bare);
        check(bareResult.NoteError==null&&bareResult.Corrected.LeftAverage==result.Corrected.LeftAverage
            &&bareResult.Corrected.RightAverage==result.Corrected.RightAverage
            &&bareResult.MedianLeft==result.MedianLeft&&bareResult.MedianRight==result.MedianRight,
            "Unwritten isolated player track preserves nominal swing metrics without a zero event");
        check(bareResult.SquatError!=null&&bareResult.LegacyHistoryStatus=="extension-positions-unverified"
            &&bareResult.BeatmapSha256==BeatmapFingerprint.Compute(bare.ToString()),
            "Bare player assignment preserves physical refusal, legacy barrier and source identity");
        bool bareReferenceRefused=false;
        try{LocalMap.LoadDocuments(new MapDocuments(info,bare.ToString(),file:"map.dat"),"Standard","Expert");}
        catch(NotSupportedException){bareReferenceRefused=true;}
        check(bareReferenceRefused,"Bare player assignment does not open full reference admission");
        foreach(string variant in new[]{"note","wall","environment","late","target","duplicate","time","parent"})
        {
            var invalid=(JObject)bare.DeepClone();var ev=(JObject)invalid["customData"]!["customEvents"]![0]!;
            switch(variant)
            {
                case "note":invalid["colorNotes"]![0]!["customData"]!["track"]="person";break;
                case "wall":invalid["obstacles"]![0]!["customData"]=new JObject{["track"]="person"};break;
                case "environment":invalid["customData"]!["environment"]=JArray.Parse("""[{"id":"x","lookupMethod":"Exact","track":"person"}]""");break;
                case "late":ev["b"]=1;break;
                case "target":ev["d"]!["target"]="Head";break;
                case "duplicate":((JArray)ev.Parent!).Add(ev.DeepClone());break;
                case "time":((JArray)ev.Parent!).Add(JObject.Parse("""{"b":0,"t":"AnimateTrack","d":{"track":"person","time":[[0,0],[1,1]]}}"""));break;
                case "parent":((JArray)ev.Parent!).Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"person","childrenTracks":["notes"]}}"""));break;
            }
            check(Analyze(invalid).NoteError!=null,"Bare player guard rejects "+variant);
        }
        Refuse("Multiple assignments remain closed",r=>((JArray)r["customData"]!["customEvents"]!).Add(r["customData"]!["customEvents"]![1]!.DeepClone()));
        Refuse("Moving offset remains closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["offsetPosition"]=new JArray(1,0,0));
        Refuse("World position remains closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["position"]=new JArray(0,0,0));
        Refuse("Repeated player writes remain closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["repeat"]=1);
        Refuse("Mixed target arrays remain closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["track"]=new JArray("person","notes"));
        Refuse("Unknown event types remain closed",r=>r["customData"]!["customEvents"]![0]!["t"]="UnverifiedEvent");
        Refuse("Unknown player properties remain closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["unverified"]=true);
        Refuse("Fake notes remain outside initial player scope",r=>r["colorNotes"]![0]!["customData"]!["NE_fake"]=true);
        var bareBomb=JObject.Parse(raw);bareBomb["bombNotes"]=JArray.Parse("""[{"b":3,"x":1,"y":0,"customData":{"track":"notes","color":[0.7,0.7,0.7,1]}}]""");
        check(Analyze(bareBomb).NoteError==null,"Property-only note/bomb track is admitted in initial player scope");
        var bareChain=(JObject)bareBomb.DeepClone();bareChain["burstSliders"]=JArray.Parse("""[{"b":2,"x":0,"y":0,"c":0,"d":1,"tb":4,"tx":3,"ty":0,"sc":4,"s":1,"customData":{"track":"notes"}}]""");
        check(Analyze(bareChain).NoteError==null,"Property-only chain may share an inert note/bomb track");
        void RefuseActor(string name,Action<JObject> change)
        {
            var root=(JObject)bareChain.DeepClone();change(root);check(Analyze(root).NoteError!=null,name);
        }
        RefuseActor("Moving tracked bombs remain closed",r=>r["bombNotes"]![0]!["customData"]!["animation"]=new JObject{["offsetPosition"]=new JArray(1,0,0)});
        RefuseActor("Fake tracked bombs remain closed",r=>r["bombNotes"]![0]!["customData"]!["NE_fake"]=true);
        RefuseActor("Bomb/player track collision remains closed",r=>r["bombNotes"]![0]!["customData"]!["track"]="person");
        RefuseActor("Chain/player track collision remains closed",r=>r["burstSliders"]![0]!["customData"]!["track"]="person");
        RefuseActor("Animated tracked chains remain closed",r=>r["burstSliders"]![0]!["customData"]!["animation"]=new JObject{["offsetPosition"]=new JArray(1,0,0)});
        RefuseActor("Shared actor track cannot receive even visual events",r=>((JArray)r["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":1,"t":"AnimateTrack","d":{"track":"notes","duration":1,"dissolve":[[1,0],[1,1]]}}""")));
        RefuseActor("Environment shared with actor track remains closed",r=>r["customData"]!["environment"]=JArray.Parse("""[{"id":"other","lookupMethod":"Exact","track":"notes"}]"""));
        Refuse("Named offset curves remain closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["offsetPosition"]="zero");
        bool fullRefused=false;
        try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert");}catch(NotSupportedException){fullRefused=true;}
        check(fullRefused,"Full reference admission is unchanged for player tracks");
    }
}
