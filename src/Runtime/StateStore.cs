using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
namespace VencordAutoUpdate {
internal sealed class PersistentState {
    public int Schema { get; set; }
    public bool Paused { get; set; }
    public bool Automatic { get; set; }
    public long LastRestart { get; set; }
    public List<GenerationState> Generations { get; set; }
    public PersistentState() { Schema=1; Automatic=true; Generations=new List<GenerationState>(); }
}
internal sealed class StateStore {
    readonly string directory, path;
    internal PersistentState Value { get; private set; }
    internal bool Writable { get; private set; }
    internal string Error { get; private set; }
    internal StateStore(string root) {
        directory=root; path=Path.Combine(root,"state.json"); Value=new PersistentState();
        try {
            SafePath.Local(path);
            if (File.Exists(path)) {
                string json=new UTF8Encoding(false,true).GetString(SafePath.ReadBounded(path,MaximumBytes));
                bool nonIntegerNotation;
                var shape=StrictJson.Object(StrictJson.Parse(json,out nonIntegerNotation));
                if(shape.Count!=5)throw new IOException("Incomplete state.");
                var generations=shape["Generations"] as List<object>;
                if(generations==null || generations.Count>512)throw new IOException("Invalid generations.");
                var saved=new PersistentState {
                    Schema=checked((int)Integer(shape,"Schema")),
                    Paused=Boolean(shape,"Paused"),Automatic=Boolean(shape,"Automatic"),
                    LastRestart=Integer(shape,"LastRestart")
                };
                foreach(var item in generations) {
                    var fields=StrictJson.Object(item);
                    if(fields.Count!=9)throw new IOException("Incomplete generation.");
                    saved.Generations.Add(new GenerationState {
                        Key=StrictJson.String(fields,"Key"),Cohort=StrictJson.String(fields,"Cohort"),
                        Eligible=Boolean(fields,"Eligible"),Deferred=Boolean(fields,"Deferred"),
                        Reserved=Boolean(fields,"Reserved"),VerificationFailed=Boolean(fields,"VerificationFailed"),
                        Attempts=checked((int)Integer(fields,"Attempts")),LastAttempt=Integer(fields,"LastAttempt"),
                        VerifyAfter=Integer(fields,"VerifyAfter")
                    });
                }
                // Save writes plain integers. Hand-edited fractions and exponents
                // can convert differently, so preserve the previous reader for those.
                if(nonIntegerNotation)saved=ReadNonIntegerNotation(json);
                Validate(saved);
                Value=saved;
            }
            Writable=true;
        } catch(Exception e) { Value=new PersistentState(); Writable=false; Error="State cannot be loaded; preserve state.json and inspect logs. " + e.GetType().Name; }
    }
    static PersistentState ReadNonIntegerNotation(string json) {
        return new JavaScriptSerializer().Deserialize<PersistentState>(json);
    }
    static bool Boolean(Dictionary<string,object> fields,string name) {
        object value;
        if(!fields.TryGetValue(name,out value) || !(value is bool))throw new IOException("Invalid state Boolean: "+name);
        return (bool)value;
    }
    static long Integer(Dictionary<string,object> fields,string name) {
        object value;
        if(!fields.TryGetValue(name,out value) || !(value is decimal) || Decimal.Truncate((decimal)value)!=(decimal)value)
            throw new IOException("Invalid state integer: "+name);
        return Decimal.ToInt64((decimal)value);
    }
    static void Validate(PersistentState state) {
        if(state==null || state.Schema!=1 || state.Generations==null || state.Generations.Count>512 || state.LastRestart<0 || state.LastRestart>DateTime.MaxValue.Ticks) throw new IOException("Invalid state schema.");
        HashSet<string> keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var g in state.Generations) {
            if(g==null || String.IsNullOrEmpty(g.Key) || g.Cohort==null || !keys.Add(g.Key) || g.Attempts<0 || g.Attempts>3 || g.LastAttempt<0 || g.LastAttempt>DateTime.MaxValue.Ticks || g.VerifyAfter<0 || g.VerifyAfter>DateTime.MaxValue.Ticks) throw new IOException("Invalid generation state.");
        }
    }
    internal GenerationState Find(string key) { return Value.Generations.Find(g=>String.Equals(g.Key,key,StringComparison.OrdinalIgnoreCase)); }
    internal const int MaximumBytes=1024*1024;
    // At capacity, history for generations that can no longer recur is retired before refusing.
    internal bool Add(GenerationState state,Func<GenerationState,bool> obsolete=null) {
        if(Value.Generations.Count>=512 && obsolete!=null) Value.Generations.RemoveAll(g=>obsolete(g));
        if(Value.Generations.Count>=512) { Writable=false;Error="Generation history is full; automatic work is disabled. Preserve state for review.";return false; }
        Value.Generations.Add(state); return Save();
    }
    internal bool Save() {
        if(!Writable) return false;
        string temporary=Path.Combine(directory,"state."+Guid.NewGuid().ToString("N")+".tmp");
        try {
            Validate(Value); SafePath.Local(directory); Directory.CreateDirectory(directory);
            byte[] bytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer() { MaxJsonLength=Int32.MaxValue }.Serialize(Value));
            // Never persist a file the reader would refuse; the previous state stays authoritative.
            if(bytes.Length>MaximumBytes) throw new IOException("State exceeds its supported size.");
            SafePath.WriteNew(temporary,bytes);
            SafePath.Local(path);
            if(File.Exists(path)) File.Replace(temporary,path,null);
            else NativeFiles.MoveNew(temporary,path);
            return true;
        } catch(Exception e) { Writable=false;Error="State cannot be saved; automatic work disabled. "+e.GetType().Name+": "+e.Message;return false; }
    }
}
}
