using System.Reflection;
using System.Text;
using BeatInsight.Formats;
using BeatInsight.Tooling;

internal static class CancellationTextChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var type=typeof(LocalMap).Assembly.GetType("BeatInsight.Formats.CancellationText")!;
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var read=(Func<TextReader,CancellationToken,string>)type.GetMethod("Read",flags)!.CreateDelegate(typeof(Func<TextReader,CancellationToken,string>));
        var fileRead=(Func<string,CancellationToken,string>)type.GetMethod("ReadFile",flags)!.CreateDelegate(typeof(Func<string,CancellationToken,string>));
        using var live=new CancellationTokenSource();
        foreach(string text in new[]{"", "abc\r\nПривет\n😀", new string('x',50000)})
        {
            using var source=new ObservedReader(text,()=>{},int.MaxValue);
            check(read(source,live.Token)==text&&!source.Disposed,"Cancelable text preserves characters and caller reader ownership");
        }
        foreach(int cancelAt in new[]{1,5})
        {
            using var cancel=new CancellationTokenSource();using var source=new ObservedReader(new string('x',50000),cancel.Cancel,cancelAt);
            bool canceled=false;
            try{read(source,cancel.Token);}catch(OperationCanceledException e)when(e.CancellationToken==cancel.Token){canceled=true;}
            check(canceled&&source.Reads==cancelAt&&source.Characters<50000&&!source.Disposed,"Text cancellation stops before full input and keeps reader ownership: "+cancelAt);
        }
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();using var source=new ObservedReader("unused",()=>{},int.MaxValue);bool canceled=false;
            try{read(source,cancel.Token);}catch(OperationCanceledException){canceled=true;}
            check(canceled&&source.Reads==0,"Pre-canceled text reader does not touch input");
            canceled=false;
            try{fileRead("missing-input",cancel.Token);}catch(OperationCanceledException){canceled=true;}
            check(canceled,"Pre-canceled text file read exits before filesystem access");
        }
        string directory=LocalArtifacts.PathFor("text-reader-checks");Directory.CreateDirectory(directory);
        string file=Path.Combine(directory,Guid.NewGuid().ToString("N")+".txt");
        try
        {
            foreach(var encoding in new Encoding[]{new UTF8Encoding(false),new UTF8Encoding(true),Encoding.Unicode,Encoding.BigEndianUnicode,new UTF32Encoding(false,true),new UTF32Encoding(true,true)})
            {
                File.WriteAllText(file,"α\r\nПривет 😀 "+new string('x',16383)+"終",encoding);
                string expected=File.ReadAllText(file);
                check(fileRead(file,live.Token)==expected&&fileRead(file,default)==expected,"Cancelable file read preserves BOM/Unicode decoding: "+encoding.CodePage);
            }
        }
        finally{if(File.Exists(file))File.Delete(file);if(!Directory.EnumerateFileSystemEntries(directory).Any())Directory.Delete(directory);}
    }
    sealed class ObservedReader : StringReader
    {
        readonly Action cancel;readonly int cancelAt;internal int Reads,Characters;internal bool Disposed;
        internal ObservedReader(string text,Action cancel,int cancelAt):base(text){this.cancel=cancel;this.cancelAt=cancelAt;}
        public override int Read(char[] buffer,int index,int count)
        {int read=base.Read(buffer,index,Math.Min(31,count));Characters+=read;if(++Reads==cancelAt)cancel();return read;}
        protected override void Dispose(bool disposing){Disposed=true;base.Dispose(disposing);}
    }
}
