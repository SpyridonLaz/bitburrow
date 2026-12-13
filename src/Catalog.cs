using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;

// Each caller owns a lease. The last lease closes SQLite and the process lock.
// File I/O and inference never run inside the statement lock.
sealed class Catalog : IDisposable
{
    static readonly Dictionary<string,CatalogConnection> sessions=
        new Dictionary<string,CatalogConnection>(StringComparer.OrdinalIgnoreCase);
    readonly string root;
    CatalogConnection connection;

    public Catalog(string path)
    {
        root=Backup.Root(path);
        lock (sessions) {
            if (!sessions.TryGetValue(root,out connection)) {
                connection=new CatalogConnection(root);
                sessions.Add(root,connection);
            }
            connection.Users++;
        }
    }

    public List<string[]> Query(string sql, params string[] args)
    {
        lock (connection) return connection.Query(sql,args);
    }

    internal string Snapshot()
    {
        string folder=Backup.Subfolder(root,@".bitburrow\.snapshots");
        string target=Path.Combine(folder,Guid.NewGuid().ToString("N")+".sqlite");
        lock (connection) connection.Snapshot(target);
        return target;
    }

    internal void Transaction(Action write)
    {
        lock (connection) {
            Query("BEGIN IMMEDIATE");
            try { write(); Query("COMMIT"); }
            catch { Query("ROLLBACK"); throw; }
        }
    }

    internal void Measure(string target,long bytes)
    {
        Query("INSERT OR IGNORE INTO sizes(target,kind,bytes) VALUES(?,?,?)",
            target,Scanner.Category(target),bytes.ToString(CultureInfo.InvariantCulture));
    }

    public void Record(Item item, string target, bool copied=false)
    {
        Transaction(delegate {
            Query("INSERT OR REPLACE INTO items(source,hash,target,tags,category) VALUES(?,?,?,?,?)",
                item.CatalogKey ?? item.Source, item.Hash, target, item.Tags, item.Route);
            if (target=="") return;
            if (copied) Query("DELETE FROM sizes WHERE target=?",target);
            Measure(target,item.Bytes);
            Query("INSERT OR REPLACE INTO backup_details VALUES(?,?,?,?)",target,item.Hash,
                DriveSetup.Encode(root,item.RootPath??Path.GetDirectoryName(item.Source)),item.Reason.StartsWith("Exact duplicate")?"Exact duplicate":
                item.Reason.Contains("ID or contract")?"ID or contract":item.Route);
            if (!copied) return;
            string day=DateTime.Today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            Query("INSERT OR REPLACE INTO transfers(day,bytes) VALUES(?,coalesce((SELECT bytes FROM transfers WHERE day=?),0)+?)",
                day,day,item.Bytes.ToString(CultureInfo.InvariantCulture));
        });
    }

    public void Dispose()
    {
        lock (sessions) {
            if (connection==null) return;
            if (--connection.Users==0) {
                sessions.Remove(root);
                connection.Dispose();
            }
            connection=null;
        }
    }
}

