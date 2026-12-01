using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Initial default player assignment with absent or zero offset only. This permits nominal
// notes, never a physical player pose or a wall/squat timeline.
internal static class NoodleNominalPlayerTrack
{
    static bool Number(JToken? value,double min,double max)=>value!=null&&value.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)value)&&(double)value>=min&&(double)value<=max;
    static bool Assigned(JToken value,string name)=>value.Type==JTokenType.String?(string?)value==name:
        value is JArray array&&array.Any(v=>Assigned(v,name));
    internal static bool Project(JObject root,int major,string characteristic,bool wallContext,CancellationToken token)
    {
        if(major!=3||(string?)root["version"]!="3.3.0"||characteristic is not ("Standard" or "Lawless")
            ||root["customData"] is not JObject metadata||metadata["customEvents"] is not JArray events)return false;
        var assignments=events.OfType<JObject>().Where(e=>(string?)e["t"]=="AssignPlayerToTrack").Take(2).ToArray();
        if(assignments.Length!=1)return false;
        var assignment=assignments[0];
        if(!Number(assignment["b"],0,0)||assignment["d"] is not JObject {Count:1} assigned
            ||assigned["track"]?.Type!=JTokenType.String||string.IsNullOrEmpty((string?)assigned["track"]))return false;
        string name=(string)assigned["track"]!;
        if(new[]{"_customData","environment","_environment"}.Any(k=>!NoodleStaticProfile.IsEmptyTrackValue(root[k]))
            ||!NoodleStaticProfile.IsEmptyTrackValue(metadata["_customEvents"])
            ||root["colorNotes"] is not JArray notes)return false;
        if(!NoodleStaticProfile.IsEmptyTrackValue(root["bombNotes"])
            &&(root["bombNotes"] is not JArray bombs||bombs.Any(b=>!NoodleIsolatedVisualTracks.IsColorOnlyTrackObjectCancelable(b,true,token))))return false;
        foreach(var note in notes)
        {
            token.ThrowIfCancellationRequested();
            if(note is not JObject||NoodleFakeData.IsFake(note,3))return false;
        }
        var propertyTracks=new HashSet<string>(StringComparer.Ordinal);
        foreach(string collection in new[]{"bombNotes","burstSliders"})
            foreach(var item in root[collection] as JArray??new JArray())
                if(NoodleIsolatedVisualTracks.IsColorOnlyTrackObjectCancelable(item,true,token)&&item["customData"] is JObject data)
                {
                    var target=data["track"];
                    if(target?.Type==JTokenType.String)propertyTracks.Add((string)target!);
                    else if(target is JArray array)foreach(var member in array)propertyTracks.Add((string)member!);
                }
        var removals=new List<JToken>{assignment};
        foreach(var item in events)
        {
            token.ThrowIfCancellationRequested();
            if(item is not JObject ev||ev.Properties().Any(p=>p.Name is not ("b" or "t" or "d"))
                ||!Number(ev["b"],0,1000000)||ev["d"] is not JObject data||ev["t"]?.Type!=JTokenType.String)return false;
            if(ReferenceEquals(ev,assignment))continue;
            if((string)ev["t"]! !="AnimateTrack"||data["track"]==null||NoodleStaticProfile.IsEmptyTrackValue(data["track"]))return false;
            try{NoodleStaticProfile.ValidateTrackAssignment(data["track"]!,true);}catch(NotSupportedException){return false;}
            if(data.Properties().Any(p=>p.Name is not ("track" or "duration" or "easing" or "repeat" or "position" or "offsetPosition"
                or "rotation" or "localRotation" or "scale" or "dissolve" or "dissolveArrow" or "color")))return false;
            if(data["duration"]!=null&&!Number(data["duration"],0,1000000)
                ||data["repeat"]!=null&&(data["repeat"]!.Type!=JTokenType.Integer||!Number(data["repeat"],0,1000000))
                ||data["easing"]!=null&&(data["easing"]!.Type!=JTokenType.String||!NoodleVectorEasing.TryRead((string)data["easing"]!,out _)))return false;
            if(NoodleNominalTracks.Assigned(data["track"],propertyTracks))return false;
            if(!Assigned(data["track"]!,name))continue;
            if(data["track"]!.Type!=JTokenType.String||!Number(ev["b"],0,0)
                ||data.Properties().Any(p=>p.Name is not ("track" or "duration" or "easing" or "offsetPosition"))
                ||data["duration"]!=null&&!Number(data["duration"],0,1000000)
                ||data["easing"]!=null&&(data["easing"]!.Type!=JTokenType.String||!NoodleVectorEasing.TryRead((string)data["easing"]!,out _))
                ||data["offsetPosition"]==null||!NoodleVectorCurve.TryRead(data["offsetPosition"]!,out var curve)||!curve!.AlwaysZero)return false;
            removals.Add(ev);
        }
        // An unwritten Track property is null; TransformController leaves that
        // component unchanged. An explicit zero-offset event is not required.
        // Repeated writes still need a separate event-ordering scope.
        if(removals.Count>2)return false;
        // Look beyond ordinary notes: walls, fake arrays, environment/materials,
        // aliases and parent links can bind the same name. No name-only shortcut.
        bool Linked(JToken scope)
        {
            if(scope is not JContainer container)return false;
            foreach(var property in container.DescendantsAndSelf().OfType<JProperty>())
            {
                token.ThrowIfCancellationRequested();
                if(property.Name is ("track" or "_track" or "parentTrack" or "childrenTracks" or "_parentTrack" or "_childrenTracks"))
                {
                    try{NoodleStaticProfile.ValidateTrackAssignment(property.Value,true);}catch(NotSupportedException){return true;}
                    if(Assigned(property.Value,name))return true;
                }
            }
            return false;
        }
        foreach(var property in root.Properties())
            if(property.Name!="customData"&&Linked(property))return false;
        foreach(var property in metadata.Properties())
            if(property.Name!="customEvents"&&Linked(property))return false;
        bool emptyWalls=root["obstacles"]==null||root["obstacles"] is JArray walls&&walls.All(w=>w is JObject&&NoodleFakeData.IsFake(w,3));
        if(wallContext&&!emptyWalls)throw new NotSupportedException("Player-track physical wall context has not been validated");
        foreach(var item in removals)item.Remove();
        return true;
    }
}
