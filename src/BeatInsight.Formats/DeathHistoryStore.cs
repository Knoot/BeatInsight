using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using BeatInsight.Core;

namespace BeatInsight.Formats;

public sealed class DeathHistoryReadResult
{
    public string Status { get; set; } = "";
    public List<DeathRecord> Records { get; set; } = new List<DeathRecord>();
}

public static class DeathHistoryStore
{
    public const string FileName = "BeatInsight.Deaths.json";
    static readonly object WriteLock = new object();
    public static DeathHistoryReadResult Read(string path)
        => Read(path,null,CancellationToken.None);

    internal static DeathHistoryReadResult Read(string path,string? mapKey,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!System.IO.File.Exists(path)) return new DeathHistoryReadResult {Status="source-missing"};
        try {
            var records=new List<DeathRecord>();
            string status;
            if(mapKey!=null&&TryReadSelected(path,mapKey,token,records,out status))
                return new DeathHistoryReadResult {Status=status,Records=status=="available"?records:new List<DeathRecord>()};
            records.Clear();
            status=Validate(ReadDocument(path,token),records,mapKey,token);
            return new DeathHistoryReadResult {Status=status,Records=status=="available"?records:new List<DeathRecord>()};
        } catch(Exception e) when(e is JsonException || e is FormatException || e is InvalidCastException || e is OverflowException) {
            return new DeathHistoryReadResult {Status="invalid-data"};
        } catch(Exception e) when(e is IOException || e is UnauthorizedAccessException) {
            return new DeathHistoryReadResult {Status="source-unreadable"};
        }
    }

    static StreamReader OpenSnapshot(string path)
        =>new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete));

    static JObject ReadDocument(string path,CancellationToken token=default)
    {
        using var stream=OpenSnapshot(path);
        return CancellationJson.Read(stream,token);
    }

    // The writer's ordinary schema/order can be read one entry at a time.
    // Other layouts use the compatibility reader, including duplicate properties.
    static bool TryReadSelected(string path,string mapKey,CancellationToken token,List<DeathRecord> records,out string status)
    {
        status="invalid-data";
        using var stream=OpenSnapshot(path);
        using var reader=BeatInsight.Internal.CancellationJson.OpenReader(stream,token);
        bool ReadContent()
        {
            token.ThrowIfCancellationRequested();
            while(reader.Read())if(reader.TokenType!=JsonToken.Comment)return true;
            return false;
        }
        bool IsProperty(string name)=>reader.TokenType==JsonToken.PropertyName&&Equals(reader.Value,name);
        if(!ReadContent()||reader.TokenType!=JsonToken.StartObject||
            !ReadContent()||!IsProperty("schemaVersion")||!ReadContent()||
            reader.TokenType!=JsonToken.Integer||!Equals(reader.Value,1L)||
            !ReadContent()||!IsProperty("deaths")||!ReadContent()||reader.TokenType!=JsonToken.StartArray)
            return false;

        bool valid=true;
        while(ReadContent()&&reader.TokenType!=JsonToken.EndArray)
        {
            var entry=JToken.ReadFrom(reader);
            if(!valid)continue;
            try {valid=TryReadRecord(entry,mapKey,records);}
            catch(Exception error) when(error is JsonException or FormatException or InvalidCastException or OverflowException)
            {valid=false;}
        }
        if(reader.TokenType!=JsonToken.EndArray||!ReadContent()||reader.TokenType!=JsonToken.EndObject)
            return false;
        if(ReadContent())throw new JsonReaderException("Unexpected trailing history content");
        status=valid?"available":"invalid-data";
        return true;
    }

    static string Validate(JObject root,List<DeathRecord>? records,string? mapKey=null,CancellationToken token=default)
    {
        if((int?)root["schemaVersion"]!=1)return "unsupported-schema";
        if(root["deaths"] is not JArray entries)return "invalid-data";
        foreach(var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if(!TryReadRecord(entry,mapKey,records))return "invalid-data";
        }
        return "available";
    }

    static bool TryReadRecord(JToken entry,string? mapKey,List<DeathRecord>? records)
    {
        if(entry is not JObject item||item.GetValue("MapKey",StringComparison.OrdinalIgnoreCase)?.Type!=JTokenType.String||
            item.GetValue("SongTimeSeconds",StringComparison.OrdinalIgnoreCase)?.Type is not (JTokenType.Float or JTokenType.Integer))
            return false;
        var record=item.ToObject<DeathRecord>()!;
        // Preserve historical mask aliases, including validation on other maps.
        if(record.Modifiers!=null&&record.Modifiers.LegacyParam==null&&
            item.GetValue("Modifiers",StringComparison.OrdinalIgnoreCase) is JObject modifiers)
        {
            var masks=modifiers.Properties().Where(p=>p.Name.EndsWith("Param",StringComparison.OrdinalIgnoreCase)&&p.Value.Type==JTokenType.Integer).ToArray();
            if(masks.Length==1)record.Modifiers.LegacyParam=masks[0].Value.Value<int>();
        }
        if(mapKey==null||record.MapKey==mapKey)records?.Add(record);
        return true;
    }

    // Explicit own-history write API. Never called by import or by the long map comparison.
    public static bool Append(string path, DeathRecord? record)
    {
        lock(WriteLock) return AppendCore(path,record);
    }
    static bool AppendCore(string path, DeathRecord? record)
    {
        if(record==null||record.IsPractice)return false;
        if(!string.Equals(Path.GetFileName(path),FileName,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Own history may only be written to "+FileName,nameof(path));
        if(string.IsNullOrWhiteSpace(record.MapKey)||double.IsNaN(record.SongTimeSeconds)||double.IsInfinity(record.SongTimeSeconds)||record.SongTimeSeconds<0)
            throw new ArgumentException("Invalid death record",nameof(record));
        JObject root;
        if(System.IO.File.Exists(path)) {
            try
            {
                root=ReadDocument(path);
                if(Validate(root,null)!="available")
                    throw new InvalidDataException("Refusing to overwrite invalid or unsupported history");
            }
            catch(Exception e) when(e is JsonException or FormatException or InvalidCastException or OverflowException or UnauthorizedAccessException)
            {
                throw new InvalidDataException("Refusing to overwrite unreadable history",e);
            }
        } else root=new JObject { ["schemaVersion"]=1,["deaths"]=new JArray() };
        ((JArray)root["deaths"]!).Add(JObject.FromObject(record));
        string fullPath=Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporary=fullPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var stream=new StreamWriter(temporary))
            using(var writer=new JsonTextWriter(stream) {Formatting=Formatting.Indented})
                root.WriteTo(writer);
            if(System.IO.File.Exists(fullPath))System.IO.File.Replace(temporary,fullPath,null);
            else System.IO.File.Move(temporary,fullPath);
        } finally {if(System.IO.File.Exists(temporary))System.IO.File.Delete(temporary);}
        return true;
    }
}
