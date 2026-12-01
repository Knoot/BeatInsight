using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace BeatInsight.Mod;

// Read the game's populated cache on its main thread. Never re-open Info.dat:
// the cached original text also preserves extension requirements/custom fields.
internal static class CachedCustomInfo
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    static readonly FieldInfo? loaderField=typeof(BeatmapLevelsModel).GetField("_customLevelLoader",Fields);
    static readonly FieldInfo? cacheField=typeof(CustomLevelLoader).GetField("_loadedBeatmapSaveData",Fields);
    internal static string Read(BeatmapLevelsModel model,string levelId)
    {
        if(loaderField?.GetValue(model) is not CustomLevelLoader loader
            ||cacheField?.GetValue(loader) is not Dictionary<string,CustomLevelLoader.LoadedSaveData> cache
            ||!cache.TryGetValue(levelId,out var source))
            throw new NotSupportedException("Cached custom level Info is unavailable");
        string info=source.customLevelFolderInfo.levelInfoJsonString;
        if(string.IsNullOrWhiteSpace(info))throw new InvalidDataException("Cached custom level Info is empty");
        return info;
    }
}
