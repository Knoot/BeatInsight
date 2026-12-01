using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;

namespace BeatInsight.Formats;

internal static class CancellationText
{
    internal static string ReadFile(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!token.CanBeCanceled)return File.ReadAllText(path);
        using var reader=File.OpenText(path);
        return Read(reader,token);
    }
    // The caller owns the reader. Keep one bounded pooled buffer, including on cancellation.
    internal static string Read(TextReader reader,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(reader==null)throw new ArgumentNullException(nameof(reader));
        var buffer=ArrayPool<char>.Shared.Rent(8192);
        try
        {
            var text=new StringBuilder();
            while(true)
            {
                token.ThrowIfCancellationRequested();
                int count=reader.Read(buffer,0,8192);
                token.ThrowIfCancellationRequested();
                if(count==0)break;
                text.Append(buffer,0,count);
            }
            token.ThrowIfCancellationRequested();
            string result=text.ToString();
            token.ThrowIfCancellationRequested();return result;
        }
        finally{ArrayPool<char>.Shared.Return(buffer);}
    }
}
