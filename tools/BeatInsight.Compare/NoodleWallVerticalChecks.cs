using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEngine;

namespace BeatInsight.Compare;

// Actual spawn offsets relative to the same native floor reference. No Transform.
static class NoodleWallVerticalChecks
{
    internal static object Run(object noodleData,IDictionary tracks,float bpm)
    {
        const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
        // DeserializedData belongs to Heck; wall constructors belong to Noodle.
        var noodle=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="NoodleExtensions");
        var main=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="Main");
        var managerType=noodle.GetType("NoodleExtensions.Managers.SpawnDataManager",true)!;
        var manager=RuntimeHelpers.GetUninitializedObject(managerType);
        var movementType=main.GetType("BeatmapObjectSpawnMovementData",true)!;
        var movement=RuntimeHelpers.GetUninitializedObject(movementType);
        movementType.GetField("_noteLinesCount",flags)!.SetValue(movement,4);
        movementType.GetField("_rightVec",flags)!.SetValue(movement,new Vector3(1,0,0));
        var heightType=main.GetType("PlayerHeightToJumpOffsetYProvider",true)!;
        var height=RuntimeHelpers.GetUninitializedObject(heightType);
        movementType.GetField("_jumpOffsetYProvider",flags)!.SetValue(movement,height);
        managerType.GetField("_movementData",flags)!.SetValue(manager,movement);
        managerType.GetField("_deserializedData",flags)!.SetValue(manager,noodleData);
        var spawn=managerType.GetMethod("GetObstacleSpawnData",flags)!;
        var outputType=spawn.GetParameters()[1].ParameterType.GetElementType()!;
        var offset=outputType.GetField("moveOffset",flags)!;
        var ctor=noodle.GetType("NoodleExtensions.NoodleObstacleData",true)!.GetConstructors(flags).Single();
        var objects=(IDictionary)noodleData.GetType().GetProperty("ObjectCustomDatas",flags)!.GetValue(noodleData)!;
        int cases=0,failed=0,positiveControls=0,lengthControls=0;
        float minDelta=float.PositiveInfinity,maxDelta=float.NegativeInfinity;
        foreach(var entry in objects.Keys.Cast<object>().OfType<ObstacleData>().Select(k=>new DictionaryEntry(k,objects[k])).ToArray())
        {
            var wall=entry.Key;var original=entry.Value!;
            var metadata=(IDictionary)wall.GetType().GetProperty("customData")!.GetValue(wall)!;
            IDictionary Copy()
            {
                var copy=(IDictionary)Activator.CreateInstance(metadata.GetType())!;
                foreach(DictionaryEntry p in metadata)copy.Add(p.Key,p.Value);
                return copy;
            }
            object Parse(IDictionary data,bool left)=>ctor.Invoke(new object[]{wall,data,bpm,Activator.CreateInstance(ctor.GetParameters()[3].ParameterType)!,tracks,false,left});
            Vector3 Spawn(object parsed)
            {
                objects[wall]=parsed;
                object?[] args={wall,Activator.CreateInstance(outputType)};
                if((bool)spawn.Invoke(manager,args)!)throw new InvalidDataException("Native custom wall spawn fell back");
                var v=(Vector3)offset.GetValue(args[1])!;
                if(!float.IsFinite(v.x)||!float.IsFinite(v.y)||!float.IsFinite(v.z))throw new InvalidDataException("Nonfinite native wall offset");
                return v;
            }
            try
            {
                foreach(bool left in new[]{false,true})foreach(float playerHeight in new[]{-.25f,0f,.25f})
                {
                    heightType.GetField("_jumpOffsetY",flags)!.SetValue(height,playerHeight);
                    var floor=Copy();floor.Remove("track");floor["coordinates"]=new List<object>{0f,0f};
                    float floorY=Spawn(Parse(floor,left)).y;
                    float actualY=Spawn(Parse(metadata,left)).y;
                    float delta=actualY-floorY;minDelta=Math.Min(minDelta,delta);maxDelta=Math.Max(maxDelta,delta);
                    cases++;if(actualY>floorY)failed++;
                    var above=Copy();above.Remove("track");above["coordinates"]=new List<object>{0f,1f};
                    positiveControls++;if(Spawn(Parse(above,left)).y<=floorY)failed++;
                    foreach(float length in new[]{0f,10f})
                    {
                        var changed=Copy();var size=((IEnumerable)metadata["size"]!).Cast<object>().ToList();
                        size[2]=length;changed["size"]=size;
                        lengthControls++;if(Spawn(Parse(changed,left)).y!=actualY)failed++;
                    }
                }
            }
            finally{objects[wall]=original;}
        }
        return new{cases,failed,positiveControls,lengthControls,minDelta,maxDelta,
            scope="Actual NoodleObstacleData constructors and GetObstacleSpawnData relative to native Y=0 floor with identical shape; both hands and controlled player height. Positive-Y and length counterexamples included. Dictionary bindings restored. No Transform, collision or complete length timeline proof"};
    }
}
