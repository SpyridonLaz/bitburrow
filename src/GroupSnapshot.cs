using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Xml.Linq;
using System.Threading;
using System.Xml;

static class GroupSnapshot
{
    static IEnumerable<string> Walk(string dir,CancellationToken cancel)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(dir)) {
            cancel.ThrowIfCancellationRequested();
            var attrs=File.GetAttributes(path);
            if ((attrs&FileAttributes.ReparsePoint)!=0 || DriveSetup.Reserved(Path.GetFileName(path)))
                throw new IOException("Reserved directory or link in group. Snapshot blocked.");
            yield return path;
            if ((attrs&FileAttributes.Directory)!=0)
                foreach (string child in Walk(path,cancel)) yield return child;
        }
    }

    internal static string Capture(Catalog db,string root,Registered member,CancellationToken token)
    {
        bool folder=member.Protection.StartsWith("Folder • ");
        if (!folder && !member.Protection.StartsWith("Bundle • ")) throw new IOException("Choose a protected folder or bundle member.");
        string basePath=Backup.Root(folder ? member.Protection.Substring("Folder • ".Length) : Path.GetDirectoryName(member.Location));
        if (Library.Under(root,basePath)) throw new IOException("Group contains the repository.");
        var files=Library.Read(db,root).Where(f=>f.Protection==member.Protection).ToArray();
        if (!files.Any(f=>f.Id==member.Id) || files.Any(f=>!Library.Under(f.Location,basePath)))
            throw new IOException("Group membership changed. Refresh first.");
        if (!folder && files.Length!=db.Query("SELECT subject FROM active_edits WHERE kind='bundle' AND value=?",
            member.Protection.Substring("Bundle • ".Length)).Count) throw new IOException("Incomplete bundle.");
        var paths=files.Select(f=>f.Location).ToArray();
        using (var lease=new FileLease(folder?new[]{basePath}:paths,token)) {
            var tree=folder?Walk(basePath,token).ToArray():paths;
            var expected=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
            if (!expected.SetEquals(tree.Where(File.Exists))) throw new IOException("Missing, private or unindexed members. Group capture blocked.");
            var xml=new XElement("group",new XAttribute("source",basePath),new XAttribute("utc",DateTime.UtcNow.ToString("o")),
                new XAttribute("mode",folder?"folder":"bundle"));
            foreach (var dir in tree.Where(Directory.Exists))
                xml.Add(new XElement("directory",new XAttribute("path",Library.Branch(dir.Substring(basePath.Length)))));
            foreach (var f in files) {
                token.ThrowIfCancellationRequested();
                Recovery.CaptureLocked(db,root,f,token);
                xml.Add(new XElement("file",new XAttribute("id",f.Id),new XAttribute("path",Library.Branch(f.Location.Substring(basePath.Length))),
                    new XAttribute("sha256",f.Hash),new XAttribute("bytes",f.Bytes),new XAttribute("modified",File.GetLastWriteTimeUtc(f.Location).ToString("o"))));
            }
            foreach (var f in files) using (Recovery.Open(f,token)) {}
            if (folder && !new HashSet<string>(tree).SetEquals(Walk(basePath,token))) throw new IOException("Group changed during capture.");
            string name="group-"+Guid.NewGuid().ToString("N");
            Recovery.Manifest(root,name,xml);
            return Path.Combine(root,@".bitburrow\.manifests",name+".xml");
        }
    }

    internal static void Restore(Catalog db,string root,string manifest,string newDirectory,CancellationToken token)
    {
        string parent=Backup.Root(Path.GetDirectoryName(newDirectory));
        string name=Library.Branch(Path.GetFileName(newDirectory));
        string dest=Path.Combine(parent,name);
        if (File.Exists(dest) || Directory.Exists(dest)) throw new IOException("Choose a new folder name.");
        XElement group;
        using (var reader=XmlReader.Create(manifest,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=64000000}))
            group=XElement.Load(reader);
        if (group.Name!="group" || !group.Elements("file").Any()) throw new IOException("Invalid group manifest.");
        var job=Guid.NewGuid().ToString("N");
        string stage=Path.Combine(parent,".bitburrow-"+job+".part");
        using (var lease=new FileLease(dest,token)) {
            db.Query("INSERT INTO journal VALUES(?,'STAGING',?,?,?,'group')",job,manifest,dest,stage);
            if (Directory.Exists(stage)) throw new IOException("Staging path occupied.");
            Directory.CreateDirectory(stage);
            foreach (var dir in group.Elements("directory"))
                Backup.Subfolder(stage,Library.Branch((string)dir.Attribute("path")));
            foreach (var file in group.Elements("file")) {
                token.ThrowIfCancellationRequested();
                string path=Library.Branch((string)file.Attribute("path"));
                string hash=(string)file.Attribute("sha256");
                if (!System.Text.RegularExpressions.Regex.IsMatch(hash??"","^[0-9a-f]{64}$")) throw new IOException("Invalid hash.");
                string target=Path.Combine(stage,path);
                string source=Backup.Resolve(root,@".bitburrow\.versions\"+hash);
                if (!Recovery.Matches(source,hash,token)) throw new IOException("Group version missing or damaged.");
                using (var input=File.OpenRead(source))
                using (var output=File.Open(target,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    input.CopyTo(output);
                    output.Flush(true);
                }
                File.SetLastWriteTimeUtc(target,XmlConvert.ToDateTime((string)file.Attribute("modified"),XmlDateTimeSerializationMode.Utc));
                if (!Recovery.Matches(target,hash,token)) throw new IOException("Group restore verification failed.");
            }
            db.Query("UPDATE journal SET state='VERIFIED' WHERE job=?",job);
            token.ThrowIfCancellationRequested();
            Directory.Move(stage,dest);
            db.Query("UPDATE journal SET state='COMPLETED' WHERE job=?",job);
        }
    }
}
