using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// Restrict only independent canonical track events. No parent/environment inference.
internal static class NoodleTrackScope
{
    static bool Number(JToken? token)
        =>token!=null&&(token.Type==JTokenType.Integer||token.Type==JTokenType.Float)
            &&(double)token>=0&&(double)token<=1000000;
    internal static bool TrySelectReadOnly(JObject root,JArray events,bool notes,bool walls,out IReadOnlyList<JToken> selected,CancellationToken token)
    {
        var result=new List<JToken>();selected=result;
        token.ThrowIfCancellationRequested();
        foreach(var metadata in new JToken?[]{root,root["customData"],root["_customData"]})
            if(metadata is JObject obj&&new[]{"environment","_environment"}.Any(k=>!NoodleStaticProfile.IsEmptyTrackValue(obj[k])))return false;
        var tracks=new HashSet<string>(StringComparer.Ordinal);
        var collections=new List<string>();
        if(notes)collections.AddRange(new[]{"colorNotes","bombNotes","sliders","burstSliders"});
        if(walls)collections.Add("obstacles");
        try
        {
            foreach(string key in collections)
            {
                token.ThrowIfCancellationRequested();
                if(root[key]==null||root[key]!.Type==JTokenType.Null)continue;
                if(root[key] is not JArray items)return false;
                foreach(var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    if(item is not JObject)return false;
                    if(item["customData"] is JToken custom&&custom.Type!=JTokenType.Null&&custom is not JObject)return false;
                    var assignment=(item["customData"] as JObject)?["track"];
                    if(assignment==null||NoodleStaticProfile.IsEmptyTrackValue(assignment))continue;
                    NoodleStaticProfile.ValidateTrackAssignmentCancelable(assignment,true,token);
                    if(assignment is JArray names)foreach(var name in names)
                    {token.ThrowIfCancellationRequested();tracks.Add((string)name!);}
                    else tracks.Add((string)assignment!);
                }
            }
            foreach(var ev in events)
            {
                token.ThrowIfCancellationRequested();
                if(ev is not JObject obj||obj["d"] is not JObject data||!Number(obj["b"])||obj["t"]?.Type!=JTokenType.String
                    ||obj.Properties().Any(p=>p.Name!="b"&&p.Name!="t"&&p.Name!="d"))return false;
                string type=(string)obj["t"]!;
                if(type!="AnimateTrack"&&type!="AssignPathAnimation")return false;
                var target=data["track"];
                if(target==null||NoodleStaticProfile.IsEmptyTrackValue(target))return false;
                NoodleStaticProfile.ValidateTrackAssignmentCancelable(target,true,token);
                foreach(var p in data.Properties())
                {
                    token.ThrowIfCancellationRequested();
                    if(p.Name=="track")continue;
                    if(p.Name=="duration"){if(!Number(p.Value))return false;continue;}
                    if(p.Name=="easing")
                    {if(p.Value.Type!=JTokenType.String||!NoodleVectorEasing.TryRead((string)p.Value!,out _))return false;continue;}
                    if(p.Name=="dissolve"||p.Name=="dissolveArrow")
                    {if(!NoodleVisualEvents.PointsCancelable(p.Value,token))return false;continue;}
                    if(p.Name!="offsetPosition"&&p.Name!="definitePosition"&&p.Name!="localRotation"&&p.Name!="worldRotation"&&p.Name!="scale")return false;
                    if(!NoodleVectorCurve.TryReadCancelable(p.Value,out _,token))return false;
                }
                bool relevant=target is JArray a?a.Any(n=>{token.ThrowIfCancellationRequested();return tracks.Contains((string)n!);}):tracks.Contains((string)target!);
                if(relevant)result.Add(ev);
            }
        }
        catch(NotSupportedException){return false;}
        token.ThrowIfCancellationRequested();return true;
    }
}
