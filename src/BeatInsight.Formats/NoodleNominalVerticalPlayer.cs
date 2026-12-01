using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Nominal streams only. Matching vertical event clocks do not establish
// physical compensation between player and note coordinate systems.
internal static class NoodleNominalVerticalPlayer
{
    static bool Number(JToken? v,double min,double max)=>v!=null&&v.Type is (JTokenType.Integer or JTokenType.Float)
        &&double.IsFinite((double)v)&&(double)v>=min&&(double)v<=max;
    static bool Vertical(JToken? v)=>NoodleVectorCurve.TryRead(v,out _)&&v is JArray frames
        &&frames.All(f=>f is JArray {Count:4 or 5} a&&(double)a[0]==0&&(double)a[2]==0);
    internal static bool Project(JObject root,int major,string characteristic,bool wallContext,CancellationToken token,out bool sharedWallProjection)
    {
        sharedWallProjection=false;
        if(major!=3||(string?)root["version"]!="3.3.0"||characteristic is not ("Standard" or "Lawless")
            ||root["customData"] is not JObject metadata||metadata["customEvents"] is not JArray events
            ||root["colorNotes"] is not JArray notes)return false;
        var assignments=events.OfType<JObject>().Where(e=>e["t"]?.Type==JTokenType.String&&(string)e["t"]! =="AssignPlayerToTrack").Take(2).ToArray();
        if(assignments.Length!=1||!Number(assignments[0]["b"],0,0)||assignments[0]["d"] is not JObject {Count:1} assigned
            ||assigned["track"]?.Type!=JTokenType.String||string.IsNullOrEmpty((string?)assigned["track"]))return false;
        string player=(string)assigned["track"]!;string? target=null;
        foreach(var note in notes)
        {
            token.ThrowIfCancellationRequested();
            var value=note["customData"]?["track"];if(value==null)continue;
            if(value.Type!=JTokenType.String||string.IsNullOrEmpty((string?)value))return false;
            string name=(string)value!;if(target!=null&&name!=target)return false;target=name;
        }
        if(target==null||target==player)return false;
        // The moving actor may belong to gameplay notes/bombs/sliders only.
        // Initial-player validation separately protects the player name.
        bool LinkedOrInvalid(JToken scope)
        {
            if(scope is not JContainer container)return false;
            foreach(var property in container.DescendantsAndSelf().OfType<JProperty>())
            {
                token.ThrowIfCancellationRequested();
                if(property.Name is not ("track" or "_track" or "parentTrack" or "childrenTracks" or "_parentTrack" or "_childrenTracks"))continue;
                try{NoodleStaticProfile.ValidateTrackAssignment(property.Value,true);}catch(NotSupportedException){return true;}
                if(property.Value.Type==JTokenType.String&&(string?)property.Value==target
                    ||property.Value is JArray names&&names.Any(n=>(string?)n==target))return true;
            }
            return false;
        }
        bool sharedWalls=false;
        bool KnownSharedWall(JToken value)
        {
            if(value is not JObject wall||wall.Properties().Any(p=>p.Name is not ("b" or "x" or "y" or "d" or "w" or "h" or "customData"))
                ||wall["customData"] is not JObject data||data["track"]?.Type!=JTokenType.String||(string?)data["track"]!=target
                ||data.Properties().Any(p=>p.Name is not ("track" or "coordinates" or "size" or "localRotation" or "_isAnchor"))
                ||!Number(wall["b"],0,1000000)||!Number(wall["d"],.000001,1000000)
                ||!Number(wall["x"],-1000000,1000000)||!Number(wall["y"],-1000000,1000000)
                ||!Number(wall["w"],.000001,1000000)||!Number(wall["h"],.000001,1000000)
                ||data["_isAnchor"]!=null&&data["_isAnchor"]!.Type!=JTokenType.Boolean)return false;
            foreach(string key in new[]{"coordinates","size","localRotation"})
                if(data[key]!=null&&(data[key] is not JArray values||values.Count!=(key=="coordinates"?2:3)
                    ||values.Any(v=>!Number(v,key=="size"?.000001:-1000000,1000000))))return false;
            return true;
        }
        foreach(var property in root.Properties())
        {
            if(property.Name is ("colorNotes" or "bombNotes" or "sliders" or "burstSliders" or "customData")||!LinkedOrInvalid(property))continue;
            if(property.Name!="obstacles"||property.Value is not JArray walls)return false;
            foreach(var wall in walls)
            {
                token.ThrowIfCancellationRequested();
                if(!LinkedOrInvalid(wall))continue;
                if(!KnownSharedWall(wall))return false;
                sharedWalls=true;
            }
        }
        foreach(var property in metadata.Properties())
            if(property.Name!="customEvents"&&LinkedOrInvalid(property))return false;
        var playerEvents=new List<(int Index,JObject Event)>();var noteEvents=new List<(int Index,JObject Event)>();
        for(int i=0;i<events.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            if(events[i] is not JObject ev||ev.Properties().Any(p=>p.Name is not ("b" or "t" or "d"))
                ||!Number(ev["b"],0,1000000)||ev["d"] is not JObject data||ev["t"]?.Type!=JTokenType.String)return false;
            if(ReferenceEquals(ev,assignments[0]))continue;
            if((string)ev["t"]! !="AnimateTrack"||data["track"]?.Type!=JTokenType.String)return false;
            string name=(string)data["track"]!;
            if(name!=player&&name!=target)continue;
            if(name==player&&Number(ev["b"],0,0)&&data["offsetPosition"]!=null
                &&NoodleVectorCurve.TryRead(data["offsetPosition"],out var zero)&&zero!.AlwaysZero)continue;
            string field=name==player?"position":"offsetPosition";
            if(data.Properties().Any(p=>p.Name!="track"&&p.Name!="duration"&&p.Name!=field)
                ||!Number(data["duration"],.000001,1000000)||!Vertical(data[field]))return false;
            (name==player?playerEvents:noteEvents).Add((i,ev));
        }
        if(playerEvents.Count==0||playerEvents.Count!=noteEvents.Count)return false;
        playerEvents.Sort((a,b)=>((double)a.Event["b"]!).CompareTo((double)b.Event["b"]!));
        noteEvents.Sort((a,b)=>((double)a.Event["b"]!).CompareTo((double)b.Event["b"]!));
        for(int i=0;i<playerEvents.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var p=playerEvents[i].Event;var n=noteEvents[i].Event;
            double delta=(double)n["b"]!-(double)p["b"]!;
            if(Math.Abs(delta-.001)>.000001||(double)p["d"]!["duration"]! !=(double)n["d"]!["duration"]!)return false;
            if(i>0&&(double)p["b"]! <(double)playerEvents[i-1].Event["b"]!+(double)playerEvents[i-1].Event["d"]!["duration"]!)return false;
            var a=(JArray)p["d"]!["position"]!;var b=(JArray)n["d"]!["offsetPosition"]!;
            if(a.Count!=b.Count)return false;
            for(int j=0;j<a.Count;j++)
                if(!JToken.DeepEquals(new JArray(a[j].Skip(3)),new JArray(b[j].Skip(3))))return false;
        }
        // Validate the resulting initial-player context before touching the
        // caller's working tree. Failed guards cannot partially erase events.
        var copy=(JObject)root.DeepClone();var reduced=(JArray)copy["customData"]!["customEvents"]!;
        foreach(int index in playerEvents.Concat(noteEvents).Select(e=>e.Index).OrderByDescending(i=>i))reduced.RemoveAt(index);
        if(sharedWalls)foreach(var wall in (JArray)copy["obstacles"]!)
            if((string?)wall["customData"]?["track"]==target)((JObject)wall["customData"]!).Remove("track");
        if(!NoodleNominalPlayerTrack.Project(copy,major,characteristic,wallContext,token))return false;
        metadata["customEvents"]=reduced;
        if(sharedWalls)root["obstacles"]=copy["obstacles"]!;
        sharedWallProjection=sharedWalls;
        return true;
    }
}
