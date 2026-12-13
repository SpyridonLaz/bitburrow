using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

sealed class SourceWatch : IDisposable {
    readonly FileSystemWatcher watcher;
    readonly Action<string,string,string> report;
    readonly string root;
    internal volatile bool Failed;
    internal SourceWatch(string directory,Action<string,string,string> report){
        this.report=report;
        root=Backup.Root(directory);
        watcher=new FileSystemWatcher(root){IncludeSubdirectories=true,InternalBufferSize=32768,
            NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size};
        watcher.Created+=(s,e)=>Send("Added",e.FullPath,null);
        watcher.Changed+=(s,e)=>Send("Modified",e.FullPath,null);
        watcher.Deleted+=(s,e)=>Send("Removed",e.FullPath,null);
        watcher.Renamed+=(s,e)=>Send("Renamed",e.FullPath,e.OldFullPath);
        watcher.Error+=delegate{Failed=true;report("Rescan needed",root,null);};
        try{watcher.EnableRaisingEvents=true;}catch{watcher.Dispose();throw;}
    }
    bool Visible(string path){
        return path!=null && path.StartsWith(root,StringComparison.OrdinalIgnoreCase) &&
            !path.Substring(root.Length).Split('\\').Any(DriveSetup.Reserved);
    }
    void Send(string kind,string path,string old){
        if(!Visible(path)){if(Visible(old))report("Removed",old,null);return;}
        if(old!=null&&!Visible(old)){kind="Added";old=null;}
        report(kind,path,old);
    }
    public void Dispose(){watcher.Dispose();}
}

sealed class ChangeEntry {
    public string At {get;set;}
    public string Kind {get;set;}
    public string Name {get;set;}
    public string Folder {get;set;}
    internal string Full,Old;
}

