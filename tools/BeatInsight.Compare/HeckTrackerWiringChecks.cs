using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace BeatInsight.Compare;

// Actual constructor/Dispose and delegate caches. No manager notification is emitted here.
static class HeckTrackerWiringChecks
{
    public static object Run(string gameRoot)
    {
        foreach(var pin in new[]{("MonoMod.Utils","B712EC7781C5BFC9F8A1B65527A43478BCBD0F022A7ED2D2B1823923DC2C1DE8"),
            ("0Harmony","9846EB9EDF64A5E2473342C75B8C5AB37293FB4C27418BC7A5B9A156AA0D7214")})
            if(Comparison.HashFile(Path.Combine(gameRoot,"Libs",pin.Item1+".dll"))!=pin.Item2)
                throw new InvalidDataException("Reinspect changed tracker emitter dependency: "+pin.Item1);
        var previous=Environment.GetEnvironmentVariable("MONOMOD_DMD_TYPE");
        try
        {
            // Installed MonoMod emit backend targets the game's runtime. Use its
            // existing Cecil backend for the standalone .NET diagnostic host.
            Environment.SetEnvironmentVariable("MONOMOD_DMD_TYPE","cecil");
            return RunCore();
        }
        finally{Environment.SetEnvironmentVariable("MONOMOD_DMD_TYPE",previous);}
    }

    static object RunCore()
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var trackerType=heck.GetType("Heck.HarmonyPatches.GameObjectTracker",true)!;
        var contextCtor=heck.GetType("Heck.Deserialize.DeserializedData",true)!.GetConstructors(flags).Single();
        var trackerCtor=trackerType.GetConstructors(flags).Single();
        var managerType=main.GetType("BeatmapObjectManager",true)!;
        var concrete=main.GetType("BasicBeatmapObjectManager",true)!;
        var emitter=heck.GetType("Heck.InstanceTranspilers",true)!;
        var cache=(IDictionary)emitter.GetField("_delegateCache",flags)!.GetValue(null)!;
        var indices=(IDictionary)emitter.GetField("_indices",flags)!.GetValue(null)!;
        int cases=0,failed=0;var failures=new List<object>();
        void Check(string name,bool pass,int round){cases++;if(!pass){failed++;failures.Add(new{name,round});}}
        string[] names={"noteWasSpawnedEvent","noteWasDespawnedEvent","obstacleWasSpawnedEvent","obstacleWasDespawnedEvent","sliderWasSpawnedEvent","sliderWasDespawnedEvent"};
        for(int round=0;round<10;round++)
        {
            var context=contextCtor.Invoke(contextCtor.GetParameters().Select(p=>Activator.CreateInstance(p.ParameterType)!).ToArray());
            var manager=RuntimeHelpers.GetUninitializedObject(concrete);
            object? tracker=null;int cacheBefore=cache.Count,indicesBefore=indices.Count;
            var oldCacheKeys=cache.Keys.Cast<object>().ToHashSet();var oldIndices=indices.Keys.Cast<object>().ToHashSet();
            try
            {
                tracker=trackerCtor.Invoke(new[]{context,manager});
                Check("constructor-registers-one-instance-delegate",cache.Count==cacheBefore+1&&indices.Count==indicesBefore+1,round);
                for(int i=0;i<names.Length;i++)
                {
                    var listeners=((Delegate?)managerType.GetField(names[i],flags)!.GetValue(manager))?.GetInvocationList()??Array.Empty<Delegate>();
                    Check("constructor-wires-"+names[i],listeners.Length==1&&ReferenceEquals(listeners[0].Target,tracker)&&listeners[0].Method.Name=="<.ctor>b__3_"+i,round);
                }
            }
            finally
            {
                if(tracker!=null)trackerType.GetMethod("Dispose",flags)!.Invoke(tracker,null);
                else
                {
                    // A generator failure can occur after inserting its delegate
                    // and before the constructor returns a disposable receiver.
                    foreach(var key in cache.Keys.Cast<object>().Where(k=>!oldCacheKeys.Contains(k)).ToArray())cache.Remove(key);
                    foreach(var key in indices.Keys.Cast<object>().Where(k=>!oldIndices.Contains(k)).ToArray())indices.Remove(key);
                }
            }
            Check("dispose-releases-instance-delegate-cache",cache.Count==cacheBefore&&indices.Count==indicesBefore,round);
            Check("dispose-does-not-unsubscribe-manager-events",names.All(n=>((Delegate?)managerType.GetField(n,flags)!.GetValue(manager))?.GetInvocationList().Length==1),round);
        }
        for(int round=0;round<3;round++)
        {
            var weak=CreateReleasedGraph(contextCtor,trackerCtor,concrete,flags);
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            Check("released-manager-graph-is-collectable",!weak[0].IsAlive,round);
            Check("released-tracker-graph-is-collectable",!weak[1].IsAlive,round);
            Check("released-registry-graph-is-collectable",!weak[2].IsAlive,round);
        }
        return new{schemaVersion=1,cases,failed,rounds=10,failures,gameStarted=false,menuAdmissionChanged=false,
                scope="actual GameObjectTracker constructor/Dispose, six manager event subscriptions and emitted-delegate caches; three released managed manager/tracker/registry graphs tested via weak references and forced GC; installed MonoMod Cecil backend scoped to standalone host; no Unity access/notifications, manager reuse, Unity scene unload or native asset collection proof; Dispose frees emitted delegate but leaves manager subscriptions"};
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] CreateReleasedGraph(ConstructorInfo contextCtor,ConstructorInfo trackerCtor,Type concrete,BindingFlags flags)
    {
        var context=contextCtor.Invoke(contextCtor.GetParameters().Select(p=>Activator.CreateInstance(p.ParameterType)!).ToArray());
        var manager=RuntimeHelpers.GetUninitializedObject(concrete);
        var tracker=trackerCtor.Invoke(new[]{context,manager});
        try{return new[]{new WeakReference(manager),new WeakReference(tracker),new WeakReference(context)};}
        finally{tracker.GetType().GetMethod("Dispose",flags)!.Invoke(tracker,null);}
    }
}
