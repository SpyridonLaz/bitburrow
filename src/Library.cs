using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

sealed class Registered
{
    internal string Id,Hash,Identity,Key;
    internal long Bytes;
    public string Name { get {return Path.GetFileName(Location);} }
    public string Alias {get;internal set;}
    public string DisplayName {get{return String.IsNullOrEmpty(Alias) ? Name : Alias;}}
    public string DirectoryName {get{return Path.GetDirectoryName(Location);}}
    public string Location {get;set;}
    public string Category {get;set;}
    public string Tags {get;set;}
    public string Protection {get;set;}
    public string GroupSize {get;set;}
    public string State {get;set;}
    public string Collections {get {return String.Join("  |  ",Branches.OrderBy(x=>x));}}
    internal readonly HashSet<string> Branches=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

static class Library
{
    [StructLayout(LayoutKind.Sequential)]
    struct Info {
        public uint attrs,createdLow,createdHigh,accessLow,accessHigh,writeLow,writeHigh,
            volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file,out Info info);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
    // Asks for no access to the content, so it works while another program has the file locked.
    // Of a link, the link's own identity. Empty when Windows won't say.
    internal static string Identity(string path)
    {
        using (var handle=CreateFile(path,0,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero))
            return handle.IsInvalid ? "" : Identity(handle);
    }
    internal static string Identity(FileStream file) { return Identity(file.SafeFileHandle); }
    static string Identity(SafeFileHandle file)
    {
        Info i;
        if (!GetFileInformationByHandle(file,out i) || i.links!=1 ||
            (i.indexLow==0 && i.indexHigh==0)) return "";
        return String.Format("{0:X8}-{1:X8}{2:X8}-{3:X8}{4:X8}",i.volume,i.indexHigh,i.indexLow,i.createdHigh,i.createdLow);
    }

    internal static void Observe(Catalog db,string root,Item item,FileStream input)
    {
        string key=DriveSetup.Encode(root,item.Source), identity=Identity(input);
        string modified=File.GetLastWriteTimeUtc(item.Source).ToString("o");
        string category=item.Route=="Files" ? Scanner.Category(item.Source) : item.Route;
        bool visible=item.Status!="Review" && item.Status!="Skipped" && category!="Explicit";
        db.Transaction(delegate {
            var old=db.Query("SELECT id,identity FROM registry WHERE location=?",key).FirstOrDefault();
            string id=old==null ? null : old[0];
            if (old!=null && old[1]!=identity) {
                // Leave the previous record and history intact for manual reconciliation.
                db.Query("UPDATE registry SET location=NULL,visible=0 WHERE id=?",id);
                id=null;
            }
            if (id==null && identity!="") {
                var possible=db.Query("SELECT id,location FROM registry WHERE identity=? AND location IS NOT NULL",identity);
                if (possible.Count==1 && !File.Exists(DriveSetup.Decode(root,possible[0][1]))) id=possible[0][0];
            }
            if (id==null) id=Guid.NewGuid().ToString("N");
            db.Query("INSERT OR REPLACE INTO registry VALUES(?,?,?,?,?,?,?,?,?)",id,key,identity,item.Hash,
                category,item.Tags,input.Length.ToString(),modified,visible?"1":"0");
        });
    }

