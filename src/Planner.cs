using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Xml.Linq;

sealed class Proposal
{
    internal Registered File;
    public string Source {get {return File.Location;}}
    public string Destination {get;set;}
    public string Status {get;set;}
    public string SHA256 {get {return File.Hash;}}
    public string Size {get {return StorageStats.Size(File.Bytes);}}
}

sealed class Planner
{
    internal readonly string Id=Guid.NewGuid().ToString("N");
    internal readonly List<Proposal> Rows=new List<Proposal>();
    internal readonly string Destination;
    internal readonly string Scope;
    internal Planner(IEnumerable<Registered> selection,string scope,string destination,CancellationToken cancel)
    {
        Destination=Backup.Root(destination);
        Scope=scope;
        foreach (var f in selection) {
            cancel.ThrowIfCancellationRequested();
            var branches=f.Branches.Where(b=>scope=="" || Library.Under(b,scope)).ToArray();
            string status="";
            if (f.Protection!="") status="Blocked • "+f.Protection;
            else if (branches.Length>1) status="Competing destinations • select one branch";
            else if (branches.Length==0) status="No membership";
            if (f.Protection=="") {
                try {
                    using (var lease=new FileLease(f.Location,cancel))
                    using (Recovery.Open(f,cancel)) {}
                } catch (OperationCanceledException) {throw;}
                  catch (Exception ex) {status="Blocked • "+ex.Message+" "+status;}
            }
            foreach (string branch in branches.DefaultIfEmpty("")) {
                var row=new Proposal {File=f,Status=status,Destination=""};
                try {
                    string suffix=f.DisplayName;
                    if (f.Protection.StartsWith("Folder • ")) {
                        string folder=f.Protection.Substring("Folder • ".Length);
                        suffix=Path.Combine(new DirectoryInfo(folder).Name,f.Location.Substring(folder.Length).TrimStart('\\'));
                        if (Library.Under(Destination,folder)) row.Status+=" • Destination inside group";
                    }
                    string relative=Library.Branch(branch+"\\"+suffix);
                    row.Destination=Backup.Resolve(Destination,relative);
                    if (row.Destination.Length>=260) row.Status+=" • Long path";
                    if (File.Exists(row.Destination) || Directory.Exists(row.Destination)) row.Status+=" • Occupied";
                    for (var dir=new FileInfo(row.Destination).Directory;dir!=null;dir=dir.Parent)
                        if (File.Exists(dir.FullName)) row.Status+=" • Parent is a file";
                } catch (Exception ex) {row.Status+=" • "+ex.Message;}
                Rows.Add(row);
            }
        }
        foreach (var group in Rows.GroupBy(r=>r.Destination,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1))
            foreach (var r in group) r.Status+=" • Name collision";
        foreach (var r in Rows) if (r.Status=="") r.Status="Preview only • execution locked";
    }

    internal string Summary()
    {
        long bytes=Rows.Select(x=>x.File).Distinct().Sum(x=>x.Bytes);
        int groups=Rows.Where(x=>x.File.Protection!="").Select(x=>x.File.Protection).Distinct().Count();
        int duplicates=Rows.Select(x=>x.File).Distinct().GroupBy(x=>x.Hash).Sum(g=>g.Count()-1);
        string capacity=new DriveInfo(Destination).AvailableFreeSpace<bytes ? " • Insufficient staging space" : "";
        return Rows.Select(x=>x.File).Distinct().Count()+" items   •   "+Rows.Count+" routes   •   "+
            groups+" groups or suggestions   •   "+duplicates+" duplicate hashes   •   "+
            StorageStats.Size(bytes)+" for one full staged copy"+capacity+"   •   "+Rows.Count(x=>!x.Status.StartsWith("Preview only"))+
            " routes need review   •   Independent backup unverified";
    }

    internal void Save(string root)
    {
        Recovery.Manifest(root,"preview-"+Id,new XElement("preview",new XAttribute("id",Id),
            new XAttribute("scope",Scope),new XAttribute("destination",Destination),
            new XAttribute("executable",false),Rows.Select(x=>new XElement("item",
            new XAttribute("id",x.File.Id),new XAttribute("source",x.Source),new XAttribute("sha256",x.SHA256),
            new XAttribute("target",x.Destination),new XAttribute("status",x.Status)))));
    }
}
