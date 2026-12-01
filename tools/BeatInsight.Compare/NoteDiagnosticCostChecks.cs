using Newtonsoft.Json.Linq;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace BeatInsight.Compare;

static class NoteDiagnosticCostChecks
{
    const BindingFlags flags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    internal static object Run(string gameRoot,string pluginPath)
    {
        var plugin=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(pluginPath));
        var diagnostics=plugin.GetType("BeatInsight.Mod.RuntimeDiagnostics",true)!;
        var capture=plugin.GetType("BeatInsight.Mod.RuntimeCapture",true)!;
        var configuration=plugin.GetType("BeatInsight.Mod.Plugin",true)!.GetProperty("Config",flags)!.GetValue(null)!;
        var diagnosticSetting=configuration.GetType().GetProperty("DiagnosticLogging",flags)!;
        var fields=new[]{"active","noteSamples","notePoseSamples","noteCandidates","noteGeometryMask","mainThread","emitted","obstacleSamples"}.Select(n=>diagnostics.GetField(n,flags)!).ToArray();
        var captureFields=new[]{"enabled","current"}.Select(n=>capture.GetField(n,flags)!).ToArray();
        var saved=fields.Concat(captureFields).ToDictionary(f=>f,f=>f.GetValue(null));
        var oldSetting=diagnosticSetting.GetValue(configuration);
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var controllerType=main.GetType("GameNoteController",true)!;
        var controller=RuntimeHelpers.GetUninitializedObject(controllerType);
        var baseType=controllerType.BaseType!;
        var map=GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[{"b":2,"x":0,"y":0,"c":0,"d":1}]}""",120);
        var note=OracleBridge.GetItems(map).OfType<NoteData>().Single();
        if((int)note.scoringType<=0)throw new InvalidDataException("Note observer guard control needs a real scoring note");
        baseType.GetField("_noteData",flags)!.SetValue(controller,note);
        var session=RuntimeHelpers.GetUninitializedObject(capture.GetNestedType("Session",flags)!);
        var observer=diagnostics.GetMethod("NoteInitialized",flags)!;
        var missObserver=diagnostics.GetMethod("NoteBeforeMissed",flags)!;
        var recorder=diagnostics.GetMethod("RecordNotePose",flags)!;
        Action Compile(MethodInfo target)
        {
            var method=new DynamicMethod("CallGuardedNoteObserver",typeof(void),new[]{typeof(object)},typeof(NoteDiagnosticCostChecks).Module,true);
            var il=method.GetILGenerator();
            if(target==recorder)il.Emit(OpCodes.Ldstr,"offline-budget-control");
            il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Castclass,target==missObserver?controllerType:baseType);
            if(target==recorder){var ordinal=il.DeclareLocal(typeof(int?));il.Emit(OpCodes.Ldloca,ordinal);il.Emit(OpCodes.Initobj,typeof(int?));il.Emit(OpCodes.Ldloc,ordinal);il.Emit(OpCodes.Ldc_I4_0);}
            il.Emit(OpCodes.Call,target);il.Emit(OpCodes.Ret);
            return(Action)method.CreateDelegate(typeof(Action),controller);
        }
        var observe=Compile(observer);var record=Compile(recorder);var miss=Compile(missObserver);var results=new List<object>();int failed=0;
        try
        {
            var inspect=(Func<IDictionary?,int>)diagnostics.GetMethod("ReadNoteGeometry",flags)!.CreateDelegate(typeof(Func<IDictionary?,int>));
            int metadataChecks=0;
            foreach(string key in new[]{"coordinates","_position","track","_track","animation","_animation","size","worldRotation","_localRotation","disableNoteGravity"})
            {
                IDictionary metadata=new Hashtable{{key,new[]{1,2,3}}};
                if(inspect(metadata)==0)failed++;metadataChecks++;
            }
            foreach(IDictionary? metadata in new IDictionary?[]{null,new Hashtable(),new Hashtable{{"color",new[]{1,0,0}}},
                new Hashtable{{"track",Array.Empty<string>()}},new Hashtable{{"track",""}},new Hashtable{{"animation",new Hashtable()}}})
            {if(inspect(metadata)!=0)failed++;metadataChecks++;}
            int baseline=inspect(new Hashtable{{"coordinates",new[]{0,0}}});
            int same=inspect(new Hashtable{{"_position",new[]{1,1}}});
            int added=inspect(new Hashtable{{"coordinates",new[]{0,0}},{"animation",new Hashtable{{"offsetPosition",new[]{1,2,3}}}}});
            if((same&~baseline)!=0||(added&~baseline)==0)failed++;metadataChecks++;
            var detailed=diagnostics.GetMethod("NoteMetadata",flags)!.Invoke(null,new object?[]{new Hashtable{{"animation",new Hashtable{{"offsetPosition",new[]{1f,2f,3f}}}}},0});
            if(Newtonsoft.Json.Linq.JObject.FromObject(detailed!)["animation"]?["offsetPosition"]?["count"]?.Value<int>()!=3)failed++;metadataChecks++;
            var emptyMetadata=new Hashtable{{"color",new[]{1,0,0}}};
            for(int i=0;i<16384;i++)inspect(emptyMetadata);
            long metadataBefore=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<1048576;i++)inspect(emptyMetadata);
            long metadataAllocated=GC.GetAllocatedBytesForCurrentThread()-metadataBefore;
            if(metadataAllocated!=0)failed++;
            results.Add(new{branch="geometry-metadata",passes=1048576,allocatedBytes=metadataAllocated,metadataChecks});
            foreach(string branch in new[]{"inactive","logging-disabled","diagnostic-limit","note-budget","candidate-budget","ordinary-search","no-attempt","snapshot-budget"})
            {
                void Set(string name,object value)=>diagnostics.GetField(name,flags)!.SetValue(null,value);
                Set("active",branch!="inactive");Set("mainThread",Environment.CurrentManagedThreadId);Set("emitted",branch=="diagnostic-limit"?512:0);
                Set("noteGeometryMask",0);Set("noteCandidates",branch=="candidate-budget"?256:0);Set("noteSamples",branch=="note-budget"?3:branch=="ordinary-search"?2:0);Set("notePoseSamples",branch=="snapshot-budget"?12:0);
                diagnosticSetting.SetValue(configuration,branch!="logging-disabled");
                captureFields[0].SetValue(null,true);captureFields[1].SetValue(null,branch=="no-attempt"?null:session);
                var call=branch=="snapshot-budget"?record:observe;
                int count=(int)diagnostics.GetField("noteSamples",flags)!.GetValue(null)!;
                int poses=(int)diagnostics.GetField("notePoseSamples",flags)!.GetValue(null)!;
                for(int i=0;i<16384;i++)call();
                bool searchBounded=branch!="ordinary-search"||(int)diagnostics.GetField("noteCandidates",flags)!.GetValue(null)! ==256;
                if(!searchBounded)failed++;
                const int passes=1048576;
                long before=GC.GetAllocatedBytesForCurrentThread(),started=Stopwatch.GetTimestamp();
                for(int i=0;i<passes;i++)call();
                long ticks=Stopwatch.GetTimestamp()-started,allocated=GC.GetAllocatedBytesForCurrentThread()-before;
                bool unchanged=(int)diagnostics.GetField("noteSamples",flags)!.GetValue(null)! ==count
                    &&(int)diagnostics.GetField("notePoseSamples",flags)!.GetValue(null)! ==poses;
                if(allocated!=0||!unchanged)failed++;
                results.Add(new{branch,passes,allocatedBytes=allocated,unchanged,searchBounded,nanosecondsPerCall=ticks*(1000000000.0/Stopwatch.Frequency)/passes});
            }
            var obstacleCall=new DynamicMethod("CallGuardedObstacleObserver",typeof(void),Type.EmptyTypes,typeof(NoteDiagnosticCostChecks).Module,true);
            var obstacleIL=obstacleCall.GetILGenerator();obstacleIL.Emit(OpCodes.Ldnull);
            obstacleIL.Emit(OpCodes.Call,diagnostics.GetMethod("ObstacleInitialized",flags)!);obstacleIL.Emit(OpCodes.Ret);
            var observeObstacle=(Action)obstacleCall.CreateDelegate(typeof(Action));
            foreach(string branch in new[]{"inactive","logging-disabled","obstacle-budget","diagnostic-limit","no-attempt","wrong-thread"})
            {
                diagnostics.GetField("active",flags)!.SetValue(null,branch!="inactive");
                diagnosticSetting.SetValue(configuration,branch!="logging-disabled");
                diagnostics.GetField("obstacleSamples",flags)!.SetValue(null,branch=="obstacle-budget"?3:0);
                diagnostics.GetField("emitted",flags)!.SetValue(null,branch=="diagnostic-limit"?512:0);
                diagnostics.GetField("mainThread",flags)!.SetValue(null,branch=="wrong-thread"?-1:Environment.CurrentManagedThreadId);
                captureFields[1].SetValue(null,branch=="no-attempt"?null:session);
                for(int i=0;i<16384;i++)observeObstacle();
                long before=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<1048576;i++)observeObstacle();
                long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
                bool unchanged=(int)diagnostics.GetField("obstacleSamples",flags)!.GetValue(null)! ==(branch=="obstacle-budget"?3:0);
                if(allocated!=0||!unchanged)failed++;
                results.Add(new{branch="obstacle-"+branch,passes=1048576,allocatedBytes=allocated,unchanged});
            }
            diagnostics.GetField("mainThread",flags)!.SetValue(null,Environment.CurrentManagedThreadId);
            // Exercise an active metadata search on genuine CustomNoteData, not
            // just the exhausted-budget return. Counter reset belongs to this
            // offline benchmark only; the production limit remains 256.
            GameLoader.Load(gameRoot,"""{"version":"3.3.0","colorNotes":[]}""",120,noodleExtensions:true);
            var custom=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="CustomJSONData");
            var nativeMetadata=(IDictionary)Activator.CreateInstance(custom.GetType("CustomJSONData.CustomBeatmap.CustomData",true)!)!;
            nativeMetadata["coordinates"]=new[]{0f,0f};
            var factory=custom.GetType("CustomJSONData.CustomBeatmap.CustomNoteData",true)!.GetMethod("CreateCustomBasicNoteData")!;
            var parameters=factory.GetParameters();
            var customNote=factory.Invoke(null,new object[]{1f,2f,0,0,Enum.ToObject(parameters[4].ParameterType,0),Enum.ToObject(parameters[5].ParameterType,0),Enum.ToObject(parameters[6].ParameterType,1),nativeMetadata,new Version(3,3)})!;
            baseType.GetField("_noteData",flags)!.SetValue(controller,customNote);
            void State(string name,object value)=>diagnostics.GetField(name,flags)!.SetValue(null,value);
            State("active",true);State("emitted",0);State("noteSamples",2);State("notePoseSamples",0);State("noteGeometryMask",inspect(nativeMetadata));
            diagnosticSetting.SetValue(configuration,true);captureFields[0].SetValue(null,true);captureFields[1].SetValue(null,session);
            var searchMethod=new DynamicMethod("RepeatActualMetadataSearch",typeof(void),new[]{typeof(object)},typeof(NoteDiagnosticCostChecks).Module,true);
            var searchIL=searchMethod.GetILGenerator();searchIL.Emit(OpCodes.Ldc_I4_0);searchIL.Emit(OpCodes.Stsfld,diagnostics.GetField("noteCandidates",flags)!);
            searchIL.Emit(OpCodes.Ldarg_0);searchIL.Emit(OpCodes.Castclass,baseType);searchIL.Emit(OpCodes.Call,observer);searchIL.Emit(OpCodes.Ret);
            var search=(Action)searchMethod.CreateDelegate(typeof(Action),controller);
            for(int i=0;i<16384;i++)search();
            long searchBefore=GC.GetAllocatedBytesForCurrentThread(),searchStarted=Stopwatch.GetTimestamp();
            for(int i=0;i<1048576;i++)search();
            long searchTicks=Stopwatch.GetTimestamp()-searchStarted,searchAllocated=GC.GetAllocatedBytesForCurrentThread()-searchBefore;
            bool searchUnchanged=(int)diagnostics.GetField("noteSamples",flags)!.GetValue(null)! ==2
                &&(int)diagnostics.GetField("notePoseSamples",flags)!.GetValue(null)! ==0
                &&(int)diagnostics.GetField("noteCandidates",flags)!.GetValue(null)! ==1;
            if(searchAllocated!=0||!searchUnchanged)failed++;
            results.Add(new{branch="active-custom-metadata-search",passes=1048576,allocatedBytes=searchAllocated,unchanged=searchUnchanged,
                nanosecondsPerCall=searchTicks*(1000000000.0/Stopwatch.Frequency)/1048576});
            var selected=(IList)diagnostics.GetField("sampledNotes",flags)!.GetValue(null)!;
            selected.Clear();State("notePoseSamples",0);
            foreach(bool logging in new[]{false,true})
            {
                diagnosticSetting.SetValue(configuration,logging);
                for(int i=0;i<16384;i++)miss();
                long missBefore=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<1048576;i++)miss();
                long allocated=GC.GetAllocatedBytesForCurrentThread()-missBefore;
                bool unchanged=selected.Count==0&&(int)diagnostics.GetField("notePoseSamples",flags)!.GetValue(null)! ==0;
                if(allocated!=0||!unchanged)failed++;
                results.Add(new{branch=logging?"miss-empty-selection":"miss-logging-disabled",allocatedBytes=allocated,passes=1048576,unchanged});
            }
            var tupleType=selected.GetType().GetGenericArguments()[0];var tupleArguments=tupleType.GetGenericArguments();
            var otherController=RuntimeHelpers.GetUninitializedObject(controllerType);
            selected.Add(Activator.CreateInstance(tupleType,new[]{Activator.CreateInstance(tupleArguments[0],otherController),Activator.CreateInstance(tupleArguments[1],customNote),(object)false}));
            for(int i=0;i<16384;i++)miss();
            long unselectedBefore=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<1048576;i++)miss();
            long unselectedAllocated=GC.GetAllocatedBytesForCurrentThread()-unselectedBefore;
            bool unselectedUnchanged=selected.Count==1&&(int)diagnostics.GetField("notePoseSamples",flags)!.GetValue(null)! ==0;
            GC.KeepAlive(otherController);selected.Clear();
            if(unselectedAllocated!=0||!unselectedUnchanged)failed++;
            results.Add(new{branch="miss-unselected-controller",allocatedBytes=unselectedAllocated,passes=1048576,unchanged=unselectedUnchanged});
            selected.Add(Activator.CreateInstance(tupleType,new[]{Activator.CreateInstance(tupleArguments[0],controller),Activator.CreateInstance(tupleArguments[1],note),(object)false}));
            // Controller now carries customNote while the selected entry still names note.
            miss();bool reusedRejected=selected.Count==0&&(int)diagnostics.GetField("notePoseSamples",flags)!.GetValue(null)! ==0;
            miss();reusedRejected&=selected.Count==0&&(int)diagnostics.GetField("notePoseSamples",flags)!.GetValue(null)! ==0;
            if(!reusedRejected)failed++;
            results.Add(new{branch="miss-pool-reuse",rejectedAndConsumedOnce=reusedRejected});
        }
        finally
        {
            foreach(var pair in saved)pair.Key.SetValue(null,pair.Value);
            diagnosticSetting.SetValue(configuration,oldSetting);
            ((System.Collections.IList)diagnostics.GetField("sampledNotes",flags)!.GetValue(null)!).Clear();
        }
        return new{failed,cases=results.Count,framework=RuntimeInformation.FrameworkDescription,results,
            scope="Actual packaged typed observer/recorder fast paths on an uninitialized managed controller carrying a real scoring NoteData. Guards must return before native pose access. "
                +"Also checks six obstacle observer guard paths with a null receiver, proving return before native reads. "
                +"Missed-marker disabled/empty-selection guards and stale pooled-data rejection execute without native pose access. "
                +"Warm offline managed allocation/CPU only; active Unity snapshot cost, Harmony wrapper, Mono gameplay frames and collider reads are not measured."};
    }
}
