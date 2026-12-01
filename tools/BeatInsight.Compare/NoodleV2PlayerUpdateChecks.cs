using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;
using Q=System.Numerics.Quaternion;
using V=System.Numerics.Vector3;

namespace BeatInsight.Compare;

// Full installed legacy player Update, with single-player Transform outputs recorded.
static class NoodleV2PlayerUpdateChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    sealed class State {public Vector3 Position;public Quaternion Rotation;public int Positions,Rotations;}
    static State? active;
    static Transform? TransformOf(Component component)=>null;
    static void Position(Transform? transform,Vector3 value){active!.Position=value;active.Positions++;}
    static void Rotation(Transform? transform,Quaternion value){active!.Rotation=value;active.Rotations++;}
    static bool Equal(UnityEngine.Object? a,UnityEngine.Object? b)=>ReferenceEquals(a,b);
    static bool Different(UnityEngine.Object? a,UnityEngine.Object? b)=>!ReferenceEquals(a,b);
    static Vector3 WorldPosition(Transform? transform)=>throw new InvalidOperationException("Multiplayer branch entered");
    static Quaternion WorldRotation(Transform? transform)=>throw new InvalidOperationException("Multiplayer branch entered");
    static void SetWorldPosition(Transform? transform,Vector3 value)=>throw new InvalidOperationException("Multiplayer branch entered");
    static void SetWorldRotation(Transform? transform,Quaternion value)=>throw new InvalidOperationException("Multiplayer branch entered");
    static Quaternion Native(Q q)=>new(q.X,q.Y,q.Z,q.W);
    static Q Mirror(Q q,bool mirror)=>mirror?new(q.X,-q.Y,-q.Z,q.W):q;
    static bool Close(Vector3 a,V b)=>Math.Abs(a.x-b.X)<1e-5&&Math.Abs(a.y-b.Y)<1e-5&&Math.Abs(a.z-b.Z)<1e-5;
    static bool Close(Quaternion a,Q b)=>Math.Abs(a.x-b.X)<1e-5&&Math.Abs(a.y-b.Y)<1e-5&&Math.Abs(a.z-b.Z)<1e-5&&Math.Abs(a.w-b.W)<1e-5;

    internal static object Run(string gameRoot)
    {
        if(active!=null)throw new InvalidOperationException("Player Update host is not reentrant");
        string hash=Comparison.HashFile(Path.Combine(gameRoot,"Plugins/NoodleExtensions.dll"));
        if(hash is not ("27AEA38F44F70D3E0EC4A1893E958BCC2FE3F5E4C6247FE780B331CB4C1F8B89" or "FE50124E33631EED7ECB78EA1A19BB7EA64CC12974B0298DAD991672C2ABDA95"))
            throw new InvalidDataException("Reinspect changed player Update");
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var heck=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Heck");
        var playerType=noodle.GetType("NoodleExtensions.Animation.PlayerTrack",true)!;
        var trackType=heck.GetType("Heck.Animation.Track",true)!;var propertyType=heck.GetType("Heck.Animation.Property`1",true)!;
        var update=InstalledTranspilerCompiler.Compile(playerType.GetMethod("Update",Flags)!,typeof(HeckMapChecks).GetMethod(nameof(HeckMapChecks.Identity))!,(code,operand)=>
        {
            if(operand is not MethodInfo m)return(code,operand);
            string? name=(m.DeclaringType!.FullName,m.Name) switch
            {
                ("UnityEngine.Component","get_transform")=>nameof(TransformOf),
                ("UnityEngine.Transform","set_localPosition")=>nameof(Position),
                ("UnityEngine.Transform","set_localRotation")=>nameof(Rotation),
                ("UnityEngine.Transform","get_position")=>nameof(WorldPosition),
                ("UnityEngine.Transform","get_rotation")=>nameof(WorldRotation),
                ("UnityEngine.Transform","set_position")=>nameof(SetWorldPosition),
                ("UnityEngine.Transform","set_rotation")=>nameof(SetWorldRotation),
                ("UnityEngine.Object","op_Equality")=>nameof(Equal),
                ("UnityEngine.Object","op_Inequality")=>nameof(Different),_=>null
            };
            return name==null?(code,operand):(OpCodes.Call,typeof(NoodleV2PlayerUpdateChecks).GetMethod(name,Flags)!);
        },exceptionBlocks:true).Method;
        void Property(object track,string name,object value)
        {
            var type=propertyType.MakeGenericType(value.GetType());var property=Activator.CreateInstance(type,true)!;
            type.GetProperty("Value",Flags)!.SetValue(property,value);((IDictionary)trackType.GetField("_properties",Flags)!.GetValue(track)!)[name]=property;
        }
        int cases=0,failed=0,scenarios=0;var failures=new List<object>();
        void Check(string name,bool pass){cases++;if(!pass){failed++;failures.Add(new{name,scenario=scenarios});}}
        try
        {
            foreach(bool mirror in new[]{false,true})foreach(var start in new[]{V.Zero,new V(-2,1,3)})
            foreach(var startRotation in new[]{Q.Identity,Q.CreateFromAxisAngle(V.UnitZ,.2f)})
            foreach(V? offset in new V?[]{null,V.Zero,new V(0,12,0),new V(3,-4,7)})
            foreach(Q? world in new Q?[]{null,Q.CreateFromAxisAngle(V.UnitY,MathF.PI*.5f)})
            foreach(Q? local in new Q?[]{null,Q.CreateFromAxisAngle(V.UnitX,.3f)})
            {
                scenarios++;active=new State();
                var player=RuntimeHelpers.GetUninitializedObject(playerType);var track=Activator.CreateInstance(trackType,true)!;
                playerType.GetField("_track",Flags)!.SetValue(player,track);playerType.GetField("_v2",Flags)!.SetValue(player,true);
                playerType.GetField("_leftHanded",Flags)!.SetValue(player,mirror);
                playerType.GetField("_startPos",Flags)!.SetValue(player,new Vector3(start.X,start.Y,start.Z));
                playerType.GetField("_startLocalRot",Flags)!.SetValue(player,Native(startRotation));
                Property(track,"position",new Vector3(999,999,999));Property(track,"rotation",Native(Q.CreateFromAxisAngle(V.UnitY,1)));
                if(offset is {} p)Property(track,"offsetPosition",new Vector3(p.X,p.Y,p.Z));
                if(world is {} w)Property(track,"offsetWorldRotation",Native(w));if(local is {} l)Property(track,"localRotation",Native(l));
                update.Invoke(null,new[]{player});
                var position=offset??V.Zero;if(mirror)position.X=-position.X;
                var rotation=Mirror(world??Q.Identity,mirror);
                var expected=V.Transform(position*.6f+start,rotation);
                Check("full-player-update-position-and-composition",active.Positions==1&&Close(active.Position,expected));
                Check("full-player-update-rotation-and-composition",active.Rotations==1&&Close(active.Rotation,rotation*startRotation*Mirror(local??Q.Identity,mirror)));
                // Clearing values or switching to an empty actor restores captured start pose.
                ((IDictionary)trackType.GetField("_properties",Flags)!.GetValue(track)!).Clear();active=new State();update.Invoke(null,new[]{player});
                Check("cleared-player-properties-reset-start-pose",active.Positions==1&&active.Rotations==1&&Close(active.Position,start)&&Close(active.Rotation,startRotation));
                playerType.GetField("_track",Flags)!.SetValue(player,Activator.CreateInstance(trackType,true));active=new State();update.Invoke(null,new[]{player});
                Check("empty-replacement-track-resets-start-pose",active.Positions==1&&active.Rotations==1&&Close(active.Position,start)&&Close(active.Rotation,startRotation));
                playerType.GetField("_track",Flags)!.SetValue(player,null);active=new State();update.Invoke(null,new[]{player});
                Check("missing-track-does-not-write",active.Positions==0&&active.Rotations==0);
            }
            return new{schemaVersion=1,cases,failed,scenarios,failures,gameStarted=false,menuAdmissionChanged=false,
                scope="full installed PlayerTrack.Update with actual track properties, mirror/vector/quaternion operations and System.Numerics expectations; v2 enabled receiver fields controlled, Transform outputs recorded and Unity null comparisons substituted; no Construct/AssignTrack, native hierarchy, room offsets, scheduling, multiplayer or v3 enabled behavior proof"};
        }
        finally{active=null;}
    }
}
