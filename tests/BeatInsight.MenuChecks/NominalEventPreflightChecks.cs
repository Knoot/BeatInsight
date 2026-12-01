using System.Reflection;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

internal static class NominalEventPreflightChecks
{
    delegate bool Rotation(JObject root,int major,string characteristic,out HashSet<string> affected,CancellationToken token);
    internal static void Run(Action<bool,string> check)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
        var assembly=typeof(LocalMap).Assembly;
        var scale=(Func<JObject,int,string,CancellationToken,bool>)assembly.GetType("BeatInsight.Formats.NoodleNominalTrackScale")!
            .GetMethod("Project",flags)!.CreateDelegate(typeof(Func<JObject,int,string,CancellationToken,bool>));
        var rotation=(Rotation)assembly.GetType("BeatInsight.Formats.NoodleNominalTrackRotation")!
            .GetMethod("ProjectCancelable",flags)!.CreateDelegate(typeof(Rotation));
        foreach(bool rotate in new[]{false,true})
        {
            bool Project(JObject root)
            {
                if(!rotate)return scale(root,3,"Standard",default);
                bool result=rotation(root,3,"Standard",out var affected,default);
                if(!result&&affected.Count!=0)throw new Exception("Refused rotation retained affected tracks");
                return result;
            }
            JObject Source()
            {
                var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1,"customData":{"track":"notes"}}],"customData":{"customEvents":[{"b":0,"t":"AnimateTrack","d":{"track":"notes","duration":1}}]}}""");
                root["customData"]!["customEvents"]![0]!["d"]![rotate?"localRotation":"scale"]=rotate?JArray.Parse("[[0,0,0,0],[0,30,0,1]]"):new JArray(.5,1,1);
                return root;
            }
            check(Project(Source()),"Known isolated baseline remains accepted: rotation="+rotate);
            foreach(string kind in new[]{"AssignPlayerToTrack","AnimateComponent","FutureEvent"})foreach(bool first in new[]{false,true})
            {
                var root=Source();var events=(JArray)root["customData"]!["customEvents"]!;
                var unrelated=new JObject{["b"]=0,["t"]=kind,["d"]=new JObject{["track"]="unrelated"}};
                if(first)events.Insert(0,unrelated);else events.Add(unrelated);
                string before=root.ToString();
                check(!Project(root)&&root.ToString()==before,"Unknown event keeps refusal and source atomicity: "+kind+"/"+first+"/"+rotate);
            }
            var malformed=Source();((JArray)malformed["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":0,"t":"AssignTrackParent","d":{"parentTrack":"parent","childrenTracks":{}}}"""));
            check(!Project(malformed),"Known event tag does not bypass parent field validation: "+rotate);
            var empty=Source();((JArray)empty["customData"]!["customEvents"]!).Add(JObject.Parse("""{"b":0,"t":"AssignPathAnimation","d":{}}"""));
            check(Project(empty),"Verified empty path event remains accepted: "+rotate);
            if(rotate)
            {
                foreach(bool visual in new[]{false,true})
                {
                    var root=Source();var events=(JArray)root["customData"]!["customEvents"]!;
                    var data=(JObject)events[0]!["d"]!;
                    data["offsetPosition"]=JArray.Parse("[[0,0,0,0],[0,0,0,1]]");
                    if(visual)data["dissolve"]=new JArray(1);
                    check(Project(root)&&(visual?events.Count==1&&data["localRotation"]==null&&data["offsetPosition"]==null&&data["dissolve"]!=null:events.Count==0),
                        "Rotation commit uses validated zero-offset edits and keeps visual data: "+visual);
                }
                foreach(string offset in new[]{"[[0,0,0,0],[1,0,0,1]]","[0,0]"})
                {
                    var root=Source();root["customData"]!["customEvents"]![0]!["d"]!["offsetPosition"]=JArray.Parse(offset);
                    string before=root.ToString();
                    check(!Project(root)&&root.ToString()==before,"Nonzero/malformed offsets cannot enter rotation commit: "+offset);
                }
            }
        }
    }
}
