using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeatInsight.Core;
using Newtonsoft.Json;
using BeatInsight.WallAlert;

namespace BeatInsight.Formats;

// Immutable source snapshot only: no Unity objects cross into the worker.
public sealed class SelectedMapRequest
{
    public string LevelId {get;}
    public string Characteristic {get;}
    public string Difficulty {get;}
    public int DifficultyRank {get;}
    public string BeatmapFile {get;}
    public string? LegacyHistoryFile {get;}
    public string? OwnHistoryFile {get;}
    public string? UnavailableReason {get;}
    public AnalysisFeatures Features {get;}
    public JumpSettingsSnapshot? JumpSettings {get;}
    public bool PreserveExtendedWallLayers {get;}
    public MapDocuments? Documents {get;}
    public LegacyV2TimingPolicy TimingPolicy {get;}
    public SelectedMapRequest(string levelId,string characteristic,string difficulty,int difficultyRank,string beatmapFile,
        string? legacyHistoryFile=null,string? ownHistoryFile=null,string? unavailableReason=null,AnalysisFeatures features=AnalysisFeatures.All,JumpSettingsSnapshot? jumpSettings=null,bool preserveExtendedWallLayers=false,MapDocuments? documents=null,LegacyV2TimingPolicy timingPolicy=LegacyV2TimingPolicy.NativeDefault)
    {
        if(timingPolicy is not (LegacyV2TimingPolicy.NativeDefault or LegacyV2TimingPolicy.CustomSaveData))throw new ArgumentOutOfRangeException(nameof(timingPolicy));
        TimingPolicy=timingPolicy;
        LevelId=levelId;Characteristic=characteristic;Difficulty=difficulty;DifficultyRank=difficultyRank;BeatmapFile=beatmapFile;
        LegacyHistoryFile=legacyHistoryFile;OwnHistoryFile=ownHistoryFile;UnavailableReason=unavailableReason;
        Documents=documents;
        PreserveExtendedWallLayers=(features&AnalysisFeatures.Squats)!=0&&preserveExtendedWallLayers;
        Features=features;JumpSettings=(features&AnalysisFeatures.Squats)!=0?jumpSettings:null;
    }
    public static string SelectionIdentity(string levelId,int rank,string characteristic,AnalysisFeatures features,JumpSettingsSnapshot? jumpSettings,bool preserveExtendedWallLayers=false,LegacyV2TimingPolicy timingPolicy=LegacyV2TimingPolicy.NativeDefault)
        =>PlayHistory.Key(levelId,rank,characteristic)+"|"+(int)features+
            ((features&AnalysisFeatures.Squats)!=0?"|jump:"+(jumpSettings?.CacheIdentity??"unknown")+(preserveExtendedWallLayers?"|extended-wall-layers":""):"")
            +(timingPolicy==LegacyV2TimingPolicy.NativeDefault?"":"|timing:"+timingPolicy);
}

public sealed class SelectedMapAnalysis
{
    internal SelectedMapAnalysis CopyStatic()
    {
        var copy=(SelectedMapAnalysis)MemberwiseClone();
        copy.Compatible=Compatible.Copy();
        copy.Corrected=Corrected.Copy();
        copy.SwingSegments=SwingSegments==null?null:(SwingSegmentStatistics[])SwingSegments.Clone();
        copy.FirstLeftNote=FirstLeftNote?.Copy();
        copy.FirstRightNote=FirstRightNote?.Copy();
        return copy;
    }

