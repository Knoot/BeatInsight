using System.Reflection;
using System.Runtime.CompilerServices;

namespace BeatInsight.Compare;

static class NoodleJumpDurationChecks
{
    internal static object Run(Type managerType,object manager,object movement,object variable,bool updated)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        void Set(object receiver,string field,object value)=>receiver.GetType().GetField(field,flags)!.SetValue(receiver,value);
        var initField=managerType.GetField("_initData",flags)!;
        var init=RuntimeHelpers.GetUninitializedObject(initField.FieldType);initField.SetValue(manager,init);
        managerType.GetField("_variableMovementDataProvider",flags)!.SetValue(manager,variable);
        Set(variable,"_jumpDuration",1.4f);Set(variable,"_noteJumpMovementSpeed",16f);
        Set(movement,"_startHalfJumpDurationInBeats",4f);Set(movement,"_maxHalfJumpDistance",18f);
        var method=managerType.GetMethod("GetJumpDuration",flags)!;
        var policy=init.GetType().GetField("noteJumpValueType",flags)!;
        int cases=0,failed=0;var results=new List<object>();
        foreach(float bpm in new[]{90f,120f,240f})foreach(int mode in new[]{0,2})
        foreach(float? speed in new float?[]{null,12f,24f})foreach(float? offset in new float?[]{null,.25f,.75f})
        {
            Set(init,"beatsPerMinute",bpm);Set(init,"noteJumpValue",.7f);policy.SetValue(init,Enum.ToObject(policy.FieldType,mode));
            float expected;
            if(!speed.HasValue&&!offset.HasValue)expected=1.4f;
            else if(mode==2&&!updated)expected=2*(offset??.7f);
            else
            {
                float beat=60/bpm,half=4;
                while((speed??16)*beat*half>18)half*=.5f;
                expected=beat*Math.Max(.25f,half+(offset??.7f))*2;
            }
            float actual=(float)method.Invoke(manager,new object?[]{speed,offset})!;
            bool pass=float.IsFinite(actual)&&Math.Abs(actual-expected)<1e-5;
            cases++;if(!pass)failed++;
            results.Add(new{bpm,mode,speed,offset,expected,actual,pass});
        }
        return new{cases,failed,updated,results,scope="Actual GetJumpDuration on controlled providers versus independent halving arithmetic; fixed-time custom overrides differ across verified versions. No Unity transforms or player settings mutation"};
    }
}
