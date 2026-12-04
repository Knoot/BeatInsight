using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BGLib.Polyglot;
#if !BEATINSIGHT_GAME_1_44_1
using LocalizationLanguage = BGLib.Polyglot.Language;
#endif

namespace BeatInsight.Mod;

internal sealed class MenuLocalization:ILocalize
{
    static readonly MenuLocalization listener=new();
    static readonly Dictionary<string,(string Key,string Russian)> translations=ReadTranslations();
    static LocalizationModel? model;
    internal static event Action? Changed;

    internal static void Initialize()
    {
        var current=Localization.Instance;
        if(current==null||ReferenceEquals(current,model))return;
        Disable();
        model=current;
        current.AddOnLocalizeEvent(listener);
    }

    internal static void Disable()
    {
        if(model==null)return;
#if BEATINSIGHT_GAME_1_44_1
        model.RemoveOnLocalizeEvent(listener);
#else
        // This version exposes AddOnLocalizeEvent but no corresponding public remove.
        typeof(LocalizationModel).GetMethod("remove__onChangeLanguage",BindingFlags.Instance|BindingFlags.NonPublic)
            ?.Invoke(model,new object[]{(Action<LocalizationModel>)listener.OnLocalize});
#endif
        model=null;
    }

    public void OnLocalize(LocalizationModel localization)
    {
#if BEATINSIGHT_GAME_1_44_1
        foreach(var item in translations)
        {
            if(localization.KeyExist(item.Value.Key))continue;
            localization.AddLocalizedString(item.Value.Key,Languages(item.Key,item.Value.Russian));
        }
#else
        if(typeof(LocalizationImporter).GetField("languageStrings",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)
            ?.GetValue(null) is IDictionary<string,List<string>> strings)
            foreach(var item in translations)
                if(!strings.ContainsKey(item.Value.Key))strings.Add(item.Value.Key,Languages(item.Key,item.Value.Russian));
#endif
        Changed?.Invoke();
    }

    static List<string> Languages(string english,string russian)
    {
        var values=new List<string>();
        int lastIndex=0;
        foreach(LocalizationLanguage language in Enum.GetValues(typeof(LocalizationLanguage)))lastIndex=Math.Max(lastIndex,(int)language);
        for(int i=0;i<=lastIndex;i++)
            values.Add(i==(int)LocalizationLanguage.Russian&&!string.IsNullOrWhiteSpace(russian)?russian:english);
        return values;
    }

    internal static bool Contains(string english)=>translations.ContainsKey(english);

    internal static string Text(string english)
    {
        if(!translations.TryGetValue(english,out var item))return english;
        if(model!=null&&model.TryGet(item.Key,model.SelectedLanguage,out string value)&&
            !string.IsNullOrWhiteSpace(value)&&value!=item.Key)return value;
        return model?.SelectedLanguage==LocalizationLanguage.Russian&&!string.IsNullOrWhiteSpace(item.Russian)?item.Russian:english;
    }

    internal static string Lines(string english)=>string.Join("\n",Array.ConvertAll(english.Split('\n'),Text));

    static Dictionary<string,(string,string)> ReadTranslations()
    {
        using var stream=typeof(MenuLocalization).Assembly.GetManifestResourceStream("BeatInsight.Localization.csv")
            ??throw new InvalidDataException("BeatInsight localization is missing.");
        using var reader=new StreamReader(stream);
        var result=new Dictionary<string,(string,string)>(StringComparer.Ordinal);
        // The older Polyglot reader can preserve the terminal LF in the last field.
        var rows=CsvReader.Parse(reader.ReadToEnd().TrimEnd('\r','\n'));
        if(rows.Count==0||rows[0].Count!=3||rows[0][0]!="Key"||rows[0][1]!="English"||rows[0][2]!="Russian")
            throw new InvalidDataException("Unexpected BeatInsight localization header.");
        for(int i=1;i<rows.Count;i++)
        {
            var row=rows[i];
            if(row.Count!=3||!row[0].StartsWith("BEATINSIGHT_",StringComparison.Ordinal)||string.IsNullOrWhiteSpace(row[1]))
                throw new InvalidDataException("Invalid BeatInsight localization row "+(i+1)+".");
            result.Add(row[1],(row[0],row[2]));
        }
        return result;
    }
}
