using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;

sealed partial class Item : System.ComponentModel.INotifyPropertyChanged
{
    public long Bytes {get;set;}
    public bool IsFolder {get;set;}
    public System.Windows.Thickness Indent {get;set;}
    public string DisplaySize {get {return IsFolder ? "" : StorageStats.Size(Bytes);}}
    public string Source {get;set;}
    string status;
    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    public string Status {
        get {return status;}
        set {
            string old=StatusLabel;
            status=value;
            if (Parents!=null) foreach(var parent in Parents) parent.Adjust(old,StatusLabel);
            NotifyStatus();
        }
    }
    public string Reason {get;set;}
    public string Tags {get;set;}
    public string Target {get;set;}
    public System.Windows.Visibility FolderVisibility {get {return IsFolder ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;}}
    public System.Windows.Visibility FileVisibility {get {return IsFolder ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;}}
    public Badge FileIcon {get {return Badge.Icon(Scanner.Category(Source));}}
    public IEnumerable<Badge> Badges {get {return Badge.For(this);}}
    public string Name { get { return Path.GetFileName(Source); } }
    internal string RootPath;
    internal string AnalysisReason,AnalysisRoute,AnalysisTags;
    internal int AnalysisInterval;
    internal string CatalogKey;
    public string Hash = "";
    public string Route = "Files";
    public Item(string source) { Source=source; Bytes=-1; Status="Review"; Reason=Tags=Target=""; }
}

// The set contains only active paths. Waiting releases the set lock so
// independent source reads and destination writes can continue.
sealed class FileLease : IDisposable
{
    static readonly HashSet<string> active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly string[] paths;

    internal FileLease(string file,CancellationToken cancel)
        : this(new[]{file},cancel) {}

    internal FileLease(IEnumerable<string> files,CancellationToken cancel)
    {
        paths=files.Select(x=>Path.GetFullPath(x).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        lock (active) {
            while (paths.Any(p=>active.Any(a=>Library.Under(p,a) || Library.Under(a,p)))) {
                cancel.ThrowIfCancellationRequested();
                Monitor.Wait(active,100);
            }
            cancel.ThrowIfCancellationRequested();
            foreach (var p in paths) active.Add(p);
        }
    }

    public void Dispose()
    {
        lock (active) {
            foreach (var p in paths) active.Remove(p);
            Monitor.PulseAll(active);
        }
    }
}

sealed class Backup : IDisposable
{
    readonly string source, destination, prefix;
    readonly Catalog catalog;
    readonly bool managed;
    readonly bool same;
    internal bool ScanOnly;
    internal bool UseFolderMarkers;
    internal Action<string> FileStarted = null;
    readonly HashSet<string> legacy=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> pending = new Dictionary<string,string>();
    CancellationToken cancel;
    internal Action<CancellationTokenSource> VideoChanged;
    readonly Action<Item> report;
    readonly Action<string> progress;
    readonly Action<Item> inspect;

