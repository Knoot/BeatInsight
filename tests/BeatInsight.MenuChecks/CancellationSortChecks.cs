using System.Reflection;
using BeatInsight.Formats;

internal static class CancellationSortChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var type=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.CancellationSort")!;
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var stable=(Func<IReadOnlyList<int>,Func<int,float>,CancellationToken,List<int>>)type.GetMethod("StableBy",flags)!.MakeGenericMethod(typeof(int))
            .CreateDelegate(typeof(Func<IReadOnlyList<int>,Func<int,float>,CancellationToken,List<int>>));
        var inPlace=(Action<List<int>,Comparison<int>,CancellationToken>)type.GetMethod("InPlace",flags)!.MakeGenericMethod(typeof(int))
            .CreateDelegate(typeof(Action<List<int>,Comparison<int>,CancellationToken>));
        foreach(float[] keys in new[]{Array.Empty<float>(),new[]{1f,1f,0f,1f},new[]{float.NaN,1f,float.PositiveInfinity,float.NegativeInfinity,float.NaN},Enumerable.Range(0,1000).Select(i=>(float)(i*73%37)).ToArray()})
        {
            var values=Enumerable.Range(0,keys.Length).ToArray();
            check(stable(values,i=>keys[i],default).SequenceEqual(values.OrderBy(i=>keys[i])),"Cancelable stable sort matches LINQ including ties/nonfinite keys");
            var expected=values.Reverse().ToList();var actual=values.Reverse().ToList();Comparison<int> compare=(a,b)=>keys[a].CompareTo(keys[b]);
            expected.Sort(compare);inPlace(actual,compare,default);
            check(actual.SequenceEqual(expected),"Cancelable ordinary sort preserves List.Sort tie order");
        }
        foreach(int cancelAt in new[]{5,100})using(var cancel=new CancellationTokenSource())
        {
            int calls=0;var source=Enumerable.Range(0,100).ToArray();bool canceled=false;
            try{stable(source,i=>{if(++calls==cancelAt)cancel.Cancel();return -i;},cancel.Token);}
            catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            check(canceled&&calls==cancelAt&&source.SequenceEqual(Enumerable.Range(0,100)),"Stable sort cancels during key projection/before first comparison without changing source");
        }
        using(var cancel=new CancellationTokenSource())
        {
            int comparisons=0;bool canceled=false;
            try{inPlace(Enumerable.Range(0,100).Reverse().ToList(),(a,b)=>{if(++comparisons==5)cancel.Cancel();return a.CompareTo(b);},cancel.Token);}
            catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            check(canceled&&comparisons==5,"Comparer cancellation escapes sort wrapper as original token cancellation");
        }
        bool ordinaryError=false;
        try{inPlace(new List<int>{2,1},(a,b)=>throw new FormatException("comparison"),default);}
        catch(InvalidOperationException e)when(e.InnerException is FormatException){ordinaryError=true;}
        check(ordinaryError,"Unrelated comparer failures retain ordinary sort exception behavior");
    }
}