    internal static string Branch(string value)
    {
        string path=value.Trim().Replace('/','\\');
        foreach (string part in path.Split('\\')) {
            if (part=="" || part!=part.Trim() || part.EndsWith(".") || part.Length>200 ||
                part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || DriveSetup.Reserved(part) ||
                System.Text.RegularExpressions.Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new IOException("Enter a valid collection path, for example Personal/Trips.");
        }
        return path;
    }

    internal static void Edit(Catalog db,IEnumerable<string[]> changes)
    {
        var batch=Guid.NewGuid().ToString("N");
        var rows=changes.ToList();
        if (rows.Count==0) throw new IOException("Select at least one item.");
        db.Transaction(delegate {
            db.Query("DELETE FROM edits WHERE undone=1");
            foreach (var r in rows)
                db.Query("INSERT INTO edits(batch,kind,subject,value,enabled) VALUES(?,?,?,?,?)",batch,r[0],r[1],r[2],r[3]);
        });
    }

    internal static string CheckedAlias(string value)
    {
        if(String.IsNullOrWhiteSpace(value) || value!=value.Trim() || value.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw new IOException("Enter a single filename including its extension.");
        return Branch(value);
    }

    internal static void SetAlias(Catalog db,Registered file,string value)
    {
        if(file.Protection!="") throw new IOException("Resolve group protection before renaming a member.");
        string alias=CheckedAlias(value);
        if(alias==file.DisplayName)return;
        var changes=new List<string[]>();
        if(!String.IsNullOrEmpty(file.Alias))changes.Add(new[]{"alias",file.Id,file.Alias,"0"});
        if(alias!=file.Name)changes.Add(new[]{"alias",file.Id,alias,"1"});
        Edit(db,changes);
    }

    internal static void Undo(Catalog db,bool redo)
    {
        db.Query(redo ? "UPDATE edits SET undone=0 WHERE batch=(SELECT batch FROM edits WHERE undone=1 ORDER BY id LIMIT 1)" :
            "UPDATE edits SET undone=1 WHERE batch=(SELECT batch FROM edits WHERE undone=0 ORDER BY id DESC LIMIT 1)");
    }

    internal static bool Under(string path,string parent)
    {
        return path.Equals(parent,StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(parent.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
    }

    internal static void Rename(Catalog db,string oldBranch,string newBranch)
    {
        oldBranch=Branch(oldBranch);
        newBranch=Branch(newBranch);
        if (Under(oldBranch,"Content") || Under(oldBranch,"Timeline") || Under(newBranch,oldBranch))
            throw new IOException("Choose a custom collection and a path outside that branch.");
        var changes=new List<string[]>();
        foreach (var row in db.Query("SELECT kind,subject,value FROM active_edits WHERE kind IN ('rule','include','exclude')")) {
            int column=row[0]=="rule"?1:2;
            if (!Under(row[column],oldBranch)) continue;
            changes.Add(new[]{row[0],row[1],row[2],"0"});
            row[column]=newBranch+row[column].Substring(oldBranch.Length);
            changes.Add(new[]{row[0],row[1],row[2],"1"});
        }
        Edit(db,changes);
    }

    internal static List<Registered> Read(Catalog db,string root)
    {
        var edits=db.Query("SELECT kind,subject,value FROM active_edits ORDER BY id");
        var byId=edits.ToLookup(x=>x[1]);
        var folders=edits.Where(x=>x[0]=="folder").Select(x=>DriveSetup.Decode(root,x[1])).OrderBy(x=>x.Length).ToArray();
        var rules=edits.Where(x=>x[0]=="rule").ToList();
        var list=new List<Registered>();
        var projects=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in db.Query(@"SELECT id,location,identity,hash,category,tags,bytes,modified FROM registry r
            WHERE visible=1 AND NOT EXISTS(SELECT 1 FROM routed p WHERE p.hash=r.hash AND p.route='Explicit')
            AND NOT EXISTS(SELECT 1 FROM registry v WHERE v.hash=r.hash AND v.category='Explicit')")) {
            var f=new Registered {Id=row[0],Key=row[1],Location=DriveSetup.Decode(root,row[1]),Identity=row[2],
                Hash=row[3],Category=row[4],Bytes=long.Parse(row[6]),Protection=""};
            f.State=File.Exists(f.Location) ? "Indexed" : "Unavailable";
            var mine=byId[f.Id].ToList();
            var alias=mine.LastOrDefault(x=>x[0]=="alias");
            if(alias!=null)f.Alias=CheckedAlias(alias[2]);
            var tags=new HashSet<string>(row[5].Split(',').Select(t=>t.Trim()).Where(t=>t!=""),StringComparer.OrdinalIgnoreCase);
            foreach (var edit in mine.Where(x=>x[0]=="tag")) tags.Add(edit[2]);
            f.Tags=String.Join(", ",tags);
            f.Branches.Add(@"Content\"+f.Category);
            f.Branches.Add(@"Timeline\"+row[7].Substring(0,4));
            foreach (var rule in rules)
                if (tags.Contains(rule[2]) || f.Category.Equals(rule[2],StringComparison.OrdinalIgnoreCase)) f.Branches.Add(rule[1]);
            foreach (var edit in mine.Where(x=>x[0]=="include")) f.Branches.Add(edit[2]);
            foreach (var edit in mine.Where(x=>x[0]=="exclude")) f.Branches.Remove(edit[2]);
            var folder=folders.FirstOrDefault(x=>Under(f.Location,x));
            var bundle=mine.FirstOrDefault(x=>x[0]=="bundle");
            if (folder!=null) f.Protection="Folder • "+folder;
            else if (bundle!=null) f.Protection="Bundle • "+bundle[2];
            else if (!mine.Any(x=>x[0]=="dismiss")) f.Protection=Suspect(f.Location,projects);
            list.Add(f);
        }
        foreach (var group in list.Where(f=>f.Protection.StartsWith("Folder") || f.Protection.StartsWith("Bundle")).GroupBy(f=>f.Protection)) {
            string summary=group.Count()+" indexed • "+StorageStats.Size(group.Sum(f=>f.Bytes));
            foreach (var f in group) f.GroupSize=summary;
        }
        return list;
    }

    static string Project(DirectoryInfo dir,Dictionary<string,string> cache)
    {
        if (dir==null) return "";
        string found;
        if (cache.TryGetValue(dir.FullName,out found)) return found;
        found=Directory.Exists(Path.Combine(dir.FullName,".git")) ||
            new[]{".git","composer.json","package.json","steam_appid.txt"}.Any(n=>File.Exists(Path.Combine(dir.FullName,n)))
                ? "Review • project "+dir.FullName : Project(dir.Parent,cache);
        cache.Add(dir.FullName,found);
        return found;
    }

    static string Suspect(string file,Dictionary<string,string> cache)
    {
        string project=Project(new FileInfo(file).Directory,cache);
        if (project!="") return project;
        string ext=Path.GetExtension(file).ToLowerInvariant();
        if (new[]{".srt",".ass",".vtt",".xmp",".rar",".001",".vmdk",".vhdx"}.Contains(ext) ||
            System.Text.RegularExpressions.Regex.IsMatch(file,@"(?i)\.(part\d+\.rar|r\d+|\d{3})$"))
            return "Review • possible bundle";
        string stem=Path.GetFileNameWithoutExtension(file);
        if (Scanner.Category(file)=="Videos" || new[]{".nef",".dng",".cr2",".arw",".cr3"}.Contains(ext)) {
            try {
                if (Directory.EnumerateFiles(Path.GetDirectoryName(file),stem+".*").Any(x=>
                    new[]{".srt",".ass",".vtt",".xmp"}.Contains(Path.GetExtension(x).ToLowerInvariant())))
                    return "Review • companion files";
            } catch (Exception) {return "Review • folder inaccessible";}
        }
        return "";
    }
}
