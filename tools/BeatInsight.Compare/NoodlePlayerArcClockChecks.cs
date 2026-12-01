using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BeatInsight.Compare;

// Base arc phase callbacks under a controlled clock, not renderer/pool lifetime.
static class NoodlePlayerArcClockChecks
{
    public static void PositionWrite(Transform? target,Vector3 position){}
    internal static object Run(BeatmapData map,object provider,float bpm,float intervalStart,float intervalEnd,int expectedCount)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var movementType=main.GetType("SliderMovement",true)!;
        var update=InstalledTranspilerCompiler.Compile(movementType.GetMethod("ManualUpdate",flags)!,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,
            (code,operand)=>operand is MethodInfo m&&m.DeclaringType==typeof(Transform)&&m.Name=="set_localPosition"
                ?(OpCodes.Call,typeof(NoodlePlayerArcClockChecks).GetMethod(nameof(PositionWrite))!):(code,operand)).Method;
        var ctor=noodle.GetType("NoodleExtensions.NoodleSliderData",true)!.GetConstructors(flags).Single();var cp=ctor.GetParameters();
        float Read(string name)=>(float)provider.GetType().GetProperty(name,flags)!.GetValue(provider)!;
        float half=Read("halfJumpDuration"),ahead=Read("spawnAheadTime");
        var results=new List<object>();var failures=new List<object>();int arcs=0,cases=0,failed=0,nominalOverlaps=0,spawnEnvelopes=0;
        foreach(var slider in OracleBridge.GetItems(map).OfType<SliderData>())
        {
            var metadata=(IDictionary)slider.GetType().GetProperty("customData")!.GetValue(slider)!;
            if(metadata["NE_fake"] is true)continue;
            if(metadata["track"]!=null||metadata["animation"]!=null||metadata["worldRotation"]!=null||metadata["localRotation"]!=null)
                throw new InvalidDataException("Player arc base clock probe requires unbound arcs without animation/rotation");
            var parsed=ctor.Invoke(new object[]{slider,metadata,bpm,Activator.CreateInstance(cp[3].ParameterType)!,Activator.CreateInstance(cp[4].ParameterType)!,false,false});
            var movement=RuntimeHelpers.GetUninitializedObject(movementType);
            void Set(string name,object value)=>movementType.GetField(name,flags)!.SetValue(movement,value);
            Set("_sliderData",slider);Set("_variableMovementDataProvider",provider);Set("_worldRotation",new Quaternion(0,0,0,1));
            var clockField=movementType.GetField("_audioTimeSyncController",flags)!;
            var clock=(ControlledWallTimeProxy)DispatchProxy.Create(clockField.FieldType,typeof(ControlledWallTimeProxy));clockField.SetValue(movement,clock);
            int head=0,tail=0,finish=0;
            movementType.GetEvent("headDidMovePastCutMarkEvent",flags)!.AddEventHandler(movement,(Action)(()=>head++));
            movementType.GetEvent("tailDidMovePastCutMarkEvent",flags)!.AddEventHandler(movement,(Action)(()=>tail++));
            movementType.GetEvent("movementDidFinishEvent",flags)!.AddEventHandler(movement,(Action)(()=>finish++));
            // Use sorted absolute times so short/long arcs exercise the same state machine.
            var times=new[]{slider.time-half,slider.time,slider.time+half*.01f,slider.tailTime,
                slider.tailTime+half*.49f,slider.tailTime+half*.51f,slider.tailTime+half}.Order().ToArray();
            bool expectedHead=false,expectedTail=false,expectedFinish=false;
            foreach(float time in times)
            {
                clock.Time=time;update.Invoke(null,new[]{movement});
                expectedHead|=(time-(slider.time-half))/(2*half)>.5f;
                expectedTail|=(time-(slider.tailTime-half))/(2*half)>.5f;
                expectedFinish|=(time-(slider.tailTime-half))/(2*half)>.75f;
                cases++;
                if(head!=(expectedHead?1:0)||tail!=(expectedTail?1:0)||finish!=(expectedFinish?1:0))
                {failed++;if(failures.Count<12)failures.Add(new{slider.beat,time,head,tail,finish,expectedHead,expectedTail,expectedFinish});}
            }
            update.Invoke(null,new[]{movement});cases++;
            if(head!=1||tail!=1||finish!=1){failed++;if(failures.Count<12)failures.Add(new{kind="repeat",slider.beat,head,tail,finish});}
            float spawn=slider.time-ahead,phaseFinish=slider.tailTime+half*.5f;
            bool nominal=slider.time<intervalEnd&&slider.tailTime>intervalStart;
            bool envelope=spawn<intervalEnd&&phaseFinish>intervalStart;
            if(nominal)nominalOverlaps++;if(envelope)spawnEnvelopes++;
            if(envelope)results.Add(new{slider.beat,tailBeat=slider.tailTime*bpm/60,spawnBeat=spawn*bpm/60,phaseFinishBeat=phaseFinish*bpm/60,
                nominalOverlap=nominal,njs=parsed.GetType().GetProperty("Njs",flags)!.GetValue(parsed),offset=parsed.GetType().GetProperty("SpawnOffset",flags)!.GetValue(parsed)});
            arcs++;
        }
        if(arcs!=expectedCount)throw new InvalidDataException("Player arc source count changed");
        return new{arcs,cases,failed,failures,nominalOverlaps,spawnEnvelopes,half,ahead,overlaps=results,
            scope="actual base SliderMovement.ManualUpdate and one-shot head/tail/finish callbacks, actual NoodleSliderData constructors and shared VariableMovementDataProvider; controlled song clock and substituted Transform position write; source arcs have no track/animation/rotation; Noodle prefix, renderer, cut/miss subscribers, actual despawn and pool not executed; phase-finish threshold is not proof of object destruction"};
    }
}
