using BeatInsight.Core;
using BeatInsight.Formats;
using Newtonsoft.Json.Linq;

static class CustomDocumentChecks
{
    internal static void Run(Action<bool,string> check)
    {
        foreach(string value in new[]{"{}",new string('a',4095)+"\U0001F3B5",new string('a',4095)+"\uD800",new string('ÿ',10000)})
        {
            var expected=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
            check(BeatmapFingerprint.Compute(value)==expected,"Chunked hash preserves UTF-8 bytes at buffer boundaries");
        }
        const string map="""{"version":"3.3.0","colorNotes":[{"b":2,"c":0,"d":1},{"b":4,"c":1,"d":8}],"obstacles":[]}""";
        foreach(bool old in new[]{true,false})
        {
            var info=old?JObject.Parse("""{"_version":"2.1.0","_beatsPerMinute":120,"_songFilename":"unreadable.egg","_difficultyBeatmapSets":[{"_beatmapCharacteristicName":"Standard","_difficultyBeatmaps":[{"_difficulty":"Expert","_beatmapFilename":"maps/Expert Standard.dat","_customData":{"_requirements":["Noodle Extensions"]}},{"_difficulty":"Hard","_beatmapFilename":"Hard.dat","_customData":{"_requirements":["Unverified Extension"]}}]}]}""")
                :JObject.Parse("""{"version":"4.0.1","audio":{"bpm":120,"songFilename":"unreadable.ogg"},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"maps/Expert Standard.dat","customData":{"requirements":["Noodle Extensions"]}},{"characteristic":"Standard","difficulty":"Hard","beatmapDataFilename":"Hard.dat","customData":{"requirements":["Unverified Extension"]}}]}""");
            SelectedMapAnalysis Analyze(MapDocuments documents,string difficulty="Expert",AnalysisFeatures? features=null)=>SelectedMapAnalyzer.Load(new SelectedMapRequest("custom-cache","Standard",difficulty,difficulty=="Expert"?3:2,
                "missing-map.dat",features:features??new MenuVisibility().Features,documents:documents));
            var documents=MapDocuments.Custom(info.ToString(),map,null,12);
            var actual=Analyze(documents);
            var expected=Analyze(new MapDocuments(info.ToString(),map,audioJson:null,file:"maps/Expert Standard.dat",durationSeconds:12));
            check(actual.NoteError==null&&actual.SquatCount==0&&actual.Duration==12,"Custom cached Info v"+(old?2:4)+" resolves the exact nested filename without filesystem fallback");
            check(JToken.DeepEquals(JToken.FromObject(actual.Corrected),JToken.FromObject(expected.Corrected))&&actual.MedianLeft==expected.MedianLeft,"Custom document metrics preserve explicit selection semantics");
            check(actual.BeatmapSha256==BeatmapFingerprint.Compute(map)&&documents.InfoJson==info.ToString()&&documents.BeatmapJson==map,"Captured original documents preserve fingerprint and metadata");
            bool unknown=false;
            try{LocalMap.LoadDocuments(documents,"Standard","Hard",AnalysisFeatures.Average);}catch(NotSupportedException){unknown=true;}
            check(unknown,"Cached requirements are not lost or replaced by bundled metadata");
            var duplicate=(JObject)info.DeepClone();var entries=(JArray)(old?duplicate["_difficultyBeatmapSets"]![0]!["_difficultyBeatmaps"]!:duplicate["difficultyBeatmaps"]!);entries.Add(entries[0]!.DeepClone());
            bool ambiguous=false;try{LocalMap.LoadDocuments(MapDocuments.Custom(duplicate.ToString(),map,null,12),"Standard","Expert");}catch(NotSupportedException){ambiguous=true;}
            check(ambiguous,"Duplicate cached selections do not guess a filename or requirements");
            bool missing=false;try{LocalMap.LoadDocuments(documents,"OneSaber","Expert");}catch(NotSupportedException){missing=true;}
            check(missing,"Cached selection requires the exact characteristic");
            foreach(float duration in new[]{float.NaN,float.PositiveInfinity,-1f})
            {
                bool invalid=false;try{LocalMap.LoadDocuments(MapDocuments.Custom(info.ToString(),map,null,duration),"Standard","Expert",AnalysisFeatures.Density);}catch(NotSupportedException){invalid=true;}
                check(invalid,"Invalid captured duration cannot fabricate a timeline");
                check(Analyze(MapDocuments.Custom(info.ToString(),map,null,duration),features:AnalysisFeatures.Average).NoteError==null,"Hidden timeline does not evaluate invalid duration");
            }
        }
        const string v4Info="""{"version":"4.0.1","audio":{"bpm":120,"audioDataFilename":"meta/AudioData.dat"},"difficultyBeatmaps":[{"characteristic":"Standard","difficulty":"Expert","beatmapDataFilename":"sub/Expert.dat","customData":{"requirements":["Chroma"]}}]}""";
        const string v4="""{"version":"4.1.0","colorNotes":[{"b":2,"i":0}],"colorNotesData":[{"x":0,"y":0,"c":0,"d":1}]}""";
        const string audio="""{"songFrequency":44100,"bpmData":[{"si":0,"ei":529200,"sb":0,"eb":24}]}""";
        var v4Map=LocalMap.LoadDocuments(MapDocuments.Custom(v4Info,v4,audio,12),"Standard","Expert",AnalysisFeatures.Average|AnalysisFeatures.Density);
        check(v4Map.Input.Duration==12&&v4Map.Input.Notes.Single().Time==1,"Custom v4 reads captured AudioData and duration without opening either path");
        const string segmentedMap="""{"version":"3.3.0","colorNotes":[{"b":0,"c":0,"d":1},{"b":1,"c":0,"d":1},{"b":3,"c":0,"d":1},{"b":4,"c":1,"d":1},{"b":5,"c":0,"d":1}],"obstacles":[]}""";
        var segmentedInfo=JObject.Parse(v4Info);
        segmentedInfo["audio"]!["audioDataFilename"]!.Parent!.Remove();
        var segmentedDocs=MapDocuments.Custom(segmentedInfo.ToString(),segmentedMap,null,3);
        const AnalysisFeatures swings=AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median;
        SelectedMapRequest Request(AnalysisFeatures features)=>new("test","Standard","Expert",3,"",
            features:features,documents:segmentedDocs);
        var one=SelectedMapAnalyzer.LoadSegmentedAsync(Request(swings),1,default).GetAwaiter().GetResult();
        var whole=SelectedMapAnalyzer.Load(Request(swings));
        var row=one.SwingSegments!.Single();
        check(one.Duration==3&&Math.Abs(row.AverageLeft-whole.Corrected.LeftAverage)<1e-6&&row.PeakLeft==whole.Corrected.LeftPeak
            &&row.MedianLeft==whole.MedianLeft&&one.Corrected.Segments.Length==0,"One swing segment matches the menu for in-song notes without requesting density");
        var two=SelectedMapAnalyzer.LoadSegmentedAsync(Request(swings|AnalysisFeatures.Density),2,default).GetAwaiter().GetResult();
        check(two.SwingSegments!.Length==2&&two.SwingSegments[0].AverageLeft==1.5&&two.SwingSegments[0].MedianLeft==1.5
            &&two.SwingSegments[0].PeakLeft==2&&two.SwingSegments[0].PeakRight==0
            &&two.SwingSegments[1].PeakLeft==1&&two.SwingSegments[1].PeakRight==1,"Swings on a segment boundary go into the earlier segment and are counted per hand");
        check(two.Corrected.Segments.SequenceEqual(new[]{2f,2f/1.5f})&&two.Corrected.Colors.Length==0,"Segmented density uses original event times without computing colors");
        foreach(int count in new[]{1,90,360})
        {
            var density=SelectedMapAnalyzer.LoadSegmentedAsync(Request(AnalysisFeatures.Density),count,default).GetAwaiter().GetResult();
            check(density.Corrected.Segments.Length==count&&density.SwingSegments==null,"Density-only request returns the requested resolution");
            if(count==90)check(density.Corrected.Segments.SequenceEqual(SelectedMapAnalyzer.Load(Request(AnalysisFeatures.Density)).Corrected.Segments),
                "90-segment density preserves the menu series");
        }

        bool audioMissing=false;try{LocalMap.LoadDocuments(MapDocuments.Custom(v4Info,v4,null,12),"Standard","Expert",AnalysisFeatures.Average);}catch(NotSupportedException){audioMissing=true;}
        check(audioMissing,"Missing captured v4 AudioData cannot fall back to disk");
    }
}
