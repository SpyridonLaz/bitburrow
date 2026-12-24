using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Windows;

using Windows.Foundation;
using Windows.Media.Editing;
using Windows.Media.Transcoding;
using Windows.Storage;

class Tests
{
    static string root=Path.Combine(Path.GetTempPath(),"bitburrow-"+Guid.NewGuid().ToString("N"));
    static string source=Path.Combine(root,"my photos");
    static string drive=Path.Combine(root,"backup");
    static CancellationToken none=CancellationToken.None;
    static List<Item> Scan()
    {
        var list=new List<Item>();
        using (var scanner=new Scanner(none,5))
        using (var engine=new Backup(source,drive,none,scanner.Inspect,list.Add,s=>{})) engine.Run();
        return list;
    }
    static void Check(bool success,string name)
    {
        if (!success) throw new Exception(name);
        Console.WriteLine("OK "+name);
    }
    static void RefusesIO(Action action,string label)
    {
        bool refused=false;
        try { action(); } catch (IOException) { refused=true; }
        Check(refused,label);
    }

    static void IndexOnly(string input,string output)
    {
        using (var scan=new Backup(input,output,none,x=>{},x=>{
            if (x.Status=="Error") throw new IOException(x.Reason);
        },s=>{})) {
            scan.ScanOnly=true;
            scan.Run();
        }
    }

