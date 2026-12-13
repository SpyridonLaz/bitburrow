using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

sealed class Archive
{
    public Badge FileIcon {get {return Badge.Icon(Type);}}
    public string Date {get;set;}
    public string Type {get;set;}
    public string Tags {get;set;}
    public string FileName {get;set;}
    public string Location {get;set;}
    public string Original {get;set;}
    internal string key;
    internal string hash;
    internal string relative;

    static DateTime Taken(string path,string type)
    {
        if (type=="Images") {
            try {
                using (var stream=File.OpenRead(path)) {
                    var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    var metadata=decoder.Frames[0].Metadata as BitmapMetadata;
                    DateTime date;
                    if (metadata!=null && DateTime.TryParse(metadata.DateTaken,out date)) return date;
                }
            } catch (Exception) { /* Many codecs lack EXIF support. */ }
        }
        return File.GetLastWriteTime(path);
    }

    internal static List<Archive> Read(string root,Catalog db)
    {
        db.Query("CREATE TABLE IF NOT EXISTS landscapes(hash TEXT PRIMARY KEY)");
        var entries=new List<Archive>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows=db.Query(@"SELECT target,items.hash,tags,coalesce(landscapes.hash,''),items.route,items.source
            FROM routed items LEFT JOIN landscapes ON items.hash=landscapes.hash
            WHERE target<>'' AND NOT EXISTS (SELECT 1 FROM routed private
            WHERE private.hash=items.hash AND private.route='Explicit')");
        foreach (var row in rows) {
            var path=row[0];
            if (path.Contains(":") || path.StartsWith("\\") || path.Split('\\').Contains("..") || !seen.Add(path)) continue;
            string full=Path.Combine(root,path);
            if (!File.Exists(full)) continue;
            string type=Scanner.Category(full);
            var tags=new List<string>();
            if (row[2]!="") tags.Add(row[2]);
            if (row[4]=="Motorcycles") tags.Add("Motorcycles");
            if (row[3]!="") tags.Add("Landscapes");
            entries.Add(new Archive { Location=full, relative=path, key=row[5], Original=DriveSetup.Decode(root,row[5]), FileName=Path.GetFileName(full),
                Type=type, Date=Taken(full,type).ToString("yyyy-MM-dd"), Tags=String.Join(", ",tags),hash=row[1] });
        }
        return entries.OrderByDescending(x=>x.Date).ToList();
    }

    internal IEnumerable<string> Views()
    {
        yield return @"By type\"+Type;
        if (Type!="Images" && Type!="Videos") yield break;
        yield return @"Timeline\"+Date.Substring(0,4)+"\\"+Date.Substring(5,2);
        if (Tags.Contains("Selfie") || Tags.Contains("Group photo")) yield return @"Subjects\People";
        foreach (string tag in new[]{"Selfie","Group photo","Landscapes","Motorcycles"})
            if (Tags.Contains(tag)) yield return @"Subjects\"+tag;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool CreateSymbolicLink(string link,string target,int flags);

    internal static string Export(string root,List<Archive> entries)
    {
        string folder=Backup.Subfolder(root,@".bitburrow\Index\"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,6));
        int number=0;
        foreach (var entry in entries) {
            number++;
            foreach (string view in entry.Views()) {
                string dir=Backup.Subfolder(folder,view);
                string link=Path.Combine(dir,number+" - "+entry.FileName);
                int depth=dir.Substring(root.Length).Split('\\').Length;
                string target=String.Concat(Enumerable.Repeat(@"..\",depth))+entry.relative;
                if (!CreateSymbolicLink(link,target,2) && !CreateSymbolicLink(link,target,0))
                    throw new IOException("Windows could not create a symlink. Use NTFS with symlink permission. The archive browser still works. Partial index: "+folder);
            }
        }
        return folder;
    }

    internal static void Rebuild(Window owner,string destination)
    {
        string root=Backup.Root(destination);
        using(var db=new Catalog(root)){
            var entries=Read(root,db);
            if(entries.Count==0) throw new IOException("No archived files available for indexing.");
            MessageBox.Show(owner,Export(root,entries),"New index snapshot");
        }
    }
}