    public LegacyV2TimingPolicy TimingPolicy {get;set;}
    public JumpSettingsSnapshot? JumpSettings {get;set;}
    public AnalysisFeatures Features {get;set;}=AnalysisFeatures.All;
    public string MapKey {get;set;}="";
    public string BeatmapSha256 {get;set;}="";
    public string MapVersion {get;set;}="";
    public float Duration {get;set;}
    public SwingSegmentStatistics[]? SwingSegments {get;set;}
    public AnalysisResult Compatible {get;set;}=new AnalysisResult();
    public AnalysisResult Corrected {get;set;}=new AnalysisResult();
    public double MedianLeft {get;set;}
    public double MedianRight {get;set;}
    public string MedianPolicy=>WindowStatistics.ActiveHandMedianPolicy;
    public string MedianUnit=>"swings/s";
    public string GraphUnit=>"prepared-objects/s";
    public bool HasLeftNote {get;set;}
    public bool HasRightNote {get;set;}
    public MapNote? FirstLeftNote {get;set;}
    public MapNote? FirstRightNote {get;set;}
    public int? SquatCount {get;set;}
    public string? SquatError {get;set;}
    public string? NoteError {get;set;}
    public bool IndependentDensity {get;set;}
    public string? DensityError {get;set;}
    public string LegacyHistoryStatus {get;set;}="not-requested";
    public string OwnHistoryStatus {get;set;}="not-requested";
    public DeathMarker[] DeathMarkers {get;set;}=Array.Empty<DeathMarker>();
}

public static class SelectedMapAnalyzer
{
    public static Task<SelectedMapAnalysis> LoadAsync(SelectedMapRequest request,CancellationToken token)
        =>Task.Run(()=>Load(request,token),token);

    public static SelectedMapAnalysis Load(SelectedMapRequest request,CancellationToken token=default)
        => Load(request, token, 0);

    public static Task<SelectedMapAnalysis> LoadSegmentedAsync(SelectedMapRequest request, int segmentCount, CancellationToken token)
    {
        if (segmentCount < 1 || segmentCount > 360) throw new ArgumentOutOfRangeException(nameof(segmentCount));
        return Task.Run(() => Load(request, token, segmentCount), token);
    }

    internal sealed class HistoryProjection
    {
        internal float[]? LegacyTimes;
        internal float Duration;
        internal string LegacyStatus="not-requested";
        internal bool ShareOrdinaryDensity;
    }

    internal static SelectedMapAnalysis LoadStatic(SelectedMapRequest request,int segmentCount,
        HistoryProjection projection,CancellationToken token)=>Load(request,token,segmentCount,projection);

