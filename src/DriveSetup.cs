using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

static class DriveSetup
{
    const string Settings=@"Software\bitburrow";
    static readonly string[] Places={"Directory","Drive",@"Directory\Background"};
    static readonly string[] Folders={
        "Add as backup source","Start backup","Scan without copying","Configure backup rules",
        "View backup history","Remove from backup sources","Back up here","Treat as single item"};
    static readonly string[] Drives={
        "Initialize backup drive","Back up all registered sources","Browse archive","Rebuild index",
        "Verify backup integrity","Manage backup sources","Add this drive as source","Start backup of this drive"};
    static readonly string[] FolderActions={"add","start","scan","rules","history","remove","here","protect"};
    static readonly string[] DriveActions={"init","all","archive","index","verify","manage","add","start"};

    internal const string Output=@".bitburrow\Backup";
    internal static bool Reserved(string name)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(name,@"^\.(bitburrow|sp)-[a-f0-9]{32}\.part$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
        return new[]{".bitburrow",".stillport","$RECYCLE.BIN","System Volume Information"}.Contains(name,StringComparer.OrdinalIgnoreCase);
    }

    internal static string Id(string root)
    {
        string path=Path.Combine(root,".bitburrow","drive.id");
        if (!File.Exists(path)) return "";
        Guid id;
        if (!Guid.TryParse(File.ReadAllText(path).Trim(),out id))
            throw new IOException("Invalid BitBurrow drive identity.");
        return id.ToString("D");
    }

    internal static string Initialize(string root)
    {
        root=Backup.Root(root);
        using (var db=new Catalog(root)) {
            string id=Id(root);
            Backup.Subfolder(root,Output);
            if (id!="") return id;
            id=Guid.NewGuid().ToString("D");
            var path=Path.Combine(root,".bitburrow","drive.id");
            string temp=path+"."+id;
            File.WriteAllText(temp,id);
            File.Move(temp,path);
            return id;
        }
    }

    internal static string Encode(string root,string path)
    {
        return path.StartsWith(root,StringComparison.OrdinalIgnoreCase) ? "@\\"+path.Substring(root.Length) : path;
    }
    internal static string Decode(string root,string path)
    {
        if (!path.StartsWith("@\\")) return path;
        string decoded=Path.GetFullPath(Path.Combine(root,path.Substring(2)));
        if (!decoded.StartsWith(root,StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid relative source.");
        return decoded;
    }
    internal static void Remember(string root)
    {
        root=Backup.Root(root);
        var id=Id(root);
        if (id=="") throw new IOException("Initialize this destination first.");
        using (var key=Registry.CurrentUser.CreateSubKey(Settings)) {
            key.SetValue("Root",root);
            key.SetValue("DriveId",id);
        }
    }

    internal static string DefaultRoot()
    {
        using (var key=Registry.CurrentUser.OpenSubKey(Settings)) {
            if (key==null) return "";
            string root=key.GetValue("Root","") as string;
            string id=key.GetValue("DriveId","") as string;
            if (String.IsNullOrEmpty(id) || String.IsNullOrEmpty(root)) return "";
            foreach (var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed || d.DriveType==DriveType.Removable)) {
                string candidate=Path.Combine(drive.Name,root.Substring(3));
                try {
                    if (Id(candidate)==id) return Backup.Root(candidate);
                } catch (IOException) {} catch (UnauthorizedAccessException) {}
            }
            return "";
        }
    }

    static string Menu(string place) {return @"Software\Classes\"+place+@"\shell\bitburrow.LocalBackup";}
    internal static bool Enabled()
    {
        using (var key=Registry.CurrentUser.OpenSubKey(Menu("Directory"))) return key!=null;
    }

    internal static string Command(string exe,string action,string place)
    {
        return "\""+exe+"\" --"+action+" \""+(place.EndsWith("Background") ? "%V" : "%1")+"\\.\"";
    }

    internal static void Integration(bool enable)
    {
        string exe=Assembly.GetExecutingAssembly().Location;
        const string here=@"Software\Classes\Directory\Background\shell\bitburrow.BackUpHere";
        Registry.CurrentUser.DeleteSubKeyTree(here,false);
        foreach (var place in Places) {
            if (!enable) {
                Registry.CurrentUser.DeleteSubKeyTree(Menu(place),false);
                continue;
            }
            bool drive=place=="Drive";
            var labels=drive ? Drives : Folders;
            var actions=drive ? DriveActions : FolderActions;
            using (var menu=Registry.CurrentUser.CreateSubKey(Menu(place))) {
                menu.SetValue("MUIVerb","BitBurrow");
                menu.SetValue("Icon","\""+exe+"\",0");
                menu.SetValue("SubCommands","");
                for (int i=0;i<actions.Length;i++) {
                    using (var verb=menu.CreateSubKey(@"shell\"+i.ToString("D2")+actions[i])) {
                        verb.SetValue("MUIVerb",labels[i]);
                        using (var command=verb.CreateSubKey("command"))
                            command.SetValue("",Command(exe,actions[i],place));
                    }
                }
            }
        }
    }

    internal static List<string[]> Profiles(string root)
    {
        root=Backup.Root(root);
        if (Id(root)=="") throw new IOException("Select an initialized backup drive.");
        using (var db=new Catalog(root)) {
            var entries=db.Query("SELECT path,interval FROM profiles ORDER BY path");
            foreach (var row in entries) row[0]=Decode(root,row[0]);
            return entries;
        }
    }

    internal static int Interval(string root,string source,int fallback)
    {
        var match=Profiles(root).FirstOrDefault(row=>row[0].Equals(source,StringComparison.OrdinalIgnoreCase));
        return match==null ? fallback : Seconds(match[1]);
    }
    internal static int Seconds(string value) {return value=="1" ? 1 : value=="15" ? 15 : 5;}

    internal static void Save(string root,string source,int seconds,bool remove)
    {
        root=Backup.Root(root);
        if (Id(root)=="") throw new IOException("Initialize your backup drive first.");
        source=remove ? Path.GetFullPath(source).TrimEnd('\\')+"\\" : Backup.Root(source);
        if (source.StartsWith(root,StringComparison.OrdinalIgnoreCase) && Reserved(source.Substring(root.Length).Split('\\')[0]))
            throw new IOException("Select a folder outside the reserved output directories.");
        if (root.Length>source.Length && root.StartsWith(source,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a destination outside the source or use exactly the same root.");
        using (var db=new Catalog(root)) {
            var path=Encode(root,source);
            if (remove) db.Query("DELETE FROM profiles WHERE path=?",path);
            else db.Query("INSERT OR REPLACE INTO profiles VALUES(?,?)",path,seconds.ToString());
        }
    }
}
