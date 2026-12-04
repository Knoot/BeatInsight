using System;
using BeatInsight.Core;

namespace BeatInsight.Formats;

public static class AnalysisAvailabilityHints
{
    // Do not display raw exceptions: they can contain machine paths, JSON paths
    // or markup. Unknown diagnostics keep a neutral explanation.
    public static string Reason(string? diagnostic)=>Reason(diagnostic,null);

    static string Reason(string? diagnostic,Func<string,string,string>? translate)
    {
        string T(string key,string english)=>translate?.Invoke(key,english)??english;
        bool Has(string text)=>diagnostic?.IndexOf(text,StringComparison.OrdinalIgnoreCase)>=0;
        if(Has("player track transformation"))return T("BEATINSIGHT_PLAYER_MOVEMENT","Player movement or rotation is not supported yet.");
        if(Has("World-rotated walls"))return T("BEATINSIGHT_WALL_WORLD_ROTATION","Wall world rotation is not supported yet.");
        if(Has("Wall pitch/yaw"))return T("BEATINSIGHT_TILTED_WALL","Tilted walls are not supported yet.");
        if(Has("worldRotation"))return T("BEATINSIGHT_OBJECT_WORLD_ROTATION","Custom object world rotation is not supported yet.");
        if(Has("named tracks need"))return T("BEATINSIGHT_TRACK_EFFECTS","The gameplay effects of this map's tracks are not verified yet.");
        if(Has("animation changes gameplay geometry"))return T("BEATINSIGHT_OBJECT_ANIMATION","This map's object animation is not supported yet.");
        if(Has("Negative Noodle wall duration"))return T("BEATINSIGHT_NEGATIVE_DURATION","Negative-duration walls are not supported yet.");
        if(Has("Negative Noodle wall dimensions"))return T("BEATINSIGHT_NEGATIVE_DIMENSIONS","Walls with negative dimensions are not supported yet.");
        if(Has("Invalid Noodle wall interval"))return T("BEATINSIGHT_INVALID_WALL_INTERVAL","The map contains an invalid wall interval.");
        if(Has("Wall length exceeds"))return T("BEATINSIGHT_WALL_TIMING_RANGE","A wall extends beyond the verified timing range.");
        if(Has("extended base coordinates"))return T("BEATINSIGHT_WALL_COORDINATES","These wall coordinates or dimensions are not supported yet.");
        if(Has("Required extensions:"))return T("BEATINSIGHT_REQUIRED_EXTENSION","A required map extension is not supported yet.");
        if(Has("Combined extension linked custom coordinates"))return T("BEATINSIGHT_LINKED_COORDINATES","Custom coordinates on linked notes are not supported with combined extensions yet.");
        if(Has("Combined Mapping Extensions and Noodle Extensions"))return T("BEATINSIGHT_EXTENSION_COMBINATION","This combination of map extensions is not supported yet.");
        if(Has("Invalid BPM")||Has("Non-positive or non-finite initial BPM")||Has("Invalid tempo"))return T("BEATINSIGHT_INVALID_TIMING","The map has invalid or unsupported timing.");
        if(Has("Game content is not ready"))return T("BEATINSIGHT_GAME_NOT_READY","The game has not loaded this map's data yet.");
        if(Has("Bundled map audio offsets"))return T("BEATINSIGHT_BUNDLED_OFFSET","Audio timing offsets for bundled maps are not supported yet.");
        if(Has("Bundled map BPM"))return T("BEATINSIGHT_BUNDLED_TEMPO","The game tempo metadata is unavailable.");
        if(Has("Bundled map duration"))return T("BEATINSIGHT_BUNDLED_DURATION","The game audio duration is unavailable.");
        if(Has("beatmap data provider"))return T("BEATINSIGHT_SOURCE_UNSUPPORTED","This map's data source is not supported yet.");
        return T("BEATINSIGHT_GAMEPLAY_UNSUPPORTED","This map uses gameplay data that is not supported yet.");
    }

    public static string Unavailable(string status,string? diagnostic)=>Unavailable(status,diagnostic,null);
    public static string Unavailable(string status,string? diagnostic,Func<string,string,string>? translate)
        =>status+"\n"+Reason(diagnostic,translate);

    public static string Selection(SelectionStatus status,string? diagnostic)=>Selection(status,diagnostic,null);

    public static string Selection(SelectionStatus status,string? diagnostic,Func<string,string,string>? translate)
    {
        string T(string key,string english)=>translate?.Invoke(key,english)??english;
        return status switch
        {
            SelectionStatus.Loading=>T("BEATINSIGHT_LOADING","Loading..."),
            SelectionStatus.Idle=>T("BEATINSIGHT_SELECT_MAP","Select a map."),
            SelectionStatus.Unsupported=>Unavailable(T("BEATINSIGHT_MAP_UNSUPPORTED","This map is not supported yet."),diagnostic,translate),
            SelectionStatus.Unavailable=>T("BEATINSIGHT_DATA_UNAVAILABLE","Data unavailable.")+"\n"+
                (diagnostic?.IndexOf("Game content is not ready",StringComparison.OrdinalIgnoreCase)>=0
                    ?T("BEATINSIGHT_GAME_NOT_READY","The game has not loaded this map's data yet."):T("BEATINSIGHT_MAP_NOT_LOADED","The selected map data could not be found or loaded.")),
            SelectionStatus.Error=>T("BEATINSIGHT_MAP_NOT_ANALYZED","The selected map data could not be analyzed."),
            _=>T("BEATINSIGHT_DATA_UNAVAILABLE","Data unavailable.")
        };
    }
}
