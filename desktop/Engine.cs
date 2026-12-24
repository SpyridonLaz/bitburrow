using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;
using Forms=System.Windows.Forms;

// Private, line-delimited JSON over the child process pipes. No web server or remote endpoint.
static class Engine {
    public sealed class Entry {
        public string path="", root="", hash="", identity="", category="", reason="", tags="", alias="", target="", group="", year="", placement="";
        public string timeline="";
        public long bytes;
        public bool verified, manual, removed;
        // No preview until the user approves a category: unmarked as Explicit, or on hold when its original went.
        public bool withheld;
        public List<string> collections=new List<string>();
    }
    public sealed class Request {
        public string cmd="", root="", path="", destination="", hash="";
        public string[] sources=new string[0], paths=new string[0], folders=new string[0];
        // exclude: other burrows' roots and sources. drop: folders whose items leave the list.
        public string[] exclude=new string[0], drop=new string[0];
        public Entry[] files=new Entry[0];
        public bool restricted=false,enable=false;
        public string check=""; // how thoroughly a scan checks videos: quick, balanced (also when empty) or thorough
        public bool quick=false; // scan: take over files that look unchanged without reading them
        public bool retry=false; // probe: also try the files the last scan couldn't open
    }
    static readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};
    static readonly CancellationTokenSource stop=new CancellationTokenSource();
    static readonly ScanControl control=new ScanControl();
    static readonly StringComparer cmp=StringComparer.OrdinalIgnoreCase;
    static readonly object gate=new object();
    static string root;
    static Catalog db;
    static int sequence,skips,errors;
    static bool opened; // the catalog is open: system messages may quote private paths from here on
    static readonly List<string> missing=new List<string>(); // sources that can't be found right now
    static ScanControl.ActiveFile active;
    static DateTime last;
    static void Send(object message){ Console.WriteLine(json.Serialize(message)); }
    static void Progress(int index,int total,string file,bool canSkip=false){
        if(index>0 && index<total && (DateTime.UtcNow-last).TotalMilliseconds<85)return;
        last=DateTime.UtcNow;
        lock(gate){
            active=canSkip?control.Current:null;
            Send(new{kind="progress",index,total,file,seq=++sequence,skip=active!=null});
        }
    }
    static void Commands(){
        try{
            string s;
            while((s=Console.ReadLine())!=null){
                if(s=="cancel"){stop.Cancel();return;}
                if(s=="pause")control.Pause(true);
                if(s=="resume")control.Pause(false);
                if(s.StartsWith("skip "))lock(gate){if(s=="skip "+sequence)control.Skip(active);}
            }
        }catch(IOException){}
    }
    // Launcher updates replace the entire install directory, including its subfolders.
    static string OutsideInstall(string path){
        string install=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\');
        string full=Path.GetFullPath(path).TrimEnd('\\');
        if(cmp.Equals(full,install)||full.StartsWith(install+"\\",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a location outside the BitBurrow installation folder.");
        return path;
    }
    static bool Connected(string path){ return !String.IsNullOrWhiteSpace(path)&&Directory.Exists(path); }
    // A source on an unplugged drive goes to `missing`, so the others still work. Without a list
    // (cleanup, which must see every source) it is an error.
    static string[] Roots(Request r,List<string> missing=null){
        var found=new List<string>();
        foreach(var raw in r.sources.Length==0?new[]{root}:r.sources){
            if(Connected(raw))found.Add(Backup.Root(raw));
            else if(missing!=null)missing.Add(raw);
            else throw new IOException("A source folder can't be found. Connect its drive, or remove the source, then try again.");
        }
        var paths=found.Distinct(cmp).OrderBy(s=>s.Length).ToArray();
        return paths.Where(x=>!paths.Any(p=>p.Length<x.Length&&x.StartsWith(p,StringComparison.OrdinalIgnoreCase))).ToArray();
    }
    static string Slash(string path){ return Path.GetFullPath(path).TrimEnd('\\')+"\\"; }
    // The folder itself or anything below it, case-insensitive, never a sibling with the same prefix.
    static bool Under(string path,string folder){
        string f=folder.TrimEnd('\\');
        return cmp.Equals(path.TrimEnd('\\'),f)||path.StartsWith(f+"\\",StringComparison.OrdinalIgnoreCase);
    }
    // Folders inside this burrow's sources that belong to another burrow (its root or one of its
    // sources). A folder that is one of our own sources, or contains one, stays ours.
    static string[] Skips(Request r,string[] roots){
        var result=new List<string>();
        foreach(var raw in r.exclude){
            string dir;
            try{dir=Slash(raw);}catch(Exception){continue;}
            if(roots.Any(p=>Under(p,dir)))continue;
            if(roots.Any(p=>Under(dir,p)))result.Add(dir);
        }
        return result.Distinct(cmp).ToArray();
    }
    static void Tables(Catalog c){
        c.Query("CREATE TABLE IF NOT EXISTS desktop_files(path TEXT PRIMARY KEY COLLATE NOCASE,payload TEXT NOT NULL)");
        c.Query("CREATE TABLE IF NOT EXISTS desktop_folders(name TEXT PRIMARY KEY COLLATE NOCASE)");
        c.Query("CREATE TABLE IF NOT EXISTS desktop_private(hash TEXT PRIMARY KEY)");
        c.Query("CREATE TABLE IF NOT EXISTS desktop_decisions(identity TEXT,hash TEXT,payload TEXT NOT NULL,PRIMARY KEY(identity,hash))");
        c.Query("CREATE TABLE IF NOT EXISTS desktop_rejected(path TEXT PRIMARY KEY COLLATE NOCASE)");
        c.Query("CREATE TABLE IF NOT EXISTS desktop_skipped(path TEXT PRIMARY KEY COLLATE NOCASE)"); // those of them the user left out
        // What the models said about a video, by its bytes: scores only, no names.
        c.Query("CREATE TABLE IF NOT EXISTS desktop_checked(hash TEXT PRIMARY KEY,rules INTEGER,level INTEGER,adult TEXT,motorcycle TEXT,people INTEGER)");
        c.Query("CREATE TABLE IF NOT EXISTS desktop_cleanup(path TEXT,hash TEXT,target TEXT,utc TEXT,result TEXT)");
        // Up to 0.6.0 a deleted original that was unmarked as Explicit had no hold on record, only this reason.
        if(c.Query("SELECT name FROM sqlite_master WHERE name='desktop_holds'").Count==0)c.Transaction(()=>{
            foreach(var table in new[]{"desktop_files","desktop_decisions"})
                c.Query("UPDATE "+table+@" SET payload=replace(payload,'""removed"":true','""removed"":true,""withheld"":true')
                    WHERE instr(payload,'""removed"":true')>0 AND instr(payload,'""reason"":""Manual""')>0
                    AND instr(payload,'""withheld"":')=0 AND instr(payload,'""category"":""Explicit""')=0");
            c.Query("CREATE TABLE IF NOT EXISTS desktop_holds(done INTEGER)"); // marks the step above as done
        });
    }
    static Entry Find(string path){
        var row=db.Query("SELECT payload FROM desktop_files WHERE path=?",path).FirstOrDefault();
        if(row==null)throw new IOException("File is no longer indexed. Scan again.");
        return json.Deserialize<Entry>(row[0]);
    }
    static void Store(Entry f){
        db.Query("INSERT OR REPLACE INTO desktop_files(path,payload) VALUES(?,?)",f.path,json.Serialize(f));
        if(f.category=="Explicit")db.Query("INSERT OR IGNORE INTO desktop_private VALUES(?)",f.hash);
        if(f.manual||f.withheld||f.alias!=""||f.collections.Count!=0||f.tags!=""||f.placement!=""||f.timeline!="")
            db.Query("INSERT OR REPLACE INTO desktop_decisions(identity,hash,payload) VALUES(?,?,?)",f.identity,f.hash,json.Serialize(f));
    }
    static void SendLibrary(){
        foreach(var row in db.Query("SELECT payload FROM desktop_files ORDER BY path COLLATE NOCASE"))
            Console.WriteLine("{\"kind\":\"entry\",\"data\":"+row[0]+"}");
        foreach(var row in db.Query("SELECT name FROM desktop_folders ORDER BY name"))Send(new{kind="folder",name=row[0]});
    }
    static string Group(string file,string source){
        string result="";
        for(var dir=new FileInfo(file).Directory;dir!=null && dir.FullName.TrimEnd('\\').Length>=source.TrimEnd('\\').Length;dir=dir.Parent){
            if(File.Exists(Path.Combine(dir.FullName,".burrowstandalone")))result=dir.FullName;
        }
        return result;
    }
    static void CheckSource(Entry f){
        Backup.Root(Path.GetDirectoryName(f.path));
        for(var d=new FileInfo(f.path).Directory;d!=null&&d.FullName.TrimEnd('\\').Length>=f.root.TrimEnd('\\').Length;d=d.Parent)
            if(File.Exists(Path.Combine(d.FullName,".burrowignore")))throw new IOException("Ignored folder. Rescan.");
        if(!cmp.Equals(Group(f.path,f.root),f.group))throw new IOException("Folder rules changed. Rescan.");
    }
    static Registered RegisteredFile(Entry f){
        return new Registered{Location=f.path,Hash=f.hash,Identity=f.identity,Bytes=f.bytes,Protection=""};
    }
    static void Isolate(Entry f){
        f.category="Explicit";f.reason="Explicit";f.tags="";f.alias="";f.placement="";f.timeline="";f.collections.Clear();f.withheld=false;
        // A removed original survives only as its copy, so its copy link must never be dropped.
        if(f.removed)return;
        if(f.target!=""&&!InExplicit(f.target)){
            f.verified=false;f.target="";
        }
    }
    // A protected member isolates its whole standalone group and all byte-identical copies.
    static void IsolateMatches(IEnumerable<Entry> entries){
        var hashes=new HashSet<string>(db.Query("SELECT hash FROM desktop_private").Select(row=>row[0]));
        var groups=new HashSet<string>(cmp);
        foreach(var f in entries)if(f.category=="Explicit")hashes.Add(f.hash);
        bool more;
        do {
            more=false;
            foreach(var f in entries){
                if(!hashes.Contains(f.hash)&&!groups.Contains(f.group))continue;
                if(f.group!="")more|=groups.Add(f.group);
                more|=hashes.Add(f.hash);
                Isolate(f);
            }
        }while(more);
    }
    // True only when Windows says no file is at this path (a folder may have taken the name).
    // A locked or unreadable file is not gone.
    static bool Gone(string path){
        try{return (File.GetAttributes(path)&FileAttributes.Directory)!=0;}
        catch(FileNotFoundException){return true;}
        catch(DirectoryNotFoundException){return true;}
        catch(Exception){return false;}
    }
    // The same file under a new name or folder (same Windows file ID and bytes) takes over the verified
    // copy and decisions of its old path, so a rename is neither a duplicate nor a deleted original.
    // Whether the copy is there with the right bytes; null when it can't be read right now (locked, no access).
    // That must not stop a scan, and says nothing about the copy.
    static bool? State(string path,string hash){
        try{
            // File.Exists (in Matches) also says no when access is refused; this throws then.
            if(!Gone(path))File.GetAttributes(path);
            return Recovery.Matches(path,hash,stop.Token);
        }
        catch(IOException){return null;}
        catch(UnauthorizedAccessException){return null;}
    }
    static bool Intact(string path,string hash){ return State(path,hash)==true; }
    // One original's claim on one copy. Identical files can share a copy, and a backup can reuse the name of
    // a missing one, so only all three together say whose it is.
    static string CopyKey(string path,string target,string hash){ return path+"|"+target+"|"+hash; }
    static string CopyKey(Entry f){ return CopyKey(Original(f),f.target,f.hash); }
    // The same file wherever it is now: its number on the disk and its bytes. Not the creation time that identity
    // ends with: Windows hands that of a name's last owner to the next file taking the name within 15 seconds.
    static string Number(string identity){ return identity.Substring(0,Math.Max(0,identity.LastIndexOf('-'))); }
    static string Number(Entry f){ return Number(f.identity); }
    static string FileKey(Entry f){ return Number(f)+"|"+f.hash; }
    // A file found under a new path. Its backup records (items rows) follow it there, so the next scan finds the
    // copy and a later file at the old path can't claim it. Collected during the scan and written together with
    // the list: a scan that stops halfway must not leave one without the other.
    sealed class Move {
        public Entry live;
        public string was, hash, target="", route, tags; // target: the copy the live entry took over, if any
        public bool vacated; // the file was the last one listed at `was`, so older versions there are its own too
    }
    static readonly List<Move> moves=new List<Move>();
    static void WriteMoves(IEnumerable<Entry> all){
        if(moves.Count==0)return;
        var claims=new HashSet<string>(all.Where(f=>f.target!="").Select(CopyKey),cmp);
        var used=new HashSet<string>(all.Select(Original),cmp);
        var away=moves.Where(m=>!cmp.Equals(m.was,m.live.path)).ToList();
        spellings=null; // the scan may have moved rows to another spelling since these were read
        foreach(var m in away)OneCase(m.was);
        // Through a placeholder first, as names can be passed on (b to c, then a to b). A row another entry relies
        // on stays. Each file's current version goes before the older ones.
        foreach(bool older in new[]{false,true})
            for(int n=0;n<away.Count;n++){
                var m=away[n];
                if(older&&!m.vacated&&used.Contains(m.was))continue;
                string source=DriveSetup.Encode(root,m.was);
                foreach(var row in db.Query("SELECT hash,target FROM items WHERE source=? AND target<>''",source))
                    if((older||row[0]==m.hash)&&!claims.Contains(CopyKey(m.was,row[1],row[0])))
                        db.Query("UPDATE items SET source=? WHERE source=? AND hash=?","moving|"+n,source,row[0]);
            }
        for(int n=0;n<away.Count;n++){
            db.Query("UPDATE OR IGNORE items SET source=? WHERE source=?",DriveSetup.Encode(root,away[n].live.path),"moving|"+n);
            db.Query("DELETE FROM items WHERE source=?","moving|"+n); // the new path already has these bytes on record
        }
        foreach(var m in moves.Where(x=>x.target!=""))
            db.Query("INSERT OR REPLACE INTO items(source,hash,target,tags,category) VALUES(?,?,?,?,?)",
                DriveSetup.Encode(root,m.live.path),m.hash,m.target,m.tags,m.route);
    }
    static bool InExplicit(string target){ return target.StartsWith(DriveSetup.Output+@"\Explicit\",StringComparison.OrdinalIgnoreCase); }
    static bool TakeOver(Entry live,Entry old,bool vacated=false){
        if(live.group!=""||old.group!=""||(live.category=="Explicit")!=(old.category=="Explicit"))return false;
        bool duplicate=live.category=="Review"&&live.reason=="Exact duplicate"&&!live.manual;
        if(live.category=="Review"&&!duplicate)return false;
        // A copy outside the Explicit folder never counts for an Explicit file, so the old entry has to keep it.
        if(live.category=="Explicit"&&!InExplicit(old.target))return false;
        // An edited file may already have found the copy through its saved decision.
        if(!live.verified&&!Intact(Backup.Resolve(root,old.target),live.hash))return false;
        if(duplicate){live.category=old.category;live.reason=old.reason;live.manual=old.manual;}
        live.withheld|=old.withheld;
        if(live.alias=="")live.alias=old.alias;
        if(live.tags=="")live.tags=old.tags;
        if(live.placement=="")live.placement=old.placement;
        if(live.timeline=="")live.timeline=old.timeline;
        if(live.collections.Count==0)live.collections=old.collections;
        if(!live.verified){live.target=old.target;live.verified=true;}
        moves.Add(new Move{live=live,was=Original(old),hash=live.hash,target=live.target,route=live.category,tags=live.tags,vacated=vacated});
        return true;
    }
    // Whether the user keeps this file out of scans: an ignored folder, another burrow, or its sources.
    static bool Ignored(Entry f,string[] others){
        if(others.Any(p=>Under(f.path,p)))return true;
        int top=f.root.TrimEnd('\\').Length;
        for(var d=new FileInfo(f.path).Directory;d!=null&&d.FullName.TrimEnd('\\').Length>=top;d=d.Parent){
            if(File.Exists(Path.Combine(d.FullName,".burrowignore")))return true;
            if(d.FullName.TrimEnd('\\').Length>top&&Directory.Exists(Path.Combine(d.FullName,".bitburrow")))return true;
        }
        return false;
    }
    // Points a gone original at its newest copy on the drive. Its entry has none when it was on hold, or
    // had changed since the last backup; then the entry goes back to the version that was backed up.
    // Copies in `listed` already belong to an entry: an earlier file had this path, not this one.
    static bool LastCopy(Entry f,HashSet<string> listed){
        OneCase(f.path);
        var rows=db.Query("SELECT hash,target,route FROM routed WHERE source=? AND target<>'' ORDER BY hash=? DESC,(SELECT max(rowid) FROM items i WHERE i.source=routed.source AND i.hash=routed.hash) DESC",DriveSetup.Encode(root,f.path),f.hash)
            .Where(x=>!listed.Contains(CopyKey(f.path,x[1],x[0]))).ToList();
        // An intact older version beats a damaged newer one, but not one that is only unreadable for now.
        var row=rows.FirstOrDefault(x=>State(Backup.Resolve(root,x[1]),x[0])!=false)
            ??rows.FirstOrDefault(x=>!Gone(Backup.Resolve(root,x[1])))??rows.FirstOrDefault();
        if(row==null)return false;
        if(row[0]!=f.hash){
            f.hash=row[0];f.identity="";
            try{f.bytes=new FileInfo(Backup.Resolve(root,row[1])).Length;}
            catch(IOException){}catch(UnauthorizedAccessException){} // only the size shown
            // The older version may have been on hold when the file was changed.
            f.withheld|=db.Query("SELECT payload FROM desktop_decisions WHERE hash=?",f.hash).Select(x=>json.Deserialize<Entry>(x[0]))
                .Any(x=>x.withheld||x.category=="Review"||x.category=="Explicit");
        }
        f.target=row[1];f.verified=true;
        if(row[2]=="Explicit"||f.reason.IndexOf("explicit",StringComparison.OrdinalIgnoreCase)>=0)f.category="Explicit";
        else if(f.category=="Review"){
            // Nothing is left to review, as in Edit. Not a decision of the user's, should the file come back.
            f.category=new[]{"Images","Motorcycles","Videos","Documents","Software","Generic"}.Contains(row[2])?row[2]:Scanner.Category(f.path);
            f.reason=f.category;f.manual=false;f.withheld=true;
        }
        return true;
    }
    // Windows ignores case in names, the items table doesn't: after a rename from n.txt to N.txt (or of a
    // folder above it) the recorded copies move to the new spelling. Compared here, as SQLite folds only ASCII.
    static ILookup<string,string> spellings;
    static void OneCase(string path){
        if(spellings==null)spellings=db.Query("SELECT DISTINCT source FROM items").Select(x=>x[0]).ToLookup(x=>x,cmp);
        string key=DriveSetup.Encode(root,path);
        foreach(var old in spellings[key])
            if(old!=key)db.Query("UPDATE OR IGNORE items SET source=? WHERE source=?",key,old);
    }
    // The current list by path. SQLite keeps ä.txt and Ä.txt apart, Windows doesn't: should both be listed,
    // the one that isn't the file on disk gives up the name, so a scan can always go on.
    static Dictionary<string,Entry> Previous(){
        var result=new Dictionary<string,Entry>(cmp);
        foreach(var row in db.Query("SELECT payload FROM desktop_files")){
            var f=json.Deserialize<Entry>(row[0]);
            Entry other;
            if(result.TryGetValue(f.path,out other)){
                bool first=!other.removed;
                if(other.removed==f.removed){
                    string disk="";
                    try{using(var s=File.OpenRead(f.path))disk=Library.Identity(s);}
                    catch(IOException){}catch(UnauthorizedAccessException){}
                    first=disk!=""&&other.identity==disk||(disk==""||f.identity!=disk)&&(other.verified||!f.verified);
                }
                var loser=first?f:other;
                result[f.path]=first?other:f;
                if(!loser.verified||loser.target=="")continue;
                loser.removed=true;loser.path=Retired(loser.path,result);
                f=loser;
            }
            result[f.path]=f;
        }
        return result;
    }
    // The user's latest decisions on this file, under any name it had. By its number, not its identity: a file
    // renamed to a name just freed gets that name's creation time, and must not lose its hold over that.
    static Entry Decision(Entry f){
        string number=Number(f);
        if(number=="")return null;
        // A range, so the primary key serves it: '.' is the character after '-'.
        var row=db.Query("SELECT payload FROM desktop_decisions WHERE identity>? AND identity<? AND hash=? ORDER BY rowid DESC LIMIT 1",number+"-",number+".",f.hash).FirstOrDefault();
        return row==null?null:json.Deserialize<Entry>(row[0]);
    }
    // How many frames of a video are checked. A quicker scan can miss what an earlier one saw; those files stay
    // Explicit all the same, by their bytes (desktop_private, IsolateMatches).
    static int Level(Request r){ return r.check=="quick"?FrameSearch.Quick:r.check=="thorough"?FrameSearch.Thorough:FrameSearch.Balanced; }
    // An earlier check of the same bytes, if it was at least as thorough and by the same rules.
    static Scanner.Observation Checked(string hash,int level){
        var row=db.Query("SELECT adult,motorcycle,people FROM desktop_checked WHERE hash=? AND rules=CAST(? AS INTEGER) AND level>=CAST(? AS INTEGER)",
            hash,FrameSearch.Rules.ToString(),level.ToString()).FirstOrDefault();
        double adult,motorcycle;int people;
        var plain=System.Globalization.CultureInfo.InvariantCulture;var any=System.Globalization.NumberStyles.Float;
        if(row==null||!Double.TryParse(row[0],any,plain,out adult)||!Double.TryParse(row[1],any,plain,out motorcycle)||!Int32.TryParse(row[2],out people))return null;
        return new Scanner.Observation{Adult=adult,Motorcycle=motorcycle,Group=(people&1)!=0,Selfie=(people&2)!=0};
    }
    static void Remember(string hash,int level,Scanner.Observation o){
        var plain=System.Globalization.CultureInfo.InvariantCulture;
        db.Query("INSERT OR REPLACE INTO desktop_checked VALUES(?,?,?,?,?,?)",hash,FrameSearch.Rules.ToString(),level.ToString(),
            o.Adult.ToString("R",plain),o.Motorcycle.ToString("R",plain),((o.Group?1:0)|(o.Selfie?2:0)).ToString());
    }
    // What the last scan saw of each file: identity, size, modified time and hash, by encoded path.
    static Dictionary<string,string[]> Seen(Catalog c){
        var seen=new Dictionary<string,string[]>(cmp);
        foreach(var row in c.Query("SELECT location,identity,bytes,modified,hash FROM registry WHERE location IS NOT NULL"))seen[row[0]]=row;
        return seen;
    }
    static bool SameStamp(FileInfo file,string[] row){
        return file.Length.ToString()==row[2]&&file.LastWriteTimeUtc.ToString("o")==row[3];
    }
    // For a quick scan: the files whose entry still holds, with their hashes. Judged by size, modified time and
    // identity, so an edit that keeps all three goes unnoticed until a full scan. Files that are probably still
    // being written are left as they were, without a hash; the minute check brings them up once they rest.
    static Dictionary<string,string> Unchanged(List<string> files,string source,Dictionary<string,Entry> previous,Dictionary<string,string[]> seen){
        var kept=new Dictionary<string,string>(cmp);
        var copies=new List<Entry>();
        var groups=new Dictionary<string,string>(cmp);
        foreach(var path in files){
            stop.Token.ThrowIfCancellationRequested();
            Entry f;string[] row;
            // A deleted original that came back takes its old entry over in this same scan, or loses its decisions.
            if(previous.TryGetValue(path,out f)&&f.removed)continue;
            try{
                var file=new FileInfo(path);
                if(Fresh(file.LastWriteTimeUtc)&&!(previous.TryGetValue(path,out f)&&seen.TryGetValue(DriveSetup.Encode(root,path),out row)&&SameStamp(file,row))
                    ||!previous.ContainsKey(path)&&Fresh(file.CreationTimeUtc)){kept[path]="";continue;}
            }catch(IOException){}catch(UnauthorizedAccessException){}
            if(!previous.TryGetValue(path,out f)||f.removed||f.path!=path||!cmp.Equals(f.root,source))continue;
            if(!seen.TryGetValue(DriveSetup.Encode(root,path),out row)||row[4]!=f.hash||row[1]!=f.identity)continue;
            try{if(!SameStamp(new FileInfo(path),row)||Library.Identity(path)!=f.identity)continue;}
            catch(IOException){continue;}catch(UnauthorizedAccessException){continue;}
            string dir=Path.GetDirectoryName(path),group;
            if(!groups.TryGetValue(dir,out group))groups[dir]=group=Group(path,source);
            if(!cmp.Equals(group,f.group))continue;
            if(f.category=="Review"&&f.reason=="Exact duplicate"&&!f.manual)copies.Add(f);
            else kept[path]=f.hash;
        }
        // A duplicate stays one only while the file it repeats is still there.
        var hashes=new HashSet<string>(kept.Values);
        foreach(var f in copies)if(hashes.Contains(f.hash))kept[f.path]=f.hash;
        return kept;
    }
    static void Scan(Request r){
        var previous=Previous();
        var all=new Dictionary<string,Entry>(cmp);
        var roots=Roots(r,missing);
        if(roots.Length==0)throw new IOException("None of the source folders can be found. Connect their drive and scan again.");
        var others=Skips(r,roots);
        var rejected=new HashSet<string>(cmp);
        var skipped=new HashSet<string>(cmp);
        var excluded=new HashSet<string>(cmp); // left out by the user for good, unlike a file skipped this time
        var seen=r.quick?Seen(db):null;
        using(var scanner=new Scanner(stop.Token,5)){
            int level=Level(r);
            scanner.Level=level;
            scanner.Known=f=>Checked(f.Hash,level);
            scanner.Checked=(f,o)=>Remember(f.Hash,level,o);
            scanner.Controls=control;
            foreach(string source in roots){
                int pos=0,count=0;
                using(var engine=new Backup(source,root,stop.Token,f=>{
                    if(Group(f.Source,source)=="")scanner.Inspect(f);
                    else f.Route="Standalone";
                },item=>{
                    if(item.Status=="Error"){errors++;rejected.Add(item.Source);return;}
                    if(item.Status=="Skipped"){skips++;if(item.Excluded)excluded.Add(item.Source);rejected.Add(item.Source);skipped.Add(item.Source);return;}
                    if(String.IsNullOrEmpty(item.Hash)){errors++;rejected.Add(item.Source);return;}
                    string category=item.Route=="Files"?Scanner.Category(item.Source):item.Route;
                    bool hidden=category=="Explicit"||item.Reason.IndexOf("explicit",StringComparison.OrdinalIgnoreCase)>=0;
                    var record=db.Query("SELECT identity,modified FROM registry WHERE location=?",DriveSetup.Encode(root,item.Source)).FirstOrDefault();
                    if(record==null){errors++;rejected.Add(item.Source);return;}
                    var f=new Entry{path=item.Source,root=source,hash=item.Hash,identity=record[0],bytes=item.Bytes,
                        year=record[1].Substring(0,4),group=Group(item.Source,source),tags=item.Tags??"",reason=item.Reason??"",
                        category=hidden?"Explicit":item.Status=="Review"?"Review":category,
                        verified=item.Status=="Verified",target=item.Status=="Verified"?item.Target.Substring(root.Length):""};
                    Entry prior;
                    if(!previous.TryGetValue(f.path,out prior)||prior.hash!=f.hash||prior.identity!=f.identity)prior=Decision(f);
                    if(prior!=null){
                        f.withheld=prior.withheld;f.alias=prior.alias;f.placement=prior.placement;f.timeline=prior.timeline;f.collections=prior.collections;f.tags=prior.tags;
                        if(prior.manual&&(!hidden||prior.category=="Review")){f.category=prior.category;f.reason=prior.reason;f.manual=true;}
                        if(prior.target!=""&&f.target==""){
                            var target=Backup.Resolve(root,prior.target);
                            if(Intact(target,f.hash)){f.target=prior.target;f.verified=true;}
                        }
                    }
                    // The same bytes rewritten at the same place (a sync tool, a copy put back by hand) stay on hold.
                    Entry same;
                    if(f.category!="Explicit"&&previous.TryGetValue(f.path,out same)&&same.hash==f.hash){
                        if(same.withheld)f.withheld=true;
                        if(prior==null&&same.category=="Review"&&same.manual){f.category="Review";f.reason=same.reason;f.manual=true;}
                    }
                    // What the user kept private or on hold stays so when its contents change: an automatic scan and
                    // the notification's Back up must not release it. Another file under that name waits in Review.
                    if((prior==null||!prior.manual)&&f.category!="Explicit"&&f.group==""&&previous.TryGetValue(f.path,out same)&&!same.removed&&same.group==""&&same.hash!=f.hash){
                        if(same.category=="Explicit"&&Number(same)!=""&&Number(same)==Number(f))f.category="Explicit";
                        else if(same.category=="Explicit"||same.withheld||same.category=="Review"&&same.manual){
                            f.category="Review";f.reason=same.category=="Review"?same.reason:"Manual";f.manual=true;
                        }
                    }
                    if(f.category=="Review"){f.verified=false;f.target="";}
                    if(f.category=="Explicit")Isolate(f);
                    if(f.reason.StartsWith("Exact duplicate"))f.reason="Exact duplicate";
                    all[f.path]=f;
                },path=>{})){
                    engine.ScanOnly=true;engine.UseFolderMarkers=true;engine.Controls=control;
                    if(r.quick){
                        engine.Unchanged=files=>Unchanged(files,source,previous,seen);
                        engine.Kept=path=>{Entry same;if(previous.TryGetValue(path,out same))all[path]=same;};
                    }
                    engine.Skip.UnionWith(others);
                    engine.FileStarted=path=>{
                        OneCase(path);
                        Entry prior;
                        var name=previous.TryGetValue(path,out prior)&&prior.category!="Explicit"&&prior.group==""?Path.GetFileName(path):"Checking file…";
                        Progress(pos,count,name,true);
                    };
                    engine.VideoChanged=cts=>scanner.token=cts==null?stop.Token:cts.Token;
                    engine.Progress=(done,total)=>{pos=done;count=total;if(total<0)Progress(0,0,"Reading folders…");};
                    engine.Run();
                }
            }
        }
        var vanished=new List<Entry>();
        // Items outside every source stay listed (with their decisions) unless the user dropped
        // their folder; dropped items' decisions stay in desktop_decisions for a later re-add.
        foreach(var f in previous.Values)
            if(!roots.Any(p=>Under(f.path,p))&&!r.drop.Any(d=>Under(f.path,d)))all[f.path]=f;
            // An original deleted by source cleanup stays listed through its verified copy. When a new
            // file now sits at its path (cameras reuse IMG_0001.JPG), it moves to a free listing name.
            // Kept even when its folder is dropped: the original is gone, so a re-add could never bring it back.
            else if(f.removed){
                Entry live;
                // The original came back with the same bytes (restored from its copy): the live entry replaces it.
                // Only once it holds the copy too, or the last link to that copy would go with the old entry.
                if(all.TryGetValue(f.path,out live)&&!live.removed&&live.hash==f.hash&&
                    (live.verified&&(f.category!="Explicit"||InExplicit(live.target))||TakeOver(live,f))){
                    live.withheld|=f.withheld;
                    // It has a new identity, so it found no decisions of its own: it takes the old entry's.
                    if(!live.manual&&live.alias==""&&live.collections.Count==0&&live.placement==""&&live.timeline==""){
                        live.alias=f.alias;live.collections=f.collections;live.placement=f.placement;live.timeline=f.timeline;
                        if(live.tags=="")live.tags=f.tags;
                        if(f.manual&&live.category!="Explicit"&&live.group==""){live.category=f.category;live.reason=f.reason;live.manual=true;}
                    }
                    continue;
                }
                if(all.ContainsKey(f.path)||File.Exists(f.path)||Directory.Exists(f.path))f.path=Retired(f.path,all);
                all[f.path]=f;
            }
            else if(!all.ContainsKey(f.path)&&!r.drop.Any(d=>Under(f.path,d))){
                if(Gone(f.path))vanished.Add(f);
                // Still there, but this scan couldn't read it (locked, no access) or was told to skip it: unchanged.
                else if(!excluded.Contains(f.path)&&!Ignored(f,others))all[f.path]=f;
            }
        // A drive unplugged during the scan makes every file on it look deleted. Its items stay as they were.
        // Checked after Gone(), so a source that is still here now was here for those answers.
        var lost=roots.Where(p=>!Connected(p)).ToArray();
        missing.AddRange(lost);
        foreach(var f in previous.Values)
            if(!all.ContainsKey(f.path)&&!r.drop.Any(d=>Under(f.path,d))&&lost.Any(p=>Under(f.path,p)))all[f.path]=f;
        // A backed-up file whose original is gone stays listed through its copy, so it can be restored.
        var present=all.Values.Where(f=>!f.removed&&f.identity!="").ToLookup(FileKey);
        var listed=new HashSet<string>(all.Values.Where(f=>f.verified&&f.target!="").Select(CopyKey),cmp);
        // Entries that have their copy go first, so the others can't claim it.
        foreach(var f in vanished.OrderBy(f=>f.verified&&f.target!=""?0:1)){
            if(all.ContainsKey(f.path))continue;
            var moved=present[FileKey(f)].ToList();
            bool copy=f.verified&&f.target!="";
            if(copy&&moved.Any(x=>TakeOver(x,f,true))){listed.Add(CopyKey(f));continue;}
            if(!copy&&moved.Count>0){
                // Moved while on hold or changed: the earlier copies now belong to its new path.
                moves.Add(new Move{live=moved[0],was=f.path,hash=f.hash,vacated=true});
                continue;
            }
            // Kept whatever state the copy is in now: it may be back, or readable, later. Restoring checks it.
            if(!copy&&!LastCopy(f,listed))continue;
            f.removed=true;listed.Add(CopyKey(f));
            if(Directory.Exists(f.path))f.path=Retired(f.path,all);
            all[f.path]=f;
        }
        // Moved, with another file at its old name by now (b renamed to c, then a to b).
        HashSet<string> unread=null; // numbers of the files this scan couldn't take
        foreach(var f in previous.Values){
            Entry now;
            if(f.removed||f.identity==""||f.group!=""||!all.TryGetValue(f.path,out now)||now==f||now.removed||Number(now)==Number(f))continue;
            var moved=present[FileKey(f)].Where(x=>x.group=="").ToList();
            bool copy=f.verified&&f.target!="";
            if(moved.Count>0){
                if(!copy||!moved.Any(x=>TakeOver(x,f,true)))moves.Add(new Move{live=moved[0],was=f.path,hash=f.hash,vacated=true});
                continue;
            }
            if(!copy)continue;
            // Its new name can't be read right now (locked, no access). Listed as a deleted original meanwhile,
            // or nothing would lead to its copy; the scan that can read the file hands the copy over, below.
            if(unread==null)unread=new HashSet<string>(rejected.Where(p=>!excluded.Contains(p)).Select(p=>Number(Library.Identity(p))).Where(n=>n!=""));
            if(!unread.Contains(Number(f)))continue;
            f.removed=true;f.path=Retired(f.path,all);listed.Add(CopyKey(f));
            all[f.path]=f;
        }
        // An original listed as gone can turn up elsewhere later, after a trip outside the sources.
        foreach(var f in all.Values.Where(x=>x.removed&&x.identity!="").ToList())
            if(present[FileKey(f)].Any(x=>TakeOver(x,f)))all.Remove(f.path);
        IsolateMatches(all.Values);
        foreach(var group in all.Values.Where(f=>f.group!="").GroupBy(f=>f.group,cmp)){
            if(group.Any(f=>f.category=="Explicit"))foreach(var f in group)Isolate(f);
            else foreach(var f in group){f.category="Standalone";f.collections.Clear();f.alias="";f.placement="";}
        }
        db.Transaction(()=>{
            // Files this scan couldn't take, so the minute check doesn't report them as new each time.
            db.Query("DELETE FROM desktop_rejected");
            foreach(var path in rejected)db.Query("INSERT OR IGNORE INTO desktop_rejected VALUES(?)",path);
            db.Query("DELETE FROM desktop_skipped");
            foreach(var path in skipped)db.Query("INSERT OR IGNORE INTO desktop_skipped VALUES(?)",path);
            db.Query("DELETE FROM desktop_files");
            WriteMoves(all.Values);
            // Deleted originals first: one can share its number and bytes with a file that is still there, and
            // that file's decisions must be the newest on record (see Decision).
            foreach(var f in all.Values.OrderBy(x=>x.removed?0:1)){
                Store(f);
                db.Query("UPDATE registry SET visible=?,category=?,tags=? WHERE location=?",
                    f.category=="Explicit"||f.category=="Review"||f.group!=""?"0":"1",f.category,f.tags,DriveSetup.Encode(root,f.path));
            }
        });
        SendLibrary();
    }
    // Listing name for a deleted original whose path a new file took: "IMG_0001 (deleted original).JPG",
    // then "(deleted original 2)"… Never a name in the catalog or on disk. Only the listing changes:
    // the copy link (target) and the cleanup log keep pointing at the real copy and original path.
    static string Retired(string path,Dictionary<string,Entry> all){
        string dir=Path.GetDirectoryName(path),stem=Path.GetFileNameWithoutExtension(path),ext=Path.GetExtension(path);
        if(stem.EndsWith(")")){
            int at=stem.LastIndexOf(" (deleted original",StringComparison.Ordinal);
            if(at>0)stem=stem.Substring(0,at);
        }
        for(int i=1;;i++){
            string candidate=Path.Combine(dir,stem+(i==1?" (deleted original)":" (deleted original "+i+")")+ext);
            if(!all.ContainsKey(candidate)&&!File.Exists(candidate)&&!Directory.Exists(candidate))return candidate;
        }
    }
    // The real path behind a listing name made by Retired(). A file really called that has a registry row.
    static string Original(Entry f){
        string stem=Path.GetFileNameWithoutExtension(f.path);
        var m=System.Text.RegularExpressions.Regex.Match(stem,@"^(.+) \(deleted original( \d+)?\)$");
        if(!f.removed||!m.Success||db.Query("SELECT id FROM registry WHERE location=?",DriveSetup.Encode(root,f.path)).Count!=0)return f.path;
        return Path.Combine(Path.GetDirectoryName(f.path),m.Groups[1].Value+Path.GetExtension(f.path));
    }
    // A deleted original is back at `path`: its entry becomes that file, with its copy and decisions.
    // `batch` holds the entries being restored, so one that has to give up its listing name is renamed there too.
    static void Returned(Entry f,string path,List<Entry> batch){
        // An Explicit file can't rest on a copy outside the Explicit folder, so the next scan sorts this out.
        if(f.category=="Explicit"&&!InExplicit(f.target))return;
        string identity;
        using(var s=File.OpenRead(path))identity=Library.Identity(s);
        if(identity=="")return;
        // Compared here: SQLite would miss a listed name that differs only in the case of an accented letter.
        bool same=cmp.Equals(path,f.path);
        var names=same?null:db.Query("SELECT path FROM desktop_files").Select(x=>x[0]).GroupBy(x=>x,cmp).ToDictionary(g=>g.Key,g=>(Entry)null,cmp);
        string taken=same?null:names.Keys.FirstOrDefault(x=>cmp.Equals(x,path));
        if(taken!=null){
            var other=batch.FirstOrDefault(x=>x!=f&&cmp.Equals(x.path,path))??Find(taken);
            if(!other.removed&&other.identity==identity&&other.hash==f.hash)return; // the file here is already listed as itself
            // Otherwise the other entry's original is gone too (maybe since the last scan). It keeps its own copy.
            bool keep=other.removed||other.verified&&other.target!="";
            if(!keep){
                var listed=new HashSet<string>(db.Query("SELECT payload FROM desktop_files").Select(x=>json.Deserialize<Entry>(x[0])).Where(x=>x.verified).Select(CopyKey),cmp);
                keep=LastCopy(other,listed);
            }
            db.Transaction(()=>{
                db.Query("DELETE FROM desktop_files WHERE path=?",taken);
                if(!keep)return;
                other.removed=true;
                if(other.category=="Explicit")Isolate(other);
                other.path=Retired(path,names);
                Store(other);
            });
        }
        string was=f.path,original=Original(f);
        f.path=path;f.identity=identity;f.removed=false;
        db.Transaction(()=>{
            db.Query("DELETE FROM desktop_files WHERE path=?",was);
            Store(f);
            // A copy kept under Explicit stays recorded as Explicit, whatever the listing says.
            if(f.category!="Explicit"&&InExplicit(f.target))return;
            db.Query("INSERT OR REPLACE INTO items(source,hash,target,tags,category) VALUES(?,?,?,?,?)",
                DriveSetup.Encode(root,f.path),f.hash,f.target,f.tags,f.category);
            // The record leaves the old name, unless a file listed there relies on it. Removed, not blanked:
            // a record without a target means "excluded by you".
            if(cmp.Equals(original,f.path))return;
            string claim=CopyKey(original,f.target,f.hash);
            if(db.Query("SELECT payload FROM desktop_files").Select(x=>json.Deserialize<Entry>(x[0])).Any(x=>x.target!=""&&cmp.Equals(CopyKey(x),claim)))return;
            OneCase(original);
            db.Query("DELETE FROM items WHERE source=? AND hash=? AND target<>''",DriveSetup.Encode(root,original),f.hash);
        });
    }
    static void Edit(Request r){
        db.Transaction(()=>{
            foreach(var folder in r.folders)db.Query("INSERT OR IGNORE INTO desktop_folders VALUES(?)",Library.Branch(folder));
            var hidden=new HashSet<string>();
            foreach(var edit in r.files){
                var f=Find(edit.path);
                if(f.hash!=edit.hash||f.group!="")throw new IOException("Selection changed or protected.");
                // A deleted original has nothing left to review, and Review would drop the link to its only
                // copy. So for it, Review means: leave Explicit for its usual category, or keep the category it has.
                // Catalog labels only: its copy never moves.
                if(f.removed&&edit.category=="Review"){
                    if(f.category=="Explicit"){edit.category=Scanner.Category(f.path);edit.reason="Manual";f.withheld=edit.withheld=true;}
                    else {edit.category=f.category;edit.reason=f.reason;}
                }
                if(f.category=="Explicit"&&edit.category!="Explicit"&&edit.category!="Review"&&!f.removed)throw new IOException("Review isolated items first.");
                if(f.removed&&f.category=="Explicit"&&edit.category!="Explicit")db.Query("DELETE FROM desktop_private WHERE hash=?",f.hash);
                if(f.category=="Explicit"&&edit.category=="Review")db.Query("DELETE FROM desktop_private WHERE hash=?",f.hash);
                if(f.category!=edit.category||f.reason!=edit.reason)f.manual=true;
                if(edit.alias!=f.alias){
                    var rows=db.Query("SELECT id FROM registry WHERE location=?",DriveSetup.Encode(root,f.path));
                    if(rows.Count==1){
                        var id=rows[0][0];var batch=Guid.NewGuid().ToString("N");
                        foreach(var old in db.Query("SELECT value FROM active_edits WHERE kind='alias' AND subject=?",id))
                            db.Query("INSERT INTO edits(batch,kind,subject,value,enabled) VALUES(?,'alias',?,?,0)",batch,id,old[0]);
                        if(edit.alias!="")db.Query("INSERT INTO edits(batch,kind,subject,value,enabled) VALUES(?,'alias',?,?,1)",batch,id,Library.CheckedAlias(edit.alias));
                    }
                }
                f.alias=edit.alias==""?"":Library.CheckedAlias(edit.alias);
                // Approving is a decision to remember, also when the category stays the same. Undo brings the hold back.
                if(f.withheld&&!edit.withheld)f.manual=true;
                f.withheld=edit.withheld;
                f.category=Library.CheckedAlias(edit.category);f.reason=edit.reason;f.tags=edit.tags;
                f.collections=edit.collections.Select(Library.Branch).Distinct(cmp).ToList();
                f.placement=edit.placement==""?"":Library.Branch(edit.placement);
                f.timeline=edit.timeline==""?"":Library.Branch(edit.timeline);
                if(f.category=="Explicit"){hidden.Add(f.hash);Isolate(f);}
                if(f.category=="Review"){f.verified=false;f.target="";f.collections.Clear();}
                Store(f);
                db.Query("UPDATE registry SET visible=?,category=?,tags=? WHERE location=?",f.category=="Explicit"||f.category=="Review"?"0":"1",f.category,f.tags,DriveSetup.Encode(root,f.path));
            }
            if(hidden.Count>0){
                var all=db.Query("SELECT payload FROM desktop_files").Select(row=>json.Deserialize<Entry>(row[0])).ToList();
                IsolateMatches(all);
                foreach(var f in all.Where(x=>x.category=="Explicit")){
                    Store(f);db.Query("UPDATE registry SET visible=0,category='Explicit',tags='' WHERE location=?",DriveSetup.Encode(root,f.path));
                }
            }
        });
        SendLibrary();
    }
    static void CheckGroup(string folder,IEnumerable<Entry> files){
        var expected=new HashSet<string>(files.Select(x=>x.path),cmp);
        var pending=new Stack<string>();pending.Push(folder);
        while(pending.Count>0){
            stop.Token.ThrowIfCancellationRequested();
            var dir=pending.Pop();
            Backup.Root(dir);
            if(File.Exists(Path.Combine(dir,".burrowignore")))throw new IOException("An ignored subfolder prevents a complete standalone backup.");
            foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
                var name=Path.GetFileName(path);
                if(cmp.Equals(name,".burrowstandalone")||DriveSetup.Reserved(name))continue;
                var attrs=File.GetAttributes(path);
                if((attrs&FileAttributes.ReparsePoint)!=0)throw new IOException("A link prevents a complete standalone backup.");
                if((attrs&FileAttributes.Directory)!=0)pending.Push(path);
                else if(!expected.Remove(path))throw new IOException("Standalone contents changed. Scan again before copying.");
            }
        }
        if(expected.Count!=0)throw new IOException("Incomplete standalone folder. Scan again.");
    }
    sealed class CopyRow { public Entry f; public string folder, inner, relative, target; }
    // Numbered free name, as the legacy backup does: "a.bin", "a (1).bin", "a (2).bin"…
    static string Numbered(string name,int n){
        return n==0?name:Path.GetFileNameWithoutExtension(name)+" ("+n+")"+Path.GetExtension(name);
    }
    // A target is usable when nothing is there, or the same bytes already are (then it is reused).
    static bool Usable(string target,string hash,HashSet<string> taken){
        if(taken.Contains(target)||Directory.Exists(target))return false;
        // A file where one of its folders must go (a group member that became a folder) blocks it too.
        for(var dir=Path.GetDirectoryName(target);!String.IsNullOrEmpty(dir)&&!cmp.Equals(dir.TrimEnd('\\'),root.TrimEnd('\\'));dir=Path.GetDirectoryName(dir))
            if(File.Exists(dir))return false;
        return !File.Exists(target)||Recovery.Matches(target,hash,stop.Token);
    }
    // What a copy or restore run could not do. One bad file never stops the others.
    sealed class Problems {
        readonly List<object> list=new List<object>();
        public int count;
        public string stopped="";
        public void Add(string name,string reason,int files=1){count+=files;if(list.Count<200)list.Add(new{name,reason});}
        public object[] Shown(){ return list.ToArray(); }
    }
    // Problems that would hit every following file too: the run stops there.
    static string Fatal(Exception ex,string to){
        int code=ex.GetBaseException().HResult&0xFFFF;
        if(ex.GetBaseException() is IOException&&(code==0x70||code==0x27))return "The destination drive is full.";
        if(!Directory.Exists(to)||!Directory.Exists(root))return "The drive was disconnected.";
        return null;
    }
    static string CopyProblem(Entry f,Exception ex){
        if(!Directory.Exists(f.root))return "Its source folder can't be found.";
        if(Gone(f.path))return "The original is no longer there.";
        if(f.identity=="")return "It has several hard links, so it can't be checked safely.";
        if(ex.GetBaseException().Message.StartsWith("Identity or contents changed"))return "Changed since the last scan.";
        return Why(ex,Label(f));
    }
    static string GroupLabel(Entry f){ return f.category=="Explicit"?"Protected folder":new DirectoryInfo(f.group).Name+" (standalone folder)"; }
    static void Copy(Request r){
        var to=r.destination==""?root:OutsideInstall(Backup.Root(r.destination));
        bool export=r.destination!="";
        var problems=new Problems();
        var rows=new List<CopyRow>();
        var broken=new Dictionary<string,string>(cmp); // standalone folder → why it can't be copied whole
        foreach(var x in r.files){
            var f=Find(x.path);
            if(f.removed)throw new IOException("Original deleted after backup. Selection changed.");
            if(f.hash!=x.hash||f.category=="Review"||r.restricted!=(f.category=="Explicit"))throw new IOException("Selection changed or is on hold.");
            string branch,inner;
            try{
                CheckSource(f);
                branch=r.restricted?"Explicit":Library.Branch(x.placement);
                inner=Library.CheckedAlias(f.alias==""?Path.GetFileName(f.path):f.alias);
                if(f.group!=""){
                    string tail=Path.GetDirectoryName(f.path.Substring(f.group.TrimEnd('\\').Length).TrimStart('\\'));
                    if(!String.IsNullOrEmpty(tail))inner=Path.Combine(Library.Branch(tail),inner);
                }
            }catch(Exception ex){
                if(f.group=="")problems.Add(Label(f),CopyProblem(f,ex));
                else if(!broken.ContainsKey(f.group))broken[f.group]=CopyProblem(f,ex);
                if(f.group=="")continue;
                branch="";inner="";
            }
            if(!r.restricted&&branch!=""&&Library.Under(branch,"Explicit"))throw new IOException("Reserved private destination.");
            if(f.group!="")branch=Path.Combine(r.restricted?"Explicit":"Standalone",new DirectoryInfo(f.group).Name.Replace(':','-'));
            rows.Add(new CopyRow{f=f,folder=Path.Combine(export?"":DriveSetup.Output,branch),inner=inner});
        }
        // A standalone folder is copied whole or not at all.
        Action<string,string> drop=(group,reason)=>{
            var members=rows.Where(x=>cmp.Equals(x.f.group,group)).ToList();
            problems.Add(GroupLabel(members[0].f),reason,members.Count);
            rows.RemoveAll(x=>cmp.Equals(x.f.group,group));
        };
        if(rows.Any(x=>x.f.group!="")){
            var all=db.Query("SELECT payload FROM desktop_files").Select(x=>json.Deserialize<Entry>(x[0])).Where(x=>x.group!=""&&!x.removed).ToLookup(x=>x.group,cmp);
            foreach(var g in rows.Where(x=>x.f.group!="").GroupBy(x=>x.f.group,cmp).ToList()){
                if(g.Count()!=all[g.Key].Count())throw new IOException("Select the entire standalone folder.");
                string why;
                if(!broken.TryGetValue(g.Key,out why))
                    try{CheckGroup(g.Key,all[g.Key]);}
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex){why=CopyProblem(g.First().f,ex);}
                if(why!=null)drop(g.Key,why);
            }
        }
        // Conflicting content never overwrites a copy: it gets the next numbered name. A standalone
        // folder stays one unit, so the whole folder moves to "Name (1)" instead of single files.
        var taken=new HashSet<string>(cmp);
        // Numbering only renames the file (or the group folder), so a file sitting where a folder above
        // it must go can never be numbered away: refuse instead of trying forever.
        Action<string> clear=folder=>{
            for(var dir=OutsideInstall(Backup.Resolve(to,folder));!String.IsNullOrEmpty(dir)&&!cmp.Equals(dir.TrimEnd('\\'),to.TrimEnd('\\'));dir=Path.GetDirectoryName(dir))
                if(File.Exists(dir))throw new IOException("A file in the backup folder is in the way of "+Path.GetFileName(dir)+". Choose another place.");
        };
        foreach(var row in rows)clear(row.f.group==""?row.folder:Path.GetDirectoryName(row.folder));
        Func<CopyRow,string,string> place=(row,folder)=>{
            row.relative=Path.Combine(folder,row.inner);
            return row.target=OutsideInstall(Backup.Resolve(to,row.relative));
        };
        var copies=new Lazy<List<string[]>>(()=>db.Query("SELECT source,target FROM items WHERE target<>''"));
        var claimed=new Dictionary<string,string>(cmp); // group backup folder → group placed there in this batch
        foreach(var g in rows.Where(x=>x.f.group!="").GroupBy(x=>x.f.group,cmp).ToList())try{
            for(int n=0;;n++){
                stop.Token.ThrowIfCancellationRequested();
                var folder=g.First().folder;
                folder=Path.Combine(Path.GetDirectoryName(folder),Numbered(Path.GetFileName(folder),n));
                if(File.Exists(OutsideInstall(Backup.Resolve(to,folder))))continue;
                string owner;
                if(claimed.TryGetValue(folder,out owner)&&!cmp.Equals(owner,g.Key))continue;
                // Another standalone folder with the same name already owns this backup folder: each one is kept apart.
                // Compared here, not in SQL: SQLite's lower() and substr() mishandle non-ASCII names.
                if(!export&&copies.Value.Any(x=>x[1].StartsWith(folder+"\\",StringComparison.OrdinalIgnoreCase)&&!Under(DriveSetup.Decode(root,x[0]),g.Key)))continue;
                var seen=new HashSet<string>(taken,cmp);
                if(g.All(row=>{var t=place(row,folder);bool ok=Usable(t,row.f.hash,seen);seen.Add(t);return ok;})){
                    foreach(var row in g)taken.Add(row.target);
                    claimed[folder]=g.Key;
                    break;
                }
            }
        }catch(OperationCanceledException){throw;}
         catch(Exception ex){drop(g.Key,CopyProblem(g.First().f,ex));}
        foreach(var row in rows.Where(x=>x.f.group=="").ToList())try{
            string name=row.inner;
            for(int n=0;;n++){
                stop.Token.ThrowIfCancellationRequested();
                row.inner=Numbered(name,n);
                if(Usable(place(row,row.folder),row.f.hash,taken))break;
            }
            taken.Add(row.target);
        }catch(OperationCanceledException){throw;}
         catch(Exception ex){problems.Add(Label(row.f),CopyProblem(row.f,ex));rows.Remove(row);}
        int i=0,copied=0;
        var failed=new HashSet<string>(cmp); // standalone folders with a member that failed
        // Members of the standalone folder being copied: all are checked and held open (so nothing can
        // change or delete them) before the first one is written.
        var held=new Dictionary<string,FileStream>(cmp);
        var opened=new HashSet<string>(cmp);
        try{foreach(var row in rows){
            control.Wait(stop.Token);var f=row.f;
            Progress(i++,rows.Count,r.restricted||f.group!=""?"Protected file":Path.GetFileName(f.path));
            if(f.group!=""&&opened.Add(f.group)){
                var members=rows.Where(x=>cmp.Equals(x.f.group,f.group)).ToList();
                foreach(var m in members)try{
                    control.Wait(stop.Token);
                    held[m.f.path]=Recovery.Open(RegisteredFile(m.f),stop.Token);
                }catch(OperationCanceledException){throw;}
                 catch(Exception ex){
                    failed.Add(f.group);
                    problems.Add(GroupLabel(f),CopyProblem(m.f,ex),members.Count);
                    foreach(var x in members)if(held.ContainsKey(x.f.path)){held[x.f.path].Dispose();held.Remove(x.f.path);}
                    break;
                }
            }
            if(f.group!=""&&failed.Contains(f.group))continue;
            try{
                using(var lease=new FileLease(f.path,stop.Token))
                using(var input=f.group==""?Recovery.Open(RegisteredFile(f),stop.Token):held[f.path]){
                    if(cmp.Equals(f.path,row.target))throw new IOException("Source and destination are the same file.");
                    Backup.Subfolder(to,Path.GetDirectoryName(row.relative));
                    bool created=!File.Exists(row.target);
                    if(created){
                        Recovery.Publish(db,input,row.target,f.hash,stop.Token);
                        KeepDate(row.target,File.GetLastWriteTimeUtc(f.path));
                    }
                    if(!Recovery.Matches(row.target,f.hash,stop.Token))throw new IOException("Conflict or failed verification. Original retained.");
                    if(!export){
                        f.target=row.relative;f.verified=true;
                        db.Record(new Item(f.path){RootPath=f.root,CatalogKey=DriveSetup.Encode(root,f.path),Hash=f.hash,Route=f.category,Tags=f.tags,Bytes=f.bytes,Reason=f.reason},row.relative,created);
                        Store(f);
                    }
                }
                copied++;
            }catch(OperationCanceledException){throw;}
             catch(Exception ex){
                problems.stopped=Fatal(ex,to)??"";
                if(problems.stopped!=""){problems.count+=rows.Skip(i-1).Count(x=>!failed.Contains(x.f.group));break;}
                if(f.group==""){problems.Add(Label(f),CopyProblem(f,ex));continue;}
                failed.Add(f.group);
                problems.Add(GroupLabel(f),CopyProblem(f,ex),rows.Skip(i-1).Count(x=>cmp.Equals(x.f.group,f.group)));
            }
        }}finally{foreach(var x in held.Values)x.Dispose();}
        Send(new{kind="copied",copied,failedCount=problems.count,failed=problems.Shown(),problems.stopped});
        SendLibrary();
    }
    // The date is a courtesy: a drive that refuses it doesn't make the verified copy worse.
    static void KeepDate(string path,DateTime utc){
        try{File.SetLastWriteTimeUtc(path,utc);}
        catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentOutOfRangeException){}
    }
    // Writes verified copies back: to their original folders, or below `destination` with the same
    // subfolders. Reads only the backup. Never overwrites: different content in the way gets a numbered name.
    static void Restore(Request r){
        string to=r.destination==""?null:OutsideInstall(Backup.Root(r.destination));
        var problems=new Problems();
        int i=0,restored=0,already=0;
        var full=new HashSet<string>(cmp); // drives without room; files for other drives still go on
        // Checked for the whole selection first, so a stale one writes nothing.
        var files=r.files.Select(x=>{
            var f=Find(x.path);
            if(f.hash!=x.hash||r.restricted!=(f.category=="Explicit"))throw new IOException("Selection changed. Try again.");
            return f;
        }).ToList();
        foreach(var f in files){
            control.Wait(stop.Token);
            string label=Label(f),into=to??f.root;
            Progress(i++,r.files.Length,label);
            try{
                if(!f.verified||f.target=="")throw new IOException("Not backed up, so there is nothing to restore.");
                if(!Connected(into))throw new IOException("Its original folder can't be found. Restore it to another folder instead.");
                into=OutsideInstall(Backup.Root(into));
                if(full.Contains(Path.GetPathRoot(into)))throw new IOException("The destination drive is full.");
                string original=Original(f);
                string relative=Under(original,f.root)?original.Substring(f.root.TrimEnd('\\').Length).TrimStart('\\'):Path.GetFileName(original);
                string copy=Backup.Resolve(root,f.target);
                if(!File.Exists(copy)||(File.GetAttributes(copy)&FileAttributes.ReparsePoint)!=0)throw new IOException("The backup copy is missing.");
                using(var lease=new FileLease(copy,stop.Token))
                using(var input=new FileStream(copy,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(Backup.Digest(input,stop.Token)!=f.hash)throw new IOException("The backup copy is damaged or was replaced. Nothing was restored.");
                    string folder=Path.GetDirectoryName(relative);
                    bool rebuilt=to==null&&f.group!=""&&!Directory.Exists(f.group);
                    folder=OutsideInstall(String.IsNullOrEmpty(folder)?into:Backup.Subfolder(into,folder));
                    // A standalone folder that was deleted whole needs its marker back, or it would be sorted file by file.
                    if(rebuilt&&Directory.Exists(f.group))
                        using(File.Open(Path.Combine(f.group,".burrowstandalone"),FileMode.CreateNew,FileAccess.Write)){}
                    for(int n=0;;n++){
                        stop.Token.ThrowIfCancellationRequested();
                        string target=Path.Combine(folder,Numbered(Path.GetFileName(relative),n));
                        if(Directory.Exists(target))continue;
                        if(File.Exists(target)){
                            if(!Recovery.Matches(target,f.hash,stop.Token))continue;
                            if(to==null&&f.removed)Returned(f,target,files);
                            already++;break;
                        }
                        Recovery.Publish(db,input,target,f.hash,stop.Token);
                        KeepDate(target,Modified(f,original,copy));
                        if(to==null&&f.removed)Returned(f,target,files);
                        restored++;break;
                    }
                }
            }catch(OperationCanceledException){throw;}
             catch(Exception ex){
                problems.stopped=Fatal(ex,to??root)??"";
                if(to==null&&problems.stopped!=""&&Directory.Exists(root)){
                    full.Add(Path.GetPathRoot(into));problems.Add(label,problems.stopped);problems.stopped="";continue;
                }
                if(problems.stopped!=""){problems.count+=r.files.Length-i+1;break;}
                problems.Add(label,Why(ex,label));
            }
        }
        Send(new{kind="restored",restored,already,failedCount=problems.count,failed=problems.Shown(),problems.stopped});
        SendLibrary();
    }
    // The original's own date as last scanned; older copies carry the day they were copied.
    static DateTime Modified(Entry f,string original,string copy){
        var row=db.Query("SELECT modified FROM registry WHERE location=? AND hash=?",DriveSetup.Encode(root,original),f.hash).FirstOrDefault();
        DateTime utc;
        if(row!=null&&DateTime.TryParse(row[0],System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out utc))return utc.ToUniversalTime();
        return File.GetLastWriteTimeUtc(copy);
    }
    // The file behind a preview: the original, or the backup copy when the original is gone.
    static FileStream Previewed(Entry f,bool video){
        if(!f.removed){
            CheckSource(f);
            if(!video)return Recovery.Open(RegisteredFile(f),stop.Token);
        }
        string path=f.removed?Backup.Resolve(root,f.target):f.path;
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Special file.");
        var file=File.OpenRead(path);
        try{
            bool same=file.Length==f.bytes;
            // Hashing a long video for one frame would keep the app busy. Size, identity and date have to do.
            if(video){
                if(!f.removed)same=same&&f.identity!=""&&Library.Identity(file)==f.identity&&
                    db.Query("SELECT id FROM registry WHERE location=? AND hash=? AND modified=?",DriveSetup.Encode(root,f.path),f.hash,File.GetLastWriteTimeUtc(path).ToString("o")).Count==1;
            }
            else same=same&&Backup.Digest(file,stop.Token)==f.hash;
            if(!same)throw new IOException("The file changed. Scan again.");
            file.Position=0;
            return file;
        }catch{file.Dispose();throw;}
    }
    // Cameras store portrait photos sideways, with the turn in the EXIF orientation.
    static BitmapSource Upright(Stream input){
        int turn=0;
        try{
            var info=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames[0].Metadata as BitmapMetadata;
            var value=info==null?null:info.GetQuery("System.Photo.Orientation");
            if(value!=null)turn=Convert.ToInt32(value);
        }
        catch(NotSupportedException){}catch(InvalidOperationException){}catch(ArgumentException){}catch(IOException){} // no such metadata
        input.Position=0;
        var img=new BitmapImage();img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;
        img.DecodePixelWidth=480;img.StreamSource=input;img.EndInit();
        if(turn<2||turn>8)return img;
        var move=System.Windows.Media.Matrix.Identity;
        if(turn==2||turn==4||turn==5||turn==7)move.Scale(-1,1);
        move.Rotate(turn==3||turn==4?180:turn==5||turn==8?270:turn==6||turn==7?90:0);
        return new TransformedBitmap(img,new System.Windows.Media.MatrixTransform(move));
    }
    static void Thumb(Request r){
        var f=Find(r.path);
        if(f.withheld||f.category=="Review"||f.group!=""||r.hash!=f.hash||r.restricted!=(f.category=="Explicit")||f.removed&&f.target=="")return;
        bool video=Scanner.Video(f.path);
        using(var file=Previewed(f,video))
        using(var scanner=video?new Scanner(stop.Token,5):null)
        using(var output=new MemoryStream()){
            try{
                using(var still=video?scanner.Still(file.Name,480):null){
                    var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(Upright(video?(Stream)still:file)));enc.Save(output);
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){throw new IOException("Windows can't show this file. It may be damaged or need a codec.");}
            Send(new{kind="thumbnail",path=f.path,png=Convert.ToBase64String(output.ToArray())});
        }
    }

    // ---- Optional source cleanup -------------------------------------------------------------
    // Deletes originals only when every file in scope has a verified copy. Nothing else is touched:
    // no folders, no roots, no marker files, no excluded files, nothing under .bitburrow.
    sealed class Candidate { public Entry f; public string copy, label; }
    sealed class CleanPlan {
        public readonly List<Candidate> ready=new List<Candidate>();
        public readonly List<object> blocked=new List<object>();
        public int kept, hidden;
        public long bytes;
        public bool same;
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file,int infoClass,ref uint info,int size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file,int infoClass,ref byte info,int size);
    // Marks the exact file behind this handle for deletion. Deleting by path could hit a different
    // file that another program saved at the same path after the checks.
    static void DeleteOpened(FileStream s){
        uint ex=1|2; // FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS
        if(SetFileInformationByHandle(s.SafeFileHandle,21,ref ex,4))return;
        byte classic=1; // FileDispositionInfo for older file systems
        if(!SetFileInformationByHandle(s.SafeFileHandle,4,ref classic,1))
            throw new IOException("Windows refused to delete the file.",new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential,CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    struct StreamData { public long size; [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr,SizeConst=296)] public string name; }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern IntPtr FindFirstStreamW(string file,int level,out StreamData data,int flags);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool FindNextStreamW(IntPtr find,out StreamData data);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr find);
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool GetVolumeInformationW(string root,System.Text.StringBuilder name,int nameSize,out uint serial,out uint maxPart,out uint flags,System.Text.StringBuilder fs,int fsSize);
    // True when the file has a named data stream other than Zone.Identifier (the "downloaded" mark).
    // Backups copy only the main stream, so data in other streams (Mac resource forks, app notes)
    // would be lost with the original. Volumes without named streams (FAT, exFAT) never have any.
    static bool ExtraStreams(string path){
        StreamData data;
        var find=FindFirstStreamW(path,0,out data,0);
        if(find==new IntPtr(-1)){
            int error=System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if(error==38)return false; // ERROR_HANDLE_EOF: no streams at all
            uint serial,maxPart,flags;
            string volume=Path.GetPathRoot(Path.GetFullPath(path));
            if(GetVolumeInformationW(volume,null,0,out serial,out maxPart,out flags,null,0)&&(flags&0x40000)==0)return false; // no FILE_NAMED_STREAMS
            throw new IOException("Can't read the file's data streams.");
        }
        try{
            do {
                var name=data.name??"";
                if(!cmp.Equals(name,"::$DATA")&&!cmp.Equals(name,":Zone.Identifier:$DATA"))return true;
            }while(FindNextStreamW(find,out data));
            if(System.Runtime.InteropServices.Marshal.GetLastWin32Error()!=38)throw new IOException("Can't read the file's data streams.");
            return false;
        }finally{FindClose(find);}
    }
    // Protected names must never surface, and system messages often quote the full path.
    static string Why(Exception ex,string label){
        var m=ex.GetBaseException().Message;
        return label=="Protected file"&&m.IndexOf('\\')>=0?"File busy or unreadable.":m;
    }
    static string Label(Entry f){ return f.category=="Explicit"||f.group!=""?"Protected file":Path.GetFileName(f.path); }
    const FileAttributes Special=FileAttributes.ReparsePoint|FileAttributes.SparseFile|FileAttributes.Encrypted|FileAttributes.System;
    // Reads identity, length and SHA-256 from one handle, so the checked bytes are the bytes on disk.
    static bool Same(FileStream s,string identity,long bytes,string hash){
        return identity!=""&&Library.Identity(s)==identity&&s.Length==bytes&&Backup.Digest(s,stop.Token)==hash;
    }
    // Returns the reason a candidate is unsafe, or null when the original and its copy both check out.
    static string Verify(Entry f,string copy){
        if(!File.Exists(f.path))return "Original missing. Scan again.";
        if((File.GetAttributes(f.path)&Special)!=0)return "Special file. Kept.";
        if((File.GetAttributes(f.path)&FileAttributes.ReadOnly)!=0)return "Read-only file. Kept.";
        if(ExtraStreams(f.path))return "Has extra data streams. Kept.";
        if(!File.Exists(copy)||(File.GetAttributes(copy)&Special)!=0)return "Copy missing or not a plain file.";
        using(var c=new FileStream(copy,FileMode.Open,FileAccess.Read,FileShare.Read)){
            var id=Library.Identity(c);
            if(id==""||id==f.identity)return "Copy is a link to the original.";
            if(c.Length!=f.bytes||Backup.Digest(c,stop.Token)!=f.hash)return "Copy damaged or changed.";
        }
        using(var o=new FileStream(f.path,FileMode.Open,FileAccess.Read,FileShare.Read))
            if(!Same(o,f.identity,f.bytes,f.hash))return "Original changed since the scan. Scan again.";
        return null;
    }
    static CleanPlan Cleanup(Request r){
        var plan=new CleanPlan();
        var roots=Roots(r);
        var entries=db.Query("SELECT payload FROM desktop_files").Select(x=>json.Deserialize<Entry>(x[0]))
            .Where(f=>!f.removed&&roots.Any(p=>Under(f.path,p))).ToList();
        var known=new HashSet<string>(entries.Select(f=>f.path),cmp);
        var targets=new HashSet<string>(cmp);
        foreach(var f in db.Query("SELECT payload FROM desktop_files").Select(x=>json.Deserialize<Entry>(x[0])))
            if(f.target!="")try{targets.Add(Backup.Resolve(root,f.target));}catch(IOException){}
        var legacy=new HashSet<string>(db.Query("SELECT target FROM items WHERE target<>'' AND target NOT LIKE ?",DriveSetup.Output+@"\%")
            .Select(x=>Path.Combine(root,x[0])),cmp);
        string managed=Path.Combine(root,".bitburrow");
        var seen=new HashSet<string>(cmp);
        plan.same=roots.Any(p=>cmp.Equals(Path.GetPathRoot(p),Path.GetPathRoot(root)));
        // 1. Every file on disk in scope must be catalogued, or excluded by the user.
        // Other burrows' folders are outside this backup, as in the scan; nothing in them is catalogued here.
        var others=Skips(r,roots);
        var catalogGroups=entries.Select(f=>f.group).Where(g=>g!="").Distinct(cmp).ToList();
        foreach(var source in roots){
            var pending=new Stack<string>();pending.Push(source);
            while(pending.Count>0){
                stop.Token.ThrowIfCancellationRequested();
                var dir=pending.Pop();
                if(others.Any(d=>Under(dir,d)))continue;
                Progress(0,0,"Reading folders…");
                // An unreadable folder blocks the cleanup. Its system message quotes the full path, so it is
                // reported by name only, and as "Protected folder" inside a standalone group.
                try{
                    if(File.Exists(Path.Combine(dir,".burrowignore")))continue;
                    foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
                        var name=Path.GetFileName(path);
                        if(cmp.Equals(name,".burrowstandalone")||cmp.Equals(name,".burrowignore")||DriveSetup.Reserved(name)||legacy.Contains(path))continue;
                        var attrs=File.GetAttributes(path);
                        if((attrs&FileAttributes.ReparsePoint)!=0)continue;
                        if((attrs&FileAttributes.Directory)!=0){pending.Push(path);continue;}
                        if(known.Contains(path)){seen.Add(path);continue;}
                        if(db.Query("SELECT 1 FROM routed WHERE source IN (?,?) AND target=''",DriveSetup.Encode(root,path),path).Count>0){plan.kept++;continue;}
                        plan.blocked.Add(new{name=Group(path,source)==""?name:"Protected file",reason="Not scanned yet. Scan again."});
                    }
                }catch(OperationCanceledException){throw;}
                 catch(Exception ex){
                    if(ex is ThreadAbortException)throw;
                    string group;
                    try{group=Group(Path.Combine(dir,"x"),source);}catch(Exception){group="?";}
                    // The marker of an unreadable group folder can't be read, so the catalog decides too.
                    if(group==""&&catalogGroups.Any(g=>Under(g,dir)||Under(dir,g)))group="?";
                    plan.blocked.Add(new{name=group==""?Path.GetFileName(dir.TrimEnd('\\'))+"\\":"Protected folder",reason="Folder can't be read. Nothing can be deleted until it can."});
                }
            }
        }
        // 2. Every catalogued file in scope must have a verified, intact copy and an unchanged original.
        int i=0;
        foreach(var f in entries){
            control.Wait(stop.Token);
            var label=Label(f);
            Progress(i++,entries.Count,label);
            if(f.category=="Explicit"||f.group!="")plan.hidden++;
            string reason=null,copy=null;
            try{
                // Only files the walk reached qualify: never inside ignored folders or linked folders.
                if(!seen.Contains(f.path))reason=File.Exists(f.path)?"Inside an ignored or linked folder. Scan again.":"Original missing. Scan again.";
                else if(f.category=="Review")reason="Needs review.";
                else if(!f.verified||f.target=="")reason="Not backed up yet.";
                else if(!f.target.StartsWith(DriveSetup.Output+@"\",StringComparison.OrdinalIgnoreCase))reason="Copy is outside the backup folder.";
                else if(Under(f.path,managed)||targets.Contains(f.path))reason="This file is itself a backup copy.";
                else {
                    copy=Backup.Resolve(root,f.target);
                    if(cmp.Equals(copy,f.path))reason="Copy and original are the same file.";
                    else { CheckSource(f); reason=Verify(f,copy); }
                }
            }catch(OperationCanceledException){throw;}
             catch(Exception ex){reason=Why(ex,label);}
            if(reason!=null)plan.blocked.Add(new{name=label,reason});
            else {plan.ready.Add(new Candidate{f=f,copy=copy,label=label});plan.bytes+=f.bytes;}
        }
        return plan;
    }
    static void CleanCheck(Request r){
        var plan=Cleanup(r);
        Send(new{kind="cleancheck",ready=plan.ready.Count,bytes=plan.bytes,kept=plan.kept,hidden=plan.hidden,same=plan.same,
            blocked=plan.blocked.Take(200).ToArray(),blockedCount=plan.blocked.Count,
            files=plan.ready.Select(c=>new{path=c.f.path,hash=c.f.hash}).ToArray()});
    }
    static void Clean(Request r){
        // Preflight: the whole plan is recomputed and must match what the user confirmed exactly.
        var plan=Cleanup(r);
        if(plan.blocked.Count>0)throw new IOException("Something changed since the check. Nothing was deleted.");
        var confirmed=new HashSet<string>(r.files.Select(x=>x.path+"|"+x.hash),cmp);
        if(plan.ready.Count==0||confirmed.Count!=plan.ready.Count||!plan.ready.All(c=>confirmed.Contains(c.f.path+"|"+c.f.hash)))
            throw new IOException("Something changed since the check. Nothing was deleted.");
        int deleted=0;long freed=0;string stopped=null;
        for(int i=0;i<plan.ready.Count;i++){
            var c=plan.ready[i];var f=c.f;
            if(stop.IsCancellationRequested){stopped="Stopped by you.";break;}
            Progress(i,plan.ready.Count,c.label);
            string result=null;bool marked=false;
            try{
                control.Wait(stop.Token);
                using(var lease=new FileLease(new[]{f.path,c.copy},stop.Token)){
                    CheckSource(f);
                    if((File.GetAttributes(f.path)&Special)!=0||!File.Exists(c.copy)||(File.GetAttributes(c.copy)&Special)!=0)
                        throw new IOException("Original or copy changed.");
                    // Both handles stay open until the delete: the copy can't be written, renamed or deleted, and the
                    // original can't be written or renamed (no delete sharing), so the checked bytes are the ones deleted.
                    using(var copy=new FileStream(c.copy,FileMode.Open,FileAccess.Read,FileShare.Read))
                    using(var original=new FileStream(f.path,FileMode.Open,System.Security.AccessControl.FileSystemRights.Read|System.Security.AccessControl.FileSystemRights.Delete,FileShare.Read,4096,FileOptions.None)){
                        var id=Library.Identity(copy);
                        if(id==""||id==f.identity||copy.Length!=f.bytes||Backup.Digest(copy,stop.Token)!=f.hash)throw new IOException("Copy damaged or changed.");
                        if(!Same(original,f.identity,f.bytes,f.hash))throw new IOException("Original changed.");
                        if(ExtraStreams(f.path))throw new IOException("Original has extra data streams.");
                        // Write-ahead: the catalog says "removed" before the file goes, so a crash never loses the copy link.
                        f.removed=true;Store(f);marked=true;
                        DeleteOpened(original);
                    }
                }
                result="deleted";
            }catch(OperationCanceledException){stopped="Stopped by you.";}
             catch(Exception ex){stopped=c.label+": "+Why(ex,c.label);result="kept: "+Why(ex,c.label);}
            if(result=="deleted"){deleted++;freed+=f.bytes;}
            else if(marked){
                f.removed=false;
                try{Store(f);}catch(Exception ex){stopped=(stopped??"")+" Catalog not updated: "+ex.GetBaseException().Message+" Scan again.";}
            }
            if(result!=null)try{
                db.Query("INSERT INTO desktop_cleanup(path,hash,target,utc,result) VALUES(?,?,?,?,?)",f.path,f.hash,f.target,DateTime.UtcNow.ToString("o"),result);
            }catch(Exception ex){stopped=stopped??("Cleanup log not written: "+ex.GetBaseException().Message);}
            // Any failed recheck stops the run: something is changing these files.
            if(stopped!=null)break;
        }
        Send(new{kind="cleaned",deleted,bytes=freed,total=plan.ready.Count,stopped=stopped??""});
        SendLibrary();
    }
    // Still being written, probably: the next check looks again. A time in the future says nothing.
    static bool Fresh(DateTime utc){ double age=(DateTime.UtcNow-utc).TotalSeconds; return age>=0&&age<30; }
    static bool Readable(string path){
        try{using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))return true;}
        catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    // Cheap check for the once-a-minute timer: walks the sources with the scan's own rules and reports files
    // that are new, changed (by size or modified time) or gone since the last scan. Reads no file contents.
    // `print` stands for exactly this set of changes, so the window can tell a new finding from the same one.
    // The catalog (and its session lock) is held only while reading what is known, never during
    // the walk, so other tasks can start meanwhile. Files the last scan rejected count as known.
    static void Probe(Request r){
        var known=new HashSet<string>(cmp);
        var rejected=new HashSet<string>(cmp);
        var skipped=new HashSet<string>(cmp); // by the user: not tried again on its own
        Dictionary<string,string[]> seen;
        // Legacy 2.x targets outside .bitburrow\Backup, which the scan skips when a source holds the root.
        var legacy=new List<string>();
        using(var catalog=new Catalog(root)){
            Tables(catalog);
            // An original listed as gone is not known: a file at its path means it came back.
            foreach(var row in catalog.Query(@"SELECT path FROM desktop_files WHERE instr(payload,'""removed"":true')=0"))known.Add(row[0]);
            foreach(var row in catalog.Query("SELECT path FROM desktop_rejected"))rejected.Add(row[0]);
            foreach(var row in catalog.Query("SELECT path FROM desktop_skipped"))skipped.Add(row[0]);
            seen=Seen(catalog);
            if(DriveSetup.Id(root)!="")
                foreach(var row in catalog.Query(@"SELECT target FROM items WHERE target<>'' AND target NOT LIKE ?",DriveSetup.Output+@"\%"))
                    legacy.Add(Path.Combine(root,row[0]));
        }
        var roots=Roots(r,missing);
        var others=Skips(r,roots);
        int fresh=0,changed=0;
        var found=new List<string>();
        foreach(string source in roots){
            using(var walk=new Backup(source,stop.Token,source.StartsWith(root,StringComparison.OrdinalIgnoreCase)?legacy:null)){
                walk.UseFolderMarkers=true;
                walk.Skip.UnionWith(others);
                foreach(var path in walk.Plan()){
                    if(path.EndsWith("\\"))continue;
                    bool listed=known.Remove(path);
                    string[] row;
                    try{
                        var file=new FileInfo(path);
                        if(listed){
                            if(!seen.TryGetValue(DriveSetup.Encode(root,path),out row)||SameStamp(file,row)||Fresh(file.LastWriteTimeUtc))continue;
                            // The scan couldn't take the changed file, so it kept the entry as it was.
                            if(rejected.Contains(path)&&!(r.retry&&!skipped.Contains(path)&&Readable(path)))continue;
                            changed++;
                        }else{
                            if(rejected.Contains(path)?!(r.retry&&!skipped.Contains(path)&&Readable(path)):Fresh(file.LastWriteTimeUtc)||Fresh(file.CreationTimeUtc))continue;
                            fresh++;
                        }
                        found.Add(path+"|"+file.Length+"|"+file.LastWriteTimeUtc.Ticks);
                    }catch(IOException){}catch(UnauthorizedAccessException){} // gone again, or no access
                }
            }
        }
        // What is left was listed under these sources but is not there now. A source unplugged during the walk
        // makes everything on it look that way.
        int gone=0;
        foreach(var source in roots.Where(Connected))
            foreach(var path in known.Where(p=>Under(p,source))){gone++;found.Add(path);}
        found.Sort(StringComparer.Ordinal);
        string print="";
        if(found.Count>0)using(var sha=System.Security.Cryptography.SHA256.Create())
            print=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(String.Join("\n",found)))).Replace("-","");
        Send(new{kind="probe",found=found.Count,fresh,changed,gone,print});
    }
    // Stop tracking folders: one inside a source gets a .burrowignore marker so later scans skip it;
    // one outside every source (left over from a removed source) only leaves the list.
    static void Untrack(Request r){
        var away=new List<string>();
        var roots=Roots(r,away);
        foreach(var raw in r.paths){
            string dir=Slash(raw);
            if(away.Any(p=>Under(dir,p)))throw new IOException("This folder can't be found. Connect its drive, then try again.");
            if(roots.Any(p=>cmp.Equals(p,dir)))throw new IOException("This folder is a source. Remove the source instead.");
            if(!roots.Any(p=>Under(dir,p)))continue;
            dir=OutsideInstall(Backup.Root(dir));
            string marker=Path.Combine(dir,".burrowignore");
            if(!File.Exists(marker))using(File.Open(marker,FileMode.CreateNew,FileAccess.Write)){}
        }
        r.drop=r.drop.Concat(r.paths).ToArray();
        Scan(r);
    }
    static readonly string[] StateFiles={"catalog.sqlite","catalog.sqlite-wal","catalog.sqlite-shm","catalog.sqlite-journal","drive.id"};
    static readonly string[] StateFolders={".snapshots",".manifests","Index"};
    static bool IsLink(string path){ return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0; }
    static string FreeName(string path){
        string candidate=path;
        for(int i=2;File.Exists(candidate)||Directory.Exists(candidate);i++)candidate=path+" ("+i+")";
        return candidate;
    }
    // Deletes a generated folder without following links: a link is removed, never its target.
    static void RemoveTree(string dir){
        if(IsLink(dir)){Directory.Delete(dir,false);return;}
        foreach(var path in Directory.EnumerateFileSystemEntries(dir).ToArray()){
            var attrs=File.GetAttributes(path);
            if((attrs&FileAttributes.Directory)!=0){
                if((attrs&FileAttributes.ReparsePoint)!=0)Directory.Delete(path,false);
                else RemoveTree(path);
            }else{
                if((attrs&FileAttributes.ReadOnly)!=0)File.SetAttributes(path,attrs&~FileAttributes.ReadOnly);
                File.Delete(path);
            }
        }
        Directory.Delete(dir,false);
    }
    // Removes a burrow from the drive and keeps every copy: Backup (with older versions inside it)
    // moves out of .bitburrow in one rename, then only BitBurrow's own state files are deleted.
    // Unknown files stay, so .bitburrow itself goes only once it is empty. Sources are never touched.
    static void Retire(){
        string state=Path.Combine(root,".bitburrow");
        if(!Directory.Exists(state)){Send(new{kind="done",kept=""});return;}
        if(IsLink(state))throw new IOException("The .bitburrow folder is a link. Nothing was changed.");
        string kept;
        // Hold the session lock, as every catalog user does, for the whole removal: no other engine
        // can open the catalog or publish copies meanwhile. The lock file is deleted when it closes.
        using(new FileStream(Path.Combine(state,"session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose)){
            string catalog=Path.Combine(state,"catalog.sqlite");
            // Fail before moving anything if another program still has the catalog open.
            if(File.Exists(catalog))using(new FileStream(catalog,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
            kept=KeepFiles(state);
            foreach(var name in StateFiles){
                string path=Path.Combine(state,name);
                if(File.Exists(path)&&!IsLink(path))File.Delete(path);
            }
            foreach(var name in StateFolders){
                string path=Path.Combine(state,name);
                if(Directory.Exists(path))RemoveTree(path);
            }
            foreach(var path in Directory.EnumerateFiles(state).Where(p=>DriveSetup.Reserved(Path.GetFileName(p))).ToArray())
                File.Delete(path);
        }
        if(!Directory.EnumerateFileSystemEntries(state).Any())Directory.Delete(state,false);
        Send(new{kind="done",kept});
    }
    // Moves .versions into Backup, then Backup out to <root>\BitBurrow files in a single rename.
    // If that rename fails, .versions goes back, so a failed removal leaves the burrow as it was.
    static string KeepFiles(string state){
        string backup=Path.Combine(state,"Backup"),versions=Path.Combine(state,".versions");
        foreach(var dir in new[]{backup,versions})
            if(Directory.Exists(dir)&&IsLink(dir))throw new IOException("A backup folder is a link. Nothing was changed.");
        bool hasBackup=Directory.Exists(backup),hasVersions=Directory.Exists(versions);
        if(!hasBackup&&!hasVersions)return "";
        string movedVersions=null;
        if(hasVersions){
            if(!hasBackup)Directory.CreateDirectory(backup);
            movedVersions=FreeName(Path.Combine(backup,"Older versions"));
            Directory.Move(versions,movedVersions);
        }
        string kept=FreeName(Path.Combine(root,"BitBurrow files"));
        try{Directory.Move(backup,kept);}
        catch(Exception){
            if(movedVersions!=null){
                Directory.Move(movedVersions,versions);
                if(!hasBackup)Directory.Delete(backup,false);
            }
            throw;
        }
        return kept;
    }
    // The Rust window owns this pipe. Closing it disposes the watchers and tray icon.
    static void Watch(Request r){
        // null while the source's drive is unplugged; checked again every few seconds.
        var watchers=new Dictionary<string,FileSystemWatcher>(cmp);
        using(var appIcon=System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath))
        using(var icon=new Forms.NotifyIcon{Icon=appIcon ?? System.Drawing.SystemIcons.Information,Text="BitBurrow"})
        using(var debounce=new Forms.Timer{Interval=750}){
            int dirty=0;
            var away=new List<string>();
            var roots=Roots(r,away);
            var others=Skips(r,roots);
            FileSystemEventHandler changed=(s,e)=>{
                if(e.FullPath!=null&&others.Any(d=>Under(e.FullPath,d)))return;
                if(e.Name==null||!e.Name.Split('\\').Any(DriveSetup.Reserved))Interlocked.Exchange(ref dirty,1);
            };
            var failing=new System.Collections.Concurrent.ConcurrentQueue<string>();
            Func<string,FileSystemWatcher> open=path=>{
                var w=new FileSystemWatcher(path){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite};
                w.Changed+=changed;w.Created+=changed;w.Deleted+=changed;
                w.Renamed+=(s,e)=>changed(s,e);
                w.Error+=(s,e)=>{failing.Enqueue(path);Interlocked.Exchange(ref dirty,1);};
                w.EnableRaisingEvents=true;return w;
            };
            foreach(var path in roots)watchers[path]=open(path);
            foreach(var path in away)watchers[path]=null;
            // A watcher dies with its drive: drop it, and watch (and scan) again once the folder is back.
            Action reconnect=()=>{
                string bad;
                while(failing.TryDequeue(out bad))if(watchers[bad]!=null){watchers[bad].Dispose();watchers[bad]=null;}
                foreach(var path in watchers.Keys.ToArray()){
                    bool here=Connected(path);
                    if(here==(watchers[path]!=null))continue;
                    if(here)try{watchers[path]=open(path);}catch(Exception){continue;}
                    else {watchers[path].Dispose();watchers[path]=null;}
                    Interlocked.Exchange(ref dirty,1);
                }
            };
            int ticks=0;
            // tray: the window is hidden in the tray, so the icon stays until the window is back.
            // balloon: what clicking the last balloon opens (the review queue, or just the window).
            bool tray=false,held=false;string balloon="show";
            icon.BalloonTipClicked+=(s,e)=>Send(new{kind=balloon});
            icon.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left)Send(new{kind="show"});};
            var menu=new Forms.ContextMenuStrip();
            menu.Items.Add("Open BitBurrow",null,(s,e)=>Send(new{kind="show"}));
            menu.Items.Add("Quit BitBurrow",null,(s,e)=>Send(new{kind="quit"}));
            icon.ContextMenuStrip=menu;
            var commands=new System.Collections.Concurrent.ConcurrentQueue<string>();
            new Thread(()=>{
                try{string line;while((line=Console.ReadLine())!=null)commands.Enqueue(line);}
                catch(IOException){}
                finally{commands.Enqueue("quit");}
            }){IsBackground=true}.Start();
            bool pending=false;
            debounce.Tick+=(s,e)=>{
                string command;
                while(commands.TryDequeue(out command)){
                    if(command=="quit"){Forms.Application.ExitThread();return;}
                    if(command=="notify"){
                        held=true;icon.Visible=true;balloon="review";
                        icon.ShowBalloonTip(6000,"BitBurrow","Some files need review. Click to open the review queue.",Forms.ToolTipIcon.Info);
                    }
                    // "changes" and "ready" come after a scan of changed files, the second when some can be backed up;
                    // "say" is a plain message. The text follows, without file names: anyone may see the screen.
                    int cut=command.IndexOf(' ');
                    string kind=cut<0?"":command.Substring(0,cut);
                    if(kind=="changes"||kind=="ready"||kind=="say"){
                        string text=command.Substring(cut+1),press=kind=="say"?"show":"results";
                        var buttons=new List<KeyValuePair<string,string>>();
                        if(kind!="say")buttons.Add(new KeyValuePair<string,string>("results","Show results"));
                        if(kind=="ready")buttons.Add(new KeyValuePair<string,string>("backup","Back up"));
                        if(!Notice.Show(text,press,buttons,answer=>{if(answer=="results"||answer=="backup"||answer=="show")Send(new{kind=answer});})){
                            icon.Visible=true;balloon=press;
                            icon.ShowBalloonTip(6000,"BitBurrow",text,Forms.ToolTipIcon.Info);
                        }
                    }
                    if(command=="tray on"){tray=true;icon.Visible=true;icon.Text="BitBurrow is running";}
                    if(command=="tray off"){tray=false;icon.Text="BitBurrow";icon.Visible=held;}
                    if(command=="clear"){held=false;icon.Visible=tray;}
                }
                if(++ticks%7==0)reconnect();
                if(Interlocked.Exchange(ref dirty,0)!=0)pending=true;
                else if(pending){pending=false;Send(new{kind="changed"});}
            };
            debounce.Start();
            try{Forms.Application.Run();}
            finally{Notice.Clear();foreach(var w in watchers.Values)if(w!=null)w.Dispose();menu.Dispose();}
        }
    }
    [STAThread] public static int Main(){
        Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
        Request r=null;
        try{
            r=json.Deserialize<Request>(Console.ReadLine());
            if(r.cmd=="pick"){
                using(var pick=new Forms.FolderBrowserDialog{Description="Choose a BitBurrow folder",ShowNewFolderButton=true})
                    if(pick.ShowDialog()==Forms.DialogResult.OK)Send(new{kind="picked",path=pick.SelectedPath});
                return 0;
            }
            if(String.IsNullOrWhiteSpace(r.root))throw new IOException("Choose a backup location first.");
            if(!Directory.Exists(r.root))throw new IOException("The backup location "+r.root+" can't be found. Connect its drive, then try again.");
            root=OutsideInstall(Backup.Root(r.root));
            if(r.cmd=="watch"){Watch(r);return 0;}
            if(r.cmd=="retire"){Retire();return 0;}
            if(r.cmd=="probe"){
                if(File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))){new Thread(Commands){IsBackground=true}.Start();Probe(r);}
                else Send(new{kind="probe",found=0,fresh=0,changed=0,gone=0,print=""});
                Send(new{kind="done",skips,errors});return 0;
            }
            if(r.cmd=="load"&&!File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))){Send(new{kind="done",count=0});return 0;}
            if(r.cmd=="scan")DriveSetup.Initialize(root);
            using(db=new Catalog(root)){
                Tables(db);opened=true;
                new Thread(Commands){IsBackground=true}.Start();
                switch(r.cmd){
                    case "load":SendLibrary();break;
                    case "scan":Scan(r);break;
                    case "edit":Edit(r);break;
                    case "copy":Copy(r);break;
                    case "restore":Restore(r);break;
                    case "thumb":Thumb(r);break;
                    case "cleancheck":CleanCheck(r);break;
                    case "clean":Clean(r);break;
                    case "untrack":Untrack(r);break;
                    case "standalone":
                        var dir=OutsideInstall(Backup.Root(r.path));
                        if(!Roots(r,new List<string>()).Any(p=>dir.StartsWith(p,StringComparison.OrdinalIgnoreCase)))throw new IOException("Folder outside sources.");
                        string marker=Path.Combine(dir,".burrowstandalone");
                        if(r.enable){if(!File.Exists(marker))using(File.Open(marker,FileMode.CreateNew,FileAccess.Write)){}}
                        else if(File.Exists(marker)&&new FileInfo(marker).Length==0)File.Delete(marker);
                        Scan(r);break;
                    default:throw new IOException("Unknown command.");
                }
            }
            Send(new{kind="done",skips,errors,missing=missing.Distinct(cmp).ToArray()});return 0;
        }catch(OperationCanceledException){
            Send(new{kind="error",message=r!=null&&(r.cmd=="clean"||r.cmd=="cleancheck")?"Cancelled. Nothing was deleted.":"Cancelled. Completed copies retained."});return 2;
        }
        catch(Exception ex){
            var message=ex.GetBaseException().Message;
            // Cleanup can reach protected (Explicit, standalone) files, and system messages quote full paths.
            if(r!=null&&(r.cmd=="clean"||r.cmd=="cleancheck")&&message.IndexOf('\\')>=0)message="A file or folder couldn't be read. Scan again and check again.";
            // So do the others once files are being handled. A file's own problem is reported under its label instead.
            else if(opened&&message.IndexOf('\\')>=0)message="A file or folder couldn't be read or changed. Check that it isn't in use and that you have access, then try again.";
            Send(new{kind="error",message});return 1;
        }
    }
}