    static SelectedMapAnalysis Load(SelectedMapRequest request, CancellationToken token, int segmentCount,
        HistoryProjection? projection=null)
    {
        token.ThrowIfCancellationRequested();
        if(request.UnavailableReason!=null)throw new NotSupportedException(request.UnavailableReason);
        if(string.IsNullOrWhiteSpace(request.LevelId)||string.IsNullOrWhiteSpace(request.Characteristic)||request.DifficultyRank<0||request.DifficultyRank>4)
            throw new ArgumentException("Exact levelId, characteristic and difficulty are required");
        string[] difficulties={"Easy","Normal","Hard","Expert","ExpertPlus"};
        if(difficulties[request.DifficultyRank]!=request.Difficulty)throw new ArgumentException("Difficulty name and rank disagree");
        var features=request.Features;
        bool Has(AnalysisFeatures feature)=>(features&feature)!=0;
        string key=PlayHistory.Key(request.LevelId,request.DifficultyRank,request.Characteristic);
        if(features==AnalysisFeatures.None)return new SelectedMapAnalysis {MapKey=key,Features=features,TimingPolicy=request.TimingPolicy};
        var selected=request.Documents==null?LocalMap.CaseFromFile(request.BeatmapFile,request.Characteristic,request.Difficulty):null;
        Func<AnalysisFeatures,bool,LoadedMap>? fileSource=null;
        Func<AnalysisFeatures,bool,LoadedMap>? documentSource=null;
        LoadedMap ReadMap(AnalysisFeatures requested,bool includeSwingWindowWalls=true)=>request.Documents==null
            ?(fileSource??=LocalMap.CaptureFileSourceWithContext(selected!,request.JumpSettings,token,request.TimingPolicy))(requested,includeSwingWindowWalls)
            :(documentSource??=LocalMap.CaptureDocumentSourceWithContext(request.Documents,request.Characteristic,request.Difficulty,request.JumpSettings,token,request.TimingPolicy))(requested,includeSwingWindowWalls);
        LoadedMap map;string? wallFailure=null,noteFailure=null,densityFailure=null;
        try{map=ReadMap(features);}
        catch(NotSupportedException e) when(!Has(AnalysisFeatures.Reference))
        {
            token.ThrowIfCancellationRequested();
            // Walls can only append zero swing bins. Positive-bin averages,
            // peaks, active medians and note directions do not depend on that tail.
            // A second validated load still rejects unsupported note/player data.
            try
            {
                // A typed note-context refusal survives removal of walls.
                // Keep the separate wall/density paths, without reparsing notes.
                if(e is NoteContextUnavailableException)throw;
                map=ReadMap(features&~AnalysisFeatures.Squats,includeSwingWindowWalls:false);
                if(Has(AnalysisFeatures.Squats))wallFailure=e.Message;
            }
            catch(NotSupportedException notesError) when(Has(AnalysisFeatures.Squats)||Has(AnalysisFeatures.Density)||segmentCount>0&&Has(AnalysisFeatures.OwnDeaths))
            {
                token.ThrowIfCancellationRequested();
                // Keep a separately validated wall result; never project unsupported notes.
                var wallFeatures=(features&AnalysisFeatures.Squats)|((features&(AnalysisFeatures.OwnDeaths|AnalysisFeatures.Density))!=0?AnalysisFeatures.OwnDeaths:AnalysisFeatures.None);
                try{map=ReadMap(wallFeatures);}
                catch(NotSupportedException wallError) when(Has(AnalysisFeatures.Density))
                {
                    wallFailure=Has(AnalysisFeatures.Squats)?wallError.Message:null;
                    map=ReadMap(AnalysisFeatures.OwnDeaths);
                }
                noteFailure=notesError.Message;
            }
        }
        token.ThrowIfCancellationRequested();
        string legacyStatus="not-requested";
        var records=projection==null&&Has(AnalysisFeatures.ImportedDeaths)&&noteFailure==null&&!(map.HasNoodleGeometry||map.HasNoodleChains)?ReadLegacy(request.LegacyHistoryFile,key,token,out legacyStatus):new List<PlayRecord>();
        if(Has(AnalysisFeatures.ImportedDeaths)&&(map.HasNoodleGeometry||map.HasNoodleChains))legacyStatus="extension-positions-unverified";
        if(Has(AnalysisFeatures.ImportedDeaths)&&noteFailure!=null)legacyStatus="note-analysis-unavailable";
        var own=projection!=null||!Has(AnalysisFeatures.OwnDeaths)||request.OwnHistoryFile==null?new DeathHistoryReadResult {Status="not-requested"}:DeathHistoryStore.Read(request.OwnHistoryFile,key,token);
        token.ThrowIfCancellationRequested();
        var compatible=Has(AnalysisFeatures.Reference)?CompatibleAnalysis.Analyze(map.Input,history:records):new AnalysisResult();
        token.ThrowIfCancellationRequested();
        // Legacy positions must stay on the compatible sequence. The UI gets
        // explicit DeathMarkers, never legacy indices projected onto corrected notes.
        var swingFeatures=features&(AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median);
        var correctedFeatures=features&~AnalysisFeatures.ImportedDeaths;
        if(segmentCount>0)correctedFeatures&=~swingFeatures;
        var corrected=noteFailure==null&&(features&(AnalysisFeatures.Average|AnalysisFeatures.Peak|AnalysisFeatures.Median|AnalysisFeatures.FirstNotes|AnalysisFeatures.Density))!=0
            ?CompatibleAnalysis.Analyze(map.Input,reproduceKnownDefects:false,history:null,features:correctedFeatures,segmentCount:segmentCount==0?90:segmentCount,includeColors:segmentCount==0):new AnalysisResult();
        token.ThrowIfCancellationRequested();
        bool independentDensity=false;
        if(noteFailure!=null&&Has(AnalysisFeatures.Density))
        {
            try
            {
                var density=ReadMap(AnalysisFeatures.Density,includeSwingWindowWalls:false);
                corrected=CompatibleAnalysis.Analyze(density.Input,reproduceKnownDefects:false,history:null,features:AnalysisFeatures.Density,segmentCount:segmentCount==0?90:segmentCount,includeColors:segmentCount==0);
                independentDensity=true;
            }
            catch(NotSupportedException e){densityFailure=e.Message;}
        }
        string hash="";
        token.ThrowIfCancellationRequested();
        if(Has(AnalysisFeatures.OwnDeaths))
        {
            hash=BeatmapFingerprint.Compute(map.Json,token);
        }
        token.ThrowIfCancellationRequested();
        if(projection!=null)
        {
            projection.Duration=map.Input.Duration;
            projection.LegacyStatus=legacyStatus;
            if(Has(AnalysisFeatures.ImportedDeaths)&&noteFailure==null&&!map.HasNoodleGeometry&&!map.HasNoodleChains)
                projection.LegacyTimes=DeathHistory.LegacyNoteTimes(map.Input);
            projection.ShareOrdinaryDensity=Has(AnalysisFeatures.Density)&&noteFailure==null&&
                !map.NoodleExtensions&&!map.MappingExtensions&&map.Input.Duration>0;
        }
        var markers=(Has(AnalysisFeatures.ImportedDeaths)&&records.Count>0?DeathHistory.LegacyMarkers(records,map.Input):Array.Empty<DeathMarker>())
            .Concat(Has(AnalysisFeatures.OwnDeaths)?DeathHistory.OwnMarkers(own.Records,key,map.Input.Duration,hash):Array.Empty<DeathMarker>()).ToArray();
        int? squats=null;string? squatError=wallFailure;
        token.ThrowIfCancellationRequested();
        if(Has(AnalysisFeatures.Squats)&&wallFailure==null)try {squats=WallAlertAdapter.CountCancelable(map.SquatJson??map.Json,map.Bpm,token,map.MappingExtensions,map.NoodleExtensions,request.PreserveExtendedWallLayers);}catch(Exception e)when(e is not OperationCanceledException){squatError=e.Message;}
        if(noteFailure!=null&&!squats.HasValue&&!independentDensity&&segmentCount==0)throw new NotSupportedException("Note analysis unavailable: "+noteFailure+"; squat analysis unavailable: "+squatError+"; density unavailable: "+densityFailure);
        token.ThrowIfCancellationRequested();
        float duration=request.Documents?.DurationSeconds??map.Input.Duration;
        var swingSegments=segmentCount>0&&noteFailure==null&&swingFeatures!=0&&float.IsFinite(duration)&&duration>0
            ? SwingSegmentStatistics.Calculate(map.Input.Notes,duration,segmentCount,swingFeatures,token) : null;
        return new SelectedMapAnalysis {SwingSegments=swingSegments,TimingPolicy=request.TimingPolicy,JumpSettings=request.JumpSettings,Features=features,MapKey=key,BeatmapSha256=hash,MapVersion=map.Version,Duration=segmentCount>0?duration:map.Input.Duration,
            Compatible=compatible,Corrected=corrected,MedianLeft=segmentCount==0&&Has(AnalysisFeatures.Median)?WindowStatistics.ActiveWindowMedian(corrected.LeftBins):0,
            MedianRight=segmentCount==0&&Has(AnalysisFeatures.Median)?WindowStatistics.ActiveWindowMedian(corrected.RightBins):0,HasLeftNote=Has(AnalysisFeatures.FirstNotes)&&map.Input.Notes.Any(n=>n.Color==0&&!n.IsFake),
            HasRightNote=Has(AnalysisFeatures.FirstNotes)&&map.Input.Notes.Any(n=>n.Color==1&&!n.IsFake),FirstLeftNote=Has(AnalysisFeatures.FirstNotes)?map.Input.Notes.FirstOrDefault(n=>n.Color==0&&!n.IsFake):null,FirstRightNote=Has(AnalysisFeatures.FirstNotes)?map.Input.Notes.FirstOrDefault(n=>n.Color==1&&!n.IsFake):null,
            SquatCount=squats,SquatError=squatError,NoteError=noteFailure,IndependentDensity=independentDensity,DensityError=densityFailure,LegacyHistoryStatus=legacyStatus,OwnHistoryStatus=own.Status,DeathMarkers=markers};
    }

