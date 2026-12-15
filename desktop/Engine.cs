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
        public bool verified, manual;
        public List<string> collections=new List<string>();
    }
    public sealed class Request {
        public string cmd="", root="", path="", destination="", hash="";
        public string[] sources=new string[0], paths=new string[0], folders=new string[0];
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
        using(var scanner=new Scanner(stop.Token,5)){
            scanner.Controls=control;
            foreach(string source in roots){
                int pos=0,count=0;
                using(var engine=new Backup(source,root,stop.Token,f=>{
                    if(Group(f.Source,source)=="")scanner.Inspect(f);
                    else f.Route="Standalone";
                },item=>{
                    if(item.Status=="Error"){errors++;return;}
                    if(item.Status=="Skipped"){skips++;return;}
                    if(String.IsNullOrEmpty(item.Hash)){errors++;return;}
                    string category=item.Route=="Files"?Scanner.Category(item.Source):item.Route;
                    bool hidden=category=="Explicit"||item.Reason.IndexOf("explicit",StringComparison.OrdinalIgnoreCase)>=0;
                    var record=db.Query("SELECT identity,modified FROM registry WHERE location=?",DriveSetup.Encode(root,item.Source)).FirstOrDefault();
                    if(record==null){errors++;return;}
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
        // Removing a source stops watching it without erasing its collected items.
        foreach(var f in previous.Values)
            if(!roots.Any(p=>f.path.StartsWith(p,StringComparison.OrdinalIgnoreCase)))all[f.path]=f;
        IsolateMatches(all.Values);
        foreach(var group in all.Values.Where(f=>f.group!="").GroupBy(f=>f.group,cmp)){
            if(group.Any(f=>f.category=="Explicit"))foreach(var f in group)Isolate(f);
            else foreach(var f in group){f.category="Standalone";f.collections.Clear();f.alias="";f.placement="";}
        }
        db.Transaction(()=>{
            db.Query("DELETE FROM desktop_files");
            foreach(var f in all.Values){
                Store(f);
                db.Query("UPDATE registry SET visible=?,category=?,tags=? WHERE location=?",
                    f.category=="Explicit"||f.category=="Review"||f.group!=""?"0":"1",f.category,f.tags,DriveSetup.Encode(root,f.path));
            }
        });
        SendLibrary();
    }
    static void Edit(Request r){
        db.Transaction(()=>{
            foreach(var folder in r.folders)db.Query("INSERT OR IGNORE INTO desktop_folders VALUES(?)",Library.Branch(folder));
            var hidden=new HashSet<string>();
            foreach(var edit in r.files){
                var f=Find(edit.path);
                if(f.hash!=edit.hash||f.group!="")throw new IOException("Selection changed or protected.");
                if(f.category=="Explicit"&&edit.category!="Explicit"&&edit.category!="Review")throw new IOException("Review isolated items first.");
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
    static void Copy(Request r){
        var to=r.destination==""?root:OutsideInstall(Backup.Root(r.destination));
        bool export=r.destination!="";
        var rows=r.files.Select(x=>{
            var f=Find(x.path);
            if(f.hash!=x.hash||f.category=="Review"||r.restricted!=(f.category=="Explicit"))throw new IOException("Selection changed or is on hold.");
            CheckSource(f);
            string branch=Library.Branch(x.placement);
            if(r.restricted)branch="Explicit";
            else if(Library.Under(branch,"Explicit"))throw new IOException("Reserved private destination.");
            if(f.group!=""){
                string tail=Path.GetDirectoryName(f.path.Substring(f.group.TrimEnd('\\').Length).TrimStart('\\'));
                branch=Path.Combine(r.restricted?"Explicit":"Standalone",new DirectoryInfo(f.group).Name.Replace(':','-'));
                if(!String.IsNullOrEmpty(tail))branch=Path.Combine(branch,Library.Branch(tail));
            }
            string name=Library.CheckedAlias(f.alias==""?Path.GetFileName(f.path):f.alias);
            string relative=Path.Combine(export?"":DriveSetup.Output,branch,name);
            return new{f,relative,target=OutsideInstall(Backup.Resolve(to,relative))};
        }).ToArray();
        if(rows.Select(x=>x.target).Distinct(cmp).Count()!=rows.Length)throw new IOException("Name collision. Set a unique alias before copying.");
        if(rows.Any(x=>x.f.group!="")){
            var all=db.Query("SELECT payload FROM desktop_files").Select(x=>json.Deserialize<Entry>(x[0])).Where(x=>x.group!="").ToLookup(x=>x.group,cmp);
            foreach(var g in rows.Where(x=>x.f.group!="").GroupBy(x=>x.f.group,cmp)){
                if(g.Count()!=all[g.Key].Count())throw new IOException("Select the entire standalone folder.");
                CheckGroup(g.Key,all[g.Key]);
            }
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
        if(f.category=="Review"||f.group!=""||r.hash!=f.hash||r.restricted!=(f.category=="Explicit"))return;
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
    // The Rust window owns this pipe. Closing it disposes the watchers and tray icon.
    static void Watch(Request r){
        var watchers=new List<FileSystemWatcher>();
        using(var appIcon=System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath))
        using(var icon=new Forms.NotifyIcon{Icon=appIcon ?? System.Drawing.SystemIcons.Information,Text="BitBurrow"})
        using(var debounce=new Forms.Timer{Interval=750}){
            int dirty=0;
            FileSystemEventHandler changed=(s,e)=>{
                if(e.Name==null||!e.Name.Split('\\').Any(DriveSetup.Reserved))Interlocked.Exchange(ref dirty,1);
            };
            foreach(var path in Roots(r)){
                var w=new FileSystemWatcher(path){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite};
                w.Changed+=changed;w.Created+=changed;w.Deleted+=changed;
                w.Renamed+=(s,e)=>changed(s,e);
                w.Error+=(s,e)=>Interlocked.Exchange(ref dirty,1);
                w.EnableRaisingEvents=true;watchers.Add(w);
            }
            icon.BalloonTipClicked+=(s,e)=>Send(new{kind="review"});
            icon.DoubleClick+=(s,e)=>Send(new{kind="review"});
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
                        icon.Visible=true;
                        icon.ShowBalloonTip(6000,"BitBurrow","Some files need review. Click to open the review queue.",Forms.ToolTipIcon.Info);
                    }
                    if(command=="clear")icon.Visible=false;
                }
                if(Interlocked.Exchange(ref dirty,0)!=0)pending=true;
                else if(pending){pending=false;Send(new{kind="changed"});}
            };
            debounce.Start();
            try{Forms.Application.Run();}
            finally{foreach(var w in watchers)w.Dispose();}
        }
    }
    [STAThread] public static int Main(){
        Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
        try{
            var r=json.Deserialize<Request>(Console.ReadLine());
            if(r.cmd=="pick"){
                using(var pick=new Forms.FolderBrowserDialog{Description="Choose a BitBurrow folder",ShowNewFolderButton=true})
                    if(pick.ShowDialog()==Forms.DialogResult.OK)Send(new{kind="picked",path=pick.SelectedPath});
                return 0;
            }
            root=OutsideInstall(Backup.Root(r.root));
            if(r.cmd=="watch"){Watch(r);return 0;}
            if(r.cmd=="load"&&!File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))){Send(new{kind="done",count=0});return 0;}
            if(r.cmd=="scan")DriveSetup.Initialize(root);
            using(db=new Catalog(root)){
                db.Query("CREATE TABLE IF NOT EXISTS desktop_files(path TEXT PRIMARY KEY COLLATE NOCASE,payload TEXT NOT NULL)");
                db.Query("CREATE TABLE IF NOT EXISTS desktop_folders(name TEXT PRIMARY KEY COLLATE NOCASE)");
                db.Query("CREATE TABLE IF NOT EXISTS desktop_private(hash TEXT PRIMARY KEY)");
                db.Query("CREATE TABLE IF NOT EXISTS desktop_decisions(identity TEXT,hash TEXT,payload TEXT NOT NULL,PRIMARY KEY(identity,hash))");
                new Thread(Commands){IsBackground=true}.Start();
                switch(r.cmd){
                    case "load":SendLibrary();break;
                    case "scan":Scan(r);break;
                    case "edit":Edit(r);break;
                    case "copy":Copy(r);break;
                    case "thumb":Thumb(r);break;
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
        }catch(OperationCanceledException){Send(new{kind="error",message="Cancelled. Completed copies retained."});return 2;}
        catch(Exception ex){Send(new{kind="error",message=ex.GetBaseException().Message});return 1;}
    }
}
