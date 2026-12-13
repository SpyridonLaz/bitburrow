using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;
using Forms=System.Windows.Forms;

sealed partial class App
{
    CancellationTokenSource organizing;
    void Organize(string protect)
    {
        string root=Backup.Root(Destination);
        if (!File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))) {
            if (!Directory.Exists(Path.Combine(root,@".bitburrow\.manifests")))
                throw new IOException("Choose a destination and run Scan only or an initial backup first.");
            if (MessageBox.Show(Window,"The catalog is missing. Create a new catalog here to recover files from the existing manifests?\n"+root,
                "Open recovery",MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
        }
        if(activeOrganizer!=null && activeOrganizer.Root==root && protect==null){activeOrganizer.Show();return;}
        var db=new Catalog(root);
        try{new Organizer(this,db,root,protect).Show();}catch{db.Dispose();throw;}
    }

    Organizer activeOrganizer;
    sealed partial class Organizer
    {
        readonly Catalog db;
        readonly App app;
        readonly Window win;
        readonly UserControl view;
        bool detached,working,loaded;
        string folderPath;
        readonly Dictionary<string,TreeViewItem> folders=new Dictionary<string,TreeViewItem>(StringComparer.OrdinalIgnoreCase);
        internal string Root {get{return root;}}
        readonly string root,repository;
        readonly DataGrid files;
        readonly TreeView tree;
        List<Registered> entries=new List<Registered>();
        string scope="";
        Planner preview;
        Registered versionFile;
        T Get<T>(string name) where T:class {return (T)view.FindName(name);}
        string Text(string name) {return Get<TextBox>(name).Text.Trim();}
        void Note(string message) {Get<TextBlock>("Notice").Text=message;}
        void Bind(string name,Action action)
        {
            Get<Button>(name).Click+=delegate {Guard(action);};
        }
        void Guard(Action action)
        {
            try {
                if (DriveSetup.Id(root)!=repository) throw new IOException("Repository changed. Reopen Organize.");
                action();
            } catch (Exception ex) {Note(ex.GetBaseException().Message);}
        }
        Registered[] Selected()
        {
            var set=files.SelectedItems.Cast<Registered>().ToArray();
            if (set.Length==0) throw new IOException("Select one or more files.");
            return set;
        }
        Registered One()
        {
            var set=Selected();
            if (set.Length!=1) throw new IOException("Select one file.");
            return set[0];
        }
        internal Organizer(App app,Catalog db,string root,string protect)
        {
            this.db=db; this.root=root; this.app=app; repository=DriveSetup.Id(root);
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Organize.xaml"))
                view=(UserControl)XamlReader.Load(stream);
            win=app.Window;
            files=Get<DataGrid>("Files");
            tree=Get<TreeView>("Tree");
            Preview.Attach(files,Get<Image>("FilePreview"),item=>((Registered)item).Location);
            files.SelectionChanged+=delegate{Details();};
            Bind("Locate",()=>{
                var f=One();Get<TextBox>("Find").Text="";
                if(!folders.ContainsKey(f.DirectoryName))return;
                var node=folders[f.DirectoryName];
                for(var parent=node.Parent as TreeViewItem;parent!=null;parent=parent.Parent as TreeViewItem)parent.IsExpanded=true;
                node.IsSelected=true;node.BringIntoView();files.SelectedItem=f;files.ScrollIntoView(f);
            });
            Bind("Favorite",()=>{
                Get<TextBox>("Branch").Text="Favorites";
                Membership(true);
            });
            Bind("ProtectNode",()=>Folder(folderPath??One().DirectoryName,true));
            tree.SelectedItemChanged+=delegate {
                var node=tree.SelectedItem as TreeViewItem;
                if (node==null) return;
                string key=(string)node.Tag;
                folderPath=key.StartsWith("|")?key.Substring(1):null;
                scope=folderPath==null?key:"";
                if (scope!="") Get<TextBox>("Branch").Text=scope;
                Filter();
                if(folderPath!=null)files.SelectAll();
            };
            Get<TextBox>("Find").TextChanged+=delegate {Filter();};
            Get<Button>("StopJob").Click+=delegate {if (app.organizing!=null) app.organizing.Cancel();};
            Bind("RefreshLibrary",Refresh);
            Bind("Undo",()=>{Library.Undo(db,false);Refresh();});
            Bind("Redo",()=>{Library.Undo(db,true);Refresh();});
            Bind("History",()=>ShowList("Virtual edit history",db.Query("SELECT batch,kind,subject,value,enabled,undone FROM edits ORDER BY id DESC")
                .Select(x=>x[0].Substring(0,8)+"   "+(x[5]=="1"?"Undone   ":"")+(x[4]=="1"?"+ ":"− ")+x[1]+"   "+x[2]+"   "+x[3])));
            Bind("Pending",InspectPending);
            Bind("FileManifest",()=>{
                var dialog=new Microsoft.Win32.OpenFileDialog {InitialDirectory=Path.Combine(root,@".bitburrow\.manifests"),
                    Filter="File snapshot|version-*.xml",Title="Choose a trusted version manifest from this repository"};
                if (dialog.ShowDialog(win)!=true) return;
                var version=Recovery.FromManifest(root,dialog.FileName);
                Get<DataGrid>("VersionList").ItemsSource=new[]{version};
                Get<DataGrid>("VersionList").SelectedIndex=0;
                Get<TextBlock>("VersionTitle").Text=version.OriginalName+"  •  Manifest only. Choose Restore as new file to verify and recover.";
            });
            Bind("Snapshot",()=>{
                var name="collections-"+Guid.NewGuid().ToString("N");
                var xml=new XElement("collections",new XAttribute("utc",DateTime.UtcNow.ToString("o")),
                    db.Query("SELECT kind,subject,value FROM active_edits").Select(r=>new XElement("edit",
                        new XAttribute("kind",r[0]),new XAttribute("subject",r[1]),new XAttribute("value",r[2]))),
                    entries.Select(f=>new XElement("item",new XAttribute("id",f.Id),new XAttribute("location",f.Location),
                        new XAttribute("sha256",f.Hash),new XAttribute("tags",f.Tags),
                        f.Branches.Select(b=>new XElement("branch",b)))));
                Recovery.Manifest(root,name,xml);
                string database=db.Snapshot();
                Note("Saved structure in .manifests and repository metadata in "+database);
            });
            Bind("GroupCapture",()=>{
                var member=One();
                if (!member.Protection.StartsWith("Folder") && !member.Protection.StartsWith("Bundle"))
                    throw new IOException("Choose a protected folder or bundle member.");
                var members=entries.Where(x=>x.Protection==member.Protection).ToList();
                if (MessageBox.Show(win,member.Protection+"\nCapture "+members.Count+" indexed files ("+
                    StorageStats.Size(members.Sum(f=>f.Bytes))+")? Close programs editing this group before capture.",
                    "Group snapshot",MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
                string path=null;
                Work(t=>path=GroupSnapshot.Capture(db,root,member,t),()=>Note("Saved group manifest • "+path));
            });
            Bind("GroupRestore",()=>{
                var dialog=new Microsoft.Win32.OpenFileDialog {InitialDirectory=Path.Combine(root,@".bitburrow\.manifests"),
                    Filter="Group snapshot|group-*.xml",Title="Select a trusted group manifest from this repository"};
                if (dialog.ShowDialog(win)!=true) return;
                string manifest=dialog.FileName;
                string folder=Pick("");
                if (folder==null) return;
                string target=Path.Combine(folder,"Recovered-"+Path.GetFileNameWithoutExtension(manifest));
                if (MessageBox.Show(win,"Restore all captured files to a new folder?\n"+target,
                    "Recover group",MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
                Work(t=>GroupSnapshot.Restore(db,root,manifest,target,t),()=>Note("Group restored • "+target));
            });
            Bind("Include",()=>Membership(true));
            Bind("Exclude",()=>Membership(false));
            Bind("Rename",()=>{
                string path=Library.Branch(Text("Branch"));
                if (scope=="") throw new IOException("Choose a custom branch to move.");
                if (entries.Any(f=>f.Branches.Any(b=>Library.Under(b,path))))
                    throw new IOException("That collection already exists. Choose a new path.");
                if (MessageBox.Show(win,"Move the virtual branch "+scope+" to "+path+"?",
                    "Move branch",MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
                Library.Rename(db,scope,path);
                scope=path;
                Refresh();
            });
            Bind("Tag",()=>Assign("tag",Value(),true));
            Bind("Untag",()=>Assign("tag",Value(),false));
            Bind("Rule",()=>Rule(true));
            Bind("Unrule",()=>Rule(false));
            Bind("Folder",()=>Folder(Pick(app.SourceFolder),true));
            Bind("Unfolder",()=>Folder(Pick(app.SourceFolder),false));
            Bind("Bundle",Bundle);
            Bind("Unbundle",Unbundle);
            Bind("Dismiss",()=>Assign("dismiss","review",true));
            Bind("Destination",()=>{string path=Pick(Text("Target"));if (path!=null) Get<TextBox>("Target").Text=path;});
            Bind("Plan",()=>Plan(false));
            Bind("PlanAll",()=>Plan(true));
            Bind("Export",()=>{
                if (preview==null) throw new IOException("Generate a preview first.");
                preview.Save(root);Note("Saved .bitburrow\\.manifests\\preview-"+preview.Id+".xml");
            });
            Bind("Versions",()=>Versions(One()));
            Bind("Capture",()=>{
                var set=Selected();
                if (MessageBox.Show(win,"Save verified byte copies of "+set.Length+" file(s) in "+root+@".bitburrow\.versions ?",
                    "Capture versions",MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
                Work(t=>{foreach (var f in set) Recovery.Capture(db,root,f,t);},()=>{Versions(set[0]);Note("Captured "+set.Length+" verified versions.");});
            });
            Bind("RestoreVersion",RestoreVersion);
            files.ContextMenu=new ContextMenu();
            AddFileCommands();
            foreach (var name in new[]{"Include","Exclude","Tag","Versions","Bundle","Unbundle","Dismiss"}) {
                var control=Get<Button>(name);
                var menu=new MenuItem {Header=control.Content};
                menu.Click+=delegate {control.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));};
                files.ContextMenu.Items.Add(menu);
            }
            var single=new MenuItem {Header="Treat containing folder as single item"};
            single.Click+=delegate {Guard(()=>Folder(Path.GetDirectoryName(One().Location),true));};
            files.ContextMenu.Items.Add(single);
            view.Loaded+=delegate {if(loaded)return;loaded=true;Guard(delegate {
                Refresh();
                if (protect!=null) Folder(protect,true);
                else if (Recovery.Pending(db).Any())
                    Work(t=>Recovery.Reconcile(db,root,t),()=>Note(Recovery.Pending(db).Any() ?
                        "Unfinished copies found. Open Recovery → Inspect unfinished copies." : "Published copies verified."));
            });};
        }

        internal void Show() {
            if(app.Control<ContentControl>("PageHost").Content==view)return;
            detached=false;
            app.Present("Organize",view,()=>{
                detached=true;
                if(!working){db.Dispose();if(app.activeOrganizer==this)app.activeOrganizer=null;}
            });
            app.activeOrganizer=this;
        }
        void Details(){
            var f=files.SelectedItem as Registered;
            var count=files.SelectedItems.Count;
            Get<TextBlock>("SelectionTitle").Text=count>1?count+" indexed files":f==null?"Select a file":f.DisplayName;
            Get<TextBlock>("LocationInfo").Text=count>1?(folderPath??"Multiple items")+"\n\nActions apply to selected indexed files.":f==null?"":"Original location\n"+f.Location+"\n\n"+f.State+"    •    "+StorageStats.Size(f.Bytes)+"\n\nCollections\n"+f.Collections.Replace("  |  ","\n")+"\n\n"+f.Protection+" "+f.GroupSize;
            Get<Button>("Locate").IsEnabled=count==1;
            Get<Button>("Favorite").IsEnabled=count>0;
            Get<Button>("ProtectNode").IsEnabled=folderPath!=null||count==1;
        }
        void InspectPending()
        {
            var jobs=db.Query("SELECT job,state,target,stage,hash FROM journal WHERE state<>'COMPLETED' ORDER BY rowid DESC");
            if (jobs.Count==0) {Note("No unfinished copies.");return;}
            var panel=new DockPanel {Margin=new Thickness(12)};
            var resume=new Button {Content="Verify and resume selected file",IsEnabled=false,Padding=new Thickness(12,7,12,7)};
            DockPanel.SetDock(resume,Dock.Bottom);
            panel.Children.Add(resume);
            var list=new ListBox {ItemsSource=jobs.Select(r=>r[1]+"   "+r[2]+"\nStaging file   "+r[3]+"\n").ToArray()};
            panel.Children.Add(list);
            ShowHistory(panel);
            list.SelectionChanged+=delegate {
                var index=list.SelectedIndex;
                resume.IsEnabled=index>=0 && jobs[index][1]=="VERIFIED" && jobs[index][4]!="group";
            };
            resume.Click+=delegate {
            var row=jobs[list.SelectedIndex];
            if (MessageBox.Show(win,"Recheck the file and publish it here if the path is free?\n"+row[2],
                "Resume copy",MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
            Work(t=>Recovery.Resume(db,root,row[0],t),()=>{resume.IsEnabled=false;Note("Verified and completed • "+row[2]);});
            };
        }
        void ShowHistory(UIElement child){
            var host=Get<DockPanel>("HistoryContent");host.Children.Clear();host.Children.Add(child);
            Get<TabControl>("Pages").SelectedIndex=3;
        }
        void ShowList(string title,IEnumerable<string> lines)
        {
            ShowHistory(app.Box(title,new ListBox{ItemsSource=lines.DefaultIfEmpty("No entries.").ToList()}));
        }

        async void Work(Action<CancellationToken> job,Action done)
        {
            if (app.organizing!=null) {Note("Another recovery or preview operation is running. Please wait.");return;}
            var cancel=app.organizing=new CancellationTokenSource();
            working=true;app.UpdateControls();
            Get<Button>("StopJob").IsEnabled=true;
            Note("Checking files…");
            try {
                await Task.Run(()=>job(cancel.Token));
                Guard(done);
            } catch (OperationCanceledException) {Note("Stopped. Completed copies retained. Inspect Recovery for partial copies.");}
              catch (Exception ex) {Note(ex.GetBaseException().Message);}
            finally {
                working=false;
                Get<Button>("StopJob").IsEnabled=false;
                app.organizing=null;cancel.Dispose();app.UpdateControls();
                if(detached){db.Dispose();if(app.activeOrganizer==this)app.activeOrganizer=null;}
            }
        }

        void Refresh()
        {
            var ids=new HashSet<string>(files.SelectedItems.Cast<Registered>().Select(x=>x.Id));
            entries=Library.Read(db,root);
            var prior=scope;
            string priorFolder=folderPath;
            tree.Items.Clear();folders.Clear();
            var physical=new TreeViewItem{Header="Source folders",Tag="",IsExpanded=true,FontWeight=FontWeights.SemiBold};
            tree.Items.Add(physical);
            foreach(string path in entries.Select(f=>f.DirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x)){
                var parent=physical;
                string current=Path.GetPathRoot(path);
                foreach(var name in new[]{current}.Concat(path.Substring(current.Length).Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries))){
                    if(name!=Path.GetPathRoot(path))current=Path.Combine(current,name);
                    if(!folders.ContainsKey(current)){
                        var node=new TreeViewItem{Header="▸  "+name,Tag="|"+current,IsExpanded=folders.Count<25,ToolTip=current,FontWeight=FontWeights.Normal};
                        parent.Items.Add(node);folders[current]=node;
                    }
                    parent=folders[current];
                }
            }
            var nodes=new Dictionary<string,TreeViewItem>(StringComparer.OrdinalIgnoreCase);
            nodes[""]=new TreeViewItem {Header="Collections   /   All items",Tag="",IsExpanded=true,FontWeight=FontWeights.SemiBold};
            tree.Items.Add(nodes[""]);
            foreach (var path in entries.SelectMany(f=>f.Branches).Concat(db.Query("SELECT subject FROM active_edits WHERE kind='rule'").Select(x=>x[0])).Distinct().OrderBy(x=>x)) {
                string key="";
                foreach (string part in path.Split('\\')) {
                    var parent=nodes[key];
                    key=key=="" ? part : key+"\\"+part;
                    if (nodes.ContainsKey(key)) continue;
                    nodes[key]=new TreeViewItem {Header=part,Tag=key,IsExpanded=true,FontWeight=FontWeights.Normal};
                    parent.Items.Add(nodes[key]);
                }
            }
            scope=nodes.ContainsKey(prior)?prior:"";
            (priorFolder!=null&&folders.ContainsKey(priorFolder)?folders[priorFolder]:nodes[scope]).IsSelected=true;
            Filter();
            if(ids.Count>0){
                files.UnselectAll();
                foreach (Registered f in files.Items) if (ids.Contains(f.Id)) files.SelectedItems.Add(f);
                if(files.SelectedItems.Count==0&&files.Items.Count>0)files.SelectedIndex=0;
            }
            if(app.Control<ComboBox>("GroupBy").SelectedIndex==2)app.LoadStats();
            preview=null; Get<DataGrid>("Routes").ItemsSource=null;
            Get<TextBlock>("Summary").Text="Choose a destination and preview the current selection or branch.";
        }
        void Filter()
        {
            string query=Text("Find");
            var list=entries.Where(f=>(folderPath==null||Library.Under(f.Location,folderPath))&&(scope=="" || f.Branches.Any(b=>Library.Under(b,scope))) &&
                (f.DisplayName+" "+f.Location+" "+f.Tags+" "+f.Category+" "+f.Protection+" "+f.State+" "+f.Collections)
                .IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            files.ItemsSource=list;
            if(list.Count>0)files.SelectedIndex=0;
            Details();
            Note(list.Count+" of "+entries.Count+" indexed items  •  Run Scan only to update the index. Private and held files are omitted.");
        }
        string Value()
        {
            var tag=Text("Value");
            if (tag=="" || tag.Contains(",")) throw new IOException("Enter one tag or type in the field beside Add tag.");
            return tag;
        }
        void Assign(string kind,string value,bool enable)
        {
            Library.Edit(db,Selected().Select(f=>new[]{kind,f.Id,value,enable?"1":"0"}));
            Refresh();
        }
        void Membership(bool include)
        {
            string branch=Library.Branch(Text("Branch"));
            Library.Edit(db,Selected().SelectMany(f=>new[]{new[]{"include",f.Id,branch,include?"1":"0"},
                new[]{"exclude",f.Id,branch,include?"0":"1"}}));
            Refresh();
        }
        void Rule(bool enable)
        {
            Library.Edit(db,new[]{new[]{"rule",Library.Branch(Text("Branch")),Value(),enable?"1":"0"}});
            Refresh();
        }
        string Pick(string initial)
        {
            using (var dialog=new Forms.FolderBrowserDialog {SelectedPath=initial,ShowNewFolderButton=false})
                return dialog.ShowDialog()==Forms.DialogResult.OK ? dialog.SelectedPath : null;
        }
        void Folder(string path,bool protect)
        {
            if (path==null) return;
            string full=Backup.Root(path);
            if (MessageBox.Show(win,(protect?"Protect all descendants of ":"Remove folder protection from ")+full+"?",
                "Virtual organization",MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
            Library.Edit(db,new[]{new[]{"folder",DriveSetup.Encode(root,full),"tree",protect?"1":"0"}});
            Refresh();
        }
        void Bundle()
        {
            var set=Selected();
            if (set.Length<2 || set.Any(f=>f.Protection.StartsWith("Bundle") || f.Protection.StartsWith("Folder")) ||
                set.Select(f=>Path.GetDirectoryName(f.Location)).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1)
                throw new IOException("Choose two or more ungrouped files in the same folder.");
            Assign("bundle",Guid.NewGuid().ToString("N"),true);
        }
        void Unbundle()
        {
            var rows=db.Query("SELECT subject,value FROM active_edits WHERE kind='bundle'");
            var ids=Selected().Select(f=>f.Id).ToList();
            var groups=rows.Where(r=>ids.Contains(r[0])).Select(r=>r[1]).ToList();
            Library.Edit(db,rows.Where(r=>groups.Contains(r[1])).Select(r=>new[]{"bundle",r[0],r[1],"0"}));
            Refresh();
        }
        void Plan(bool all)
        {
            var set=all ? entries.Where(f=>(folderPath==null||Library.Under(f.Location,folderPath))&&(scope=="" || f.Branches.Any(b=>Library.Under(b,scope)))).ToArray() : Selected();
            if (set.Length==0) throw new IOException("This branch is empty.");
            string target=Text("Target");
            Planner plan=null;
            var branch=scope;
            Work(t=>plan=new Planner(set,branch,target,t),()=>{
                preview=plan;
                Get<DataGrid>("Routes").ItemsSource=plan.Rows;
                Get<TextBlock>("Summary").Text=plan.Summary();
                Get<TabControl>("Pages").SelectedIndex=1;
                Note("Dry run "+plan.Id+"  •  No source or destination changes.");
            });
        }
        void Versions(Registered f)
        {
            versionFile=f;
            var versions=Recovery.Versions(db,f);
            Get<DataGrid>("VersionList").ItemsSource=versions;
            Get<TextBlock>("VersionTitle").Text=f.Location+"  •  "+versions.Count+" recorded copies. Availability and hash checked on restore.";
            Get<TabControl>("Pages").SelectedIndex=2;
        }
        void RestoreVersion()
        {
            var version=Get<DataGrid>("VersionList").SelectedItem as VersionRow;
            if (version==null) throw new IOException("Select a captured version first.");
            var dialog=new Microsoft.Win32.SaveFileDialog {FileName="Recovered-"+(version.OriginalName??versionFile.Name),OverwritePrompt=false,AddExtension=false};
            if (dialog.ShowDialog(win)!=true) return;
            string target=dialog.FileName;
            Work(t=>Recovery.Restore(db,root,version,target,t),()=>Note("Verified recovered copy • "+target));
        }
    }
}
