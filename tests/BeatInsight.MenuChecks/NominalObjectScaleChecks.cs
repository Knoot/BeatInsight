using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class NominalObjectScaleChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Lawless","difficulty":"ExpertPlus","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        const string raw="""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"animation":{"scale":[[0.2,0.7,0.7,0],[0.7,0.7,0.7,0.5]]}}},{"b":4,"x":1,"y":1,"c":0,"d":0}],"bombNotes":[],"sliders":[{"b":2,"x":0,"y":0,"c":0,"d":1,"tb":4,"tx":1,"ty":1,"tc":0}],"burstSliders":[],"obstacles":[]}""";
        SelectedMapAnalysis Analyze(JObject root,AnalysisFeatures? features=null)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("object-scale","Lawless","ExpertPlus",4,"",features:features??new MenuVisibility().Features,documents:new MapDocuments(info,root.ToString(),file:"map.dat")));
        foreach(var scale in new[]{"[0.2,0.7,0.7]","[[0.2,0.7,0.7,0]]","[[0.2,0.7,0.7,0],[0.7,0.7,0.7,0.5]]","[[0.2,0.7,0.7,0],[0.7,0.7,0.7,1]]"})
        {
            var root=JObject.Parse(raw);root["colorNotes"]![0]!["customData"]!["animation"]!["scale"]=JArray.Parse(scale);
            var own=Analyze(root);check(own.NoteError==null&&own.FirstLeftNote?.CutDirectionAngleOffset==null,"Positive inline object scale supplies nominal arc notes with unknown physical tilt");
        }
        var map=LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Lawless","ExpertPlus",AnalysisFeatures.Average|AnalysisFeatures.FirstNotes,false);
        check(map.HasNoodleGeometry&&map.Features.Contains("noodle-nominal-object-scale")&&map.Json==raw,"Object scale projection records its scope and preserves source");
        void Refuse(string name,Action<JObject> change)
        {var changed=JObject.Parse(raw);change(changed);check(Analyze(changed).NoteError!=null,name);}
        foreach(var scale in new[]{"[0,1,1]","[-1,1,1]","[[1,1,1,0.1]]","[[1,1,1,0],[1,1,1,0]]","[[1,1,1,0],[1,1,1,1.1]]","[[1,1,1,0],[1,1,1,0.5],[1,1,1,1]]","[[1,1,1,0],[1,1,1,1,\"easeOutBack\"]]"})
            Refuse("Unverified object scale shape remains closed: "+scale,r=>r["colorNotes"]![0]!["customData"]!["animation"]!["scale"]=JArray.Parse(scale));
        Refuse("Named object scale remains closed",r=>r["colorNotes"]![0]!["customData"]!["animation"]!["scale"]="unverified");
        Refuse("Additional object geometry remains closed",r=>r["colorNotes"]![0]!["customData"]!["animation"]!["offsetPosition"]=new JArray(0,1,0));
        Refuse("Real bombs remain outside object-scale scope",r=>r["bombNotes"]=JArray.Parse("""[{"b":3,"x":1,"y":0}]"""));
        Refuse("Chains remain outside object-scale scope",r=>r["burstSliders"]=JArray.Parse("""[{"b":8,"x":0,"y":0,"c":1,"d":1,"tb":9,"tx":1,"ty":0,"sc":3,"s":1}]"""));
        var hidden=JObject.Parse(raw);hidden["colorNotes"]![0]!["customData"]!["animation"]!["scale"]="invalid";
        check(Analyze(hidden,AnalysisFeatures.Squats).SquatCount==0,"Hidden object scale metrics do not block independent squat-only request");
        bool refused=false;try{LocalMap.LoadDocuments(new MapDocuments(info,raw,file:"map.dat"),"Lawless","ExpertPlus");}catch(NotSupportedException){refused=true;}
        check(refused,"Object scale does not promote Reference admission");
    }
}
