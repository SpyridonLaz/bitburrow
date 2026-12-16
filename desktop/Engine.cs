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
        public List<string> collections=new List<string>();
    }
    public sealed class Request {
        public string cmd="", root="", path="", destination="", hash="";
        public string[] sources=new string[0], paths=new string[0], folders=new string[0];
        // exclude: other burrows' roots and sources. drop: folders whose items leave the list.
        public string[] exclude=new string[0], drop=new string[0];
        public Entry[] files=new Entry[0];
        public bool restricted=false,enable=false;
    }
    static readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};
    static readonly CancellationTokenSource stop=new CancellationTokenSource();
    static readonly ScanControl control=new ScanControl();
    static readonly StringComparer cmp=StringComparer.OrdinalIgnoreCase;
    static readonly object gate=new object();
    static string root;
    static Catalog db;
    static int sequence,skips,errors;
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
    static string[] Roots(Request r){
        var paths=(r.sources.Length==0?new[]{root}:r.sources).Select(Backup.Root).Distinct(cmp).OrderBy(s=>s.Length).ToArray();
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
        c.Query("CREATE TABLE IF NOT EXISTS desktop_cleanup(path TEXT,hash TEXT,target TEXT,utc TEXT,result TEXT)");
    }
    static Entry Find(string path){
        var row=db.Query("SELECT payload FROM desktop_files WHERE path=?",path).FirstOrDefault();
        if(row==null)throw new IOException("File is no longer indexed. Scan again.");
        return json.Deserialize<Entry>(row[0]);
    }
    static void Store(Entry f){
        db.Query("INSERT OR REPLACE INTO desktop_files(path,payload) VALUES(?,?)",f.path,json.Serialize(f));
        if(f.category=="Explicit")db.Query("INSERT OR IGNORE INTO desktop_private VALUES(?)",f.hash);
        if(f.manual||f.alias!=""||f.collections.Count!=0||f.tags!=""||f.placement!=""||f.timeline!="")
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
        f.category="Explicit";f.reason="Explicit";f.tags="";f.alias="";f.placement="";f.timeline="";f.collections.Clear();
        // A removed original survives only as its copy, so its copy link must never be dropped.
        if(f.removed)return;
        if(f.target!=""&&!f.target.StartsWith(DriveSetup.Output+@"\Explicit\",StringComparison.OrdinalIgnoreCase)){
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
    static void Scan(Request r){
        var previous=db.Query("SELECT payload FROM desktop_files").Select(x=>json.Deserialize<Entry>(x[0])).ToDictionary(f=>f.path,cmp);
        var all=new Dictionary<string,Entry>(cmp);
        var roots=Roots(r);
        var others=Skips(r,roots);
        var rejected=new HashSet<string>(cmp);
        using(var scanner=new Scanner(stop.Token,5)){
            scanner.Controls=control;
            foreach(string source in roots){
                int pos=0,count=0;
                using(var engine=new Backup(source,root,stop.Token,f=>{
                    if(Group(f.Source,source)=="")scanner.Inspect(f);
                    else f.Route="Standalone";
                },item=>{
                    if(item.Status=="Error"){errors++;rejected.Add(item.Source);return;}
                    if(item.Status=="Skipped"){skips++;rejected.Add(item.Source);return;}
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
                    if(!previous.TryGetValue(f.path,out prior)||prior.hash!=f.hash||prior.identity!=f.identity){
                        var old=f.identity==""?null:db.Query("SELECT payload FROM desktop_decisions WHERE identity=? AND hash=?",f.identity,f.hash).FirstOrDefault();
                        prior=old==null?null:json.Deserialize<Entry>(old[0]);
                    }
                    if(prior!=null){
                        f.alias=prior.alias;f.placement=prior.placement;f.timeline=prior.timeline;f.collections=prior.collections;f.tags=prior.tags;
                        if(prior.manual&&(!hidden||prior.category=="Review")){f.category=prior.category;f.reason=prior.reason;f.manual=true;}
                        if(prior.target!=""&&f.target==""){
                            var target=Backup.Resolve(root,prior.target);
                            if(Recovery.Matches(target,f.hash,stop.Token)){f.target=prior.target;f.verified=true;}
                        }
                    }
                    if(f.category=="Review"){f.verified=false;f.target="";}
                    if(f.category=="Explicit")Isolate(f);
                    if(f.reason.StartsWith("Exact duplicate"))f.reason="Exact duplicate";
                    all[f.path]=f;
                },path=>{})){
                    engine.ScanOnly=true;engine.UseFolderMarkers=true;engine.Controls=control;
                    engine.Skip.UnionWith(others);
                    engine.FileStarted=path=>{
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
                if(all.TryGetValue(f.path,out live)&&!live.removed&&live.hash==f.hash){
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
        IsolateMatches(all.Values);
        foreach(var group in all.Values.Where(f=>f.group!="").GroupBy(f=>f.group,cmp)){
            if(group.Any(f=>f.category=="Explicit"))foreach(var f in group)Isolate(f);
            else foreach(var f in group){f.category="Standalone";f.collections.Clear();f.alias="";f.placement="";}
        }
        db.Transaction(()=>{
            // Files this scan couldn't take, so the minute check doesn't report them as new each time.
            db.Query("DELETE FROM desktop_rejected");
            foreach(var path in rejected)db.Query("INSERT OR IGNORE INTO desktop_rejected VALUES(?)",path);
            db.Query("DELETE FROM desktop_files");
            foreach(var f in all.Values){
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
                    if(f.category=="Explicit"){edit.category=Scanner.Category(f.path);edit.reason="Manual";}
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
    static void Copy(Request r){
        var to=r.destination==""?root:OutsideInstall(Backup.Root(r.destination));
        bool export=r.destination!="";
        var rows=r.files.Select(x=>{
            var f=Find(x.path);
            if(f.removed)throw new IOException("Original deleted after backup. Selection changed.");
            if(f.hash!=x.hash||f.category=="Review"||r.restricted!=(f.category=="Explicit"))throw new IOException("Selection changed or is on hold.");
            CheckSource(f);
            string branch=Library.Branch(x.placement);
            if(r.restricted)branch="Explicit";
            else if(Library.Under(branch,"Explicit"))throw new IOException("Reserved private destination.");
            string inner=Library.CheckedAlias(f.alias==""?Path.GetFileName(f.path):f.alias);
            if(f.group!=""){
                string tail=Path.GetDirectoryName(f.path.Substring(f.group.TrimEnd('\\').Length).TrimStart('\\'));
                branch=Path.Combine(r.restricted?"Explicit":"Standalone",new DirectoryInfo(f.group).Name.Replace(':','-'));
                if(!String.IsNullOrEmpty(tail))inner=Path.Combine(Library.Branch(tail),inner);
            }
            return new CopyRow{f=f,folder=Path.Combine(export?"":DriveSetup.Output,branch),inner=inner};
        }).ToArray();
        if(rows.Any(x=>x.f.group!="")){
            var all=db.Query("SELECT payload FROM desktop_files").Select(x=>json.Deserialize<Entry>(x[0])).Where(x=>x.group!="").ToLookup(x=>x.group,cmp);
            foreach(var g in rows.Where(x=>x.f.group!="").GroupBy(x=>x.f.group,cmp)){
                if(g.Count()!=all[g.Key].Count())throw new IOException("Select the entire standalone folder.");
                CheckGroup(g.Key,all[g.Key]);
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
        foreach(var g in rows.Where(x=>x.f.group!="").GroupBy(x=>x.f.group,cmp)){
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
        }
        foreach(var row in rows.Where(x=>x.f.group=="")){
            string name=row.inner;
            for(int n=0;;n++){
                stop.Token.ThrowIfCancellationRequested();
                row.inner=Numbered(name,n);
                if(Usable(place(row,row.folder),row.f.hash,taken))break;
            }
            taken.Add(row.target);
        }
        int i=0;
        foreach(var row in rows){
            control.Wait(stop.Token);var f=row.f;
            Progress(i++,rows.Length,r.restricted||f.group!=""?"Protected file":Path.GetFileName(f.path));
            using(var lease=new FileLease(f.path,stop.Token))
            using(var input=Recovery.Open(RegisteredFile(f),stop.Token)){
                if(cmp.Equals(f.path,row.target))throw new IOException("Source and destination are the same file.");
                Backup.Subfolder(to,Path.GetDirectoryName(row.relative));
                bool created=!File.Exists(row.target);
                if(created)Recovery.Publish(db,input,row.target,f.hash,stop.Token);
                if(!Recovery.Matches(row.target,f.hash,stop.Token))throw new IOException("Conflict or failed verification. Originals retained.");
                if(!export){
                    f.target=row.relative;f.verified=true;
                    db.Record(new Item(f.path){RootPath=f.root,CatalogKey=DriveSetup.Encode(root,f.path),Hash=f.hash,Route=f.category,Tags=f.tags,Bytes=f.bytes,Reason=f.reason},row.relative,created);
                    Store(f);
                }
            }
        }
        SendLibrary();
    }
    static void Thumb(Request r){
        var f=Find(r.path);
        if(f.removed||f.category=="Review"||f.group!=""||r.hash!=f.hash||r.restricted!=(f.category=="Explicit"))return;
        CheckSource(f);
        using(var stream=Recovery.Open(RegisteredFile(f),stop.Token)){
            var img=new BitmapImage();img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;
            img.DecodePixelWidth=480;img.StreamSource=stream;img.EndInit();
            using(var output=new MemoryStream()){
                var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(img));enc.Save(output);
                Send(new{kind="thumbnail",path=f.path,png=Convert.ToBase64String(output.ToArray())});
            }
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
    // Cheap check for the once-a-minute timer: walks the sources with the scan's own rules and
    // counts files the catalog doesn't list yet. Reads nothing but folder listings.
    // The catalog (and its session lock) is held only while reading the known paths, never during
    // the walk, so other tasks can start meanwhile. Files the last scan rejected count as known.
    static void Probe(Request r){
        var known=new HashSet<string>(cmp);
        // Legacy 2.x targets outside .bitburrow\Backup, which the scan skips when a source holds the root.
        var legacy=new List<string>();
        using(var catalog=new Catalog(root)){
            Tables(catalog);
            foreach(var row in catalog.Query("SELECT path FROM desktop_files"))known.Add(row[0]);
            foreach(var row in catalog.Query("SELECT path FROM desktop_rejected"))known.Add(row[0]);
            if(DriveSetup.Id(root)!="")
                foreach(var row in catalog.Query(@"SELECT target FROM items WHERE target<>'' AND target NOT LIKE ?",DriveSetup.Output+@"\%"))
                    legacy.Add(Path.Combine(root,row[0]));
        }
        var roots=Roots(r);
        var others=Skips(r,roots);
        int found=0;
        foreach(string source in roots)
            using(var walk=new Backup(source,stop.Token,source.StartsWith(root,StringComparison.OrdinalIgnoreCase)?legacy:null)){
                walk.UseFolderMarkers=true;
                walk.Skip.UnionWith(others);
                found+=walk.Plan().Count(p=>!p.EndsWith("\\")&&!known.Contains(p));
            }
        Send(new{kind="probe",found});
    }
    // Stop tracking folders: one inside a source gets a .burrowignore marker so later scans skip it;
    // one outside every source (left over from a removed source) only leaves the list.
    static void Untrack(Request r){
        var roots=Roots(r);
        foreach(var raw in r.paths){
            string dir=Slash(raw);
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
        var watchers=new List<FileSystemWatcher>();
        using(var appIcon=System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath))
        using(var icon=new Forms.NotifyIcon{Icon=appIcon ?? System.Drawing.SystemIcons.Information,Text="BitBurrow"})
        using(var debounce=new Forms.Timer{Interval=750}){
            int dirty=0;
            var roots=Roots(r);
            var others=Skips(r,roots);
            FileSystemEventHandler changed=(s,e)=>{
                if(e.FullPath!=null&&others.Any(d=>Under(e.FullPath,d)))return;
                if(e.Name==null||!e.Name.Split('\\').Any(DriveSetup.Reserved))Interlocked.Exchange(ref dirty,1);
            };
            foreach(var path in roots){
                var w=new FileSystemWatcher(path){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite};
                w.Changed+=changed;w.Created+=changed;w.Deleted+=changed;
                w.Renamed+=(s,e)=>changed(s,e);
                w.Error+=(s,e)=>Interlocked.Exchange(ref dirty,1);
                w.EnableRaisingEvents=true;watchers.Add(w);
            }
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
                    int count;
                    if(command.StartsWith("found ")&&Int32.TryParse(command.Substring(6),out count)&&count>0){
                        icon.Visible=true;balloon="show";
                        icon.ShowBalloonTip(6000,"BitBurrow",count==1?"1 new file found in your sources.":count+" new files found in your sources.",Forms.ToolTipIcon.Info);
                    }
                    if(command=="tray on"){tray=true;icon.Visible=true;icon.Text="BitBurrow is running";}
                    if(command=="tray off"){tray=false;icon.Text="BitBurrow";icon.Visible=held;}
                    if(command=="clear"){held=false;icon.Visible=tray;}
                }
                if(Interlocked.Exchange(ref dirty,0)!=0)pending=true;
                else if(pending){pending=false;Send(new{kind="changed"});}
            };
            debounce.Start();
            try{Forms.Application.Run();}
            finally{foreach(var w in watchers)w.Dispose();menu.Dispose();}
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
            root=OutsideInstall(Backup.Root(r.root));
            if(r.cmd=="watch"){Watch(r);return 0;}
            if(r.cmd=="retire"){Retire();return 0;}
            if(r.cmd=="probe"){
                if(File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))){new Thread(Commands){IsBackground=true}.Start();Probe(r);}
                else Send(new{kind="probe",found=0});
                Send(new{kind="done",skips,errors});return 0;
            }
            if(r.cmd=="load"&&!File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))){Send(new{kind="done",count=0});return 0;}
            if(r.cmd=="scan")DriveSetup.Initialize(root);
            using(db=new Catalog(root)){
                Tables(db);
                new Thread(Commands){IsBackground=true}.Start();
                switch(r.cmd){
                    case "load":SendLibrary();break;
                    case "scan":Scan(r);break;
                    case "edit":Edit(r);break;
                    case "copy":Copy(r);break;
                    case "thumb":Thumb(r);break;
                    case "cleancheck":CleanCheck(r);break;
                    case "clean":Clean(r);break;
                    case "untrack":Untrack(r);break;
                    case "standalone":
                        var dir=OutsideInstall(Backup.Root(r.path));
                        if(!Roots(r).Any(p=>dir.StartsWith(p,StringComparison.OrdinalIgnoreCase)))throw new IOException("Folder outside sources.");
                        string marker=Path.Combine(dir,".burrowstandalone");
                        if(r.enable){if(!File.Exists(marker))using(File.Open(marker,FileMode.CreateNew,FileAccess.Write)){}}
                        else if(File.Exists(marker)&&new FileInfo(marker).Length==0)File.Delete(marker);
                        Scan(r);break;
                    default:throw new IOException("Unknown command.");
                }
            }
            Send(new{kind="done",skips,errors});return 0;
        }catch(OperationCanceledException){
            Send(new{kind="error",message=r!=null&&(r.cmd=="clean"||r.cmd=="cleancheck")?"Cancelled. Nothing was deleted.":"Cancelled. Completed copies retained."});return 2;
        }
        catch(Exception ex){
            var message=ex.GetBaseException().Message;
            // Cleanup can reach protected (Explicit, standalone) files, and system messages quote full paths.
            if(r!=null&&(r.cmd=="clean"||r.cmd=="cleancheck")&&message.IndexOf('\\')>=0)message="A file or folder couldn't be read. Scan again and check again.";
            Send(new{kind="error",message});return 1;
        }
    }
}
