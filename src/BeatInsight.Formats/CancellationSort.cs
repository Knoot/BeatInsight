using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace BeatInsight.Formats;

internal static class CancellationSort
{
    // Array/List.Sort wrap comparer exceptions. Preserve cancellation as such,
    // while keeping all unrelated comparer failure behavior unchanged.
    internal static void InPlace<T>(List<T> values,Comparison<T> comparison,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try{values.Sort((a,b)=>{token.ThrowIfCancellationRequested();return comparison(a,b);});}
        catch(InvalidOperationException e)when(e.InnerException is OperationCanceledException canceled&&canceled.CancellationToken==token)
        {ExceptionDispatchInfo.Capture(e.InnerException!).Throw();throw;}
        token.ThrowIfCancellationRequested();
    }
    internal static List<T> StableBy<T>(IReadOnlyList<T> values,Func<T,float> key,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var keys=new float[values.Count];var order=new int[values.Count];
        for(int i=0;i<keys.Length;i++){token.ThrowIfCancellationRequested();keys[i]=key(values[i]);order[i]=i;}
        try
        {
            Array.Sort(order,(a,b)=>{
                token.ThrowIfCancellationRequested();
                int compared=keys[a].CompareTo(keys[b]);
                return compared==0?a.CompareTo(b):compared;
            });
        }
        catch(InvalidOperationException e)when(e.InnerException is OperationCanceledException canceled&&canceled.CancellationToken==token)
        {ExceptionDispatchInfo.Capture(e.InnerException!).Throw();throw;}
        token.ThrowIfCancellationRequested();
        var result=new List<T>(order.Length);
        foreach(int index in order){token.ThrowIfCancellationRequested();result.Add(values[index]);}
        token.ThrowIfCancellationRequested();return result;
    }
}
