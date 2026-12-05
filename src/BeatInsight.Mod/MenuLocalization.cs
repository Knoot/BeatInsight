using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BGLib.Polyglot;
using HarmonyLib;
using UnityEngine;
#if !BEATINSIGHT_GAME_1_44_1
using LocalizationLanguage = BGLib.Polyglot.Language;
#endif

namespace BeatInsight.Mod;

internal static class MenuLocalization
{
    static readonly string content=ReadResource();
    static readonly Dictionary<string,List<string>> translations=ReadTranslations();

    internal static void AddResource(IList<TextAsset> resources)
    {
        var asset=new TextAsset(content) {name="BeatInsight.Localization"};
        resources.Add(asset);
    }

    // Dynamic enable can happen after the game's installer has already run.
    // Fill missing keys only, so an active localization provider keeps its overrides.
    internal static void EnsureRegistered()
    {
        var model=Localization.Instance;
        if(model==null)return;
#if BEATINSIGHT_GAME_1_44_1
        foreach(var entry in translations)
            if(!model.KeyExist(entry.Key))model.AddLocalizedString(entry.Key,new List<string>(entry.Value));
#else
        // The older model exposes no public incremental importer.
        if(typeof(LocalizationImporter).GetField("languageStrings",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)
            ?.GetValue(null) is IDictionary<string,List<string>> strings)
            foreach(var entry in translations)
                if(!strings.ContainsKey(entry.Key))strings.Add(entry.Key,new List<string>(entry.Value));
#endif
    }

    internal static string Text(string key,string? fallback=null)
    {
        var model=Localization.Instance;
        if(model!=null&&model.TryGet(key,model.SelectedLanguage,out string value)&&
            !string.IsNullOrWhiteSpace(value)&&value!=key)return value;
        if(!translations.TryGetValue(key,out var languages))return fallback??key;
        int selected=(int)(model?.SelectedLanguage??LocalizationLanguage.English);
        return selected>=0&&selected<languages.Count&&!string.IsNullOrWhiteSpace(languages[selected])
            ?languages[selected]:languages[(int)LocalizationLanguage.English];
    }

    static string ReadResource()
    {
        using var stream=typeof(MenuLocalization).Assembly.GetManifestResourceStream("BeatInsight.Localization.csv")
            ??throw new InvalidDataException("BeatInsight localization is missing.");
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd().TrimEnd('\r','\n');
    }

    static Dictionary<string,List<string>> ReadTranslations()
    {
        var rows=CsvReader.Parse(content);
        if(rows.Count==0||rows[0].Count<2||rows[0][0]!="Polyglot")
            throw new InvalidDataException("Unexpected BeatInsight localization header.");
        var catalog=new Dictionary<string,List<string>>(StringComparer.Ordinal);
        for(int i=1;i<rows.Count;i++)
        {
            var row=rows[i];
            if(row.Count!=30||!row[0].StartsWith("BEATINSIGHT_",StringComparison.Ordinal)||string.IsNullOrWhiteSpace(row[2]))
                throw new InvalidDataException("Invalid BeatInsight localization row "+(i+1)+".");
            catalog.Add(row[0],row.GetRange(2,row.Count-2));
        }
        return catalog;
    }
}

[HarmonyPatch(typeof(LocalizationAsyncInstaller),"LoadResourcesBeforeInstall")]
internal static class MenuLocalizationResourcePatch
{
    [HarmonyPrefix]
    [HarmonyPriority(Priority.Last)]
    static void Prefix(IList<TextAsset> __0)=>MenuLocalization.AddResource(__0);
}

[HarmonyPatch(typeof(LocalizationModel),"set_SelectedLanguage")]
internal static class MenuLanguagePatch
{
    [HarmonyPostfix]
    static void Postfix()=>MenuUI.RefreshLocalization();
}
