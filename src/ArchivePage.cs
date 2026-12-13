using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

sealed partial class App {
    async void OpenArchive(){
        bool active=true;
        try{
            string root=Backup.Root(Destination);
            if(!File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))&&!File.Exists(Path.Combine(root,".stillport","catalog.sqlite")))
                throw new IOException("Choose a folder containing a BitBurrow backup.");
            var tree=Tree();var details=new StackPanel();
            var rows=new DataGrid{Name="ArchiveFiles",IsReadOnly=true,AutoGenerateColumns=false,SelectionMode=DataGridSelectionMode.Single,
                HeadersVisibility=DataGridHeadersVisibility.Column,Background=System.Windows.Media.Brushes.White,BorderThickness=new Thickness(0),
                MinRowHeight=39,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=Color("#DFE8EF")};
            rows.Columns.Add(Badge.FileColumn("FileName"));
            foreach(var name in new[]{"Date","Type","Tags","Original"})rows.Columns.Add(new DataGridTextColumn{Header=name,Binding=new Binding(name),Width=name=="Original"?285:100});
            var search=new TextBox{Width=175,Padding=new Thickness(6),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0),ToolTip="Search names, paths, dates or tags"};
            var thumb=new Image{Height=154,Visibility=Visibility.Collapsed};var imageHost=new Grid();imageHost.Children.Add(thumb);
            Preview.Attach(rows,thumb,x=>((Archive)x).Location);
            var info=Heading("Reading the archive…",14);
            var center=new DockPanel();info.Margin=new Thickness(12);DockPanel.SetDock(info,Dock.Top);center.Children.Add(info);center.Children.Add(rows);
            List<Archive> entries=new List<Archive>();string folder="";
            Action refresh=delegate{
                var visible=entries.Where(x=>(folder==""||Library.Under(x.Original,folder))&&
                    (x.FileName+" "+x.Location+" "+x.Original+" "+x.Date+" "+x.Tags+" "+x.Type+
                     (x.Tags.Contains("Selfie")||x.Tags.Contains("Group photo")?" People":"")).IndexOf(search.Text,StringComparison.OrdinalIgnoreCase)>=0).ToList();
                rows.ItemsSource=visible;info.Text=visible.Count+" files    •    "+(folder==""?"All original locations":folder);
                if(visible.Count>0)rows.SelectedIndex=0;
            };
            tree.SelectedItemChanged+=delegate{var node=tree.SelectedItem as TreeViewItem;if(node!=null){folder=(string)node.Tag;refresh();}};
            search.TextChanged+=delegate{refresh();};
            rows.SelectionChanged+=delegate{
                var x=rows.SelectedItem as Archive;details.Children.Clear();if(x==null)return;
                details.Children.Add(Heading(x.FileName,16));Info(details,"Original location",x.Original);Info(details,"Backup location",x.Location);
                var versions=new ListBox{Name="ArchiveVersions",MaxHeight=128};
                List<VersionRow> records;
                try{
                    using(var db=new Catalog(root)){
                        var match=db.Query("SELECT id FROM registry WHERE location=? AND visible=1",DriveSetup.Encode(root,x.Original)).FirstOrDefault();
                        var f=new Registered{Location=x.Original,Key=x.key,Id=match==null?"":match[0]};
                        records=Recovery.Versions(db,f);
                    }
                }catch(Exception ex){details.Children.Add(Text(ex.Message));return;}
                Info(details,"Recoverable versions","Select a version to verify on restore.");
                foreach(var v in records){
                    var option=new ListBoxItem{Content=v.Storage+"   •   "+(v.Storage=="Snapshot"?v.Observed:Path.GetFileName(v.Relative)),ToolTip=v.Relative+"\nSHA-256   "+v.Hash};
                    versions.Items.Add(option);if(v.Relative==x.relative)versions.SelectedItem=option;
                }
                details.Children.Add(versions);
                ActionRow(details,Btn("Restore as new file…",async ()=>{
                    int i=versions.SelectedIndex;if(i<0||organizing!=null){Msg("Select a version and finish any current recovery job.");return;}
                    var dialog=new Microsoft.Win32.SaveFileDialog{FileName="Recovered-"+Path.GetFileName(x.Original),OverwritePrompt=false,AddExtension=false};
                    if(dialog.ShowDialog(Window)!=true)return;
                    var output=dialog.FileName;
                    var job=organizing=new CancellationTokenSource();UpdateControls();
                    try{
                        await Task.Run(()=>{using(var db=new Catalog(root)) Recovery.Restore(db,root,records[i],output,job.Token);});
                        Msg("Verified recovered copy   •   "+output);
                    }catch(Exception ex){Msg(ex.GetBaseException().Message);}
                    finally{organizing=null;job.Dispose();UpdateControls();}
                },true));
                ActionRow(details,Btn("Show in folder",()=>System.Diagnostics.Process.Start("explorer.exe","/select,\""+x.Location+"\"")),
                    Btn("Toggle landscape",()=>{
                        using(var db=new Catalog(root))db.Query(x.Tags.Contains("Landscapes")?"DELETE FROM landscapes WHERE hash=?":"INSERT OR IGNORE INTO landscapes VALUES(?)",x.hash);
                        OpenArchive();
                    }));
            };
            var right=new DockPanel();DockPanel.SetDock(imageHost,Dock.Top);right.Children.Add(imageHost);right.Children.Add(Scroll(details));
            Present("BrowseIndex",Page("Archive","Browse by original folder. Search by filename, tag, type or date.",
                Columns(Box("Original folders",tree),new Border{Style=(Style)Window.FindResource("Card"),Child=center},Box("Version history",right)),
                Text("Search    "),search,Btn("Refresh",OpenArchive),Btn("Create links for view",()=>{
                    if(rows.Items.Count>0)System.Diagnostics.Process.Start("explorer.exe","\""+Archive.Export(root,rows.Items.Cast<Archive>().ToList())+"\"");
                })),()=>active=false);
            entries=await Task.Run(()=>{using(var db=new Catalog(root))return Archive.Read(root,db);});
            if(!active)return;
            var top=Node(tree,"All files","","\uEDA2","#276A98");
            var dirs=new Dictionary<string,TreeViewItem>(StringComparer.OrdinalIgnoreCase);
            foreach(string path in entries.Select(x=>Path.GetDirectoryName(x.Original)).Where(x=>!String.IsNullOrEmpty(x)).Distinct().OrderBy(x=>x)){
                string current=Path.GetPathRoot(path);var parent=top;
                foreach(string part in new[]{current}.Concat(path.Substring(current.Length).Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries))){
                    current=Path.Combine(current,part);
                    if(!dirs.ContainsKey(current)){dirs[current]=Node(parent,part,current);dirs[current].IsExpanded=dirs.Count<25;}
                    parent=dirs[current];
                }
            }
            top.IsSelected=true;refresh();
        }catch(Exception ex){if(active)EmptyPage("BrowseIndex",ex.GetBaseException().Message);}
    }
}