sealed class CatalogConnection : IDisposable
{
    const string Library = "winsqlite3.dll";
    [DllImport(Library, CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int sqlite3_open16(string path, out IntPtr database);
    [DllImport(Library)] static extern int sqlite3_close(IntPtr database);
    [DllImport(Library)] static extern IntPtr sqlite3_errmsg16(IntPtr database);
    [DllImport(Library, CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport(Library, CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int sqlite3_bind_text16(IntPtr stmt, int index, string value, int length, IntPtr destroy);
    [DllImport(Library)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Library)] static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(Library)] static extern IntPtr sqlite3_column_text16(IntPtr stmt, int index);
    [DllImport(Library)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Library)] static extern IntPtr sqlite3_backup_init(IntPtr destination,string destName,IntPtr source,string sourceName);
    [DllImport(Library)] static extern int sqlite3_backup_step(IntPtr backup,int pages);
    [DllImport(Library)] static extern int sqlite3_backup_finish(IntPtr backup);

    internal void Snapshot(string target)
    {
        IntPtr copy;
        string temp=target+".part";
        using (File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {}
        int opened=sqlite3_open16(temp,out copy);
        try {
            if (opened!=0) throw new IOException("Cannot open metadata snapshot.");
            var backup=sqlite3_backup_init(copy,"main",db,"main");
            if (backup==IntPtr.Zero) throw new IOException("Cannot start metadata snapshot.");
            int result;
            try {result=sqlite3_backup_step(backup,-1);}
            finally {if (sqlite3_backup_finish(backup)!=0) throw new IOException("Metadata snapshot failed.");}
            if (result!=101) throw new IOException("Metadata snapshot incomplete.");
        } finally {if (copy!=IntPtr.Zero) sqlite3_close(copy);}
        File.Move(temp,target);
    }

    IntPtr db;
    FileStream gate;

    internal int Users;

    public CatalogConnection(string root)
    {
        string path = Backup.Subfolder(root, ".bitburrow");
        gate = File.Open(Path.Combine(path,"session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try {
            string database=Path.Combine(path,"catalog.sqlite");
            string legacy=Path.Combine(root,".stillport","catalog.sqlite");
            if (!File.Exists(database) && File.Exists(legacy)) {
                using (var prior=File.Open(Path.Combine(root,".stillport","session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
                    if (File.Exists(legacy+"-journal") || File.Exists(legacy+"-wal"))
                        throw new IOException("Close the old app after letting it recover the previous catalog.");
                    string temp=database+"."+Guid.NewGuid().ToString("N");
                    File.Copy(legacy,temp);
                    File.Move(temp,database);
                }
            }
            Check(sqlite3_open16(database, out db));
            Query("CREATE TABLE IF NOT EXISTS items(source TEXT, hash TEXT, target TEXT, tags TEXT, PRIMARY KEY(source,hash))");
            if (!Query("PRAGMA table_info(items)").Exists(column=>column[1]=="category"))
                Query("ALTER TABLE items ADD COLUMN category TEXT");
            // Pre-2.2 targets start with their category. New targets start with the source name.
            Query(@"CREATE TEMP VIEW routed AS SELECT source,hash,target,tags,
                coalesce(category,substr(target,1,instr(target,'\')-1)) AS route FROM items");
            Query("CREATE TABLE IF NOT EXISTS profiles(path TEXT PRIMARY KEY COLLATE NOCASE,interval INTEGER)");
            Query("CREATE TABLE IF NOT EXISTS repository(slot INTEGER PRIMARY KEY,uuid TEXT)");
            Query("INSERT OR IGNORE INTO repository VALUES(1,?)",Guid.NewGuid().ToString("N"));
            Query("CREATE TABLE IF NOT EXISTS history(stamp TEXT,source TEXT,result TEXT)");
            Query("CREATE TABLE IF NOT EXISTS sizes(target TEXT PRIMARY KEY COLLATE NOCASE,kind TEXT,bytes INTEGER)");
            Query("CREATE TABLE IF NOT EXISTS backup_details(target TEXT PRIMARY KEY COLLATE NOCASE,hash TEXT,folder TEXT,reason TEXT)");
            Query("CREATE TABLE IF NOT EXISTS transfers(day TEXT PRIMARY KEY,bytes INTEGER)");
            Query("CREATE INDEX IF NOT EXISTS by_hash ON items(hash)");
            Query("CREATE TABLE IF NOT EXISTS registry(id TEXT PRIMARY KEY, location TEXT UNIQUE COLLATE NOCASE, identity TEXT, hash TEXT, category TEXT, tags TEXT, bytes INTEGER, modified TEXT, visible INTEGER)");
            Query("CREATE INDEX IF NOT EXISTS by_identity ON registry(identity)");
            Query("CREATE INDEX IF NOT EXISTS registry_content ON registry(hash,category)");
            Query("CREATE TABLE IF NOT EXISTS captures(id TEXT, hash TEXT, stamp TEXT, location TEXT, object TEXT, PRIMARY KEY(id,hash))");
            Query("CREATE TABLE IF NOT EXISTS journal(job TEXT PRIMARY KEY, state TEXT, source TEXT, target TEXT, stage TEXT, hash TEXT)");
            Query("CREATE TABLE IF NOT EXISTS edits(id INTEGER PRIMARY KEY, batch TEXT, kind TEXT, subject TEXT, value TEXT, enabled INTEGER, undone INTEGER DEFAULT 0)");
            Query("CREATE INDEX IF NOT EXISTS edit_lookup ON edits(kind,subject,value,id)");
            Query(@"CREATE TEMP VIEW active_edits AS SELECT * FROM edits e
                WHERE undone=0 AND enabled=1 AND NOT EXISTS (SELECT 1 FROM edits newer
                WHERE newer.kind=e.kind AND newer.subject=e.subject AND newer.value=e.value
                AND newer.undone=0 AND newer.id>e.id)");
        } catch { Dispose(); throw; }
    }

    void Check(int status)
    {
        if (status != 0) throw new IOException("Catalog error. " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
    }

    public List<string[]> Query(string sql, params string[] args)
    {
        IntPtr statement;
        Check(sqlite3_prepare16_v2(db, sql, -1, out statement, IntPtr.Zero));
        try {
            for (int i=0; i<args.Length; ++i)
                Check(sqlite3_bind_text16(statement, i+1, args[i], -1, new IntPtr(-1)));
            var rows = new List<string[]>();
            int status;
            while ((status = sqlite3_step(statement)) == 100) {
                var values = new string[sqlite3_column_count(statement)];
                for (int i=0; i<values.Length; ++i)
                    values[i] = Marshal.PtrToStringUni(sqlite3_column_text16(statement,i));
                rows.Add(values);
            }
            if (status != 101) Check(status);
            return rows;
        } finally { sqlite3_finalize(statement); }
    }

    public void Dispose()
    {
        if (db != IntPtr.Zero) sqlite3_close(db);
        db = IntPtr.Zero;
        gate.Dispose();
    }
}
