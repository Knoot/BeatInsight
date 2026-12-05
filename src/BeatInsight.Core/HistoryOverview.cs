using System;
using System.Collections.Generic;
using System.Linq;

namespace BeatInsight.Core;

public readonly struct HistoryHoverRegion
{
    public readonly bool Enabled;
    public readonly float Left,Right;
    public HistoryHoverRegion(bool enabled,float left,float right){Enabled=enabled;Left=left;Right=right;}
}

public static class HistoryHoverLayout
{
    public static HistoryHoverRegion Region(bool imported,bool own,bool ownSource)=>ownSource
        ?new HistoryHoverRegion(own,imported?.5f:0,1)
        :new HistoryHoverRegion(imported,0,own?.5f:1);
}

public sealed class HistoryOverview
{
    public string Tooltip {get;private set;}="";
    public int Records {get;private set;}
    public int Shown {get;private set;}
    public int Changed {get;private set;}
    public int Invalid {get;private set;}
    public int Unverified {get;private set;}
    public static bool CanDraw(DeathMarker marker)=>marker.SongTimeSeconds.HasValue&&marker.NormalizedPosition.HasValue&&
        !double.IsNaN(marker.SongTimeSeconds.Value)&&!double.IsInfinity(marker.SongTimeSeconds.Value)&&marker.SongTimeSeconds.Value>=0&&
        !double.IsNaN(marker.NormalizedPosition.Value)&&!double.IsInfinity(marker.NormalizedPosition.Value)&&
        marker.NormalizedPosition.Value>=0&&marker.NormalizedPosition.Value<=1&&marker.MapVersionStatus!="changed"&&marker.PositionStatus!="beatmap-changed";

    public static HistoryOverview Create(string source,string status,IEnumerable<DeathMarker> markers)
        =>Create(source,status,markers,null);