sealed partial class App {
    readonly List<ChangeEntry> changes=new List<ChangeEntry>();
    readonly Dictionary<string,SourceWatch> watches=new Dictionary<string,SourceWatch>(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentQueue<ChangeEntry> incoming=new ConcurrentQueue<ChangeEntry>();
    readonly DispatcherTimer batchClock=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
    Action refreshActivity;
    int overflow;
    void BeginWatching(){
        batchClock.Tick+=delegate{FlushChanges();};
        batchClock.Start();
        UpdateWatches();
    }
    void StopWatching(){
        batchClock.Stop();
        foreach(var w in watches.Values)w.Dispose();
        watches.Clear();
    }
    void OnChange(string kind,string path,string old){
        if(incoming.Count>=4096){Interlocked.Exchange(ref overflow,1);return;}
        incoming.Enqueue(new ChangeEntry{At=DateTime.Now.ToString("HH:mm:ss"),Kind=kind,Full=path,Old=old,
            Name=(old==null?"":Path.GetFileName(old)+" → ")+Path.GetFileName(path),Folder=Path.GetDirectoryName(path)});
    }
    void UpdateWatches(){
        if(quitting)return;
        var desired=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try{
            foreach(var pair in GetBook().Entries.Where(p=>p.Watch)){
                try{
                    string path=pair.Source;
                    if(Library.Under(path,pair.Destination))path=DriveSetup.Decode(pair.Locate(),DriveSetup.Encode(pair.Destination,path));
                    desired.Add(Backup.Root(path));
                    pair.Monitoring="Watching";
                }catch(Exception){pair.Monitoring="Offline";}
            }
            foreach(string path in watches.Keys.ToArray()){
                if(!desired.Contains(path)||watches[path].Failed){watches[path].Dispose();watches.Remove(path);}
            }
            foreach(string path in desired.Where(x=>!watches.ContainsKey(x))){
                try{watches.Add(path,new SourceWatch(path,OnChange));}
                catch(Exception){OnChange("Watch unavailable",path,null);}
            }
        }catch(Exception ex){Msg("Monitoring unavailable • "+ex.Message);}
    }
    void FlushChanges(){
        if(Interlocked.Exchange(ref overflow,0)!=0)OnChange("Rescan needed","Event limit reached",null);
        var grouped=new Dictionary<string,ChangeEntry>(StringComparer.OrdinalIgnoreCase);
        ChangeEntry e;
        while(grouped.Count<4096 && incoming.TryDequeue(out e)){
            ChangeEntry previous;
            if(grouped.TryGetValue(e.Full,out previous)&&e.Kind=="Modified"&&(previous.Kind=="Added"||previous.Kind=="Renamed"))continue;
            grouped[e.Full]=e;
        }
        if(grouped.Count==0)return;
        changes.InsertRange(0,grouped.Values.Reverse());
        if(changes.Count>500)changes.RemoveRange(500,changes.Count-500);
        if(refreshActivity!=null)refreshActivity();
        if(Control<ComboBox>("Overview").SelectedIndex==1)DrawOverview();
        if(tray!=null && book!=null && book.Notify && !quitting){
            string summary=String.Join("   •   ",grouped.Values.GroupBy(x=>x.Kind).Select(g=>g.Count()+" "+g.Key.ToLowerInvariant()));
            if(!book.HideNames && grouped.Count==1)summary+="\n"+changes[0].Name;
            try{tray.ShowBalloonTip(4500,"BitBurrow • Source changes",summary.Substring(0,Math.Min(230,summary.Length)),System.Windows.Forms.ToolTipIcon.Info);}
            catch(InvalidOperationException){}
        }
    }
    void ActivityPage(ChangeEntry select){
        var list=List(new[]{"Time","Change","Item","Folder"},new[]{1.1,1.3,2.4,2.9});
        var details=new StackPanel();
        var history=List(new[]{"When","Source","Result"},new[]{1.2,1.7,2.5});
        try{
            if(File.Exists(Path.Combine(Destination,".bitburrow","catalog.sqlite")))
                using(var db=new Catalog(Destination))history.ItemsSource=db.Query("SELECT stamp,source,result FROM history ORDER BY rowid DESC LIMIT 200");
        }catch(Exception ex){Msg(ex.Message);}
        var filter=new ComboBox{ItemsSource=new[]{"All events","Added","Modified","Renamed","Removed","Rescan needed"},SelectedIndex=0,Width=145,Padding=new Thickness(7,5,7,5),Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        ChangeEntry[] visible=null;
        list.CanUserSortColumns=false;
        list.SelectionChanged+=delegate{
            int i=list.SelectedIndex;details.Children.Clear();
            if(i<0||i>=visible.Length)return;
            var row=visible[i];details.Children.Add(Heading(row.Kind,18));Info(details,"Location",row.Full);
            if(row.Old!=null)Info(details,"Previous location",row.Old);
            Info(details,"Detected",row.At);
            Info(details,"Next step","Run Scan only to update the index. No automatic moves or deletions are performed.");
            if(File.Exists(row.Full))ActionRow(details,Btn("Show in Explorer",()=>System.Diagnostics.Process.Start("explorer.exe","/select,\""+row.Full+"\"")));
            ActionRow(details,Btn("Notification settings",()=>Manage("")));
        };
        Action update=delegate{
            visible=changes.Where(x=>filter.SelectedIndex==0||x.Kind==(string)filter.SelectedItem).ToArray();
            list.ItemsSource=visible.Select(x=>new[]{x.At,x.Kind,x.Name,x.Folder}).ToList();
            int ix=Array.IndexOf(visible,select);if(visible.Length>0)list.SelectedIndex=ix<0?0:ix;
            else {details.Children.Clear();details.Children.Add(Text("Enable monitoring for a saved pair in Sources & schedules. Changes appear here while BitBurrow is open."));}
        };
        filter.SelectionChanged+=delegate{update();};update();
        var left=new Grid();left.RowDefinitions.Add(new RowDefinition{Height=new GridLength(2,GridUnitType.Star)});left.RowDefinitions.Add(new RowDefinition());
        var bottom=Box("Backup history    •    Selected repository",history);Grid.SetRow(bottom,1);bottom.Margin=new Thickness(0,10,0,0);
        left.Children.Add(Box("Source changes    •    Current session",list));left.Children.Add(bottom);
        Present("Activity",Page("Activity","Source changes and backup jobs",Columns(left,Box("Event details",Scroll(details)),null),filter,Btn("Sources & schedules",Schedules)),()=>refreshActivity=null);
        refreshActivity=update;
    }
}