    static void CollectionTests()
    {
        string input=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"library input")).FullName);
        string repo=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"library database")).FullName);
        string output=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"library plan")).FullName);
        string file=Path.Combine(input,"Notes.txt");
        File.WriteAllText(file,"original");
        DateTime mod=File.GetLastWriteTimeUtc(file);
        IndexOnly(input,repo);
        string id;
        using (var db=new Catalog(repo)) {
            var f=Library.Read(db,repo).Single();
            id=f.Id;
            Check(f.Location==file && f.Identity!="" && db.Query("SELECT * FROM items").Count==0,
                "A01 scan records identity without backing up content");
            string branch=Library.Branch("Personal/Trips");
            Check(branch==@"Personal\Trips" && !Library.Under(@"Personal\Trips2",branch),"A04 exact branch boundaries");
            Library.Edit(db,new[]{new[]{"include",id,branch,"1"},new[]{"tag",id,"travel","1"},
                new[]{"rule",@"Trips\2026","Travel","1"}});
            f=Library.Read(db,repo).Single();
            Check(f.Branches.Contains(branch) && f.Branches.Contains(@"Trips\2026") &&
                f.Branches.Contains(@"Content\Documents"),"A02 coexisting manual, tag and type memberships");
            Check(File.ReadAllText(file)=="original" && File.GetLastWriteTimeUtc(file)==mod &&
                Directory.GetFileSystemEntries(input).Single()==file,"A01 virtual changes preserve the original");
            Library.Undo(db,false);
            f=Library.Read(db,repo).Single();
            Check(!f.Branches.Contains(branch) && f.Tags=="" && !f.Branches.Contains(@"Trips\2026"),"A01 atomic virtual undo");
            Library.Undo(db,true);
            f=Library.Read(db,repo).Single();
            Check(f.Tags=="travel" && f.Branches.Contains(branch) && f.Branches.Contains(@"Trips\2026"),"A01 atomic virtual redo");
            Library.Rename(db,"Personal","Journal");
            var restructured=Library.Read(db,repo).Single();
            Check(restructured.Branches.Contains(@"Journal\Trips") && !restructured.Branches.Contains(branch) &&
                restructured.Location==file && File.ReadAllText(file)=="original","A01 branch rename carries children without moving originals");
            Library.Undo(db,false);
            Check(Library.Read(db,repo).Single().Branches.Contains(branch),"A01 undo branch rename");
            RefusesIO(()=>Library.Rename(db,"Personal",@"Personal\Nested"),"A01 recursive branch rename refused");
            string copy=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"catalog clone")).FullName);
            File.Copy(db.Snapshot(),Path.Combine(Backup.Subfolder(copy,".bitburrow"),"catalog.sqlite"));
            using (var snapshot=new Catalog(copy))
                Check(snapshot.Query("PRAGMA integrity_check").Single()[0]=="ok" &&
                    Library.Read(snapshot,copy).Single().Id==id && Library.Read(snapshot,copy).Single().Branches.Contains(branch),
                    "A20 catalog snapshot reopens independently with registry and edits");
            var scoped=new Planner(new[]{f},"Personal",output,none);
            Check(scoped.Rows.Single().Destination==Path.Combine(output,branch,f.Name) &&
                !Directory.EnumerateFileSystemEntries(output).Any(),"A04 dry run selects only requested branch without creating targets");
            var all=new Planner(new[]{f},"",output,none);
            Check(all.Rows.Count==f.Branches.Count && all.Rows.All(r=>r.Status.Contains("Competing")),
                "A05 all competing paths reported");
            scoped.Save(repo);
            var preview=System.Xml.Linq.XElement.Load(Path.Combine(repo,@".bitburrow\.manifests","preview-"+scoped.Id+".xml"));
            Check(!(bool)preview.Attribute("executable") && (string)preview.Element("item").Attribute("sha256")==f.Hash,
                "A04 exported dry run marked non-executable with a fingerprint");
            Check(scoped.Summary().Contains("Independent backup unverified"),"A24 no unearned independent recovery claim");
            Library.Edit(db,new[]{new[]{"exclude",id,@"Trips\2026","1"}});
        }
        string renamed=Path.Combine(input,"Updated.txt");
        File.Move(file,renamed);
        IndexOnly(input,repo);
        using (var db=new Catalog(repo)) {
            var f=Library.Read(db,repo).Single();
            Check(f.Location==renamed && f.Id==id && f.Tags=="travel" && f.Branches.Contains(@"Personal\Trips")
                && !f.Branches.Contains(@"Trips\2026"),"A03 rescan after rename preserves ID and overrides");
            File.WriteAllText(renamed,"replaced");
            Check(new Planner(new[]{f},"Content",output,none).Rows.Single().Status.Contains("Blocked"),
                "A12 same-length edit invalidates original fingerprint");
            Check(!Recovery.Versions(db,f).Any(),"A19 no fabricated versions after unobserved edits");
            string away=Path.Combine(root,"offline source");
            Directory.Move(input.TrimEnd('\\'),away);
            Check(Library.Read(db,repo).Single().State=="Unavailable","A21 unavailable source remains registered");
            Directory.Move(away,input.TrimEnd('\\'));
            IndexOnly(input,repo);
            var current=Library.Read(db,repo).Single();
            Check(current.Id==id && current.Hash!=f.Hash && current.Tags=="travel","A03 content update retains identity");
            Directory.CreateDirectory(Path.Combine(output,"Content","Documents"));
            var target=Path.Combine(output,"Content","Documents",current.Name);
            File.WriteAllText(target,"occupied");
            Check(new Planner(new[]{current},"Content",output,none).Rows.Single().Status.Contains("Occupied") &&
                File.ReadAllText(target)=="occupied","A13 existing destination detected and preserved");
            string sibling=Directory.CreateDirectory(Path.Combine(input,"sibling")).FullName;
            File.WriteAllText(Path.Combine(sibling,"updated.TXT"),"different");
            IndexOnly(input,repo);
            var collision=new Planner(Library.Read(db,repo),"Content",output,none);
            Check(collision.Rows.Count==2 && collision.Rows.All(r=>r.Status.Contains("collision")),"A29 case-insensitive destination collision");
        }
        foreach (var invalid in new[]{"","..","../escape","A//B","F:/x","a./b","A/CON.txt","x/.bitburrow","NUL","a?b",new string('b',260)})
            RefusesIO(()=>Library.Branch(invalid),"A29 unsafe path rejected: "+invalid.Substring(0,Math.Min(16,invalid.Length)));
    }

    static void ProtectionTests()
    {
        string input=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"group input")).FullName);
        string repo=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"group repo")).FullName);
        string outer=Backup.Root(Directory.CreateDirectory(Path.Combine(input,"project")).FullName);
        string inner=Backup.Root(Directory.CreateDirectory(Path.Combine(outer,"assets")).FullName);
        Directory.CreateDirectory(Path.Combine(outer,".git"));
        Directory.CreateDirectory(Path.Combine(inner,"empty"));
        File.WriteAllText(Path.Combine(inner,"cover.jpg"),"cover bytes");
        File.WriteAllText(Path.Combine(input,"film.mkv"),"movie");
        File.WriteAllText(Path.Combine(input,"film.en.srt"),"subtitle");
        File.WriteAllText(Path.Combine(input,"notes.txt"),"independent");
        IndexOnly(input,repo);
        using (var db=new Catalog(repo)) {
            var files=Library.Read(db,repo);
            Check(files.Single(x=>x.Name=="cover.jpg").Protection.Contains("project"),"A06 project marker triggers review");
            var movie=files.Where(f=>f.Name.StartsWith("film.")).ToArray();
            Check(movie.Length==2 && movie.All(f=>f.Protection.StartsWith("Review")),"A08 movie and companion file detection");
            Library.Edit(db,movie.Select(x=>new[]{"bundle",x.Id,"movie-group","1"}));
            files=Library.Read(db,repo);
            Check(files.Count(x=>x.Protection.Contains("movie-group"))==2 &&
                files.Single(x=>x.Name=="notes.txt").Protection=="","A08 explicit bundle excludes unrelated neighbor");
            string bundle=GroupSnapshot.Capture(db,repo,files.Single(f=>f.Name=="film.mkv"),none);
            string playback=Path.Combine(root,"recovered-bundle");
            GroupSnapshot.Restore(db,repo,bundle,playback,none);
            Check(Directory.GetFiles(playback).Length==2 && File.ReadAllText(Path.Combine(playback,"film.mkv"))=="movie" &&
                File.ReadAllText(Path.Combine(playback,"film.en.srt"))=="subtitle" && !File.Exists(Path.Combine(playback,"notes.txt")),
                "A08 restored bundle includes only its members");
            Library.Edit(db,new[]{new[]{"folder",inner,"inner-id","1"},new[]{"folder",outer,"outer-id","1"}});
            files=Library.Read(db,repo);
            var image=files.Single(x=>x.Name=="cover.jpg");
            Check(image.Protection.EndsWith(outer),"A30 outer protection takes precedence");
            var preview=new Planner(new[]{image},@"Content\Images",repo,none);
            Check(preview.Rows.Single().Status.StartsWith("Blocked") && File.Exists(image.Location),"A07 protected image extraction blocked");
            File.WriteAllText(Path.Combine(inner,"late.bin"),"new member");
            RefusesIO(()=>GroupSnapshot.Capture(db,repo,image,none),"A09 stale folder capture refused before rescan");
            IndexOnly(input,repo);
            Check(Library.Read(db,repo).Single(x=>x.Name=="late.bin").Protection.EndsWith(outer),"A09 new descendants inherit protection");
            Library.Edit(db,new[]{new[]{"folder",outer,"outer-id","0"}});
            Check(Library.Read(db,repo).Single(x=>x.Name=="late.bin").Protection.EndsWith(inner),"A30 removing outer protection preserves inner");
            Library.Undo(db,false);
            Check(Library.Read(db,repo).Single(x=>x.Name=="late.bin").Protection.EndsWith(outer),"A06 unprotect can be undone");
            string snapshot=GroupSnapshot.Capture(db,repo,image,none);
            string recovered=Path.Combine(root,"recovered-project");
            GroupSnapshot.Restore(db,repo,snapshot,recovered,none);
            Check(Directory.Exists(Path.Combine(recovered,".git")) && Directory.Exists(Path.Combine(recovered,"assets","empty")) &&
                File.ReadAllText(Path.Combine(recovered,"assets","cover.jpg"))=="cover bytes" &&
                File.ReadAllText(Path.Combine(recovered,"assets","late.bin"))=="new member","A06 nested relative paths and empty directories restored");
            RefusesIO(()=>GroupSnapshot.Restore(db,repo,snapshot,recovered,none),"A16 group restore never merges an occupied target");
            var manifest=System.Xml.Linq.XElement.Load(snapshot);
            string lastObject=Path.Combine(repo,@".bitburrow\.versions",(string)manifest.Elements("file").Last().Attribute("sha256"));
            File.Move(lastObject,lastObject+".unavailable");
            string incomplete=Path.Combine(root,"failed-project");
            RefusesIO(()=>GroupSnapshot.Restore(db,repo,snapshot,incomplete,none),"A10 missing last group member blocks publication");
            Check(!Directory.Exists(incomplete) && File.ReadAllText(Path.Combine(inner,"cover.jpg"))=="cover bytes" &&
                File.ReadAllText(Path.Combine(inner,"late.bin"))=="new member" && Recovery.Pending(db).Any(x=>x.Contains(incomplete)),
                "A10 incomplete restore leaves originals intact and staged operation discoverable");
        }
    }

    static void VersionTests()
    {
        string input=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"version input")).FullName);
        string repo=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"version repo")).FullName);
        string output=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"restore output")).FullName);
        string file=Path.Combine(input,"document.txt");
        File.WriteAllText(file,"old");
        IndexOnly(input,repo);
        string objectPath;
        using (var db=new Catalog(repo)) {
            var prev=Library.Read(db,repo).Single();
            Recovery.Capture(db,repo,prev,none);
            Recovery.Capture(db,repo,prev,none);
            var v1=Recovery.Versions(db,prev).Single();
            objectPath=Path.Combine(repo,v1.Relative);
            Check(File.ReadAllText(objectPath)=="old" && Recovery.Matches(objectPath,prev.Hash,none),"A18 deduplicated verified baseline");
            db.Query("UPDATE journal SET state='VERIFIED' WHERE target=?",objectPath);
            Check(Recovery.Pending(db).Single().Contains(objectPath),"A14 simulated interruption after publication");
            Recovery.Reconcile(db,repo,none);
            Recovery.Reconcile(db,repo,none);
            Check(!Recovery.Pending(db).Any() && Recovery.Matches(objectPath,prev.Hash,none),
                "A14 reconciles matching published version idempotently");
            File.WriteAllText(file,"new");
            RefusesIO(()=>Recovery.Capture(db,repo,prev,none),"A12 stale capture refused");
            IndexOnly(input,repo);
            var current=Library.Read(db,repo).Single();
            Recovery.Capture(db,repo,current,none);
            RefusesIO(()=>Recovery.Restore(db,repo,v1,file,none),"A16 occupied restore path refused");
            Check(File.ReadAllText(file)=="new","A17 restore preserves external edits");
            var restored=Path.Combine(output,"old.txt");
            Recovery.Restore(db,repo,v1,restored,none);
            Check(File.ReadAllText(restored)=="old" && Recovery.Versions(db,current).Count==2 &&
                !Recovery.Pending(db).Any(),"A18 restored bytes match with both versions retained");
            File.WriteAllText(restored,"edited copy");
            Check(File.ReadAllText(objectPath)=="old","A18 restored content is independent of historical bytes");
            string bad=Path.Combine(output,"bad.txt");
            using (var inputFile=File.OpenRead(file))
                RefusesIO(()=>Recovery.Publish(db,inputFile,bad,prev.Hash,none),"A11 staged digest mismatch blocked");
            Check(!File.Exists(bad) && File.ReadAllText(file)=="new" &&
                Recovery.Pending(db).Single().Contains(bad),"A15 failed staging is discoverable without source loss");
            File.WriteAllText(objectPath,"corruption");
            RefusesIO(()=>Recovery.Restore(db,repo,v1,bad,none),"A11 damaged snapshot refused before restore");
            Check(!File.Exists(bad),"A11 damaged snapshot produced no target");
        }
        using (var reopened=new Catalog(repo))
            Check(Recovery.Pending(reopened).Single().Contains("bad.txt"),"A15 journal survives catalog reopen");
        var mappings=Directory.GetFiles(Path.Combine(repo,@".bitburrow\.manifests"),"version-*.xml")
            .Select(x=>System.Xml.Linq.XElement.Load(x)).Where(x=>(string)x.Attribute("source")==file).ToList();
        Check(File.ReadAllText(file)=="new" && mappings.Any(m=>File.ReadAllText(Path.Combine(repo,(string)m.Attribute("object")))=="new"),
            "A20 source and version mapping can be read independently of the catalog");
    }

    static void RecoveryRestartTests()
    {
        string input=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"res-in")).FullName);
        string repo=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"res-db")).FullName);
        string file=Path.Combine(input,"page.txt");
        File.WriteAllText(file,"baseline");
        IndexOnly(input,repo);
        string hash;
        using (var db=new Catalog(repo)) {
            var f=Library.Read(db,repo).Single();
            hash=f.Hash;
            Recovery.Capture(db,repo,f,none);
            db.Query("DELETE FROM captures");
            Check(!Recovery.Versions(db,f).Any(),"A20 lost version metadata fixture has no catalog fallback");
        }
        File.WriteAllText(file,"current");
        string manifestDir=Path.Combine(repo,@".bitburrow\.manifests");
        string manifest=Directory.GetFiles(manifestDir,"version-*.xml").Single();
        using (var db=new Catalog(repo)) {
            var recovered=Recovery.FromManifest(repo,manifest);
            string output=Path.Combine(repo,"recovered.txt");
            Recovery.Restore(db,repo,recovered,output,none);
            Check(recovered.Hash==hash && File.ReadAllText(output)=="baseline" && File.ReadAllText(file)=="current",
                "A20 manifest restores previous bytes without capture rows or source mutation");
            foreach (string field in new[]{"sha256","object"}) {
                var invalid=System.Xml.Linq.XElement.Load(manifest);
                invalid.SetAttributeValue(field,@"..\..\"+hash);
                string path=Path.Combine(manifestDir,"version-"+(field=="sha256"?"1":"2").PadLeft(32,'0')+".xml");
                invalid.Save(path);
                RefusesIO(()=>Recovery.FromManifest(repo,path),"A26 manifest traversal rejected in "+field);
            }
            string outside=Path.Combine(input,Path.GetFileName(manifest));
            File.Copy(manifest,outside);
            RefusesIO(()=>Recovery.FromManifest(repo,outside),"A26 copied manifest outside repository rejected");
            foreach (var scenario in new[]{"ready","damaged","occupied"}) {
                string job=Guid.NewGuid().ToString("N");
                string target=Path.Combine(repo,scenario+".txt");
                string stage=Path.Combine(repo,".bitburrow-"+job+".part");
                File.WriteAllText(stage,scenario=="damaged"?"tampered":"baseline");
                if (scenario=="occupied") File.WriteAllText(target,"unrelated");
                db.Query("INSERT INTO journal(job,state,source,target,stage,hash) VALUES(?,'VERIFIED',?,?,?,?)",
                    job,Path.Combine(repo,recovered.Relative),target,stage,hash);
                if (scenario=="ready") {
                    Recovery.Resume(db,repo,job,none);
                    Check(File.ReadAllText(target)=="baseline" && !File.Exists(stage) &&
                        db.Query("SELECT state FROM journal WHERE job=?",job).Single()[0]=="COMPLETED",
                        "A15 resume publishes verified stage and completes journal");
                } else {
                    RefusesIO(()=>Recovery.Resume(db,repo,job,none),"A15 resume rejects "+scenario+" job");
                    Check((scenario=="occupied"?File.ReadAllText(target)=="unrelated":!File.Exists(target)) &&
                        db.Query("SELECT state FROM journal WHERE job=?",job).Single()[0]!="COMPLETED",
                        "A15 failed resume preserves target state for "+scenario);
                }
            }
        }
    }

    static void OrganizerTests(App app)
    {
        var owner=app.Window;
        string input=Directory.CreateDirectory(Path.Combine(root,"ui input")).FullName;
        string repo=Directory.CreateDirectory(Path.Combine(root,"ui destination")).FullName;
        string target=Directory.CreateDirectory(Path.Combine(root,"ui proposed")).FullName;
        File.WriteAllText(Path.Combine(input,"Book.txt"),"fixture");
        ((TextBox)owner.FindName("SourceFolder")).Text=input;
        ((TextBox)owner.FindName("Destination")).Text=repo;
        var overview=(ComboBox)owner.FindName("Overview");
        Check(overview.SelectedIndex==0,"backup coverage is default overview");
        using (var reached=new ManualResetEventSlim())
        using (var resume=new ManualResetEventSlim()) {
            app.ScanCheckpoint=entry=>{
                reached.Set();
                if (!resume.Wait(20000)) throw new TimeoutException("Test scan stalled");
            };
            try {
                Press(owner,"ScanVirtual");
                PumpUntil(owner,()=>reached.IsSet);
                Check(overview.SelectedIndex==2,"overview switches to progress while fixture scan is held");
            } finally {app.ScanCheckpoint=null;resume.Set();}
            PumpUntil(owner,()=>((ProgressBar)owner.FindName("Busy")).Visibility!=Visibility.Visible);
        }
        Check(overview.SelectedIndex==0,"completed scan returns to coverage");
        Check(!Directory.Exists(Path.Combine(repo,DriveSetup.Output)),"A01 Scan only button creates no backup payload");
        Press(owner,"Organize");
        var host=(ContentControl)owner.FindName("PageHost");
        PumpUntil(owner,()=>host.Content is UserControl && ((UserControl)host.Content).IsLoaded);
        var page=(UserControl)host.Content;
        Check(host.IsVisible && owner.OwnedWindows.Count==0,"organizer opens inline from main window");
        var files=(DataGrid)page.FindName("Files");
        PumpUntil(owner,()=>files.Items.Count==1 && files.SelectedIndex==0);
        Check(files.ContextMenu.Items.Count>0,"A01 organizer loads embedded XAML, index, auto-selection and actions");
        ((TextBox)page.FindName("Value")).Text="sample";
        Press(page,"Tag");
        Check(((Registered)files.Items[0]).Tags=="sample","A03 organizer adds tag");
        Press(page,"Undo");
        Check(((Registered)files.Items[0]).Tags=="","A01 organizer reverses virtual edit");
        Press(page,"Redo");
        Check(((Registered)files.Items[0]).Tags=="sample","A01 organizer repeats virtual edit");
        var tree=(TreeView)page.FindName("Tree");
        Check(tree.Items.Count==2 && ((TreeViewItem)tree.Items[0]).Items.Count==1,"physical source tree alongside collections");
        Press(page,"Locate");
        owner.UpdateLayout();
        Check((string)((TreeViewItem)tree.SelectedItem).Tag=="|"+input && files.SelectedItems.Count==1,
            "Locate selects the original containing folder and file");
        Press(page,"Favorite");
        owner.UpdateLayout();
        var favorites=((TreeViewItem)tree.Items[1]).Items.Cast<TreeViewItem>().Single(node=>(string)node.Tag=="Favorites");
        favorites.IsSelected=true;
        owner.UpdateLayout();
        Check(files.Items.Count==1 && ((Registered)files.Items[0]).Branches.Contains("Favorites") &&
            File.ReadAllText(Path.Combine(input,"Book.txt"))=="fixture","Favorites links the indexed member without modifying its source");
        Press(page,"Locate");
        owner.UpdateLayout();
        Check((string)((TreeViewItem)tree.SelectedItem).Tag=="|"+input &&
            ((Registered)files.SelectedItem).Location==Path.Combine(input,"Book.txt"),"Locate follows a favorite back to its physical file");
        ((TextBox)page.FindName("Target")).Text=target;
        Press(page,"PlanAll");
        PumpUntil(owner,()=>!((Button)page.FindName("StopJob")).IsEnabled);
        var routes=(DataGrid)page.FindName("Routes");
        Check(routes.Items.Count>=2 && !Directory.EnumerateFileSystemEntries(target).Any(),"A05 competing dry-run routes appear in organizer without writing files");
        Press(owner,"Workspace");
        owner.UpdateLayout();
        Check(!host.IsVisible && ((DataGrid)owner.FindName("Rows")).IsVisible,"return to workspace from organizer");
    }

    static void ExclusionTests()
    {
        string input=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"exclude input")).FullName);
        string repo=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"exclude repo")).FullName);
        string file=Path.Combine(input,"private.txt");
        File.WriteAllText(file,"sensitive");
        Item held=null;
        using (var scan=new Backup(input,repo,none,x=>x.Reason="held",x=>held=x,s=>{})) {
            scan.Run();
            scan.Process(held,"Skip");
        }
        File.WriteAllText(file,"unrelated edit");
        IndexOnly(input,repo);
        using (var db=new Catalog(repo))
            Check(Library.Read(db,repo).Count==1,"changed content reevaluated after exclusion");
        File.WriteAllText(file,"sensitive");
        IndexOnly(input,repo);
        using (var db=new Catalog(repo))
            Check(!Library.Read(db,repo).Any(),"reverted excluded content hides earlier visible revision");
    }

    static void TrialTests()
    {
        string input=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"trial-in")).FullName);
        string repo=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"trial-db")).FullName);
        string output=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"trial-out")).FullName);
        string[] names={"move","stage","stale","conflict","modified","blocked","race","tamper","drift","crash","stopped"};
        foreach (var name in names) File.WriteAllText(Path.Combine(input,name+".txt"),name);
        IndexOnly(input,repo);
        string interrupted,interruptedId,interruptedTarget,stopped;
        using (var db=new Catalog(repo)) {
            RefusesIO(()=>new TrialMigration(db,repo,input),"trial executor refuses non-sandbox root");
            var trial=new TrialMigration(db,repo,root);
            var entries=Library.Read(db,repo);
            var f=entries.Single(x=>x.Name=="move.txt");
            Library.Edit(db,new[]{new[]{"include",f.Id,@"Personal\Trips","1"}});
            var preview=new Planner(Library.Read(db,repo),"Content",output,none);
            Func<string,Proposal> row=name=>preview.Rows.Single(x=>x.File.Name==name+".txt");
            var move=row("move");
            string job=trial.Move(move);
            var after=Library.Read(db,repo).Single(x=>x.Id==f.Id);
            Check(File.ReadAllText(move.Destination)=="move" && !File.Exists(move.Source) &&
                after.Location==move.Destination && after.Branches.Contains(@"Personal\Trips") &&
                entries.Where(x=>x.Id!=f.Id).All(x=>File.Exists(x.Location)),"A04 trial moves selected item and retains other memberships");
            string reverse=trial.Undo(job);
            Check(File.ReadAllText(move.Source)=="move" && !File.Exists(move.Destination),"A16 inverse transaction restores original");
            trial.Undo(reverse);
            Check(File.ReadAllText(move.Destination)=="move" && !File.Exists(move.Source),"A16 inverse of undo replays migration");
            var stage=row("stage");
            var staged=trial.Move(stage,true);
            var quarantine=db.Query("SELECT quarantine FROM relocations WHERE job=?",staged).Single()[0];
            Check(File.ReadAllText(quarantine)=="stage" && File.ReadAllText(stage.Destination)=="stage" &&
                !File.Exists(stage.Source),"A15 staged trial keeps a verified quarantine copy");
            trial.Undo(staged);
            Check(File.ReadAllText(stage.Source)=="stage" && File.ReadAllText(quarantine)=="stage","A16 staged undo retains quarantine");
            var stale=row("stale");
            File.WriteAllText(stale.Source,"other");
            RefusesIO(()=>trial.Move(stale),"A12 stale migration refused");
            Check(File.ReadAllText(stale.Source)=="other" && !File.Exists(stale.Destination),"A12 stale source untouched");
            var conflict=row("conflict");
            var conflictJob=trial.Move(conflict);
            File.WriteAllText(conflict.Source,"intruder");
            RefusesIO(()=>trial.Undo(conflictJob),"A16 undo blocked when source reoccupied");
            Check(File.ReadAllText(conflict.Source)=="intruder" && File.ReadAllText(conflict.Destination)=="conflict",
                "A16 both files survive undo conflict");
            var modified=row("modified");
            var modifiedJob=trial.Move(modified);
            File.WriteAllText(modified.Destination,"external");
            RefusesIO(()=>trial.Undo(modifiedJob),"A17 edited destination blocks undo");
            Check(File.ReadAllText(modified.Destination)=="external" && !File.Exists(modified.Source),"A17 external edit preserved");
            var blocked=row("blocked");
            Library.Edit(db,new[]{new[]{"folder",input,"tree","1"}});
            RefusesIO(()=>trial.Move(blocked),"A07 protection added after preview blocks migration");
            Library.Undo(db,false);
            var race=row("race");
            trial.Checkpoint=s=>{if (s=="VERIFIED") File.WriteAllText(race.Destination,"another writer");};
            RefusesIO(()=>trial.Move(race,true),"A13 late target cannot be overwritten");
            Check(File.ReadAllText(race.Destination)=="another writer" && File.ReadAllText(race.Source)=="race",
                "A13 source and late target remain intact");
            var tamper=row("tamper");
            trial.Checkpoint=s=>{if (s=="STAGED") {
                string key=db.Query("SELECT job FROM relocations WHERE target=?",tamper.Destination).Single()[0];
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(tamper.Destination),key+".part"),"damaged");
            }};
            RefusesIO(()=>trial.Move(tamper,true),"A11 staged corruption blocks publish");
            Check(File.ReadAllText(tamper.Source)=="tamper" && !File.Exists(tamper.Destination),"A11 no original loss after corruption");
            var drift=row("drift");
            trial.Checkpoint=s=>{if (s=="DESTINATION_COMMITTED") File.WriteAllText(drift.Source,"external");};
            RefusesIO(()=>trial.Move(drift,true),"A12 last-moment change blocks quarantine");
            Check(File.ReadAllText(drift.Source)=="external" && File.ReadAllText(drift.Destination)=="drift",
                "A12 both versions retained after changed source");
            var crash=row("crash");
            trial.Checkpoint=s=>{if (s=="RENAMED") throw new IOException("injected crash");};
            RefusesIO(()=>trial.Move(crash),"A14 simulated interruption after rename");
            interrupted=db.Query("SELECT job FROM relocations WHERE target=?",crash.Destination).Single()[0];
            interruptedId=crash.File.Id;
            interruptedTarget=crash.Destination;
            Check(File.Exists(interruptedTarget) && Library.Read(db,repo).Single(x=>x.Id==interruptedId).Location==crash.Source,
                "A14 database commit deliberately absent after rename");
            var stop=row("stopped");
            trial.Checkpoint=s=>{if (s=="STAGED") throw new IOException("injected disconnect");};
            RefusesIO(()=>trial.Move(stop,true),"A15 simulated disconnect after stage");
            stopped=db.Query("SELECT job FROM relocations WHERE target=?",stop.Destination).Single()[0];
            Check(File.ReadAllText(stop.Source)=="stopped" && !File.Exists(stop.Destination),"A15 interruption leaves source intact");
        }
        using (var db=new Catalog(repo)) {
            var resumed=new TrialMigration(db,repo,root);
            Check(resumed.Reconcile(interrupted)=="COMPLETED" && resumed.Reconcile(interrupted)=="COMPLETED" &&
                Library.Read(db,repo).Single(x=>x.Id==interruptedId).Location==interruptedTarget,
                "A14 catalog reopen and idempotent reconciliation after rename");
            Check(resumed.Reconcile(stopped)=="NEEDS_RECOVERY" && File.ReadAllText(Path.Combine(input,"stopped.txt"))=="stopped",
                "A15 reopened partial job needs review");
        }
        using (var group=new FileLease(input,none))
        using (var timeout=new CancellationTokenSource(300)) {
            bool blocked=false;
            using (var other=new FileLease(output,none)) {
                try { using (var child=new FileLease(Path.Combine(input,"nested","member.txt"),timeout.Token)) {} }
                catch (OperationCanceledException) { blocked=true; }
            }
            Check(blocked,"A23 A30 group lease blocks nested children and permits unrelated work");
        }
    }

    static void GroupStatsTests()
    {
        string input=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"stats-input")).FullName);
        string repo=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"stats-storage")).FullName);
        string book=Path.Combine(input,"Book.TXT");
        File.WriteAllText(book,"content");
        using (var backup=new Backup(input,repo,none,x=>x.Tags="Travel, Trip",item=>{},s=>{})) backup.Run();
        File.WriteAllText(Path.Combine(input,"pending.txt"),"uncopied");
        File.WriteAllText(Path.Combine(input,"review.txt"),"held");
        using (var scan=new Backup(input,repo,none,x=>{if(x.Name=="review.txt")x.Reason="held";},x=>{},s=>{})) {
            scan.ScanOnly=true;
            scan.Run();
        }
        using (var db=new Catalog(repo)) {
            var file=Library.Read(db,repo).Single(f=>f.Location==book);
            Library.Edit(db,new[]{new[]{"tag",file.Id,"travel","1"},new[]{"tag",file.Id,"Manual","1"}});
        }
        Func<int,StorageStats> read=group=>{
            var stats=new StorageStats {Group=group};
            stats.Read(repo,none);
            return stats;
        };
        var type=read(0);
        Check(type.Covered==1 && type.Pending==1 && type.Held==1,"coverage separates copied, pending and held files");
        Check(type.Types[2]==7 && type.Types.Sum()==7,"type totals include only copied bytes");
        Check(read(1).Groups["Documents"]==7,"reason statistics use recorded routing");
        var tags=read(2);
        Check(tags.Groups.Count==3 && tags.Groups["Travel"]==7 && tags.Groups["Trip"]==7 &&
            tags.Groups["Manual"]==7 && tags.Types.Sum()==7,"automatic and manual tags overlap without double-counting repeated labels");
        Check(read(3).Groups["Latest indexed version"]==7,"status identifies backed-up latest version");
        Check(read(4).Groups.Single().Key.TrimEnd('\\')==input.TrimEnd('\\'),"source statistics identify the original root");
        Check(read(5).Groups[".txt"]==7,"extension statistics normalize case");
        File.WriteAllText(book,"updated");
        IndexOnly(input,repo);
        Check(read(3).Groups["Earlier version"]==7 && !read(2).Groups.ContainsKey("Manual"),
            "older backup versions exclude later manual tags");
    }

    static void WatchTests()
    {
        string folder=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"watched")).FullName);
        string nested=Directory.CreateDirectory(Path.Combine(folder,"nested")).FullName;
        var excluded=new[]{".bitburrow",".stillport"}.Select(n=>Directory.CreateDirectory(Path.Combine(folder,n)).FullName).ToArray();
        string file=Path.Combine(nested,"test.txt"),renamed=Path.Combine(nested,"renamed.txt");
        var events=new System.Collections.Concurrent.ConcurrentQueue<string[]>();
        using (var watch=new SourceWatch(folder,(kind,path,old)=>events.Enqueue(new[]{kind,path,old}))) {
            foreach (string dir in excluded) File.WriteAllText(Path.Combine(dir,"ignore.txt"),"internal");
            File.WriteAllText(Path.Combine(folder,".bitburrow-"+Guid.NewGuid().ToString("N")+".part"),"transient");
            File.WriteAllText(Path.Combine(folder,".sp-"+Guid.NewGuid().ToString("N")+".part"),"transient");
            File.WriteAllText(file,"first");
            Check(SpinWait.SpinUntil(()=>events.Any(x=>x[0]=="Added" && x[1]==file),5000),"watch reports nested source addition");
            File.AppendAllText(file," edit");
            Check(SpinWait.SpinUntil(()=>events.Any(x=>x[0]=="Modified" && x[1]==file),5000),"watch reports source edits");
            File.Move(file,renamed);
            Check(SpinWait.SpinUntil(()=>events.Any(x=>x[0]=="Renamed" && x[1]==renamed && x[2]==file),5000),
                "watch reports rename with previous path");
            File.Delete(renamed);
            Check(SpinWait.SpinUntil(()=>events.Any(x=>x[0]=="Removed" && x[1]==renamed),5000),"watch reports source removal");
            Check(!events.Any(x=>x[1].EndsWith(".part") || excluded.Any(d=>Library.Under(x[1],d))),
                "watch ignores managed repositories and staging files");
        }
    }

    static void PlanTests()
    {
        string top=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"plan top")).FullName);
        Func<string,string> dir=n=>Backup.Root(Directory.CreateDirectory(Path.Combine(top,n)).FullName);
        string photos=dir("Photos"),photos2=dir("Photos2"),skipped=dir("Skipme"),nested=dir("Nested"),plain=dir("Plain");
        Directory.CreateDirectory(Path.Combine(nested,".bitburrow"));
        File.WriteAllText(Path.Combine(nested,"inner.txt"),"x");
        File.WriteAllText(Path.Combine(photos,"a.txt"),"a");
        File.WriteAllText(Path.Combine(photos2,"b.txt"),"b");
        File.WriteAllText(Path.Combine(skipped,"c.txt"),"c");
        File.WriteAllText(Path.Combine(plain,"d.txt"),"d");
        File.WriteAllText(Path.Combine(top,"top.txt"),"t");
        Check(Backup.IsBurrow(nested) && !Backup.IsBurrow(plain),"IsBurrow detects a folder holding .bitburrow");
        string old=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"plan old")).FullName);
        Directory.CreateDirectory(Path.Combine(old,".stillport"));
        Check(Backup.IsBurrow(old),"IsBurrow detects a folder holding .stillport");
        string repo=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"plan repo")).FullName);
        List<string> files;
        using (var b=new Backup(top,repo,none,x=>{},x=>{},s=>{})) {
            b.Skip.Add(skipped);
            b.Skip.Add(photos.ToUpperInvariant());
            files=b.Plan().Where(p=>!p.EndsWith("\\")).Select(Path.GetFileName).OrderBy(x=>x).ToList();
            var all=b.Plan();
            Check(!all.Any(p=>p.StartsWith(nested,StringComparison.OrdinalIgnoreCase)),"plan leaves out a nested burrow entirely");
            Check(!all.Any(p=>p.StartsWith(skipped,StringComparison.OrdinalIgnoreCase)),"plan leaves out a Skip folder entirely");
            Check(all.Contains(photos2) && files.Contains("b.txt"),"plan keeps a sibling sharing a prefix with a Skip folder");
            Check(!files.Contains("a.txt"),"plan skip match ignores case");
            Check(files.SequenceEqual(new[]{"b.txt","d.txt","top.txt"}),"plan lists the remaining files");
        }
        // The scan root itself is never left out, even when it holds .bitburrow (back up here).
        string here=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"plan here")).FullName);
        DriveSetup.Initialize(here);
        File.WriteAllText(Path.Combine(here,"h.txt"),"h");
        using (var b=new Backup(here,here,none,x=>{},x=>{},s=>{}))
            Check(b.Plan().Any(p=>Path.GetFileName(p)=="h.txt"),"plan still walks a root that holds its own .bitburrow");
        var reported=new List<string>();
        using (var b=new Backup(top,repo,none,x=>{},x=>reported.Add(x.Name),s=>{})) {
            b.ScanOnly=true;
            b.Skip.Add(skipped);
            b.Run();
        }
        Check(reported.OrderBy(x=>x).SequenceEqual(new[]{"a.txt","b.txt","d.txt","top.txt"}),"run reports the planned files only");
    }

    static void ScheduleTests()
    {
        string config=Path.Combine(root,"schedule.xml");
        string input=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"auto input")).FullName);
        string output=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"auto output")).FullName);
        File.WriteAllText(Path.Combine(input,"test.txt"),"scheduled copy");
        var book=new ScheduleBook(config);
        var now=new DateTime(2026,12,12,8,59,0);
        Check(book.Slot(now)==now.Date.AddHours(-3) && book.Slot(now.AddMinutes(1))==now.Date.AddHours(9) &&
              book.Slot(now.Date.AddHours(21))==now.Date.AddHours(21),"two daily local time slots");
        var pair=new Pair {Id=DriveSetup.Initialize(output),Source=input,Destination=output,Seconds=5,Last=now};
        book.Entries.Add(pair);
        book.Save();
        book=new ScheduleBook(config);
        pair=book.Entries.Single();
        Check(pair.Enabled && pair.Last<book.Slot(now.AddMinutes(1)),"saved job due on schedule");
        var result=pair.Run(pair.Locate(),none);
        Check(result.Contains("1 copied") && File.Exists(Path.Combine(output,DriveSetup.Output,"auto input","Documents","test.txt")),"scheduled backup through real engine");
        pair.Last=book.Slot(now.AddMinutes(1));
        book.Save();
        Check(new ScheduleBook(config).Entries.Single().Last==book.Slot(now.AddHours(1)),"same slot suppressed after restart");
        bool blocked=false;
        try { pair.Run(input,none); } catch (IOException) {blocked=true;}
        Check(blocked,"reject wrong destination identity");
        foreach (bool value in new[]{true,false}) {
            book.Notify=value;
            book.HideNames=!value;
            book.Entries.Single().Watch=value;
            book.Save();
            var reopened=new ScheduleBook(config);
            Check(reopened.Notify==value && reopened.HideNames!=value && reopened.Entries.Single().Watch==value,
                "watch, notification and privacy settings round trip: "+value);
        }
    }

    static void DriveTests()
    {
        string driveRoot=Backup.Root(Directory.CreateDirectory(Path.Combine(root,"portable HDD")).FullName);
        File.WriteAllText(Path.Combine(driveRoot,"loose.txt"),"loose");
        foreach (var name in new[]{"Backup","Index","nested"}) {
            string sub=Directory.CreateDirectory(Path.Combine(driveRoot,name)).FullName;
            File.WriteAllText(Path.Combine(sub,"same.txt"),name);
        }
        string oldRoot=Directory.CreateDirectory(Path.Combine(root,"previous")).FullName;
        using (var old=new Catalog(oldRoot))
            old.Query("INSERT INTO items(source,hash,target,tags) VALUES('previous','abc','Images\\a.jpg','')");
        Directory.Move(Path.Combine(oldRoot,".bitburrow"),Path.Combine(oldRoot,".stillport"));
        using (var migrated=new Catalog(oldRoot))
            Check(migrated.Query("SELECT hash FROM items WHERE source='previous'").Count==1 &&
                File.Exists(Path.Combine(oldRoot,".stillport","catalog.sqlite")),"old catalog imported without moving it");
        Directory.CreateDirectory(Path.Combine(driveRoot,".stillport"));
        File.WriteAllText(Path.Combine(driveRoot,".stillport","ignore.txt"),"old state");
        string id=DriveSetup.Initialize(driveRoot);
        Check(id==DriveSetup.Initialize(driveRoot),"stable drive ID");
        DriveSetup.Save(driveRoot,driveRoot,15,false);
        Check(DriveSetup.Profiles(driveRoot).Single()[0]==driveRoot && DriveSetup.Interval(driveRoot,driveRoot,1)==15,"drive profile round trip");
        string saved=DriveSetup.Encode(driveRoot,Path.Combine(driveRoot,"nested"));
        Check(DriveSetup.Decode(Backup.Root(source),saved)==Path.Combine(source,"nested"),"relative drive source follows remount");
        var list=new List<Item>();
        using (var backup=new Backup(driveRoot,driveRoot,none,x=>{},list.Add,s=>{})) {
            backup.ScanOnly=true;
            backup.Run();
        }
        Check(list.Count==4 && list.All(x=>x.Status=="Planned") && !Directory.Exists(Path.Combine(driveRoot,DriveSetup.Output,"Documents")),"dry run creates no payload");
        list.Clear();
        using (var backup=new Backup(driveRoot,driveRoot,none,x=>{},list.Add,s=>{})) backup.Run();
        Check(list.Count==4 && list.All(x=>x.Status=="Copied" && File.Exists(x.Source) &&
            x.Target.StartsWith(Path.Combine(driveRoot,DriveSetup.Output,"Documents"))),"loose files and ordinary Backup and Index folders included");
        list.Clear();
        using (var backup=new Backup(driveRoot,driveRoot,none,x=>{},list.Add,s=>{})) backup.Run();
        Check(list.Count==4 && list.All(x=>x.Status=="Verified"),"repeat ignores all generated content");
        list.Clear();
        using (var backup=new Backup(driveRoot,driveRoot,none,x=>{},list.Add,s=>{})) backup.VerifyAll();
        Check(list.Count==4 && list.All(x=>x.Status=="Verified"),"catalog integrity verification");
        DriveSetup.Save(driveRoot,driveRoot,5,true);
        Check(DriveSetup.Profiles(driveRoot).Count==0 && list.All(x=>File.Exists(x.Target)),"unregister retains all copies");
        Check(DriveSetup.Command(@"C:\App Folder\bitburrow.exe","here",@"Directory\Background")==
            "\"C:\\App Folder\\bitburrow.exe\" --here \"%V\\.\"","Explorer background command quoting");
        using (var guide=typeof(App).Assembly.GetManifestResourceStream("Guide.html"))
            Check(guide!=null && guide.Length>20000,"offline guide embedded");
    }

    static void LayoutTests()
    {
        string from=Directory.CreateDirectory(Path.Combine(root,"Downloads")).FullName;
        string to=Directory.CreateDirectory(Path.Combine(root,"layout")).FullName;
        var list=new List<Item>();
        foreach (var group in new[]{"one","two"}) {
            string sub=Directory.CreateDirectory(Path.Combine(from,group)).FullName;
            File.WriteAllText(Path.Combine(sub,"ride.jpg"),group);
        }
        using (var engine=new Backup(from,to,none,f=>f.Route="Motorcycles",list.Add,s=>{})) engine.Run();
        string folder=Path.Combine(to,".bitburrow","Backup","Downloads","Motorcycles");
        Check(File.Exists(Path.Combine(folder,"ride.jpg")) && File.Exists(Path.Combine(folder,"ride (1).jpg")),"flattened source-first paths with collisions");
        using (var db=new Catalog(to)) {
            string legacy=Directory.CreateDirectory(Path.Combine(to,"Explicit","Downloads")).FullName;
            File.WriteAllText(Path.Combine(legacy,"hidden.jpg"),"hidden");
            db.Query(@"INSERT INTO items(source,hash,target,tags) VALUES('legacy','hidden','Explicit\Downloads\hidden.jpg','')");
            var rows=Archive.Read(Backup.Root(to),db);
            Check(rows.Count==2 && rows.All(x=>x.Tags.Contains("Motorcycles")),"new motorcycle tags and legacy explicit exclusion");
        }
        list.Clear();
        using (var engine=new Backup(from,to,none,null,list.Add,s=>{})) engine.Run();
        Check(list.All(x=>x.Status=="Verified" && x.Reason=="Motorcycles"),"repeat retains category");
    }

    static void BackupTests()
    {
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(drive);
        string first=Path.Combine(source,"Δοκιμή '1'.txt");
        File.WriteAllText(first,"hello");
        var copy=Scan().Single();
        Check(copy.Status=="Copied" && File.ReadAllText(copy.Target)=="hello","Unicode path and verified copy");
        Check(Scan().Single().Status=="Verified","repeat run skips");
        File.WriteAllText(first,"world");
        var next=Scan().Single();
        Check(next.Status=="Copied" && next.Target!=copy.Target && File.ReadAllText(copy.Target)=="hello","edits retain old copy");
        File.Delete(first);
        Check(Scan().Count==0 && File.ReadAllText(next.Target)=="world","source deletion retains backup");
        string dupe=Path.Combine(source,"new.txt");
        File.WriteAllText(dupe,"hello");
        var duplicate=Scan().Single();
        Check(duplicate.Status=="Review" && duplicate.Reason.Contains(copy.Target),"duplicate linked to original");
        using (var engine=new Backup(source,drive,none,null,null,null)) engine.Process(duplicate,"Skip");
        Check(Scan().Single().Status=="Skipped","skip remembered");
        File.WriteAllText(dupe,"This is a contract");
        var doc=Scan().Single();
        Check(doc.Status=="Review" && doc.Reason.Contains("contract"),"document content review");
        File.WriteAllText(dupe,"passport");
        using (var engine=new Backup(source,drive,none,null,null,null)) {
            bool refused=false;
            try { engine.Process(doc,"Files"); } catch (IOException) { refused=true; }
            Check(refused,"changed pending file blocked");
        }
        doc=Scan().Single();
        using (var engine=new Backup(source,drive,none,null,null,null)) engine.Process(doc,"Files");
        Check(Scan().Single().Status=="Verified","approval persists");
        File.WriteAllText(doc.Target,"changed destination");
        var repaired=Scan().Single();
        Check(repaired.Status=="Review","changed target detected");
        using (var engine=new Backup(source,drive,none,null,null,null)) engine.Process(repaired,"Files");
        Check(File.ReadAllText(repaired.Target)=="passport" && File.ReadAllText(doc.Target)=="changed destination","repair preserves existing file");
        bool nested=false;
        try { using (var engine=new Backup(source,root,none,null,null,null)) {} } catch (IOException) { nested=true; }
        Check(nested,"nested roots rejected");
        var stop=new CancellationTokenSource();
        string extra=Path.Combine(source,"extra.bin");
        File.WriteAllBytes(extra,new byte[150000]);
        bool cancelled=false;
        try {
            using (var engine=new Backup(source,drive,stop.Token,entry=>stop.Cancel(),entry=>{},s=>{}))
                engine.Process(new Item(extra),null);
        } catch (OperationCanceledException) { cancelled=true; }
        Check(cancelled && !Directory.EnumerateFiles(drive,"*.part",SearchOption.AllDirectories).Any()
            && !Directory.EnumerateFiles(drive,"extra.bin",SearchOption.AllDirectories).Any(),"cancel cleans partial copies");
        var item=new Item("a.jpg");
        new Scanner.Observation {Adult=.95,Motorcycle=.9}.Apply(item);
        Check(item.Route=="Explicit","explicit takes priority");
        item=new Item("b.jpg");
        new Scanner.Observation {Adult=.4,Motorcycle=.8}.Apply(item);
        Check(item.Reason.Contains("Possible explicit"),"uncertain match held");
        item=new Item("c.jpg");
        new Scanner.Observation {Motorcycle=.9,Group=true,Selfie=true}.Apply(item);
        Check(item.Route=="Motorcycles" && item.Tags=="Selfie, Group photo","motorcycles and dual tags");
    }

    static T Wait<T>(IAsyncOperation<T> operation)
    {
        while (operation.Status==AsyncStatus.Started) Thread.Sleep(10);
        return operation.GetResults();
    }

    static void Media()
    {
        string photo=Path.Combine(root,"scene.png");
        using (var bitmap=new System.Drawing.Bitmap(800,600))
        using (var drawing=System.Drawing.Graphics.FromImage(bitmap)) {
            drawing.Clear(System.Drawing.Color.White);
            bitmap.Save(photo,System.Drawing.Imaging.ImageFormat.Png);
        }
        Check(Preview.Load(photo).PixelWidth==400,"thumbnail decoded");
        var item=new Item(photo);
        using (var scanner=new Scanner(none,5)) scanner.Inspect(item);
        Check(item.Reason!="","missing weights hold media");
        string obj=Path.GetFullPath("tests/object.fixture");
        string mediaSource=Directory.CreateDirectory(Path.Combine(root,"media")).FullName;
        File.Copy(photo,Path.Combine(mediaSource,"test.png"));
        using (var detector=new Scanner(new Models(Path.GetFullPath("tests/flag.fixture"),obj)))
        using (var engine=new Backup(mediaSource,drive,none,detector.Inspect,entry=>item=entry,s=>{})) engine.Run();
        Check(item.Status=="Copied" && item.Target.Contains(@"\Explicit\"),"end-to-end explicit fixture routing "+item.Status+" • "+item.Reason);
        using (var db=new Catalog(drive)) {
            var entries=Archive.Read(Backup.Root(drive),db);
            Check(entries.Count>0 && entries.All(x=>!x.relative.Contains(@"\Explicit\")),"archive excludes explicit media");
            var example=new Archive {Type="Images",Tags="Group photo, Landscapes",Date="2020-12-11"};
            Check(example.Views().Contains(@"Timeline\2020\12") && example.Views().Contains(@"Subjects\People"),"timeline and people index");
            try {
                string index=Archive.Export(Backup.Root(drive),entries);
                Check(File.Exists(Directory.GetFiles(index,"*",SearchOption.AllDirectories).First()),"relative symlink resolves");
            } catch (IOException ex) { Console.WriteLine("Link unavailable "+ex.Message); }
        }
        using (var scanner=new Scanner(new Models(Path.GetFullPath("tests/flag.fixture"),obj))) {
            item=new Item(photo);
            using (var locked=File.OpenRead(item.Source)) scanner.Inspect(item);
            Check(item.Route=="Explicit" && item.Reason=="","fixture • image inference "+item.Reason);
        }
        using (var scanner=new Scanner(new Models(Path.GetFullPath("tests/safe.fixture"),obj))) {
            item=new Item(photo);
            using (var locked=File.OpenRead(item.Source)) scanner.Inspect(item);
            Check(item.Reason=="" && item.Route=="Files","fixture • object, face and OCR pipeline "+item.Reason);
            string document=Path.Combine(root,"paper.png");
            using (var bitmap=new System.Drawing.Bitmap(800,600))
            using (var drawing=System.Drawing.Graphics.FromImage(bitmap))
            using (var font=new System.Drawing.Font("Arial",32,System.Drawing.GraphicsUnit.Pixel)) {
                drawing.Clear(System.Drawing.Color.White);
                drawing.DrawString("BUSINESS CONTRACT",font,System.Drawing.Brushes.Black,10,100);
                bitmap.Save(document,System.Drawing.Imaging.ImageFormat.Png);
            }
            item=new Item(document);
            using (var locked=File.OpenRead(item.Source)) scanner.Inspect(item);
            Check(item.Reason.Contains("contract"),"OCR content review "+item.Reason);
            var composition=new MediaComposition();
            composition.Clips.Add(Wait(MediaClip.CreateFromImageFileAsync(Wait(StorageFile.GetFileFromPathAsync(photo)),TimeSpan.FromSeconds(2))));
            string video=Path.Combine(root,"sample.mp4");
            File.WriteAllBytes(video,new byte[0]);
            var render=composition.RenderToFileAsync(Wait(StorageFile.GetFileFromPathAsync(video)));
            while (render.Status==AsyncStatus.Started) Thread.Sleep(50);
            Check(render.GetResults()==TranscodeFailureReason.None,"synthetic video created");
            var folder=Directory.CreateDirectory(Path.Combine(root,"videoSkip")).FullName;
            File.Copy(video,Path.Combine(folder,"large.mp4"));
            File.Copy(video,Path.Combine(folder,"next.mp4"));
            var results=new List<Item>();
            CancellationTokenSource active=null;
            using (var engine=new Backup(folder,drive,none,entry=>{
                if (results.Count==0) active.Cancel();
                scanner.Inspect(entry);
            },results.Add,s=>{})) {
                engine.VideoChanged=videoToken=>{
                    active=videoToken;
                    scanner.token=active==null ? none : active.Token;
                };
                engine.Run();
            }
            Check(results.Count==2 && results[0].Status=="Skipped" && results[1].Status=="Copied","skip current video and continue");
            using (var db=new Catalog(drive))
                Check(db.Query("SELECT target FROM items WHERE source=?",results[0].Source).Count==0,"skip only for this run");
            item=new Item(video);
            using (var locked=File.OpenRead(item.Source)) scanner.Inspect(item);
            Check(item.Reason=="","fixture • video sampling "+item.Reason);
        }
        VideoTests(obj);
    }

    // --- Which frames of a video are checked (src/FrameSearch.cs).
    struct Look { internal double Time,Slack; internal bool Coarse; }
    static List<Look> Search(double duration,int frames,Func<double,double> score,List<double> progress=null)
    {
        var looks=new List<Look>();
        FrameSearch.Run(duration,frames,(time,slack,coarse)=>{
            looks.Add(new Look{Time=time,Slack=slack,Coarse=coarse});
            return score(time);
        },progress==null ? (Action<double>)null : progress.Add);
        return looks;
    }
    static string Times(IEnumerable<Look> looks)
    {
        return String.Join(" ",looks.Select(x=>x.Time.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    static void FrameSearchTests()
    {
        // The same table is in desktop/model.rs (`frames_checked_matches_the_engine`); the two have to agree.
        double[][] table={ new[]{0.0,1,1,1}, new[]{1.0,1,1,1}, new[]{5.0,1,1,1}, new[]{6.0,2,2,2}, new[]{60.0,6,12,12},
            new[]{600.0,12,25,120}, new[]{1800.0,18,37,360}, new[]{3600.0,23,47,720}, new[]{7200.0,29,60,1440}, new[]{86400.0,69,143,17280} };
        foreach (var row in table)
            Check(FrameSearch.Frames(row[0],FrameSearch.Quick)==row[1] && FrameSearch.Frames(row[0],FrameSearch.Balanced)==row[2] &&
                FrameSearch.Frames(row[0],FrameSearch.Thorough)==row[3],"frames to check in "+row[0]+"s");
        Check(FrameSearch.Cover(0,5)==1 && FrameSearch.Cover(10,5)==2 && FrameSearch.Cover(10.1,5)==3,"cover rounds up, at least one");
        Check(String.Join(" ",FrameSearch.Order(8))=="0 4 2 6 1 5 3 7","order halves the gaps");
        Check(String.Join(" ",FrameSearch.Order(6))=="0 4 2 1 5 3","order skips positions past the count");
        Check(!FrameSearch.Order(0).Any() && String.Join(" ",FrameSearch.Order(1))=="0","order of none and of one");
        Check(Enumerable.Range(1,300).All(n=>FrameSearch.Order(n).OrderBy(x=>x).SequenceEqual(Enumerable.Range(0,n))),"order visits every frame once");

        var progress=new List<double>();
        var looks=Search(80,8,t=>0,progress);
        Check(Times(looks)=="5 45 25 65 15 55 35 75","clean video: segment centres, spread first");
        Check(looks.All(x=>x.Coarse && x.Slack==2.5),"coarse frames may be a quarter gap off");
        Check(progress.SequenceEqual(Enumerable.Range(1,8).Select(i=>i/8.0)),"progress counts coarse frames");
        Check(Search(80,8,t=>.049).Count==8,"scores below the hint level are not followed up");
        Check(Search(80,8,t=>.90).Count==1,"a settled score stops at once");
        Check(Search(80,8,t=>t==45 ? .95 : 0).Count==2,"a settled score stops the coarse pass");

        looks=Search(100,10,t=>t==5 ? .20 : 0);
        Check(Times(looks)=="5 0 10 2.5 7.5 3.75 6.25","a suspicious frame is closed in on and the rest skipped");
        Check(looks[0].Coarse && looks.Skip(1).All(x=>!x.Coarse),"frames of a climb are not coarse");
        Check(looks[1].Slack==1.25 && looks[3].Slack==.625,"climb slack shrinks with the step");
        looks=Search(100,10,t=>t==5 ? .3 : t==10 ? .6 : 0);
        Check(Times(looks)=="5 0 10 7.5 12.5 8.75 11.25","the climb moves to the higher side");
        looks=Search(100,10,t=>t==5 ? .5 : t==10 ? .95 : 0);
        Check(Times(looks)=="5 0 10","the climb stops at a settled score");
        looks=Search(7200,1,t=>.5);
        Check(looks.Count(x=>!x.Coarse)==12 && looks.Count==13,"a climb takes at most 12 extra frames");
        Check(Search(100,100,t=>.5).Count==1,"a gap under two seconds leaves nothing to climb");

        looks=Search(40,10,t=>t==6 ? .10 : t==14 ? .15 : t==22 ? .06 : t==30 ? .12 : 0);
        Check(looks.Take(10).All(x=>x.Coarse) && Times(looks.Skip(10))=="12 16 13 15 28 32 29 31 4 8 5 7",
            "the three highest hints are climbed after the coarse pass, highest first");
        looks=Search(40,10,t=>t==6 ? .10 : t==14 ? .15 : t==12 ? .3 : 0);
        Check(looks.Count>10 && looks.Skip(10).All(x=>x.Time>10 && x.Time<18),"a hint that turns suspicious ends the search");
        looks=Search(1000,10,t=>t==50 ? .10 : t==150 ? .15 : t==250 ? .12 : 0);
        Check(looks.Count(x=>!x.Coarse)==12,"hints share one budget of 12 extra frames");

        bool inside=true,within=true;
        var random=new Random(7);
        for (int i=0;i<500;i++) {
            double duration=.1+random.NextDouble()*5000;
            int frames=FrameSearch.Frames(duration,1+i%3);
            looks=Search(duration,frames,t=>random.NextDouble()*(i%2==0 ? .25 : .1));
            inside&=looks.All(x=>x.Time>=0 && x.Time<duration);
            within&=looks.Count<=frames+12 && looks.Count(x=>!x.Coarse)<=12;
        }
        Check(inside,"every frame time is inside the video");
        Check(within,"no video takes more than 12 extra frames");
    }

    // --- The notification (src/Notice.cs). Only its XML: showing one would pop up on the user's screen.
    static void NoticeTests()
    {
        string nasty="a<b>&\"c'";
        var document=new System.Xml.XmlDocument();
        document.LoadXml(Notice.Xml(nasty,"open&\"<",new[]{
            new KeyValuePair<string,string>("backup","Back up"),new KeyValuePair<string,string>("k<\"&",nasty)}));
        var texts=document.SelectNodes("/toast/visual/binding/text");
        Check(document.DocumentElement.GetAttribute("launch")=="open&\"<","notification launch argument is escaped");
        Check(texts.Count==2 && texts[0].InnerText=="BitBurrow" && texts[1].InnerText==nasty,"notification text is escaped");
        var actions=document.SelectNodes("/toast/actions/action").Cast<System.Xml.XmlElement>().ToList();
        Check(actions.Count==2 && actions[0].GetAttribute("content")=="Back up" && actions[0].GetAttribute("arguments")=="backup" &&
            actions[1].GetAttribute("content")==nasty && actions[1].GetAttribute("arguments")=="k<\"&","notification buttons in order and escaped");
        document.LoadXml(Notice.Xml("","show",new KeyValuePair<string,string>[0]));
        Check(document.SelectNodes("//action").Count==0,"notification without buttons");
    }

    static string Render(string picture,string name,int seconds)
    {
        var composition=new MediaComposition();
        composition.Clips.Add(Wait(MediaClip.CreateFromImageFileAsync(Wait(StorageFile.GetFileFromPathAsync(picture)),TimeSpan.FromSeconds(seconds))));
        string video=Path.Combine(root,name);
        File.WriteAllBytes(video,new byte[0]);
        var render=composition.RenderToFileAsync(Wait(StorageFile.GetFileFromPathAsync(video)));
        while (render.Status==AsyncStatus.Started) Thread.Sleep(50);
        Check(render.GetResults()==TranscodeFailureReason.None,"rendered "+name);
        return video;
    }

    // The open reader behind a video check (src/VideoFrames.cs) and what Scanner does with it.
    static void VideoTests(string obj)
    {
        string halves=Path.Combine(root,"halves.png");
        using (var bitmap=new System.Drawing.Bitmap(640,480))
        using (var drawing=System.Drawing.Graphics.FromImage(bitmap)) {
            drawing.Clear(System.Drawing.Color.Blue);
            drawing.FillRectangle(System.Drawing.Brushes.Red,0,0,640,240);
            bitmap.Save(halves,System.Drawing.Imaging.ImageFormat.Png);
        }
        string video=Render(halves,"thirty.mp4",30);
        double length;
        using (var frames=VideoFrames.Open(video,none)) {
            length=frames.Duration;
            Check(Math.Abs(frames.Duration-30)<.5,"reader duration "+frames.Duration);
            foreach (double at in new[]{0.0,29.0,12.5,3.0}) {
                var picture=frames.At(at,.5,none);
                Check(picture.Bmp[0]=='B' && picture.Bmp[1]=='M' && Math.Abs(picture.Time-at)<=1.1,"frame near "+at+"s, got "+picture.Time);
            }
            var frame=frames.At(1,0,none).Bmp;
            int width=BitConverter.ToInt32(frame,18),height=BitConverter.ToInt32(frame,22),rows=Math.Abs(height);
            Check(frame.Length==54+width*rows*4 && BitConverter.ToInt32(frame,2)==frame.Length,"frame is a whole 32-bit BMP");
            Func<int,int> pixel=fromTop=>54+((height<0 ? fromTop : rows-1-fromTop)*width+width/2)*4;
            int top=pixel(rows/4),bottom=pixel(rows*3/4);
            Check(frame[top+2]>180 && frame[top]<80 && frame[bottom]>180 && frame[bottom+2]<80,"frame is upright and BGR");
            var last=frames.At(frames.Duration-.1,0,none);
            Check(last.Time>28 && last.Time<30,"a time just before the end gives a late frame, got "+last.Time);
            var cancelled=new CancellationTokenSource();
            cancelled.Cancel();
            bool halted=false;
            try { frames.At(5,0,cancelled.Token); } catch (OperationCanceledException) { halted=true; }
            Check(halted,"a cancelled read throws");
        }
        using (File.Open(video,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {}
        Check(true,"reader lets go of the file");
        string broken=Path.Combine(root,"broken.mp4");
        File.WriteAllText(broken,"not a video");
        bool refused=false;
        try { VideoFrames.Open(broken,none).Dispose(); } catch (Exception) { refused=true; }
        Check(refused,"reader refuses a file that is no video");
        ReaderTests();

        using (var scanner=new Scanner(new Models(Path.GetFullPath("tests/safe.fixture"),obj))) {
            // Legacy (one every 5 s), Quick, Balanced, Thorough. The rendered clip is a few ms over 30 s.
            int[] expected={FrameSearch.Cover(length,5),FrameSearch.Frames(length,1),FrameSearch.Frames(length,2),FrameSearch.Frames(length,3)};
            for (int level=0;level<4;level++) {
                int frames=0,kept=0;
                scanner.Level=level;
                scanner.VideoProgress=x=>frames++;
                scanner.Checked=(i,o)=>kept++;
                var item=new Item(video);
                scanner.Inspect(item);
                Check(item.Reason=="" && frames==expected[level] && kept==1,"level "+level+" checks "+expected[level]+" frames, checked "+frames+" "+item.Reason);
            }
            int stored=0;
            scanner.Checked=(i,o)=>stored++;
            var failed=new Item(broken);
            scanner.Inspect(failed);
            Check(failed.Reason.StartsWith("Scan incomplete") && stored==0,"a failed check is not stored "+failed.Reason);
            var cancel=new CancellationTokenSource();
            scanner.token=cancel.Token;
            scanner.VideoProgress=x=>cancel.Cancel();
            bool halted=false;
            try { scanner.Inspect(new Item(video)); } catch (OperationCanceledException) { halted=true; }
            Check(halted && stored==0,"a cancelled check is not stored");
            scanner.token=none;
            scanner.VideoProgress=null;
            // The header promises 30 s, but the sample table of the video track ends half way.
            var bytes=File.ReadAllBytes(video);
            int table=Enumerable.Range(0,bytes.Length-20).First(i=>bytes[i]=='s' && bytes[i+1]=='t' && bytes[i+2]=='s' && bytes[i+3]=='z');
            bytes[table+12]=0; bytes[table+13]=0; bytes[table+14]=1; bytes[table+15]=194; // 450 samples
            string cut=Path.Combine(root,"cut-short.mp4");
            File.WriteAllBytes(cut,bytes);
            var half=new Item(cut);
            scanner.Inspect(half);
            Check(half.Reason.StartsWith("Scan incomplete") && stored==0,"a video whose second half is missing is not passed as checked: "+half.Reason);
            int asked=0;
            scanner.Known=i=>{ asked++; return null; };
            scanner.Inspect(new Item(halves));
            Check(asked==0 && stored==0,"stored scores are for videos only");
        }
        using (var scanner=new Scanner(new Models(Path.GetFullPath("tests/flag.fixture"),obj))) {
            int frames=0;
            double adult=0;
            scanner.Level=FrameSearch.Thorough;
            scanner.VideoProgress=x=>frames++;
            scanner.Checked=(i,o)=>adult=o.Adult;
            var item=new Item(video);
            scanner.Inspect(item);
            Check(item.Route=="Explicit" && frames==1 && adult>=.90,"explicit video is settled by its first frame and stored");
        }
        // No models at all: stored scores are all it needs.
        using (var scanner=new Scanner(none,5)) {
            int stored=0;
            scanner.Checked=(i,o)=>stored++;
            scanner.Known=i=>new Scanner.Observation {Adult=.95};
            var item=new Item(video);
            scanner.Inspect(item);
            Check(item.Route=="Explicit" && item.Reason=="" && stored==0,"stored explicit score is reused "+item.Reason);
            scanner.Known=i=>new Scanner.Observation {Adult=.5,Group=true};
            item=new Item(video);
            scanner.Inspect(item);
            Check(item.Reason.Contains("Possible explicit content") && item.Tags=="Group photo","stored doubtful score holds again");
            string passport=Path.Combine(root,"passport.mp4");
            File.Copy(video,passport);
            scanner.Known=i=>new Scanner.Observation {Motorcycle=.9};
            item=new Item(passport);
            scanner.Inspect(item);
            Check(item.Route=="Motorcycles" && item.Reason.Contains("Possible ID or contract"),"the file name check applies to stored scores");
        }
    }

    // What Read does when the Windows reader stops early. No file makes it do that on demand (seeking past the
    // last frame gives no frame at all), so the reader itself is scripted; the frames are real samples.
    static void ReaderTests()
    {
        const int End=2,Failed=1;
        Func<double,double,object[][],string> read=(wanted,slack,steps)=>{
            var type=typeof(VideoFrames);
            var hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var frames=(VideoFrames)Activator.CreateInstance(type,true);
            var reader=new ScriptedReader(type.GetNestedType("IReader",System.Reflection.BindingFlags.NonPublic),steps);
            type.GetField("reader",hidden).SetValue(frames,reader.GetTransparentProxy());
            type.GetField("width",hidden).SetValue(frames,2);
            type.GetField("height",hidden).SetValue(frames,2);
            try { return "frame "+frames.At(wanted,slack,none).Time.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            catch (IOException ex) { return ex.Message; }
            finally { type.GetField("reader",hidden).SetValue(frames,null); }
        };
        Func<double,int,object[]> step=(time,flags)=>new object[]{time,flags};
        Func<int,object[]> only=flags=>new object[]{null,flags};
        string got=read(10,0,new[]{step(10,0)});
        Check(got=="frame 10","the frame at the wanted time "+got);
        got=read(20,.5,new[]{step(5,0),only(Failed)});
        Check(got=="Damaged video.","a reader error throws, the last good frame is not taken: "+got);
        got=read(20,.5,new[]{step(19.2,Failed)});
        Check(got=="Damaged video.","a reader error that comes with a frame short of the wanted time throws: "+got);
        got=read(20,0,new[]{step(5,0),only(End)});
        Check(got=="No frame at this time.","an end of stream long before the wanted time throws: "+got);
        got=read(20,0,new[]{step(18.9,0),only(End)});
        Check(got=="No frame at this time.","an end of stream more than a second early throws: "+got);
        got=read(20,0,new[]{step(19,0),only(End)});
        Check(got=="frame 19","an end of stream a second early gives the last frame: "+got);
        got=read(20,3,new[]{step(17,0),only(End)});
        Check(got=="frame 17","a wider slack allows an earlier last frame: "+got);
        got=read(20,3,new[]{step(16.9,0),only(End)});
        Check(got=="No frame at this time.","but not one earlier than the slack: "+got);
        got=read(20,0,new[]{only(End)});
        Check(got=="No frame at this time.","an end of stream without any frame throws: "+got);
    }

    [System.Runtime.InteropServices.DllImport("mfplat.dll",PreserveSig=false)] static extern void MFCreateSample(out IntPtr sample);
    [System.Runtime.InteropServices.DllImport("mfplat.dll",PreserveSig=false)] static extern void MFCreateMemoryBuffer(int size,out IntPtr buffer);
    [System.Runtime.InteropServices.ComImport,System.Runtime.InteropServices.Guid("045FA593-8799-42b8-BC8D-8968C6453507"),
     System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface ITestBuffer { void Lock(); void Unlock(); void GetCurrentLength(); void SetCurrentLength(int length); }
    // Only AddBuffer is called: the 30 attribute methods and the 9 sample methods before it keep its place.
    [System.Runtime.InteropServices.ComImport,System.Runtime.InteropServices.Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"),
     System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface ITestSample {
        void A1(); void A2(); void A3(); void A4(); void A5(); void A6(); void A7(); void A8(); void A9(); void A10();
        void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19(); void A20();
        void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29(); void A30();
        void B1(); void B2(); void B3(); void B4(); void B5(); void B6(); void B7(); void B8(); void B9();
        void AddBuffer(IntPtr buffer);
    }
    // Stands in for the reader: each ReadSample takes the next {time or null for no frame, flags}.
    sealed class ScriptedReader : System.Runtime.Remoting.Proxies.RealProxy
    {
        readonly Queue<object[]> steps;
        public ScriptedReader(Type reader,object[][] steps):base(reader) { this.steps=new Queue<object[]>(steps); }
        public override System.Runtime.Remoting.Messaging.IMessage Invoke(System.Runtime.Remoting.Messaging.IMessage message)
        {
            var call=(System.Runtime.Remoting.Messaging.IMethodCallMessage)message;
            var args=call.Args;
            if (call.MethodName=="ReadSample") {
                var next=steps.Dequeue();
                args[2]=0;
                args[3]=(int)next[1];
                args[4]=next[0]==null ? 0L : (long)Math.Round((double)next[0]*1e7);
                args[5]=next[0]==null ? null : Sample(call.MethodBase.GetParameters()[5].ParameterType.GetElementType());
            }
            return new System.Runtime.Remoting.Messaging.ReturnMessage(null,args,args.Length,call.LogicalCallContext,call);
        }
        // A real sample holding one black 2x2 frame, typed as the reader's own sample interface.
        static object Sample(Type type)
        {
            IntPtr sample,buffer;
            MFCreateSample(out sample);
            MFCreateMemoryBuffer(16,out buffer);
            ((ITestBuffer)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(buffer)).SetCurrentLength(16);
            ((ITestSample)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(sample)).AddBuffer(buffer);
            System.Runtime.InteropServices.Marshal.Release(buffer);
            var typed=System.Runtime.InteropServices.Marshal.GetTypedObjectForIUnknown(sample,type);
            System.Runtime.InteropServices.Marshal.Release(sample);
            return typed;
        }
    }

    static void Press(FrameworkElement window,string name)
    {
        var button=(Button)window.FindName(name);
        if (!button.IsEnabled) throw new Exception(name+" disabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void PumpUntil(Window window,Func<bool> ready)
    {
        var stop=DateTime.UtcNow.AddSeconds(12);
        while (!ready()) {
            if (DateTime.UtcNow>=stop) throw new TimeoutException("Timed out waiting for the UI");
            var frame=new System.Windows.Threading.DispatcherFrame();
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(()=>frame.Continue=false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    static void Click(Window window,string name)
    {
        Press(window,name);
        var busy=(ProgressBar)window.FindName("Busy");
        PumpUntil(window,()=>busy.Visibility!=Visibility.Visible);
    }

    static T VisualNamed<T>(DependencyObject rootElement,string name) where T:FrameworkElement
    {
        var element=rootElement as T;
        if (element!=null && element.Name==name) return element;
        for (int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(rootElement);i++) {
            var result=VisualNamed<T>(System.Windows.Media.VisualTreeHelper.GetChild(rootElement,i),name);
            if (result!=null) return result;
        }
        return null;
    }

    static void ArchivePageTests(Window owner,string input,string repo)
    {
        Press(owner,"BrowseIndex");
        var host=(ContentControl)owner.FindName("PageHost");
        owner.UpdateLayout();
        DataGrid files=null;
        PumpUntil(owner,()=>{
            files=VisualNamed<DataGrid>(host,"ArchiveFiles");
            return files!=null && files.Items.Cast<Archive>().Any(x=>x.Original==input);
        });
        var copy=files.Items.Cast<Archive>().Single(x=>x.Original==input);
        string expected=Path.Combine(repo,DriveSetup.Output,"input","Documents","test.txt");
        Check(copy.Location==expected && File.ReadAllText(expected)=="contract","inline archive links copied file to original path");
        files.SelectedItem=copy;
        owner.UpdateLayout();
        ListBox versions=null;
        PumpUntil(owner,()=>{
            versions=VisualNamed<ListBox>(host,"ArchiveVersions");
            return versions!=null && versions.Items.Count>0;
        });
        var selected=versions.SelectedItem as ListBoxItem;
        Check(selected!=null && selected.ToolTip.ToString().Contains(copy.relative) &&
            selected.ToolTip.ToString().Contains(copy.hash) && Path.Combine(repo,copy.relative)==expected,
            "inline archive selects recovery version with correct path and SHA-256");
        Press(owner,"Workspace");
        owner.UpdateLayout();
    }

    static void CaptureTab(Window owner,string name)
    {
        if (Environment.GetEnvironmentVariable("BITBURROW_CAPTURE")!="1") return;
        owner.UpdateLayout();
        var visual=(FrameworkElement)owner.Content;
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth),
            (int)Math.Ceiling(visual.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        string path=Path.Combine(Path.GetTempPath(),Path.GetFileName(root)+"-renders","render-"+name+".png");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (var stream=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) encoder.Save(stream);
        Console.WriteLine("Captured "+path);
    }

    static void LiveNavigation(Window owner,DataGrid grid)
    {
        var host=(ContentControl)owner.FindName("PageHost");
        var busy=(ProgressBar)owner.FindName("Busy");
        var overview=(ComboBox)owner.FindName("Overview");
        var grouping=(ComboBox)owner.FindName("GroupBy");
        var before=grid.Items.Cast<Item>().ToList();
        int originalView=overview.SelectedIndex,originalGroup=grouping.SelectedIndex;
        Check(overview.Items.Count>=4 && overview.IsEnabled,"all four overviews available during scan");
        foreach (int i in new[]{1,2,3,0}) {
            overview.SelectedIndex=i;
            owner.UpdateLayout();
            Check(overview.SelectedIndex==i && busy.IsVisible && ((Grid)owner.FindName("HistoryBars")).IsVisible==(i==3) &&
                ((StackPanel)owner.FindName("OverviewBody")).IsVisible==(i!=3),"switch overview while scan is active "+i);
        }
        overview.SelectedIndex=originalView;
        Check(grouping.Items.Count>=6 && grouping.IsEnabled,"all six grouping modes available during scan");
        foreach (int i in new[]{1,2,3,4,5,0}) {
            grouping.SelectedIndex=i;
            owner.UpdateLayout();
            Check(grouping.SelectedIndex==i && grid.Items.Count==before.Count && before.All(row=>grid.Items.Contains(row)),
                "changing grouping preserves live scan rows "+i);
        }
        grouping.SelectedIndex=originalGroup;
        foreach (string name in new[]{"Schedule","Drive","Activity","BrowseIndex","Help","Organize"}) {
            var button=(Button)owner.FindName(name);
            Check(button.IsEnabled && button.IsVisible,name+" enabled during active scan");
            Press(owner,name);
            owner.UpdateLayout();
            Check(host.IsVisible && host.Content!=null && owner.OwnedWindows.Count==0,name+" opens inside the main window");
            CaptureTab(owner,name);
            Press(owner,"Workspace");
            owner.UpdateLayout();
            Check(!host.IsVisible && busy.IsVisible && grid.IsVisible && grid.Items.Count==before.Count &&
                before.All(row=>grid.Items.Contains(row)),name+" preserves scan state when returning to workspace");
        }
    }

    static void LiveReview(App app)
    {
        var window=app.Window;
        string left=Directory.CreateDirectory(Path.Combine(root,"live")).FullName;
        string right=Directory.CreateDirectory(Path.Combine(root,"live-drive")).FullName;
        for (int i=0;i<4;i++) File.WriteAllText(Path.Combine(left,i+".txt"),"contract "+i);
        ((TextBox)window.FindName("SourceFolder")).Text=left;
        ((TextBox)window.FindName("Destination")).Text=right;
        var grid=(DataGrid)window.FindName("Rows");
        var busy=(ProgressBar)window.FindName("Busy");
        var decisions=(StackPanel)window.FindName("Decisions");
        int scans=0;
        var waiting=new ManualResetEventSlim();
        var resume=new ManualResetEventSlim();
        app.ScanCheckpoint=entry=>{
            if (++scans==4) {
                waiting.Set();
                if (!resume.Wait(20000)) throw new TimeoutException("Test scan stalled");
            }
        };
        try {
            Press(window,"Start");
            PumpUntil(window,()=>waiting.IsSet && grid.Items.Count==3);
            LiveNavigation(window,grid);
            var first=(Item)grid.Items[0];
            var second=(Item)grid.Items[1];
            var third=(Item)grid.Items[2];
            using (var held=new FileLease(first.Source,none)) {
                grid.SelectedItem=first;
                Press(window,"Normal");
                Check(!decisions.IsEnabled && first.Status=="Saving","same row protected while saving");
                ((Button)window.FindName("Explicit")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                grid.SelectedItem=second;
                Press(window,"Explicit");
                PumpUntil(window,()=>second.Status=="Copied");
                Check(second.Target.Contains(@"\Explicit\") && first.Status=="Saving" &&
                      busy.IsVisible && !resume.IsSet,"independent approval commits before scan or other review finishes");
                grid.SelectedItem=third;
                Press(window,"Skip");
                PumpUntil(window,()=>third.Status=="Skipped");
                Check(!resume.IsSet && busy.IsVisible,"skip persists during active scan");
            }
            PumpUntil(window,()=>first.Status=="Copied");
            Check(first.Target.Contains(@"\Documents\") && !File.Exists(Path.Combine(right,DriveSetup.Output,"live","Explicit",first.Name)),
                "second click cannot reroute the same item");
            using (var catalog=new Catalog(right))
                Check(catalog.Query("SELECT target FROM items").Count==3,"all decisions committed while scanner holds catalog");
        } finally {
            app.ScanCheckpoint=null;
            resume.Set();
        }
        PumpUntil(window,()=>!busy.IsVisible);
        Check(grid.Items.Count==4 && grid.Items.Cast<Item>().Count(x=>x.Status=="Review")==1,
            "scan resumes with accurate remaining reviews");
        Click(window,"Start");
        Check(grid.Items.Cast<Item>().Count(x=>x.Status=="Verified")==2 &&
            grid.Items.Cast<Item>().Count(x=>x.Status=="Skipped")==1,"live decisions survive repeat run");
    }

    static void StopDuringReview(App app)
    {
        Window window=app.Window;
        var rows=(DataGrid)window.FindName("Rows");
        var busy=(ProgressBar)window.FindName("Busy");
        var start=(Button)window.FindName("Start");
        string input=Directory.CreateDirectory(Path.Combine(root,"stop")).FullName;
        string output=Directory.CreateDirectory(Path.Combine(root,"dst")).FullName;
        for (int i=0;i<2;i++) File.WriteAllText(Path.Combine(input,i+".txt"),"contract "+i);
        ((TextBox)window.FindName("SourceFolder")).Text=input;
        ((TextBox)window.FindName("Destination")).Text=output;
        int scans=0;
        var resume=new ManualResetEventSlim();
        app.ScanCheckpoint=file=>{if (++scans==2) resume.Wait(20000);};
        try {
            Press(window,"Start");
            PumpUntil(window,()=>rows.Items.Count==1);
            rows.SelectedIndex=0;
            var first=(Item)rows.SelectedItem;
            using (var lease=new FileLease(first.Source,none)) {
                Press(window,"Normal");
                Press(window,"Start");
                resume.Set();
                PumpUntil(window,()=>start.Content.ToString().StartsWith("Saving"));
                Check(busy.IsVisible && !start.IsEnabled,"stop waits for submitted decisions");
            }
            PumpUntil(window,()=>!busy.IsVisible);
            Check(first.Status=="Copied" && File.Exists(first.Target),"approval finishes after scan cancellation");
        } finally {app.ScanCheckpoint=null;resume.Set();}
    }

    static void ParallelCopies()
    {
        string input=Directory.CreateDirectory(Path.Combine(root,"fc")).FullName;
        string output=Directory.CreateDirectory(Path.Combine(root,"cd")).FullName;
        var pending=new List<Item>();
        for (int i=0;i<8;i++) {
            var dir=Directory.CreateDirectory(Path.Combine(input,i.ToString()));
            File.WriteAllText(Path.Combine(dir.FullName,i%2==0?"same.txt":"same (1).txt"),"version "+i);
        }
        using (var scan=new Backup(input,output,none,x=>x.Reason="Review",pending.Add,s=>{})) scan.Run();
        using (var start=new ManualResetEventSlim()) {
            var jobs=pending.Select(entry=>Task.Run(()=>{
                using (var op=new Backup(input,output,none,null,null,null)) {
                    start.Wait();
                    op.Process(entry,"Files");
                }
            })).ToArray();
            start.Set();
            Check(Task.WaitAll(jobs,15000),"concurrent filename allocation completes");
        }
        Check(pending.Select(x=>x.Target).Distinct().Count()==8 &&
            pending.All(x=>File.ReadAllText(x.Source)==File.ReadAllText(x.Target)),
            "literal and generated numbered filenames never overwrite each other");
        var stale=new Item(pending[0].Source) {Hash=pending[0].Hash};
        using (var op=new Backup(input,output,none,null,null,null)) op.Process(stale,"Explicit");
        Check(stale.Status=="Verified" && stale.Target==pending[0].Target,"stale manual choice cannot duplicate a committed version");
        var stats=new StorageStats();
        stats.Read(output,none);
        Check(stats.Days[13]==pending.Sum(x=>x.Bytes) && stats.Types[2]==stats.Days[13],
            "parallel copies counted once and verification excluded from transfers");
        using (var db=new Catalog(output))
            Check(db.Query("SELECT DISTINCT target FROM items").Count==8,"one catalog record per committed version");
    }

    [STAThread]
    static int Main()
    {
        try {
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            CollectionTests();
            ProtectionTests();
            VersionTests();
            RecoveryRestartTests();
            ExclusionTests();
            TrialTests();
            var app=new App();
            // Opening the schedule page must use an isolated book even on a configured workstation.
            typeof(App).GetField("book",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                .SetValue(app,new ScheduleBook(Path.Combine(root,"ui-schedule.xml")));
            var window=app.Window;
            window.ShowActivated=false;
            window.ShowInTaskbar=false;
            window.Opacity=0;
            window.Show();
            window.UpdateLayout();
            Check(window.FindName("Start")!=null,"embedded WPF window");
            OrganizerTests(app);
            string left=Directory.CreateDirectory(Path.Combine(root,"input")).FullName;
            string right=Directory.CreateDirectory(Path.Combine(root,"output")).FullName;
            File.WriteAllText(Path.Combine(left,"test.txt"),"contract");
            ((System.Windows.Controls.TextBox)window.FindName("SourceFolder")).Text=left;
            ((System.Windows.Controls.TextBox)window.FindName("Destination")).Text=right;
            Click(window,"Start");
            var rows=(System.Windows.Controls.DataGrid)window.FindName("Rows");
            Check(rows.Items.Count==1 && ((Item)rows.Items[0]).Status=="Review","GUI scan to review");
            var search=(System.Windows.Controls.TextBox)window.FindName("Search");
            search.Text="unrelated";
            Check(rows.Items.Count==0,"filename search hides unmatched files");
            search.Text="TEST.TXT";
            Check(rows.Items.Count==1,"case insensitive filename search");
            Click(window,"OnlyExplicit");
            Check(rows.Items.Count==0 && App.MatchesReason(new Item("a.jpg"){Reason="Possible explicit content 44%"},"Explicit") &&
                App.MatchesReason(new Item("b.jpg"){Reason="Explicit"},"Explicit"),"explicit reason shortcut");
            Click(window,"ClearSearch");
            Check(rows.Items.Count==1,"clear combined filters");
            rows.SelectedIndex=0;
            window.UpdateLayout();
            var split=(System.Windows.Controls.Grid)window.FindName("Split");
            Click(window,"TogglePreview");
            Check(split.ColumnDefinitions[2].Width.Value==0,"collapse preview");
            Click(window,"TogglePreview");
            Check(split.ColumnDefinitions[2].Width.Value>0,"restore preview");
            window.UpdateLayout();
            if (!((Grid)window.FindName("Analytics")).IsVisible) Click(window,"ChartToggle");
            Click(window,"ChartToggle");
            Check(!((Grid)window.FindName("Analytics")).IsVisible,"collapse dashboard for more file space");
            Click(window,"ChartToggle");
            Click(window,"Normal");
            Check(File.Exists(Path.Combine(right,".bitburrow","Backup","input","Documents","test.txt")),"GUI review to copy");
            string sample=Path.Combine(left,"sample.png");
            using (var bitmap=new System.Drawing.Bitmap(300,200))
            using (var graphics=System.Drawing.Graphics.FromImage(bitmap)) {
                graphics.Clear(System.Drawing.Color.Navy);
                graphics.FillEllipse(System.Drawing.Brushes.Turquoise,90,40,120,120);
                bitmap.Save(sample,System.Drawing.Imaging.ImageFormat.Png);
            }
            Click(window,"Start");
            rows.SelectedItem=rows.Items.Cast<Item>().First(x=>x.Source==sample);
            ((ComboBox)window.FindName("Overview")).SelectedIndex=3;
            var preview=(Image)window.FindName("PreviewImage");
            PumpUntil(window,()=>preview.IsVisible && preview.Source!=null && ((TextBlock)window.FindName("OtherSize")).Text=="8 B");
            Check(((TextBlock)window.FindName("DetailName")).Text=="sample.png" &&
                ((TextBlock)window.FindName("TransferTotal")).Text.StartsWith("8 B"),"selected image preview, details and transfer history");
            window.UpdateLayout();
            if (Environment.GetEnvironmentVariable("BITBURROW_CAPTURE")=="1") {
                var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(1240,850,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render((FrameworkElement)window.Content);
                var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var stream=File.Create("render.png")) encoder.Save(stream);
            }
            rows.SelectedItem=null;
            Check(preview.Source==null,"clear stale preview on deselection");
            ArchivePageTests(window,Path.Combine(left,"test.txt"),right);
            using (var db=new Catalog(right)) {
                Check(db.Query("SELECT * FROM history").Count==2,"ordinary backups appear in Activity");
                db.Query("DELETE FROM sizes");
                db.Query("DELETE FROM transfers");
            }
            var legacy=new StorageStats();
            legacy.Read(right,none);
            Check(legacy.Types[2]==8 && legacy.Days.Sum()==0,"upgrade measures previous copies without inventing transfer dates");
            LiveReview(app);
            StopDuringReview(app);
            ParallelCopies();
            Check(app.TestTray(),"tray hide, restore and exit menu");
            window.Close();
            BackupTests();
            LayoutTests();
            DriveTests();
            ScheduleTests();
            GroupStatsTests();
            WatchTests();
            PlanTests();
            FrameSearchTests();
            NoticeTests();
            System.Threading.Tasks.Task.Run((Action)Media).GetAwaiter().GetResult();
            return 0;
        } catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
    }
}






