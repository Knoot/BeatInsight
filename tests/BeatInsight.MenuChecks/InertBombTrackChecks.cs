using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class InertBombTrackChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1},{"b":2.04,"x":1,"y":1,"c":0,"d":1},{"b":4,"x":3,"y":0,"c":1,"d":8}],"bombNotes":[{"b":2,"x":1,"y":0,"customData":{"track":"bombs","coordinates":[-0.5,0],"noteJumpMovementSpeed":14,"noteJumpStartBeatOffset":-0.782}}],"sliders":[],"burstSliders":[],"obstacles":[],"customData":{"environment":[{"id":"fixture","lookupMethod":"Exact","track":"scene"}],"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"scene","duration":1,"offsetPosition":[[0,1,0,0],[0,2,0,1]]}}]}}""";
        SelectedMapAnalysis Analyze(JObject root,AnalysisFeatures? flags=null)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("inert-bomb","Standard","Expert",3,"",features:flags??new MenuVisibility().Features,documents:new MapDocuments(info,root.ToString(),file:"map.dat")));
        var root=JObject.Parse(raw);var own=Analyze(root);
        check(own.NoteError==null&&own.SquatCount==0&&own.FirstLeftNote?.CutDirectionAngleOffset==null,"Inert unshared bomb track supplies nominal metrics with unknown physical tilt");
        var map=LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert",AnalysisFeatures.Average|AnalysisFeatures.FirstNotes,false);
        check(map.HasNoodleGeometry&&map.Features.Contains("noodle-nominal-inert-bomb-tracks")&&map.Json==raw&&own.LegacyHistoryStatus=="extension-positions-unverified","Inert bomb projection preserves source and closes legacy positions");
        check(own.BeatmapSha256==BeatmapFingerprint.Compute(root.ToString()),"Inert bomb projection retains original fingerprint");
        var parentContext=JObject.Parse(raw);parentContext["customData"]!["environment"]=new JArray();
        ((JArray)parentContext["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"scene-root","childrenTracks":["scene"]}}"""));
        check(Analyze(parentContext).NoteError==null,"Unrelated parent context does not bind an inert bomb track");
        void Refuse(string name,Action<JObject> mutate)
        {var changed=JObject.Parse(raw);mutate(changed);check(Analyze(changed).NoteError!=null,name);}
        Refuse("Animated bomb remains closed",r=>r["bombNotes"]![0]!["customData"]!["animation"]=new JObject{["offsetPosition"]=new JArray(0,1,0)});
        var fake=JObject.Parse(raw);fake["bombNotes"]![0]!["customData"]!["NE_fake"]=true;
        var fakeMap=LocalMap.LoadDocuments(new MapDocuments(info,fake.ToString(),file:"map.dat"),"Standard","Expert",AnalysisFeatures.Average|AnalysisFeatures.FirstNotes,false);
        check(!fakeMap.Features.Contains("noodle-nominal-inert-bomb-tracks"),"Fake bomb keeps its prior profile without entering inert real-bomb projection");
        Refuse("Unknown bomb metadata remains closed",r=>r["bombNotes"]![0]!["customData"]!["unverified"]=true);
        Refuse("Invalid NJS remains closed",r=>r["bombNotes"]![0]!["customData"]!["noteJumpMovementSpeed"]=0);
        Refuse("Invalid offset remains closed",r=>r["bombNotes"]![0]!["customData"]!["noteJumpStartBeatOffset"]="invalid");
        Refuse("Invalid coordinates remain closed",r=>r["bombNotes"]![0]!["customData"]!["coordinates"]=new JArray(0));
        Refuse("Array bomb target stays outside narrow schema",r=>r["bombNotes"]![0]!["customData"]!["track"]=new JArray("bombs"));
        Refuse("Shared note track remains closed",r=>r["colorNotes"]![0]!["customData"]=new JObject{["track"]="bombs"});
        Refuse("Shared wall track remains closed",r=>r["obstacles"]=JArray.Parse("""[{"b":2,"x":0,"y":2,"d":1,"w":4,"h":3,"customData":{"track":"bombs"}}]"""));
        Refuse("Shared fake wall track remains closed",r=>r["customData"]!["fakeObstacles"]=JArray.Parse("""[{"b":2,"x":0,"y":2,"d":1,"w":4,"h":3,"customData":{"track":"bombs"}}]"""));
        Refuse("Shared environment remains closed",r=>r["customData"]!["environment"]=JArray.Parse("""[{"id":"fixture","lookupMethod":"Exact","track":"bombs"}]"""));
        Refuse("Shared material remains closed",r=>r["customData"]!["materials"]=JObject.Parse("""{"fixture":{"track":"bombs"}}"""));
        Refuse("Even visual writes on bomb track remain closed",r=>((JArray)r["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":1,"t":"AnimateTrack","d":{"track":"bombs","color":[1,1,1,1]}}""")));
        Refuse("Array event writes remain closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["track"]=new JArray("scene","bombs"));
        Refuse("Parent link remains closed",r=>((JArray)r["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"scene","childrenTracks":["bombs"]}}""")));
        Refuse("Player assignment remains closed",r=>((JArray)r["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":0,"t":"AssignPlayerToTrack","d":{"track":"player"}}""")));
        Refuse("Unknown event remains closed",r=>r["customData"]!["customEvents"]![0]!["t"]="UnverifiedEvent");
        Refuse("Unknown event metadata remains closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["unverified"]=true);
        Refuse("Legacy target alias remains closed",r=>r["customData"]!["customEvents"]![0]!["d"]!["_track"]="bombs");
        var distinct=JObject.Parse(raw);distinct["customData"]!["customEvents"]![0]!["d"]!["track"]="Bombs";
        check(Analyze(distinct).NoteError==null,"Track names remain case-sensitive");
        var hidden=JObject.Parse(raw);hidden["bombNotes"]![0]!["customData"]!["noteJumpMovementSpeed"]="invalid";
        check(Analyze(hidden,AnalysisFeatures.Squats).SquatCount==0,"Hidden note metrics do not validate inert bomb metadata");
        bool refused=false;try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Standard","Expert");}catch(NotSupportedException){refused=true;}
        check(refused,"Inert bomb tracks do not expand Reference admission");
    }
}
