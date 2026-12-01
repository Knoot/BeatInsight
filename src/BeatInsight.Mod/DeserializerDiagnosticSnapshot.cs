using System;
using System.Collections;
using System.Collections.Generic;

namespace BeatInsight.Mod;

// Detached scalar evidence only; never retain manager, map, registry or events.
internal static class DeserializerDiagnosticSnapshot
{
    internal const int ModuleLimit=8,EventLimit=128;
    static readonly string[] Probes={"FogMove","BottomHolsterSupport","BottomBackground","PlayerMove"};
    internal static object Capture(object manager,object? level,object? map,object? original,object? tracks,Func<object?,string,object?> read)
    {
        int? Count(object? value)=>value is ICollection c?c.Count:read(value,"Count") is int count?count:(int?)null;
        object Source(object? source)
        {
            var custom=read(source,"customData") as IDictionary;
            object? Get(string name)=>custom!=null&&custom.Contains(name)?custom[name]:null;
            var events=read(source,"customEventDatas") as IEnumerable;
            int scanned=0;var fog=new List<object>();
            if(events!=null)foreach(var entry in events)
            {
                if(scanned==EventLimit)break;scanned++;
                if((read(entry,"eventType") as string)!="AssignFogTrack")continue;
                var data=read(entry,"customData") as IDictionary;
                object? name=data!=null&&data.Contains("_track")?data["_track"]:data!=null&&data.Contains("track")?data["track"]:null;
                fog.Add(new{track=name as string,trackType=name?.GetType().FullName});
            }
            int? total=Count(events);
            return new{type=source?.GetType().FullName,version=read(source,"version")?.ToString(),metadataReadable=custom!=null,
                environmentPresent=custom?.Contains("environment"),legacyEnvironmentPresent=custom?.Contains("_environment"),
                environment=Count(Get("environment")),legacyEnvironment=Count(Get("_environment")),materials=Count(Get("materials")),legacyMaterials=Count(Get("_materials")),
                eventCount=total,eventsScanned=scanned,eventsTruncated=events!=null&&(!total.HasValue||total.Value>scanned),fog};
        }
        var registrations=read(manager,"_customDataDeserializers") as IEnumerable;
        var modules=new List<object>();
        if(registrations!=null)foreach(var entry in registrations)
        {
            if(modules.Count==ModuleLimit)break;
            var constructor=read(entry,"_constructor") as System.Reflection.ConstructorInfo;
            modules.Add(new{id=read(entry,"Id") as string,enabled=read(entry,"Enabled") as bool?,
                deserializer=constructor?.DeclaringType?.FullName,instanceCreated=read(entry,"_instance")!=null});
        }
        var registry=tracks as IDictionary;var probes=new Dictionary<string,bool?>();
        foreach(string name in Probes)probes[name]=registry==null?(bool?)null:registry.Contains(name);
        int? moduleCount=Count(registrations);
        return new{levelId=read(level,"levelID") as string,moduleCount,modules,
            modulesTruncated=registrations!=null&&(!moduleCount.HasValue||moduleCount.Value>modules.Count),
            transformed=Source(map),untransformed=Source(original),registryCount=Count(registry),registryReadable=registry!=null,probes,
            scope="Bounded registration state and input metadata counts; fog search is a prefix, absent fog is inconclusive when truncated; no scene construction or mutation"};
    }
}
