using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;

namespace BeatInsight.Compare;

// No-cut base jump event timeline. Geometry/rotation endpoints are explicit host substitutes.
static class NoodlePlayerNoteFrameChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static Transform? TransformRead(Component component)=>null;
    static void PositionWrite(Transform? transform,Vector3 value){}
    static void RotationWrite(Transform? transform,Quaternion value){}
    static Quaternion IdentitySlerp(Quaternion a,Quaternion b,float time)
    {
        if(a.x!=0||a.y!=0||a.z!=0||a.w!=1||b.x!=0||b.y!=0||b.z!=0||b.w!=1)
            throw new InvalidDataException("Note frame host only supports identity rotation");
        return a;
    }
    static Quaternion ForbiddenLerp(Quaternion a,Quaternion b,float time)=>throw new InvalidOperationException("Player look branch entered");
    static Vector3 ForbiddenUp(Transform? transform)=>throw new InvalidOperationException("Player look branch entered");
    static void ForbiddenLook(ref Quaternion rotation,Vector3 direction,Vector3 up)=>throw new InvalidOperationException("Player look branch entered");

    internal sealed class Probe
    {
        readonly Type type;
        readonly DynamicMethod update;
        public Probe()
        {
            var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
            type=main.GetType("NoteJump",true)!;
            update=InstalledTranspilerCompiler.Compile(type.GetMethod("ManualUpdate",Flags)!,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,
                (code,operand)=>
                {
                    if(operand is not MethodInfo m)return(code,operand);
                    string? target=(m.DeclaringType!.FullName,m.Name) switch
                    {
                        ("UnityEngine.Component","get_transform")=>nameof(TransformRead),
                        ("UnityEngine.Transform","set_localPosition")=>nameof(PositionWrite),
                        ("UnityEngine.Transform","set_localRotation")=>nameof(RotationWrite),
                        ("UnityEngine.Transform","get_up")=>nameof(ForbiddenUp),
                        ("UnityEngine.Quaternion","Slerp")=>nameof(IdentitySlerp),
                        ("UnityEngine.Quaternion","Lerp")=>nameof(ForbiddenLerp),
                        ("UnityEngine.Quaternion","SetLookRotation")=>nameof(ForbiddenLook),
                        _=>null
                    };
                    return target==null?(code,operand):(OpCodes.Call,typeof(NoodlePlayerNoteFrameChecks).GetMethod(target,BindingFlags.Static|BindingFlags.NonPublic)!);
                }).Method;
        }

        public object Run(NoteData note,object provider,float half,float playerStart,float bpm)
        {
            var jump=RuntimeHelpers.GetUninitializedObject(type);
            void Set(string name,object value)=>type.GetField(name,Flags)!.SetValue(jump,value);
            Set("_noteTime",note.time);Set("_variableMovementDataProvider",provider);
            foreach(string field in new[]{"_startRotation","_middleRotation","_endRotation","_worldRotation","_inverseWorldRotation"})Set(field,new Quaternion(0,0,0,1));
            var clockField=type.GetField("_audioTimeSyncController",Flags)!;
            var clock=(ControlledWallTimeProxy)DispatchProxy.Create(clockField.FieldType,typeof(ControlledWallTimeProxy));clockField.SetValue(jump,clock);
            int start=0,mid=0,threeQuarters=0,miss=0,finish=0;
            type.GetEvent("noteJumpDidStartEvent",Flags)!.AddEventHandler(jump,(Action)(()=>start++));
            type.GetEvent("noteJumpDidPassHalfEvent",Flags)!.AddEventHandler(jump,(Action)(()=>mid++));
            type.GetEvent("noteJumpDidPassThreeQuartersEvent",Flags)!.AddEventHandler(jump,(Action<object>)(_=>threeQuarters++));
            type.GetEvent("noteJumpDidPassMissedMarkerEvent",Flags)!.AddEventHandler(jump,(Action)(()=>miss++));
            type.GetEvent("noteJumpDidFinishEvent",Flags)!.AddEventHandler(jump,(Action)(()=>finish++));
            bool passedMid=false,passedQuarters=false,passedMiss=false;int expectedFinish=0,cases=0,failed=0;
            var samples=new List<object>();
            bool playerStartWithinJump=playerStart>=note.time-half&&playerStart<=note.time+half;
            var times=new[]{note.time-half,note.time,note.time+.149f,note.time+.151f,note.time+half*.5f,
                note.time+half,note.time+half+.01f}.Concat(playerStartWithinJump?new[]{playerStart}:Array.Empty<float>()).Order().ToArray();
            foreach(float time in times)
            {
                clock.Time=time;update.Invoke(null,new[]{jump});
                float progress=(time-(note.time-half))/(2*half);
                passedMid|=progress>=.5f;passedQuarters|=progress>=.75f;passedMiss|=time>=note.time+.15f||progress>=1;
                if(progress>=1)expectedFinish++;
                bool pass=start==1&&mid==(passedMid?1:0)&&threeQuarters==(passedQuarters?1:0)&&miss==(passedMiss?1:0)&&finish==expectedFinish;
                cases++;if(!pass)failed++;
                samples.Add(new{beat=time*bpm/60,time,progress,start,mid,threeQuarters,miss,finish,pass,atPlayerStart=time==playerStart});
            }
            return new{note.beat,colored=(int)note.colorType is 0 or 1,cases,failed,half,playerStartWithinJump,missedMarkerBeat=(note.time+.15f)*bpm/60,nominalFinishBeat=(note.time+half)*bpm/60,samples,
                scope="actual base NoteJump.ManualUpdate with actual movement provider; controlled field initialization, identity rotation/no look/zero gravity base and avoidance, controlled song clock and substituted Transform/Slerp endpoints; player-start sample only inside jump interval; no cut, Noodle movement transpiler, controller listeners, actual despawn or pool; finish listener deliberately does not despawn so repeated post-finish callbacks remain observable"};
        }
    }
}
