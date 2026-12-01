using System.Reflection;
using System.Runtime.CompilerServices;
using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

static class DocumentSourceSnapshotChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var method=typeof(LocalMap).GetMethod("CaptureDocumentSourceWithContext",BindingFlags.NonPublic|BindingFlags.Static)!;
        var capture=method.CreateDelegate<Func<MapDocuments,string,string,JumpSettingsSnapshot?,CancellationToken,LegacyV2TimingPolicy,Func<AnalysisFeatures,bool,LoadedMap>>>();
        foreach(string scenario in new[]{"ordinary","neutral-noodle","noodle","mapping","combined","unsupported-requirement","bad-version","bad-bpm","bad-json"})
        {
            var info=JObject.Parse("""{"version":"4.0.1","audio":{"bpm":120},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat","customData":{"requirements":[]}}]}""");
            var requirements=(JArray)info["difficultyBeatmaps"]![0]!["customData"]!["requirements"]!;
            if(scenario is "noodle" or "neutral-noodle" or "combined")requirements.Add("Noodle Extensions");
            if(scenario is "mapping" or "combined")requirements.Add("Mapping Extensions");
            if(scenario=="unsupported-requirement")requirements.Add("Unverified Extension");
            if(scenario=="bad-bpm")info["audio"]!["bpm"]=0;
            var root=JObject.Parse("""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":0}]}""");
            if(scenario=="bad-version")root["version"]="5.0.0";
            if(scenario=="noodle")root["customData"]=JObject.Parse("""{"customEvents":[{"b":0,"t":"AssignPlayerToTrack","d":{"track":"person"}},{"b":0,"t":"AnimateTrack","d":{"track":"person","offsetPosition":[1,0,0]}}]}""");
            string json=scenario=="bad-json"?"{":root.ToString();
            var documents=MapDocuments.Custom(info.ToString(),json,null,12);
            using var cancellation=new CancellationTokenSource();
            var source=capture(documents,"Standard","Expert",null,cancellation.Token,LegacyV2TimingPolicy.NativeDefault);
            try{source(new MenuVisibility().Features,true);}catch(Exception e)when(e is NotSupportedException or JsonException){}
            LoadedMap? expected=null;Exception? expectedError=null;
            try{expected=LocalMap.LoadDocuments(documents,"Standard","Expert",AnalysisFeatures.OwnDeaths);}catch(Exception e){expectedError=e;}
            for(int repeat=0;repeat<2;repeat++)
            {
                LoadedMap? actual=null;Exception? error=null;
                try{actual=source(AnalysisFeatures.OwnDeaths,repeat==0);}catch(Exception e){error=e;}
                check(error?.GetType()==expectedError?.GetType()&&error?.Message==expectedError?.Message,"Document header reuse preserves preflight: "+scenario);
                if(expected!=null)
                {
                    check(actual!=null&&actual.Json==json&&actual.Bpm==expected.Bpm&&actual.Version==expected.Version
                        &&actual.Input.Duration==12&&actual.Input.Notes.Length==0&&actual.Input.Walls.Length==0
                        &&actual.NoodleExtensions==expected.NoodleExtensions&&actual.MappingExtensions==expected.MappingExtensions
                        &&actual.Features.SequenceEqual(expected.Features),"Document identity reuse preserves exact-feature output: "+scenario);
                    if(actual!.Features.Length>0)actual.Features[0]="caller mutation";
                }
            }
            if(scenario=="neutral-noodle")
            {
                var density=source(AnalysisFeatures.Density,false);var first=source(AnalysisFeatures.FirstNotes,false);
                check(density.Input.Notes.Single().Direction==1&&first.Input.Notes.Single().Direction==0,"Document fallbacks use fresh mutable note trees");
            }
            cancellation.Cancel();bool canceled=false;try{source(AnalysisFeatures.OwnDeaths,false);}catch(OperationCanceledException){canceled=true;}
            check(canceled,"Reused document header observes cancellation");
        }
        var docs=MapDocuments.Custom("""{"version":"4.0.1","audio":{"bpm":120},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"map.dat"}]}""","""{"version":"3.3.0","colorNotes":[]}""",null,12);
        var ownership=Ownership(capture,docs);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        check(!ownership.Reader.IsAlive&&!ownership.Context.IsAlive&&ownership.Result.Input.Duration==12,"Prepared result does not retain document reader/context");
        GC.KeepAlive(ownership.Result);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static (WeakReference Reader,WeakReference Context,LoadedMap Result) Ownership(
        Func<MapDocuments,string,string,JumpSettingsSnapshot?,CancellationToken,LegacyV2TimingPolicy,Func<AnalysisFeatures,bool,LoadedMap>> capture,MapDocuments documents)
    {
        var source=capture(documents,"Standard","Expert",null,CancellationToken.None,LegacyV2TimingPolicy.NativeDefault);
        return(new WeakReference(source),new WeakReference(source.Target!),source(AnalysisFeatures.OwnDeaths,false));
    }
}