    static string WithSlash(string path) { return path.TrimEnd('\\') + "\\"; }
    internal static string Root(string path)
    {
        if (String.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            throw new IOException("Folder not found. Connect its drive or choose another folder.");
        string full = WithSlash(Path.GetFullPath(path));
        if (full.Split('\\').Any(part=>part.Equals(".bitburrow",StringComparison.OrdinalIgnoreCase) ||
            part.Equals(".stillport",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose the parent drive or folder outside the app-managed directories.");
        if (full.StartsWith(@"\\") || new DriveInfo(full).DriveType == DriveType.Network)
            throw new IOException("Choose a local folder or attached drive.");
        for (var dir=new DirectoryInfo(full); dir!=null; dir=dir.Parent)
            RejectLink(dir.FullName);
        return full;
    }

    public Backup(string from, string to, CancellationToken token, Action<Item> classify,
                  Action<Item> update, Action<string> current)
    {
        source=Root(from);
        destination=Root(to);
        managed=DriveSetup.Id(destination)!="";
        same=source.Equals(destination,StringComparison.OrdinalIgnoreCase);
        if (managed && source.StartsWith(destination,StringComparison.OrdinalIgnoreCase) && !same &&
            DriveSetup.Reserved(source.Substring(destination.Length).Split('\\')[0]))
            throw new IOException("Choose a source outside the backup, index and catalog.");
        if ((!managed && source.StartsWith(destination,StringComparison.OrdinalIgnoreCase)) ||
            (!same && destination.StartsWith(source,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("The source and destination must be separate, non-nested folders.");
        prefix=new DirectoryInfo(source).Name;
        if (prefix.Contains(":")) prefix=source.Substring(0,1)+"-drive";
        if (prefix.Equals(".bitburrow",StringComparison.OrdinalIgnoreCase) || prefix.Equals("Index",StringComparison.OrdinalIgnoreCase))
            prefix+="-source";
        prefix=same ? DriveSetup.Output : Path.Combine(DriveSetup.Output,prefix);
        cancel=token;
        report=update;
        inspect=classify;
        progress=current;
        catalog=new Catalog(destination);
        try {
            if (!managed || inspect==null || !source.StartsWith(destination,StringComparison.OrdinalIgnoreCase)) return;
            foreach (var row in catalog.Query(@"SELECT target FROM items WHERE target<>'' AND target NOT LIKE ?",DriveSetup.Output+@"\%"))
                legacy.Add(Path.Combine(destination,row[0]));
        } catch {catalog.Dispose();throw;}
    }

    /// Walk-only: Plan() for `from` without opening a catalog, so a quick check never holds
    /// the destination's session lock while it lists folders.
    internal Backup(string from, CancellationToken token, IEnumerable<string> legacyTargets=null)
    {
        source=Root(from);
        if (legacyTargets!=null) legacy.UnionWith(legacyTargets);
        destination="";
        prefix="";
        cancel=token;
        report=item=>{};
        progress=path=>{};
    }

    static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint)!=0)
            throw new IOException("Link or cloud placeholder skipped.");
    }

    public static string Subfolder(string root, string relative)
    {
        foreach (string part in relative.Split('\\')) {
            if (part=="" || part=="." || part==".." || part.Contains(":"))
                throw new IOException("Invalid destination path.");
            root=Path.Combine(root,part);
            Directory.CreateDirectory(root);
            RejectLink(root);
        }
        return root;
    }

    internal Action<int,int> Progress;
    internal Action<Item> FolderFound;
    /// Given the files to process, returns the ones to leave alone and their hashes: nothing about them
    /// changed since the last scan. They still count when looking for duplicates. No hash: not now.
    internal Func<List<string>,Dictionary<string,string>> Unchanged;
    internal Action<string> Kept;

    /// Folders (with a trailing slash) to leave out of the walk entirely, such as another
    /// burrow's sources. A folder that holds its own .bitburrow is always left out.
    internal readonly HashSet<string> Skip=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// A folder that is the root of another burrow (BitBurrow's own data folder sits inside it).
    internal static bool IsBurrow(string folder)
    {
        return Directory.Exists(Path.Combine(folder,".bitburrow")) || Directory.Exists(Path.Combine(folder,".stillport"));
    }

    // Keep folder entries in traversal order, including empty directories.
    // Count the same files that will be processed, without a second directory walk.
    public void Run()
    {
        if (Progress!=null) Progress(0,-1);
        var plan=Plan();
        int total=plan.Count(p=>!p.EndsWith("\\")),done=0;
        if (Progress!=null) Progress(0,total);
        var kept=Unchanged==null ? new Dictionary<string,string>() : Unchanged(plan.Where(p=>!p.EndsWith("\\")).ToList());
        foreach (var file in kept) if (file.Value!="" && !pending.ContainsKey(file.Value)) pending[file.Value]=file.Key;
        foreach (string path in plan) {
            Checkpoint();
            if (kept.ContainsKey(path)) {
                Kept(path);
                if (Progress!=null) Progress(++done,total);
                continue;
            }
            if (path.EndsWith("\\")) {
                if (FolderFound!=null) FolderFound(new Item(path.TrimEnd('\\')){RootPath=source,IsFolder=true,Status=""});
                continue;
            }
            try {
                progress(path);
                // A directory can be replaced while earlier files are scanned.
                for (var dir=new FileInfo(path).Directory;dir!=null && WithSlash(dir.FullName).Length>=source.Length;dir=dir.Parent)
                    RejectLink(dir.FullName);
                var item=new Item(path);
                ProcessNext(item,()=>Process(item,null));
                report(item);
            } catch (OperationCanceledException) {throw;}
              catch (Exception ex) {Error(path,ex);}
            if (Progress!=null) Progress(++done,total);
        }
    }

    /// The walk Run would process: folders end with a slash, files don't. Nested burrows,
    /// Skip folders, reserved names and (with folder markers) ignored folders are left out.
    internal List<string> Plan()
    {
        var plan=new List<string>();
        var todo=new Stack<string>();
        todo.Push(source);
        while (todo.Count>0) {
            Checkpoint();
            string folder=todo.Pop();
            if (!folder.EndsWith("\\")) {plan.Add(folder);continue;}
            if (folder!=source) plan.Add(folder);
            var dirs=new List<string>();
            var files=new List<string>();
            try {
                RejectLink(folder);
                if (UseFolderMarkers && File.Exists(Path.Combine(folder,".burrowignore"))) continue;
                foreach (string path in Directory.EnumerateFileSystemEntries(folder)) {
                    Checkpoint();
                    try {
                        if (UseFolderMarkers && new[]{".burrowstandalone",".burrowignore"}.Contains(Path.GetFileName(path),StringComparer.OrdinalIgnoreCase)) continue;
                        if (legacy.Contains(path) || DriveSetup.Reserved(Path.GetFileName(path))) continue;
                        RejectLink(path);
                        if (Directory.Exists(path)) {
                            // Another burrow (or one of its sources) is that burrow's business.
                            if (Skip.Contains(WithSlash(path)) || IsBurrow(path)) continue;
                            dirs.Add(WithSlash(path));
                        }
                        else files.Add(path);
                    } catch (OperationCanceledException) {throw;}
                      catch (Exception ex) {Error(path,ex);}
                }
            } catch (OperationCanceledException) {throw;}
              catch (Exception ex) {Error(folder,ex);}
            for(int i=files.Count-1;i>=0;i--) todo.Push(files[i]);
            for(int i=dirs.Count-1;i>=0;i--) todo.Push(dirs[i]);
        }
        return plan;
    }

    internal ScanControl Controls;
    void Checkpoint() {
        if (Controls!=null) Controls.Wait(cancel);
        else cancel.ThrowIfCancellationRequested();
    }
    void CommitPoint() {
        if (Controls!=null) Controls.Commit(cancel);
        else cancel.ThrowIfCancellationRequested();
    }

    void ProcessNext(Item item,Action process)
    {
        if (Controls==null && VideoChanged==null) {
            process();
            return;
        }
        var batch=cancel;
        using (var file=CancellationTokenSource.CreateLinkedTokenSource(batch)) {
            cancel=file.Token;
            try {
                if (Controls!=null) Controls.Begin(item.Source,file);
                if (FileStarted!=null) FileStarted(item.Source);
                if (VideoChanged!=null) VideoChanged(file);
                process();
            } catch (OperationCanceledException) {
                if (batch.IsCancellationRequested || !file.IsCancellationRequested) throw;
                item.Status="Skipped";
                item.Reason="Skipped this run";
                item.AnalysisReason=null;
            } finally {
                if (Controls!=null) Controls.End();
                cancel=batch;
                if (VideoChanged!=null) VideoChanged(null);
            }
        }
    }

    void Error(string path, Exception ex)
    {
        report(new Item(path){RootPath=source,Status="Error",Reason=ex.GetBaseException().Message});
    }

    public static string Digest(Stream input, CancellationToken token,ScanControl controls=null)
    {
        using (var sha=SHA256.Create()) {
            var buffer=new byte[131072];
            int count;
            while ((count=input.Read(buffer,0,buffer.Length))>0) {
                if (controls!=null) controls.Wait(token);
                token.ThrowIfCancellationRequested();
                sha.TransformBlock(buffer,0,count,null,0);
            }
            sha.TransformFinalBlock(buffer,0,0);
            return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
        }
    }

    bool Matches(string path, string hash)
    {
        if (!File.Exists(path)) return false;
        RejectLink(path);
        using (var file=File.OpenRead(path)) return Digest(file,cancel,Controls)==hash;
    }

    string Resolve(string relative) { return Resolve(destination,relative); }

    internal static string Resolve(string destination,string relative)
    {
        string full=Path.GetFullPath(Path.Combine(destination,relative));
        if (!full.StartsWith(destination,StringComparison.OrdinalIgnoreCase) || relative.Contains(":"))
            throw new IOException("Invalid catalog path.");
        for (var dir=new FileInfo(full).Directory; dir!=null && dir.FullName.Length>=destination.Length; dir=dir.Parent)
            if (dir.Exists) RejectLink(dir.FullName);
        return full;
    }

    public void Process(Item item, string choice)
    {
        if (!item.Source.StartsWith(source,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Source folder changed. Scan again.");
        item.RootPath=source;
        item.CatalogKey=managed ? DriveSetup.Encode(destination,item.Source) : item.Source;
        RejectLink(item.Source);
        using (var sourceLock=new FileLease(item.Source,cancel))
        using (var input=File.Open(item.Source,FileMode.Open,FileAccess.Read,FileShare.Read)) {
            item.Bytes=input.Length;
            string hash=Digest(input,cancel,Controls);
            if (choice!=null && hash!=item.Hash) throw new IOException("This file changed. Scan it again.");
            item.Hash=hash;
            // Recheck even for manual decisions. Another job may have
            // completed this exact source version while the row was pending.
            var existing=catalog.Query("SELECT target,tags,route FROM routed WHERE source IN (?,?) AND hash=?",item.CatalogKey,item.Source,hash).FirstOrDefault();
            if (existing!=null) {
                if (existing[0]=="") {
                    CommitPoint();
                    item.Excluded=true;
                    item.Status="Skipped";
                    Library.Observe(catalog,destination,item,input);
                    item.Reason="Excluded by you";
                    return;
                }
                if (Matches(Resolve(existing[0]),hash)) {
                    CommitPoint();
                    item.Status="Verified";
                    item.Target=Resolve(existing[0]);
                    item.Tags=existing[1];
                    item.Route=item.Reason=existing[2];
                    Library.Observe(catalog,destination,item,input);
                    return;
                }
            }
            if (choice=="Skip") {
                catalog.Record(item,"");
                item.Excluded=true;
                item.Status="Skipped";
                Library.Observe(catalog,destination,item,input);
                item.Reason="Excluded by you";
                return;
            }
            if (choice==null) {
                string other;
                bool duplicate=pending.TryGetValue(hash,out other);
                if (!duplicate) {
                    foreach (var row in catalog.Query("SELECT target,tags,route FROM routed WHERE hash=? AND target<>''",hash)) {
                        if (!Matches(Resolve(row[0]),hash)) continue;
                        other=Resolve(row[0]);
                        item.Route=row[2];
                        item.Tags=row[1];
                        duplicate=true;
                        break;
                    }
                }
                Checkpoint();
                inspect(item);
                Checkpoint();
                if (duplicate) {
                    item.Reason=("Exact duplicate of "+other + (item.Reason=="" ? "" : " • "+item.Reason));
                }
                if (item.Reason!="") {
                    CommitPoint();
                    if (!duplicate) pending[hash]=item.Source;
                    Library.Observe(catalog,destination,item,input);
                    return;
                }
            } else item.Route=choice;
            if (ScanOnly) {
                CommitPoint();
                pending[hash]=item.Source;
                item.Status="Planned";
                item.Reason=item.Route=="Files" ? Scanner.Category(item.Source) : item.Route;
                Library.Observe(catalog,destination,item,input);
                return;
            }
            Write(input,item);
            Library.Observe(catalog,destination,item,input);
        }
    }

    internal void VerifyAll()
    {
        var entries=catalog.Query(@"SELECT target,hash,max(route='Explicit') FROM routed
            WHERE target<>'' GROUP BY target,hash");
        int done=0;
        if (Progress!=null) Progress(0,entries.Count);
        foreach (var row in entries) {
            Checkpoint();
            try {
                string path=Resolve(row[0]);
                progress(path);
                var item=new Item(path);
                if (row[2]=="1") item.Route="Explicit";
                ProcessNext(item,()=>{
                    bool valid=Matches(path,row[1]);
                    CommitPoint();
                    if (!valid) throw new IOException("Missing or changed backup");
                    item.Target=path;
                    item.Bytes=new FileInfo(path).Length;
                    item.Status="Verified";
                    item.Reason="SHA-256 match";
                });
                report(item);
            } catch (OperationCanceledException) {throw;}
              catch (Exception ex) {Error(row[0],ex);}
            if (Progress!=null) Progress(++done,entries.Count);
        }
    }

    void Write(FileStream input, Item item)
    {
        if (item.Route=="Files") item.Route=Scanner.Category(item.Source);
        string relative=Path.Combine(prefix,item.Route,item.Name);
        string folder=Subfolder(destination,Path.GetDirectoryName(relative));
        string target=Path.Combine(folder,item.Name);
        for (int n=1;;n++) {
            // Reserve the actual candidate, including numbered names. A
            // literal "ride (1).jpg" can collide with a renamed "ride.jpg".
            using (var targetLock=new FileLease(target,cancel)) {
                bool exists=File.Exists(target) || Directory.Exists(target);
                if (!exists || Matches(target,item.Hash)) {
                    if (!exists) CopyVerified(input,item,folder,target);
                    else CommitPoint();
                    catalog.Record(item,target.Substring(destination.Length),!exists);
                    item.Target=target;
                    item.Status=exists ? "Verified" : "Copied";
                    item.Reason=item.Route;
                    return;
                }
            }
            target=Path.Combine(folder,Path.GetFileNameWithoutExtension(item.Name)+" ("+n+")"+Path.GetExtension(item.Name));
        }
    }

    void CopyVerified(FileStream input,Item item,string folder,string target)
    {
        string temp=Path.Combine(folder,".sp-"+Guid.NewGuid().ToString("N")+".part");
        input.Position=0;
        using (var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            try {
                var buffer=new byte[131072];
                int count;
                while ((count=input.Read(buffer,0,buffer.Length))>0) {
                    Checkpoint();
                    output.Write(buffer,0,count);
                }
                output.Flush(true);
            } catch {
                output.Close();
                File.Delete(temp);
                throw;
            }
        }
        try {
            if (!Matches(temp,item.Hash)) throw new IOException("Copy verification failed.");
            File.SetLastWriteTimeUtc(temp,File.GetLastWriteTimeUtc(item.Source));
            CommitPoint();
            File.Move(temp,target);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public void Dispose() { if (catalog!=null) catalog.Dispose(); }
}