    public static HistoryOverview Create(string source,string status,IEnumerable<DeathMarker> markers,Func<string,string,string>? translate)
    {
        string T(string key,string english)=>translate?.Invoke(key,english)??english;
        string Format(string key,string english,params object[] args)
        {
            try {return string.Format(T(key,english),args);}
            catch(FormatException) {return string.Format(english,args);}
        }
        var result=new HistoryOverview();
        string title=source=="legacy"?T("BEATINSIGHT_IMPORTED_HISTORY","Imported history (yellow crosses)"):T("BEATINSIGHT_OWN_HISTORY","BeatInsight history (red crosses)");
        string? unavailable=status switch {
            "extension-positions-unverified"=>T("BEATINSIGHT_IMPORTED_UNVERIFIED","Imported positions have not been verified for this map's custom geometry or chain processing."),
            "note-analysis-unavailable"=>T("BEATINSIGHT_IMPORTED_NO_NOTES","Imported note positions are unavailable because note analysis is unsupported."),
            "source-missing"=>T("BEATINSIGHT_HISTORY_NOT_FOUND","History file not found."),"key-absent"=>T("BEATINSIGHT_HISTORY_EMPTY","No records for this difficulty."),
            "source-unreadable"=>T("BEATINSIGHT_HISTORY_NOT_READ","History file could not be read."),"invalid-data"=>T("BEATINSIGHT_HISTORY_INVALID","History file contains invalid data."),
            "unsupported-schema"=>T("BEATINSIGHT_HISTORY_FORMAT","History format is not supported."),"not-requested"=>T("BEATINSIGHT_HISTORY_NOT_REQUESTED","History was not requested."),
            "available"=>null,_=>T("BEATINSIGHT_HISTORY_UNAVAILABLE","History is unavailable.")};
        if(unavailable!=null){result.Tooltip=title+"\n"+unavailable;return result;}
        var records=markers.Where(m=>m.Source==source).ToArray();
        result.Records=records.Length;
        if(records.Length==0){result.Tooltip=title+"\n"+T("BEATINSIGHT_HISTORY_EMPTY","No records for this difficulty.");return result;}
        var visible=records.Where(CanDraw).ToArray();
        result.Shown=visible.Length;
        result.Changed=records.Count(m=>m.MapVersionStatus=="changed"||m.PositionStatus=="beatmap-changed");
        result.Invalid=records.Length-result.Shown-result.Changed;
        result.Unverified=visible.Count(m=>m.MapVersionStatus!="verified");
        var lines=new List<string> {title,Format("BEATINSIGHT_HISTORY_POSITIONS","Positions: {0} shown, {1} hidden.",result.Shown,records.Length-result.Shown)};
        if(result.Changed>0)lines.Add(Format("BEATINSIGHT_HISTORY_CHANGED","Changed map: {0} hidden.",result.Changed));
        if(result.Invalid>0)lines.Add(Format("BEATINSIGHT_HISTORY_INVALID_POSITIONS","Invalid or unavailable positions: {0} hidden.",result.Invalid));
        if(source=="legacy")lines.Add(T("BEATINSIGHT_HISTORY_ESTIMATES","Positions are estimates from note indices; map versions are unverified."));
        else
        {
            int verified=visible.Length-result.Unverified;
            if(verified>0)lines.Add(Format("BEATINSIGHT_HISTORY_VERIFIED","Map version verified: {0} shown positions.",verified));
            if(result.Unverified>0)lines.Add(Format("BEATINSIGHT_HISTORY_UNVERIFIED","Map version unverified: {0} shown positions.",result.Unverified));
            int exact=visible.Count(m=>(m.TimingSource=="failure-song-time"||m.TimingSource=="zero-energy-song-time"));
            int estimated=visible.Count(m=>m.TimingSource=="completion-song-time-fallback");
            int unknown=visible.Length-exact-estimated;
            if(exact>0)lines.Add(Format("BEATINSIGHT_HISTORY_FAILURE_TIME","Recorded failure time: {0}.",exact));
            if(estimated>0)lines.Add(Format("BEATINSIGHT_HISTORY_END_ESTIMATE","Completion-time estimates: {0}.",estimated));
            if(unknown>0)lines.Add(Format("BEATINSIGHT_HISTORY_UNKNOWN_TIME","Timing accuracy unspecified: {0}.",unknown));
        }
        string Speed(HistoryModifiers m)=>m.SpeedPreset switch {"normal"=>T("BEATINSIGHT_NORMAL","Normal"),"faster"=>T("BEATINSIGHT_FASTER","Faster"),"slower"=>T("BEATINSIGHT_SLOWER","Slower"),"super-fast"=>T("BEATINSIGHT_SUPER_FAST","Super Fast"),_=>T("BEATINSIGHT_UNKNOWN","Unknown")};
        string Walls(HistoryModifiers m)=>m.Obstacles switch {"all"=>T("BEATINSIGHT_ALL","All"),"none"=>T("BEATINSIGHT_DISABLED","Disabled"),"full-height-only"=>T("BEATINSIGHT_FULL_HEIGHT","Full height only"),_=>T("BEATINSIGHT_UNKNOWN","Unknown")};
        lines.Add(Format("BEATINSIGHT_HISTORY_SPEED","Speed presets: {0}.",string.Join(", ",records.Select(m=>Speed(m.Modifiers)).Distinct())));
        lines.Add(Format("BEATINSIGHT_HISTORY_BOMBS","Bombs: {0}.",string.Join(", ",records.Select(m=>m.Modifiers.NoBombs.HasValue?(m.Modifiers.NoBombs.Value?T("BEATINSIGHT_DISABLED","Disabled"):T("BEATINSIGHT_ENABLED","Enabled")):T("BEATINSIGHT_UNKNOWN","Unknown")).Distinct())));
        lines.Add(Format("BEATINSIGHT_HISTORY_WALLS","Walls: {0}.",string.Join(", ",records.Select(m=>Walls(m.Modifiers)).Distinct())));
        lines.Add(T("BEATINSIGHT_HISTORY_FILTER","Current modifiers do not filter these records."));
        result.Tooltip=string.Join("\n",lines);return result;
    }
}
