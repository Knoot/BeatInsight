using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace BeatInsight.Formats;

// A property-only note/arc track can remain nominal in a map with unrelated scene
// animation. Never infer neutrality across environment, material or parent links.
internal static class NoodleIsolatedVisualTracks
{
    static bool KnownEventKind(JToken? value)=>value?.Type==JTokenType.String
        &&(string?)value is "AssignTrackParent" or "AnimateTrack" or "AssignPathAnimation";
    internal static bool HasOnlyKnownEventKinds(JArray events,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        foreach(var entry in events)
        {
            token.ThrowIfCancellationRequested();
            if(entry is not JObject||!KnownEventKind(entry["t"]))return false;
        }
        token.ThrowIfCancellationRequested();return true;
    }
    static bool Number(JToken? value,double min,double max)=>value!=null
        &&value.Type is JTokenType.Integer or JTokenType.Float
        &&double.IsFinite((double)value)&&(double)value>=min&&(double)value<=max;
    static string[] Names(JToken? value,CancellationToken token=default)
    {
        if(value==null||NoodleStaticProfile.IsEmptyTrackValue(value))return Array.Empty<string>();
        NoodleStaticProfile.ValidateTrackAssignmentCancelable(value,true,token);
        if(value is not JArray array)return new[]{(string)value!};
        var names=new string[array.Count];
        for(int i=0;i<names.Length;i++){token.ThrowIfCancellationRequested();names[i]=(string)array[i]!;}
        return names;
    }
    internal static bool ColorPoints(JToken value)
        =>ColorPointsCancelable(value,default);
    internal static bool ColorPointsCancelable(JToken value,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(value is not JArray points||points.Count==0)return false;
        bool Color(JToken v)=>Number(v,-1000000,1000000);
        if(points.Count==4&&points.All(Color)){token.ThrowIfCancellationRequested();return true;}
        var times=new HashSet<double>();
        foreach(var point in points)
        {
            token.ThrowIfCancellationRequested();
            if(point is not JArray frame||frame.Count is not (5 or 6)
                ||!frame.Take(4).All(Color)||!Number(frame[4],0,1))return false;
            double time=(double)frame[4];if(!times.Add(time))return false;
            // Step is admitted only for color frames, never as a geometry clock.
            if(frame.Count==6&&(frame[5].Type!=JTokenType.String||
                (string)frame[5]! !="easeStep"&&!NoodleVectorEasing.TryRead((string)frame[5]!,out _)))return false;
        }
        token.ThrowIfCancellationRequested();return true;
    }
    static bool Visual(JObject data,CancellationToken token)
    {
        bool property=false;
        foreach(var p in data.Properties())
        {
            token.ThrowIfCancellationRequested();
            if(p.Name=="track")continue;
            if(p.Name=="duration"){if(!Number(p.Value,0,1000000))return false;continue;}
            if(p.Name=="repeat"){if(p.Value.Type!=JTokenType.Integer||!Number(p.Value,0,1000000))return false;continue;}
            if(p.Name=="easing")
            {if(p.Value.Type!=JTokenType.String||!NoodleVectorEasing.TryRead((string)p.Value!,out _))return false;continue;}
            if(p.Name=="color"){if(!ColorPointsCancelable(p.Value,token))return false;property=true;continue;}
            if(p.Name=="dissolve"||p.Name=="dissolveArrow")
            {if(!NoodleVisualEvents.PointsCancelable(p.Value,token))return false;property=true;continue;}
            return false;
        }
        return property;
    }
    internal static bool IsColorOnlyTrackObject(JToken item,bool allowTrack)
        =>IsColorOnlyTrackObjectCancelable(item,allowTrack,default);
    internal static bool IsColorOnlyTrackObjectCancelable(JToken item,bool allowTrack,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(item is not JObject||item["_customData"]!=null||NoodleFakeData.IsFake(item,3))return false;
        if(item["customData"]==null||item["customData"]!.Type==JTokenType.Null)return true;
        if(item["customData"] is not JObject data)return false;
        foreach(var property in data.Properties())
        {
            token.ThrowIfCancellationRequested();
            if(property.Name=="color"&&ColorPointsCancelable(property.Value,token))continue;
            if(property.Name=="track"&&allowTrack)
            {
                try{NoodleStaticProfile.ValidateTrackAssignmentCancelable(property.Value,true,token);}catch(NotSupportedException){return false;}
                continue;
            }
            return false;
        }
        return true;
    }
    internal static HashSet<string> Read(JObject root,int major,bool notes,bool allowPropertyOnlyTracks=false)
        =>ReadCore(root,major,notes,allowPropertyOnlyTracks,null,default);
    internal static HashSet<string> ReadCancelable(JObject root,int major,bool notes,bool allowPropertyOnlyTracks,CancellationToken token)
        =>ReadCore(root,major,notes,allowPropertyOnlyTracks,null,token);
    // Projection guards may omit already validated events without copying the
    // untouched map. Enumeration and all other source data remain read-only.
    internal static HashSet<string> ReadProjected(JObject root,int major,bool notes,IEnumerable<JToken> events)
        =>ReadCore(root,major,notes,false,events,default);
    internal static HashSet<string> ReadProjectedCancelable(JObject root,int major,bool notes,IEnumerable<JToken> events,CancellationToken token)
        =>ReadCore(root,major,notes,false,events,token);
    static HashSet<string> ReadCore(JObject root,int major,bool notes,bool allowPropertyOnlyTracks,IEnumerable<JToken>? projectedEvents,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var candidates=new HashSet<string>(StringComparer.Ordinal);
        if(major!=3||!notes)return candidates;
        try
        {
            if(root["customData"] is not JObject custom
                ||!NoodleStaticProfile.IsEmptyTrackValue(root["environment"])
                ||!NoodleStaticProfile.IsEmptyTrackValue(root["_environment"])
                ||root["_customData"]!=null&&root["_customData"]!.Type!=JTokenType.Null&&root["_customData"] is not JObject {Count:0}
                ||!NoodleStaticProfile.IsEmptyTrackValue(custom["_environment"])
                ||!NoodleStaticProfile.IsEmptyTrackValue(custom["_customEvents"]))return candidates;
            var excluded=new HashSet<string>(StringComparer.Ordinal);
            foreach(string key in new[]{"colorNotes","bombNotes","sliders","burstSliders","obstacles"})
            {
                token.ThrowIfCancellationRequested();
                if(root[key]==null||root[key]!.Type==JTokenType.Null)continue;
                if(root[key] is not JArray items)return new HashSet<string>(StringComparer.Ordinal);
                foreach(var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    if(item is not JObject||item["customData"]!=null&&item["customData"]!.Type!=JTokenType.Null&&item["customData"] is not JObject)
                        return new HashSet<string>(StringComparer.Ordinal);
                    var metadata=item["customData"] as JObject;
                    if(metadata?["_track"]!=null||item["_customData"] is JObject legacy&&!NoodleStaticProfile.IsEmptyTrackValue(legacy["_track"]))
                        return new HashSet<string>(StringComparer.Ordinal);
                    var names=Names(metadata?["track"],token);
                    bool ordinary=(key=="colorNotes"||key=="sliders")&&!NoodleFakeData.IsFake(item,3)&&((int?)item["c"]??0) is 0 or 1;
                    if(ordinary)candidates.UnionWith(names);
                    else if(!(allowPropertyOnlyTracks&&key is ("bombNotes" or "burstSliders")&&IsColorOnlyTrackObjectCancelable(item,true,token)))excluded.UnionWith(names);
                }
            }
            candidates.ExceptWith(excluded);
            if(candidates.Count==0)return candidates;
            void ExcludeBindings(JToken value)
            {
                foreach(var p in ((JContainer)value).DescendantsAndSelf().OfType<JProperty>())
                {
                    token.ThrowIfCancellationRequested();
                    if(p.Name=="track"||p.Name=="_track")excluded.UnionWith(Names(p.Value,token));
                }
            }
            if(custom["environment"]!=null&&custom["environment"]!.Type!=JTokenType.Null)
            {
                if(custom["environment"] is not JArray environment||environment.Any(e=>{token.ThrowIfCancellationRequested();return e is not JObject;}))return new HashSet<string>(StringComparer.Ordinal);
                ExcludeBindings(environment);
            }
            if(custom["materials"]!=null&&custom["materials"]!.Type!=JTokenType.Null)
            {
                if(custom["materials"] is not JObject materials||materials.Properties().Any(p=>{token.ThrowIfCancellationRequested();return p.Value.Type!=JTokenType.Null&&p.Value is not JObject;}))
                    return new HashSet<string>(StringComparer.Ordinal);
                ExcludeBindings(materials);
            }
            if(projectedEvents!=null||custom["customEvents"]!=null&&custom["customEvents"]!.Type!=JTokenType.Null)
            {
                if(projectedEvents==null&&custom["customEvents"] is not JArray)return new HashSet<string>(StringComparer.Ordinal);
                foreach(var ev in projectedEvents??(IEnumerable<JToken>)custom["customEvents"]!)
                {
                    token.ThrowIfCancellationRequested();
                    if(ev is not JObject obj||obj["d"] is not JObject data||!Number(obj["b"],0,1000000)
                        ||!KnownEventKind(obj["t"])||obj.Properties().Any(p=>p.Name!="b"&&p.Name!="t"&&p.Name!="d"))return new HashSet<string>(StringComparer.Ordinal);
                    string type=(string)obj["t"]!;
                    if(type=="AssignTrackParent")
                    {
                        // Exactly empty data fails native deserialization before
                        // binding a handler; it cannot connect these tracks.
                        if(data.Count==0)continue;
                        if(data["parentTrack"]?.Type!=JTokenType.String||Names(data["parentTrack"],token).Length!=1
                            ||Names(data["childrenTracks"],token).Length==0
                            ||data.Properties().Any(p=>p.Name!="parentTrack"&&p.Name!="childrenTracks"&&p.Name!="worldPositionStays")
                            ||data["worldPositionStays"]!=null&&data["worldPositionStays"]!.Type!=JTokenType.Boolean)return new HashSet<string>(StringComparer.Ordinal);
                        excluded.UnionWith(Names(data["parentTrack"],token));excluded.UnionWith(Names(data["childrenTracks"],token));
                    }
                    else if(type=="AnimateTrack"||type=="AssignPathAnimation")
                    {
                        if(data.Count==0)continue;
                        var targets=Names(data["track"],token);if(targets.Length==0)return new HashSet<string>(StringComparer.Ordinal);
                        if(targets.Any(candidates.Contains)&&(type!="AnimateTrack"||!Visual(data,token)))excluded.UnionWith(targets);
                    }
                    else return new HashSet<string>(StringComparer.Ordinal);
                }
            }
            token.ThrowIfCancellationRequested();
            candidates.ExceptWith(excluded);return candidates;
        }
        catch(Exception e) when(e is NotSupportedException or FormatException or OverflowException or InvalidCastException or ArgumentException)
        {return new HashSet<string>(StringComparer.Ordinal);}
    }
    internal static bool Contains(JToken value,HashSet<string> names,CancellationToken token=default)
    {
        var assigned=Names(value,token);return assigned.Length>0&&assigned.All(n=>{token.ThrowIfCancellationRequested();return names.Contains(n);});
    }
}
