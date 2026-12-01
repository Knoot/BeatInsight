using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using BeatInsight.Formats;
using HarmonyLib;

namespace BeatInsight.Mod;

internal static class LegacyTimingCapabilities
{
    const string Provider="CustomJSONData.HarmonyPatches.BeatmapDataLoaderV2_6_0AndEarlierCustomify";
    static Assembly? checkedProvider;
    static bool verified;

    // Menu-thread only. Cache one assembly verdict, never map data or patch lists.
    internal static LegacyV2TimingPolicy Snapshot()
    {
        var loader=AccessTools.TypeByName("BeatmapDataLoaderVersion2_6_0AndEarlier.BeatmapDataLoader");
        if(loader==null)return LegacyV2TimingPolicy.NativeDefault;
        bool Has(string target,string method,bool prefix,out Assembly? provider)
        {
            provider=null;var original=AccessTools.Method(loader,target);if(original==null)return false;
            var patches=Harmony.GetPatchInfo(original);if(patches==null)return false;
            var patch=(prefix?patches.Prefixes:patches.Transpilers).FirstOrDefault(p=>p.PatchMethod.Name==method&&p.PatchMethod.DeclaringType?.FullName==Provider);
            provider=patch?.PatchMethod.DeclaringType?.Assembly;return provider!=null;
        }
        if(!Has("GetBeatmapDataFromSaveDataJson","JsonTranspiler",false,out var json)
            ||!Has("GetBeatmapDataFromSaveData","Customify",false,out var factory)
            ||!Has("ConvertBeatmapSaveDataPreV2_5_0Inline","CustomConvertPreV2_5_0",true,out var conversion)
            ||json!=factory||json!=conversion)return LegacyV2TimingPolicy.NativeDefault;
        if(checkedProvider!=json)
        {
            checkedProvider=json;verified=false;
            try
            {
                using var stream=File.OpenRead(json!.Location);using var hash=SHA256.Create();
                verified=BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","")=="4F9F8EFD8012159D8995B6D936E3C21B6AA6A35E319686FA3E9B04C2B6331F7C";
            }
            catch(Exception error) when(error is IOException||error is UnauthorizedAccessException||error is NotSupportedException||error is System.Security.SecurityException){}
        }
        return verified?LegacyV2TimingPolicy.CustomSaveData:LegacyV2TimingPolicy.NativeDefault;
    }
}
