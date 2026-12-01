using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Disjoint v2 player tracks and constant vertical note offsets. This projects
// nominal note data only; neither player pose nor collision timing is inferred.
internal static class NoodleNominalV2Player
{
    static bool Number(JToken? value)=>value!=null&&value.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)value)&&(double)value>=0&&(double)value<=1000000;
    internal static bool Project(JObject root,int major,string characteristic,bool wallContext,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(major!=2||characteristic is not ("Standard" or "Lawless")
            ||root["_notes"] is not JArray notes||root["_customData"] is not JObject metadata
            ||metadata["_customEvents"] is not JArray events
            ||new[]{"customData","environment","_environment","_sliders","sliders","burstSliders"}
                .Any(k=>!NoodleStaticProfile.IsEmptyTrackValue(root[k]))
            ||!NoodleStaticProfile.IsEmptyTrackValue(metadata["customEvents"]))return false;
        var players=new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in events)
        {
            token.ThrowIfCancellationRequested();
            if(item is not JObject ev||ev.Properties().Any(p=>p.Name is not ("_time" or "_type" or "_data"))
                ||!Number(ev["_time"])||ev["_type"]?.Type!=JTokenType.String||ev["_data"] is not JObject data
                ||data["_track"]?.Type!=JTokenType.String||string.IsNullOrEmpty((string?)data["_track"]))return false;
            string type=(string)ev["_type"]!;
            if(type=="AssignPlayerToTrack")
            {
                // The v2 assignment consumes the track, not a transition duration.
                if(data.Properties().Any(p=>p.Name is not ("_track" or "_duration"))
                    ||data["_duration"]!=null&&!Number(data["_duration"]))return false;
                players.Add((string)data["_track"]!);
            }
            else if(type!="AnimateTrack")return false;
        }
        if(players.Count==0)return false;
        foreach(var ev in events.Cast<JObject>())
        {
            token.ThrowIfCancellationRequested();
            if((string)ev["_type"]! =="AssignPlayerToTrack")continue;
            var data=(JObject)ev["_data"]!;
            if(!players.Contains((string)data["_track"]!)
                ||data.Properties().Any(p=>p.Name is not ("_track" or "_duration" or "_position" or "_easing"))
                ||data["_duration"]!=null&&!Number(data["_duration"])
                ||data["_easing"]!=null&&(data["_easing"]!.Type!=JTokenType.String||!NoodleVectorEasing.TryRead((string)data["_easing"]!,out _))
                ||!NoodleVectorCurve.TryReadCancelable(data["_position"],out _,token))return false;
        }
        bool Linked(JToken scope)
        {
            if(scope is not JContainer container)return false;
            foreach(var p in container.DescendantsAndSelf().OfType<JProperty>())
            {
                token.ThrowIfCancellationRequested();
                if(p.Name is not ("track" or "_track" or "parentTrack" or "_parentTrack" or "childrenTracks" or "_childrenTracks"))continue;
                try{NoodleStaticProfile.ValidateTrackAssignmentCancelable(p.Value,true,token);}catch(NotSupportedException){return true;}
                if(NoodleNominalTracks.Assigned(p.Value,players))return true;
            }
            return false;
        }
        foreach(var p in root.Properties())if(p.Name!="_customData"&&Linked(p))return false;
        foreach(var p in metadata.Properties())if(p.Name!="_customEvents"&&Linked(p))return false;
        var offsets=new List<JProperty>();
        foreach(var note in notes)
        {
            token.ThrowIfCancellationRequested();
            if(note is not JObject||note["_customData"] is JToken custom&&custom.Type!=JTokenType.Null&&custom is not JObject)return false;
            if((note["_customData"] as JObject)?["_animation"] is not JObject animation||animation.Property("_position") is not JProperty position)continue;
            if(note["_type"]?.Type!=JTokenType.Integer||(double)note["_type"]! is not (0 or 1)||NoodleFakeData.IsFake(note,2)
                ||!NoodleVectorCurve.TryReadCancelable(position.Value,out var curve,token))return false;
            var first=curve!.At(0);
            if(first.X!=0||first.Z!=0)return false;
            if(position.Value is JArray frames&&frames[0] is JArray)
                foreach(var frame in frames)
                {
                    token.ThrowIfCancellationRequested();
                    if((double)frame[0]! !=0||(double)frame[2]! !=0||(float)frame[1]! !=first.Y)return false;
                }
            offsets.Add(position);
        }
        if(offsets.Count==0)return false;
        if(wallContext&&root["_obstacles"] is not null and not JArray {Count:0})
            throw new NotSupportedException("Player-track physical wall context has not been validated");
        // Mutate only after every scope check. Other object metadata remains
        // subject to the ordinary validator; the original JSON is kept by LocalMap.
        events.RemoveAll();
        foreach(var offset in offsets)offset.Remove();
        return true;
    }
}
