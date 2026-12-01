using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

internal static class LegacyTimingChecks
{
    internal static void Run(Action<bool,string> check)
    {
        string raw="""{"_version":"2.2.0","_notes":[{"_time":1,"_lineIndex":0,"_lineLayer":0,"_type":0,"_cutDirection":1},{"_time":4,"_lineIndex":3,"_lineLayer":0,"_type":1,"_cutDirection":1}],"_events":[{"_time":2,"_type":10,"_value":180,"_floatValue":90}]}""";
        var modern=JObject.Parse(raw);modern["_version"]="2.5.0";
        var source=MapDocuments.Bundled(raw,null,120,12,"Standard","Expert");
        var verification=MapDocuments.Bundled(modern.ToString(),null,120,12,"Standard","Expert");
        for(int mask=0;mask<256;mask++)
        {
            var features=(AnalysisFeatures)mask;
            var actual=SelectedMapAnalyzer.Load(new SelectedMapRequest("timing","Standard","Expert",3,"",features:features,documents:source,timingPolicy:LegacyV2TimingPolicy.CustomSaveData));
            var expected=SelectedMapAnalyzer.Load(new SelectedMapRequest("timing","Standard","Expert",3,"",features:features,documents:verification));
            check(JToken.DeepEquals(JToken.FromObject(actual.Corrected),JToken.FromObject(expected.Corrected)),"Custom legacy timing matches the independently verified modern projection for mask "+mask);
            check(actual.TimingPolicy==LegacyV2TimingPolicy.CustomSaveData&&actual.NoteError==expected.NoteError&&actual.SquatCount==expected.SquatCount
                &&actual.DensityError==expected.DensityError&&actual.Duration==expected.Duration&&actual.MedianLeft==expected.MedianLeft&&actual.MedianRight==expected.MedianRight,
                "Custom context survives hidden features and independent fallback for mask "+mask);
        }
        var native=SelectedMapAnalyzer.Load(new SelectedMapRequest("timing","Standard","Expert",3,"",features:AnalysisFeatures.Peak,documents:source));
        var custom=SelectedMapAnalyzer.Load(new SelectedMapRequest("timing","Standard","Expert",3,"",features:AnalysisFeatures.Peak,documents:source,timingPolicy:LegacyV2TimingPolicy.CustomSaveData));
        check(native.Corrected.LeftBins.Length==2&&custom.Corrected.LeftBins.Length==3,"Unknown/default loader context retains native pre-2.5 tempo semantics");
        string originalKey=SelectedMapRequest.SelectionIdentity("timing",3,"Standard",AnalysisFeatures.Peak,null);
        check(originalKey==SelectedMapRequest.SelectionIdentity("timing",3,"Standard",AnalysisFeatures.Peak,null,false,LegacyV2TimingPolicy.NativeDefault)
            &&originalKey!=SelectedMapRequest.SelectionIdentity("timing",3,"Standard",AnalysisFeatures.Peak,null,false,LegacyV2TimingPolicy.CustomSaveData),"Loader policy invalidates selection identity while preserving default identity");
        bool invalid=false;
        try{new SelectedMapRequest("timing","Standard","Expert",3,"",timingPolicy:(LegacyV2TimingPolicy)7);}catch(ArgumentOutOfRangeException){invalid=true;}
        check(invalid,"Unknown timing policies are rejected");
        check(source.BeatmapJson==raw,"Timing context does not rewrite source JSON");
    }
}
