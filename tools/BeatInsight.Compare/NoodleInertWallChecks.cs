using BeatInsight.Core;
using BeatInsight.Formats;
using BeatInsight.WallAlert;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Compare;

static class NoodleInertWallChecks
{
    internal static object Run(string gameRoot,string? inventory=null)
    {
        var probe=new NativeWallInteractionProbe(gameRoot);
        int cases=0,failed=0;var results=new List<object>();
        var info="""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""";
        foreach(int major in new[]{2,3})foreach(string shape in new[]{"ordinary","fake","noninteractive","mixed-inert","mixed-active","null","fake-array","explicit-active","wrong-alias","wrong-fake","fake-false","fake-and-active"})
        {
            string key=major==2?"_customData":"customData",wallsKey=major==2?"_obstacles":"obstacles";
            var root=JObject.Parse(major==2?"""{"_version":"2.6.0","_notes":[],"_customData":{"_customEvents":[{"_time":0,"_type":"AssignPlayerToTrack","_data":{"_track":"player"}}]}}""":"""{"version":"3.3.0","colorNotes":[],"customData":{"customEvents":[{"b":0,"t":"AssignPlayerToTrack","d":{"track":"player"}}]}}""");
            JObject Wall()=>major==2?JObject.Parse("""{"_time":2,"_lineIndex":0,"_type":1,"_width":4,"_duration":1}"""):JObject.Parse("""{"b":2,"x":0,"y":2,"w":4,"h":3,"d":1}""");
            var wall=Wall();var metadata=new JObject();wall[key]=metadata;
            if(shape is "fake" or "mixed-inert" or "mixed-active" or "fake-array" or "fake-and-active")metadata[major==2?"_fake":"NE_fake"]=true;
            if(shape=="noninteractive")metadata[major==2?"_interactable":"uninteractable"]=major==3;
            if(shape is "explicit-active" or "fake-and-active")metadata[major==2?"_interactable":"uninteractable"]=major==2;
            if(shape=="wrong-alias")metadata[major==2?"uninteractable":"_interactable"]=major==2;
            if(shape=="wrong-fake")metadata[major==2?"NE_fake":"_fake"]=true;
            if(shape=="fake-false")metadata[major==2?"_fake":"NE_fake"]=false;
            if(shape=="null")metadata[major==2?"_interactable":"uninteractable"]=JValue.CreateNull();
            var walls=new JArray(wall);root[wallsKey]=walls;
            if(shape is "mixed-inert" or "mixed-active")
            {
                var other=Wall();if(shape=="mixed-inert")other[key]=new JObject{[major==2?"_interactable":"uninteractable"]=major==3};walls.Add(other);
            }
            if(shape=="fake-array"&&major==3){metadata["NE_fake"]=false;root[wallsKey]=new JArray();root[key]!["fakeObstacles"]=new JArray(wall);}
            var observed=probe.Classify(root,major);bool expected=shape is "fake" or "noninteractive" or "mixed-inert" or "fake-array" or "fake-and-active";
            bool accepted=false;int? count=null;bool immutable=false;
            try
            {
                var loaded=LocalMap.LoadDocuments(new MapDocuments(info,root.ToString(),file:"map.dat"),"Standard","Expert",AnalysisFeatures.Squats|AnalysisFeatures.OwnDeaths);
                accepted=true;count=WallAlertAdapter.Count(loaded.SquatJson??loaded.Json,loaded.Bpm,noodleExtensions:true);
                immutable=loaded.Json==root.ToString()&&loaded.Input.Notes.Length==0;
            }
            catch(NotSupportedException){}
            bool pass=(observed.Damaging==0)==expected&&accepted==expected&&(!expected||count==0&&immutable);
            cases++;if(!pass)failed++;results.Add(new{major,shape,observed.Total,observed.Fake,observed.NonInteractive,observed.Damaging,accepted,count,immutable,pass});
        }
        if(inventory!=null)foreach(var item in JArray.Parse(File.ReadAllText(inventory)))
        {
            var selected=item.ToObject<MapCase>()!;string file=Path.Combine(selected.Folder,selected.File),json=File.ReadAllText(file);
            var root=JObject.Parse(json);int major=Version.Parse((string)(root["_version"]??root["version"])!).Major;
            var observed=probe.Classify(root,major);
            var loaded=LocalMap.Load(selected,AnalysisFeatures.Squats|AnalysisFeatures.OwnDeaths);
            int count=WallAlertAdapter.Count(loaded.SquatJson??loaded.Json,loaded.Bpm,noodleExtensions:true);
            bool pass=observed.Damaging==0&&count==0&&loaded.Json==json&&loaded.Input.Notes.Length==0&&File.ReadAllText(file)==json;
            cases++;if(!pass)failed++;results.Add(new{name=Path.GetFileName(selected.Folder),selected.Difficulty,mapSha256=Comparison.Hash(json),observed.Total,observed.Fake,observed.NonInteractive,observed.Damaging,count,pass});
        }
        return new{cases,failed,results,registrationAudit="Only ObstacleInitNoodlifier.Postfix calls AddActive; Fake/Uninteractable are readonly",scope="Actual custom saved obstacle collection and native Noodle flag constructors, extracted interaction/bounds branch and complete FakePatchesManager.BoundsNullCheck on controlled managed receivers. Only flags copied into a controlled base shape; no Unity Transform, physics or player-motion execution"};
    }
}
