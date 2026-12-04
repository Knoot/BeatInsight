using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using HMUI;
using HarmonyLib;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage.GameplaySetup;
using IPA.Utilities.Async;
using UnityEngine;

namespace BeatInsight.Mod;

internal static class MenuSettings
{
    static bool enabled;
    const string TabName="BeatInsight";
    static GameplaySetup? owner;
    static readonly Dictionary<TMP_Text,string> labels=new();
    static readonly Dictionary<HoverHint,string> hints=new();
    internal static void Enable()
    {
        enabled=true;
        MenuLocalization.Changed+=RefreshLocalization;
    }
    internal static void EnsureRegistered(GameplaySetup settings)
    {
        if(!enabled)return;
        try
        {
            if(ReferenceEquals(owner,settings))return;
            Remove();settings.AddTab(TabName,"BeatInsight.Mod.Settings.bsml",Plugin.Config);owner=settings;
            Plugin.Log.Debug("Gameplay setup settings tab registered.");
        }
        catch(Exception e){Plugin.Log.Warn("Settings menu registration deferred: "+e.Message);}
    }
    internal static void Disable(){enabled=false;MenuLocalization.Changed-=RefreshLocalization;Remove();}

    internal static void BindLocalization(IEnumerable<GameObject> objects)
    {
        labels.Clear();hints.Clear();
        MenuLocalization.Initialize();
        foreach(var item in objects)
        {
            foreach(var label in item.GetComponentsInChildren<TMP_Text>(true))
            {
                string source=label.text;
                // Section headings opt into bold in the BSML, independently of their translation.
                bool bold=source.StartsWith("<b>",StringComparison.Ordinal)&&source.EndsWith("</b>",StringComparison.Ordinal);
                if(bold)source=source.Substring(3,source.Length-7);
                if(!MenuLocalization.Contains(source))continue;
                labels[label]=source;
                if(bold)label.fontStyle|=FontStyles.Bold;
                if(!label.enableAutoSizing)
                {
                    label.fontSizeMin=label.fontSize*.7f;
                    label.fontSizeMax=label.fontSize;
                    label.enableAutoSizing=true;
                }
            }
            foreach(var hint in item.GetComponentsInChildren<HoverHint>(true))
                if(MenuLocalization.Contains(hint.text))hints[hint]=hint.text;
        }
        RefreshLocalization();
    }

    static void RefreshLocalization()
    {
        foreach(var pair in labels)if(pair.Key!=null)pair.Key.text=MenuLocalization.Text(pair.Value);
        foreach(var pair in hints)if(pair.Key!=null)pair.Key.text=MenuLocalization.Text(pair.Value);
    }
    static void Remove()
    {
        labels.Clear();hints.Clear();
        var previous=owner;owner=null;GameObject? view=null;
        try
        {
            if(previous==null)return;
            var menus=(IEnumerable)AccessTools.Field(typeof(GameplaySetup),"menus").GetValue(previous);
            var menu=menus.Cast<object>().FirstOrDefault(m=>ReferenceEquals(AccessTools.Property(m.GetType(),"Host").GetValue(m),Plugin.Config));
            view=menu==null?null:AccessTools.Field(menu.GetType(),"tabObject").GetValue(menu) as GameObject;
            previous.RemoveTab(TabName);
        }
        finally
        {
            // This config's notification subscribers belong to our settings view.
            // BSML refreshes its tab tree asynchronously after removal.
            Plugin.Config.ReleaseUIBindings();
            if(view!=null){view.SetActive(false);UnityEngine.Object.Destroy(view);}
        }
    }
    internal static async void ConfigChanged()
    {
        if(!enabled)return;
        bool recording=Plugin.Config.RecordDeaths;
        try
        {
            await UnityMainThreadTaskScheduler.Factory.StartNew(()=> {
                if(!enabled)return;
                if(!recording)RuntimeCapture.SuppressRecording();
                SquatWarnings.SettingsChanged();
                MenuUI.SettingsChanged();
                MenuAnalysis.SettingsChanged();
            });
        }
        catch(Exception e){Plugin.Log.Error("Could not apply settings: "+e);}
    }
}
