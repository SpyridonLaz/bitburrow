using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using System.Xml;
using System.Text.RegularExpressions;
using System.Collections.Generic;

sealed class VersionRow
{
    public string Observed {get;set;}
    public string Hash {get;set;}
    public string Storage {get;set;}
    internal string Relative;
    internal string OriginalName;
}

static class Recovery
{
    internal static VersionRow FromManifest(string root,string path)
    {
        root=Backup.Root(root);
        string name=Path.GetFileName(path);
        string expected=Backup.Resolve(root,Path.Combine(@".bitburrow\.manifests",name));
        if (!String.Equals(expected,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(name,@"^version-[a-fA-F0-9]{32}\.xml\z") ||
            (File.GetAttributes(expected)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Choose a version manifest in this repository.");
        XElement xml;
        try {
            using (var reader=XmlReader.Create(expected,new XmlReaderSettings {
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=65536}))
                xml=XElement.Load(reader);
        } catch (XmlException ex) {throw new IOException("Unreadable version manifest.",ex);}
        string hash=(string)xml.Attribute("sha256")??"";
        string relative=@".bitburrow\.versions\"+hash;
        string original=(string)xml.Attribute("source");
        if (xml.Name!="version" || !Regex.IsMatch(hash,@"\A[0-9a-f]{64}\z") ||
            (string)xml.Attribute("object")!=relative || String.IsNullOrWhiteSpace(original))
            throw new IOException("Invalid version mapping.");
        return new VersionRow {Hash=hash,Relative=relative,Storage="Manifest",Observed=(string)xml.Attribute("utc"),
            OriginalName=Library.Branch(Path.GetFileName(original))};
    }

    internal static void Resume(Catalog db,string root,string job,CancellationToken cancel)
    {
        if (!Regex.IsMatch(job??"",@"\A[0-9a-f]{32}\z")) throw new IOException("Invalid job ID.");
        var row=db.Query("SELECT target,stage,hash FROM journal WHERE job=? AND state='VERIFIED'",job).SingleOrDefault();
        if (row==null || !Regex.IsMatch(row[2]??"",@"\A[0-9a-f]{64}\z"))
            throw new IOException("Only a verified single-file copy can resume.");
        string target=row[0],stage=row[1],hash=row[2];
        string folder=Path.GetDirectoryName(target);
        string store=Path.Combine(Backup.Root(root),@".bitburrow\.versions");
        if (String.Equals(folder,store,StringComparison.OrdinalIgnoreCase)) {
            if (target!=Backup.Resolve(root,@".bitburrow\.versions\"+hash)) throw new IOException("Invalid version path.");
        } else if (target!=Path.Combine(Backup.Root(folder),Library.Branch(Path.GetFileName(target))))
            throw new IOException("Invalid restore destination.");
        if (stage!=Path.Combine(folder,".bitburrow-"+job+".part")) throw new IOException("Unexpected staging path.");
        using (var lease=new FileLease(new[]{target,stage},cancel)) {
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Destination occupied. No changes made.");
            if (!Matches(stage,hash,cancel)) throw new IOException("Staged copy missing or damaged.");
            cancel.ThrowIfCancellationRequested();
            File.Move(stage,target);
            if (!Matches(target,hash,CancellationToken.None)) throw new IOException("Published file needs review.");
            db.Query("UPDATE journal SET state='COMPLETED' WHERE job=?",job);
        }
    }

    internal static FileStream Open(Registered f,CancellationToken cancel)
    {
        Backup.Root(Path.GetDirectoryName(f.Location));
        var attrs=File.GetAttributes(f.Location);
        if ((attrs & (FileAttributes.ReparsePoint|FileAttributes.SparseFile|FileAttributes.Encrypted|FileAttributes.System))!=0)
            throw new IOException("Special file needs review.");
        var file=File.OpenRead(f.Location);
        try {
            if (f.Identity=="" || f.Identity!=Library.Identity(file) || f.Bytes!=file.Length || Backup.Digest(file,cancel)!=f.Hash)
                throw new IOException("Identity or contents changed, or multiple links found. Rescan before proceeding.");
            file.Position=0;
            return file;
        } catch {file.Dispose();throw;}
    }

    internal static bool Matches(string path,string hash,CancellationToken token)
    {
        if (!File.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) return false;
        using (var stream=File.OpenRead(path)) return Backup.Digest(stream,token)==hash;
    }

    internal static void Manifest(string root,string name,XElement xml)
    {
        string directory=Backup.Subfolder(root,@".bitburrow\.manifests");
        string path=Path.Combine(directory,name+".xml");
        string temp=Path.Combine(directory,Guid.NewGuid().ToString("N")+".part");
        using (var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            xml.Save(stream);
            stream.Flush(true);
        }
        File.Move(temp,path);
    }

    // Only publishes new files. A failed operation stays in the journal; its staging file is kept only once verified.
    internal static void Publish(Catalog db,FileStream input,string target,string hash,CancellationToken token)
    {
        string job=Guid.NewGuid().ToString("N");
        string stage=Path.Combine(Path.GetDirectoryName(target),".bitburrow-"+job+".part");
        using (var lease=new FileLease(target,token)) {
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Destination occupied. Choose a new name.");
            db.Query("INSERT INTO journal VALUES(?,'PENDING',?,?,?,?)",job,input.Name,target,stage,hash);
            db.Query("UPDATE journal SET state='STAGING' WHERE job=?",job);
            try {
                using (var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    input.Position=0;
                    var buffer=new byte[131072];
                    int n;
                    while ((n=input.Read(buffer,0,buffer.Length))>0) {
                        token.ThrowIfCancellationRequested();
                        output.Write(buffer,0,n);
                    }
                    output.Flush(true);
                }
                if (!Matches(stage,hash,token)) throw new IOException("Staged copy failed verification.");
            } catch {
                // An unverified partial copy is worthless, and a run that goes on would pile them up.
                // The journal entry stays, so the failure can still be found.
                try {File.Delete(stage);} catch (IOException) {} catch (UnauthorizedAccessException) {}
                throw;
            }
            db.Query("UPDATE journal SET state='VERIFIED' WHERE job=?",job);
            token.ThrowIfCancellationRequested();
            File.Move(stage,target);
            if (!Matches(target,hash,CancellationToken.None)) throw new IOException("Published copy failed verification.");
            db.Query("UPDATE journal SET state='COMPLETED' WHERE job=?",job);
        }
    }

    internal static void Capture(Catalog db,string root,Registered f,CancellationToken token)
    {
        using (var lease=new FileLease(f.Location,token))
            CaptureLocked(db,root,f,token);
    }

    internal static void CaptureLocked(Catalog db,string root,Registered f,CancellationToken token)
    {
        using (var input=Open(f,token)) {
            string dir=Backup.Subfolder(root,@".bitburrow\.versions");
            string target=Path.Combine(dir,f.Hash);
            if (!Matches(target,f.Hash,token)) Publish(db,input,target,f.Hash,token);
            var stamp=DateTime.UtcNow.ToString("o");
            string relative=target.Substring(root.Length);
            if (db.Query("SELECT id FROM captures WHERE id=? AND hash=? AND location=?",f.Id,f.Hash,f.Key).Count!=0) return;
            Manifest(root,"version-"+Guid.NewGuid().ToString("N"),new XElement("version",
                new XAttribute("id",f.Id),new XAttribute("source",f.Location),new XAttribute("sha256",f.Hash),
                new XAttribute("object",relative),new XAttribute("bytes",f.Bytes),new XAttribute("utc",stamp)));
            db.Query("INSERT OR IGNORE INTO captures VALUES(?,?,?,?,?)",f.Id,f.Hash,stamp,f.Key,relative);
        }
    }

    internal static List<VersionRow> Versions(Catalog db,Registered f)
    {
        var list=db.Query("SELECT stamp,hash,object FROM captures WHERE id=? ORDER BY stamp DESC",f.Id)
            .Select(r=>new VersionRow {Observed=r[0],Hash=r[1],Relative=r[2],Storage="Snapshot"}).ToList();
        foreach (var row in db.Query(@"SELECT hash,target FROM routed r WHERE source IN (?,?) AND target<>''
            AND NOT EXISTS(SELECT 1 FROM routed p WHERE p.hash=r.hash AND p.route='Explicit')",f.Key,f.Location))
            list.Add(new VersionRow {Observed="Path match only",Hash=row[0],Relative=row[1],Storage="Backup"});
        return list;
    }

    internal static void Restore(Catalog db,string root,VersionRow version,string output,CancellationToken token)
    {
        string folder=Backup.Root(Path.GetDirectoryName(output));
        string name=Library.Branch(Path.GetFileName(output));
        string source=Backup.Resolve(root,version.Relative);
        if ((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0) throw new IOException("Linked version blocked.");
        using (var input=File.OpenRead(source)) {
            if (Backup.Digest(input,token)!=version.Hash) throw new IOException("Version damaged. Restore stopped.");
            Publish(db,input,Path.Combine(folder,name),version.Hash,token);
        }
    }

    internal static IEnumerable<string> Pending(Catalog db)
    {
        foreach (var row in db.Query("SELECT state,target,stage FROM journal WHERE state<>'COMPLETED'"))
            yield return row[0]+"  •  "+row[1]+"  •  Staging: "+row[2];
    }

    internal static void Reconcile(Catalog db,string root,CancellationToken cancel)
    {
        foreach (var row in db.Query("SELECT job,target,stage,hash FROM journal WHERE state<>'COMPLETED'")) {
            cancel.ThrowIfCancellationRequested();
            if (row[3]=="group") continue;
            string target=row[1],stage=row[2];
            // Only inspect local journal destinations, and never retry writes automatically.
            if (!Library.Under(target,root) || !Library.Under(stage,root) || target.Contains("..") || stage.Contains("..")) continue;
            try {
                Backup.Resolve(root,target.Substring(root.Length));
                Backup.Resolve(root,stage.Substring(root.Length));
                using (var lease=new FileLease(new[]{target,stage},cancel)) {
                    if (Matches(target,row[3],cancel) && !File.Exists(stage) && !Directory.Exists(stage))
                        db.Query("UPDATE journal SET state='COMPLETED' WHERE job=?",row[0]);
                }
            } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
    }
}
