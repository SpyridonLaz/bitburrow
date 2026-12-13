#if TEST
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

// Compiled only into the test runner. Real device, metadata and recovery
// qualification must precede any production executor.
sealed class TrialMigration
{
    readonly Catalog db;
    readonly string root,sandbox;
    internal Action<string> Checkpoint;
    internal TrialMigration(Catalog db,string root,string sandbox)
    {
        this.db=db;
        this.root=Backup.Root(root);
        this.sandbox=Backup.Root(sandbox);
        var dir=new DirectoryInfo(this.sandbox);
        if (!dir.Name.StartsWith("bitburrow-",StringComparison.OrdinalIgnoreCase) || dir.Parent==null ||
            !Backup.Root(dir.Parent.FullName).Equals(Backup.Root(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase) ||
            !Library.Under(this.root,this.sandbox)) throw new IOException("Requires a temporary test repository.");
        db.Query(@"CREATE TABLE IF NOT EXISTS relocations(job TEXT PRIMARY KEY,id TEXT,source TEXT,target TEXT,
            hash TEXT,identity TEXT,quarantine TEXT,state TEXT)");
    }
    void Validate(string path)
    {
        string full=Path.GetFullPath(path);
        if (!full.StartsWith(sandbox,StringComparison.OrdinalIgnoreCase) || full!=path ||
            Library.Under(path,root)) throw new IOException("Outside disposable fixture.");
        Library.Branch(full.Substring(sandbox.Length));
        Backup.Resolve(sandbox,full.Substring(sandbox.Length));
    }
    void Step(string state)
    {
        if (Checkpoint!=null) Checkpoint(state);
    }
    internal string Move(Proposal row,bool stageCopy=false)
    {
        if (!row.Status.StartsWith("Preview only")) throw new IOException("Unresolved preview.");
        return Execute(row.File,row.Destination,stageCopy);
    }
    string Execute(Registered f,string target,bool stageCopy)
    {
        Validate(f.Location); Validate(target);
        var token=CancellationToken.None;
        string job=Guid.NewGuid().ToString("N");
        string quarantine=stageCopy ? Path.Combine(Path.GetDirectoryName(f.Location),".bitburrow",".quarantine",job) : "";
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Occupied target.");
        Recovery.Capture(db,root,f,token);
        using (var lease=new FileLease(new[]{f.Location,target},token)) {
            var current=Library.Read(db,root).SingleOrDefault(x=>x.Id==f.Id);
            if (current==null || current.Protection!="" || current.Location!=f.Location || current.Hash!=f.Hash ||
                db.Query("SELECT id FROM registry WHERE location=?",DriveSetup.Encode(root,target)).Count!=0)
                throw new IOException("Stale or protected item.");
            using (Recovery.Open(f,token)) {}
            db.Query("INSERT INTO relocations VALUES(?,?,?,?,?,?,?,'PENDING')",
                job,f.Id,f.Location,target,f.Hash,f.Identity,quarantine);
            Recovery.Manifest(root,"relocation-"+job,new XElement("relocation",new XAttribute("id",f.Id),
                new XAttribute("source",f.Location),new XAttribute("target",target),
                new XAttribute("hash",f.Hash),new XAttribute("quarantine",quarantine)));
            Step("PENDING");
            var parent=Path.GetDirectoryName(target);
            if (!Directory.Exists(parent)) Backup.Subfolder(sandbox,parent.Substring(sandbox.Length));
            Validate(target);
            if (stageCopy) {
                var stage=Path.Combine(parent,job+".part");
                db.Query("UPDATE relocations SET state='STAGING' WHERE job=?",job);
                using (var input=Recovery.Open(f,token))
                using (var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    input.CopyTo(output);
                    output.Flush(true);
                }
                Step("STAGED");
                DateTime stamp=File.GetLastWriteTimeUtc(f.Location);
                File.SetLastWriteTimeUtc(stage,stamp);
                if (!Recovery.Matches(stage,f.Hash,token) || File.GetLastWriteTimeUtc(stage)!=stamp)
                    throw new IOException("Stage mismatch.");
                db.Query("UPDATE relocations SET state='VERIFIED' WHERE job=?",job);
                Step("VERIFIED");
                File.Move(stage,target);
                if (!Recovery.Matches(target,f.Hash,token)) throw new IOException("Target mismatch.");
                db.Query("UPDATE relocations SET state='DESTINATION_COMMITTED' WHERE job=?",job);
                Step("DESTINATION_COMMITTED");
                Backup.Subfolder(Path.GetDirectoryName(f.Location),@".bitburrow\.quarantine");
                using (Recovery.Open(f,token)) {}
                if (!Recovery.Matches(target,f.Hash,token)) throw new IOException("Target changed.");
                File.Move(f.Location,quarantine);
            } else {
                using (Recovery.Open(f,token)) {}
                File.Move(f.Location,target);
            }
            Step("RENAMED");
            if (Reconcile(job)!="COMPLETED") throw new IOException("Manual reconciliation required.");
            return job;
        }
    }
    internal string Reconcile(string job)
    {
        var r=db.Query("SELECT id,source,target,hash,identity,quarantine,state FROM relocations WHERE job=?",job).Single();
        Validate(r[1]); Validate(r[2]);
        if (r[6]=="COMPLETED") return r[6];
        string state="NEEDS_RECOVERY";
        if (!File.Exists(r[1]) && !Directory.Exists(r[1]) && Recovery.Matches(r[2],r[3],CancellationToken.None) &&
            (r[5]=="" || Recovery.Matches(r[5],r[3],CancellationToken.None))) {
            using (var file=File.OpenRead(r[2])) {
                string identity=Library.Identity(file);
                if (identity!="" && (r[5]!="" || identity==r[4]) && Backup.Digest(file,CancellationToken.None)==r[3]) {
                    db.Transaction(delegate {
                        if (db.Query("SELECT id FROM registry WHERE id=? AND location=? AND hash=?",
                            r[0],DriveSetup.Encode(root,r[1]),r[3]).Count!=1) return;
                        db.Query("UPDATE registry SET location=?,identity=? WHERE id=?",DriveSetup.Encode(root,r[2]),identity,r[0]);
                        db.Query("UPDATE relocations SET state='COMPLETED' WHERE job=?",job);
                        state="COMPLETED";
                    });
                }
            }
        }
        if (state!="COMPLETED") db.Query("UPDATE relocations SET state=? WHERE job=?",state,job);
        return state;
    }
    internal string Undo(string job)
    {
        var r=db.Query("SELECT id,source,target,hash,quarantine FROM relocations WHERE job=? AND state='COMPLETED'",job).Single();
        var file=Library.Read(db,root).SingleOrDefault(x=>x.Id==r[0]);
        if (file==null || file.Location!=r[2] || file.Hash!=r[3]) throw new IOException("Location or hash changed.");
        return Execute(file,r[1],r[4]!="");
    }
}
#endif