    internal static void AttachHistory(SelectedMapRequest request,SelectedMapAnalysis result,
        HistoryProjection projection,CancellationToken token)
    {
        var legacy=Array.Empty<DeathMarker>();
        result.LegacyHistoryStatus=projection.LegacyStatus;
        if(projection.LegacyTimes!=null)
        {
            var records=ReadLegacy(request.LegacyHistoryFile,result.MapKey,token,out string status);
            result.LegacyHistoryStatus=status;
            legacy=DeathHistory.LegacyMarkers(records,projection.LegacyTimes,projection.Duration);
        }
        var own=Array.Empty<DeathMarker>();
        if((request.Features&AnalysisFeatures.OwnDeaths)!=0&&request.OwnHistoryFile!=null)
        {
            var history=DeathHistoryStore.Read(request.OwnHistoryFile,result.MapKey,token);
            result.OwnHistoryStatus=history.Status;
            own=DeathHistory.OwnMarkers(history.Records,result.MapKey,projection.Duration,result.BeatmapSha256);
        }
        token.ThrowIfCancellationRequested();
        result.DeathMarkers=legacy.Concat(own).ToArray();
    }

    static List<PlayRecord> ReadLegacy(string? file,string key,CancellationToken token,out string status)
    {
        var empty=new List<PlayRecord>();
        if(file==null){status="not-requested";return empty;}
        if(!System.IO.File.Exists(file)){status="source-missing";return empty;}
        try
        {
            using var stream=System.IO.File.OpenText(file);
            using var reader=BeatInsight.Internal.CancellationJson.OpenReader(stream,token);
            bool ReadContent()
            {
                token.ThrowIfCancellationRequested();
                while(reader.Read())if(reader.TokenType!=JsonToken.Comment)return true;
                return false;
            }
            if(!ReadContent()||reader.TokenType!=JsonToken.StartObject){status="invalid-data";return empty;}
            var serializer=JsonSerializer.CreateDefault();
            List<PlayRecord>? records=null;
            bool found=false;
            while(ReadContent()&&reader.TokenType==JsonToken.PropertyName)
            {
                bool selected=Equals(reader.Value,key);
                if(!ReadContent()){status="invalid-data";return empty;}
                if(selected){records=serializer.Deserialize<List<PlayRecord>>(reader);found=true;}
                else if(reader.TokenType!=JsonToken.Null)
                {
                    if(reader.TokenType!=JsonToken.StartArray){status="invalid-data";return empty;}
                    while(ReadContent()&&reader.TokenType!=JsonToken.EndArray)
                        serializer.Deserialize<PlayRecord>(reader);
                    if(reader.TokenType!=JsonToken.EndArray){status="invalid-data";return empty;}
                }
            }
            if(reader.TokenType!=JsonToken.EndObject||ReadContent()){status="invalid-data";return empty;}
            if(!found){status="key-absent";return empty;}
            if(records==null||records.Any(r=>r==null)){status="invalid-data";return empty;}
            status="available";return records.Where(r=>r.IsPractice!=true).ToList();
        }
        catch(JsonException){status="invalid-data";return empty;}
        catch(IOException){status="source-unreadable";return empty;}
        catch(UnauthorizedAccessException){status="source-unreadable";return empty;}
    }
}
