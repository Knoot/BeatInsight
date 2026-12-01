using System.Reflection;
using System.Runtime.CompilerServices;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class FileSourceSnapshotChecks
{
    internal static void Run(string scratch,Action<bool,string> check)
    {
        var method=typeof(LocalMap).GetMethod("CaptureFileSource",BindingFlags.NonPublic|BindingFlags.Static)!;
        var capture=(Func<MapCase,JumpSettingsSnapshot?,CancellationToken,Func<AnalysisFeatures,bool,LoadedMap>>)method.CreateDelegate(typeof(Func<MapCase,JumpSettingsSnapshot?,CancellationToken,Func<AnalysisFeatures,bool,LoadedMap>>));
        string folder=Path.Combine(scratch,"file-source-snapshot");Directory.CreateDirectory(folder);
        var info=JObject.Parse("""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":["Noodle Extensions"]}}]}""");
        string original="""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":0}]}""";
        string infoFile=Path.Combine(folder,"Info.dat"),mapFile=Path.Combine(folder,"map.dat");
        File.WriteAllText(infoFile,info.ToString(Formatting.None));File.WriteAllText(mapFile,original);
        var selected=new MapCase{Folder=folder,File="map.dat",Characteristic="Standard",Difficulty="Expert"};
        using var cancellation=new CancellationTokenSource();
        var source=capture(selected,null,cancellation.Token);
        info["audio"]!["bpm"]=60;File.WriteAllText(infoFile,info.ToString(Formatting.None));
        File.WriteAllText(mapFile,"""{"version":"3.3.0","colorNotes":[{"b":6,"x":0,"y":0,"c":0,"d":2}]}""");
        var density=source(AnalysisFeatures.Density,false);
        var first=source(AnalysisFeatures.FirstNotes,false);
        check(density.Input.Notes.Single().Direction==1&&first.Input.Notes.Single().Direction==0,"Fallbacks use separate mutable trees, including density normalization");
        check(first.Input.Notes.Single().Time==1&&first.Bpm==120&&first.Json==original,"One request retains its captured Info/beatmap source and fingerprint text");
        var next=capture(selected,null,cancellation.Token)(AnalysisFeatures.FirstNotes,false);
        check(next.Input.Notes.Single().Time==6&&next.Bpm==60&&next.Input.Notes.Single().Direction==2,"A new request rereads modified Info and beatmap files");
        File.Delete(infoFile);File.Delete(mapFile);
        check(source(AnalysisFeatures.FirstNotes,false).Input.Notes.Single().Time==1,"Fallback does not reread deleted Info/beatmap files");
        check(source(AnalysisFeatures.OwnDeaths,false).Input.Duration==12,"Captured duration is evaluated only when requested");
        cancellation.Cancel();bool canceled=false;
        try{source(AnalysisFeatures.FirstNotes,false);}catch(OperationCanceledException){canceled=true;}
        check(canceled,"Captured file source still obeys request cancellation");

        string v4Folder=Path.Combine(scratch,"file-source-audio-snapshot");Directory.CreateDirectory(v4Folder);
        var v4Info=JObject.Parse("""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12,"audioDataFilename":"AudioData.dat"},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat"}]}""");
        File.WriteAllText(Path.Combine(v4Folder,"Info.dat"),v4Info.ToString());
        File.WriteAllText(Path.Combine(v4Folder,"map.dat"),"""{"version":"4.1.0","colorNotes":[{"b":2,"i":0}],"colorNotesData":[{"x":0,"y":0,"c":0,"d":0}]}""");
        var v4Case=new MapCase{Folder=v4Folder,File="map.dat",Characteristic="Standard",Difficulty="Expert"};
        var v4Source=capture(v4Case,null,CancellationToken.None);
        check(v4Source(AnalysisFeatures.OwnDeaths,false).Input.Duration==12,"Hidden v4 note analysis does not eagerly read AudioData");
        string audioFile=Path.Combine(v4Folder,"AudioData.dat");
        File.WriteAllText(audioFile,"""{"songFrequency":44100,"bpmData":[{"si":0,"ei":441000,"sb":0,"eb":20}]}""");
        var firstV4=v4Source(AnalysisFeatures.FirstNotes,false);File.Delete(audioFile);
        check(firstV4.Input.Notes.Single().Time==1&&v4Source(AnalysisFeatures.Density,false).Input.Notes.Single().Time==1,"Fallbacks retain the first requested AudioData source");
        bool missing=false;
        try{capture(v4Case,null,CancellationToken.None)(AnalysisFeatures.FirstNotes,false);}
        catch(NotSupportedException error){missing=error.Message=="AudioData file is missing for v4 timing";}
        check(missing,"A new request does not reuse old AudioData after removal");
        var ownership=CaptureOwnership(capture,v4Case);
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        check(!ownership.Reader.IsAlive&&!ownership.Context.IsAlive,"Prepared result does not retain the file snapshot loader or its context");
        check(ownership.Result.Input.Duration==12,"Prepared result stays usable after its source loader is collected");
        GC.KeepAlive(ownership.Result);
        HeaderReuse(scratch,capture,check);
    }

    static void HeaderReuse(string scratch,Func<MapCase,JumpSettingsSnapshot?,CancellationToken,Func<AnalysisFeatures,bool,LoadedMap>> capture,Action<bool,string> check)
    {
        foreach(string scenario in new[]{"ordinary","noodle","chroma","mapping","combined","unsupported-requirement","bad-version","bad-bpm","fake-without-loader","bad-json"})
        {
            string folder=Path.Combine(scratch,"identity-header-"+scenario);Directory.CreateDirectory(folder);
            var requirements=new JArray();
            if(scenario is "noodle" or "combined")requirements.Add("Noodle Extensions");
            if(scenario is "mapping" or "combined")requirements.Add("Mapping Extensions");
            if(scenario=="chroma")requirements.Add("Chroma");
            if(scenario=="unsupported-requirement")requirements.Add("Unverified Extension");
            var info=JObject.Parse("""{"version":"4.0.1","audio":{"bpm":120,"songDuration":12},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{}}]}""");
            info["difficultyBeatmaps"]![0]!["customData"]!["requirements"]=requirements;
            if(scenario=="bad-bpm")info["audio"]!["bpm"]=0;
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":0}]}""");
            if(scenario=="bad-version")root["version"]="5.0.0";
            if(scenario=="fake-without-loader")root["colorNotes"]![0]!["customData"]=new JObject{["NE_fake"]=true};
            if(scenario=="noodle")root["customData"]=JObject.Parse("""{"customEvents":[{"b":0,"t":"AssignPlayerToTrack","d":{"track":"player"}}]}""");
            string json=scenario=="bad-json"?"{":root.ToString(Formatting.None);
            File.WriteAllText(Path.Combine(folder,"Info.dat"),info.ToString());File.WriteAllText(Path.Combine(folder,"map.dat"),json);
            var selected=new MapCase{Folder=folder,File="map.dat",Characteristic="Standard",Difficulty="Expert"};
            using var cancellation=new CancellationTokenSource();var source=capture(selected,null,cancellation.Token);
            try{source(new MenuVisibility().Features,true);}catch(Exception e)when(e is NotSupportedException or JsonException){}
            LoadedMap? expected=null;Exception? expectedError=null;
            try{expected=LocalMap.Load(selected,AnalysisFeatures.OwnDeaths);}catch(Exception e){expectedError=e;}
            for(int repeat=0;repeat<2;repeat++)
            {
                LoadedMap? actual=null;Exception? error=null;
                try{actual=source(AnalysisFeatures.OwnDeaths,repeat==0);}catch(Exception e){error=e;}
                check(error?.GetType()==expectedError?.GetType()&&error?.Message==expectedError?.Message,"Identity header reuse preserves preflight refusals: "+scenario+"/"+repeat);
                if(expected!=null)
                {
                    check(actual!=null&&actual.Json==expected.Json&&actual.Bpm==expected.Bpm&&actual.Version==expected.Version
                        &&actual.MappingExtensions==expected.MappingExtensions&&actual.NoodleExtensions==expected.NoodleExtensions
                        &&actual.HasNoodleGeometry==expected.HasNoodleGeometry&&actual.Input.Duration==expected.Input.Duration
                        &&actual.Input.Notes.Length==0&&actual.Input.Walls.Length==0&&actual.SquatJson==null
                        &&actual.Features.SequenceEqual(expected.Features),"Identity header reuse matches fresh exact-feature load: "+scenario+"/"+repeat);
                    if(actual!.Features.Length>0)actual.Features[0]="caller mutation";
                }
            }
            cancellation.Cancel();bool canceled=false;
            try{source(AnalysisFeatures.OwnDeaths,true);}catch(OperationCanceledException){canceled=true;}
            check(canceled,"Cached identity obeys request cancellation: "+scenario);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (WeakReference Reader,WeakReference Context,LoadedMap Result) CaptureOwnership(
        Func<MapCase,JumpSettingsSnapshot?,CancellationToken,Func<AnalysisFeatures,bool,LoadedMap>> capture,MapCase selected)
    {
        var source=capture(selected,null,CancellationToken.None);
        return(new WeakReference(source),new WeakReference(source.Target!),source(AnalysisFeatures.OwnDeaths,false));
    }
}
