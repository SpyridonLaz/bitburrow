using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;

sealed partial class StorageStats {
    internal int Group;
    internal long Covered,Pending,Held;
    internal readonly Dictionary<string,long> Groups=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
    void Breakdown(Catalog db,string root,CancellationToken cancel)
    {
        foreach(var row in db.Query(@"SELECT CASE WHEN r.visible=0 THEN 2 WHEN EXISTS
          (SELECT 1 FROM items i WHERE i.hash=r.hash AND i.source IN (r.location,?||substr(r.location,3))
          AND i.target<>'') THEN 0 ELSE 1 END AS bucket,count(*)
          FROM registry r WHERE r.location IS NOT NULL GROUP BY bucket",root)){
            long count=long.Parse(row[1]);
            if(row[0]=="0") Covered=count; else if(row[0]=="1") Pending=count; else Held=count;
        }
        if(Group==0)return;
        var tags=Group==2?db.Query("SELECT subject,value FROM active_edits WHERE kind='tag'").ToLookup(x=>x[0]):null;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var r in db.Query(@"SELECT i.target,s.bytes,i.source,i.route,i.tags,d.folder,d.reason,r.id,r.hash,i.hash
            FROM routed i JOIN sizes s ON s.target=i.target
            LEFT JOIN backup_details d ON d.target=i.target AND d.hash=i.hash
            LEFT JOIN registry r ON r.location=i.source OR (r.location='@\'||substr(i.source,length(?)+1) AND instr(i.source,?)=1)
            WHERE i.target<>'' ORDER BY i.target,i.source",root,root)){
            cancel.ThrowIfCancellationRequested();
            long size=long.Parse(r[1]);
            var labels=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(Group==1)labels.Add(r[6]??r[3]??"Unclassified");
            if(Group==2){
                foreach(string tag in (r[4]??"").Split(','))if(tag.Trim()!="")labels.Add(tag.Trim());
                if(r[7]!=null && r[8]==r[9])foreach(var tag in tags[r[7]])labels.Add(tag[1]);
                if(labels.Count==0)labels.Add("Untagged");
            }
            if(Group==3)labels.Add(r[7]==null?"Not linked":r[8]==r[9]?"Latest indexed version":"Earlier version");
            if(Group==4)labels.Add(DriveSetup.Decode(root,r[5]??Path.GetDirectoryName(r[2])??"Unknown"));
            if(Group==5)labels.Add(Path.GetExtension(r[0]).ToLowerInvariant());
            foreach(var value in labels){
                string key=String.IsNullOrEmpty(value)?"No extension":value;
                if(!seen.Add(r[0]+"\0"+(Group==2?key:"")))continue;
                long bytes;Groups.TryGetValue(key,out bytes);Groups[key]=bytes+size;
            }
        }
    }
}

sealed partial class App {
    StorageStats lastStats=new StorageStats();
    bool manualOverview,automatic;
    readonly System.Diagnostics.Stopwatch elapsed=new System.Diagnostics.Stopwatch();
    ScanControl scanControl=new ScanControl();
    volatile int scanDone,scanTotal=-1,videoPermille;
    void ReportProgress(int done,int total) {
        videoPermille=0;
        scanDone=done;
        scanTotal=total;
        if (total<0) current="Counting files...";
    }
    readonly List<Item> activeFolders=new List<Item>();
    void UpdateActiveFolders(ScanControl.ActiveFile active,bool paused) {
        var next=new List<Item>();
        if (active!=null && automated==null) {
            for (string path=Path.GetDirectoryName(active.Path);!String.IsNullOrEmpty(path);path=Path.GetDirectoryName(path)) {
                Item folder;
                if (shownFolders.TryGetValue(path,out folder)) next.Add(folder);
            }
        }
        foreach(var folder in activeFolders) if(!next.Contains(folder)) folder.SetActivity(null);
        activeFolders.Clear();
        foreach(var folder in next) {
            folder.SetActivity(paused ? "Paused" : "Processing");
            activeFolders.Add(folder);
        }
    }
    void ShowProgress() {
        var batch=cancellation ?? automated;
        bool scanning=running && batch!=null;
        bool enabled=scanning && !batch.IsCancellationRequested;
        bool paused=enabled && scanControl.Paused;
        var active=scanControl.Current;
        UpdateActiveFolders(active,paused);
        var skip=Button("SkipCurrent");
        var pause=Button("PauseScan");
        skip.Visibility=pause.Visibility=scanning ? Visibility.Visible : Visibility.Collapsed;
        Button("ScanVirtual").Visibility=scanning ? Visibility.Collapsed : Visibility.Visible;
        skip.Tag=active;
        skip.IsEnabled=enabled && active!=null && !paused;
        pause.Content=paused ? "Resume" : "Pause";
        pause.IsEnabled=enabled;
        int total=scanTotal,done=scanDone;
        double percent=total>0 ? Math.Min(100,(done+videoPermille/1000.0)*100/total) : 0;
        bool unknown=running && total<0 && !paused;
        foreach (var name in new[]{"ScanBar","Busy"}) {
            var bar=Control<ProgressBar>(name);
            bar.IsIndeterminate=unknown || (name=="Busy" && !running && HasWork);
            bar.Value=percent;
        }
        Label("ScanPercent").Text=total>0 ? (done>=total ? "100%" : (Math.Floor(percent*10)/10).ToString("0.#")+"%") : "";
        Label("ScanSummary").Text=total<0 ? (running ? "Preparing..." : "Ready to scan") :
            String.Format("{0:N0} of {1:N0} checked   \u00b7   {2:0.#} files/sec",done,total,done/Math.Max(1,elapsed.Elapsed.TotalSeconds));
        Label("ScanCurrent").Text=running ? (paused ? "Paused   " : "")+(active==null ? current : Path.GetFileName(active.Path)) : total==0 ? "No files found" :
            total>0 && done==total ? "Finished" : total>0 ? "Stopped" : "No active scan";
    }
    void ChangeOverview(bool active){
        if(active){ReportProgress(0,-1);elapsed.Restart();}else elapsed.Stop();
        if(!manualOverview){
            automatic=true;
            Control<ComboBox>("Overview").SelectedIndex=active?2:0;
            automatic=false;
        }
        ShowProgress();
        DrawOverview();
    }
    void DrawBars(){
        var s=lastStats;
        Label("DriveTitle").Text=s.Title.Split('·')[0].Replace("Backup by type","").Trim()+"  Group by";
        var extra=Control<StackPanel>("ExtraBars");extra.Children.Clear();
        var values=s.Groups.OrderByDescending(x=>x.Value).ToList();
        if(s.Group==0)values=StorageStats.TypeNames.Select((x,i)=>new KeyValuePair<string,long>(x,s.Types[i])).ToList();
        var keys=new[]{"Video","Image","Other"};
        long total=s.Types.Sum();
        for(int i=0;i<Math.Max(3,values.Count);i++){
            TextBlock label,size;ProgressBar bar;
            if(i<3){
                label=Label(keys[i]+"Label");size=Label(keys[i]+"Size");bar=Control<ProgressBar>(keys[i]+"Bar");
            }else{
                var row=new DockPanel();label=Small("");size=Small("");size.HorizontalAlignment=HorizontalAlignment.Right;
                row.Children.Add(label);row.Children.Add(size);extra.Children.Add(row);
                bar=new ProgressBar{Style=(Style)Window.FindResource("Bar")};extra.Children.Add(bar);
            }
            var visible=i<values.Count?Visibility.Visible:Visibility.Collapsed;
            ((FrameworkElement)label.Parent).Visibility=bar.Visibility=visible;
            if(i>=values.Count)continue;
            var pair=values[i];label.Text=pair.Key;label.ToolTip=pair.Key;
            label.TextTrimming=TextTrimming.CharacterEllipsis;label.MaxWidth=285;
            size.Text=StorageStats.Size(pair.Value);bar.Value=total==0?0:100.0*pair.Value/total;
            bar.ToolTip=bar.Value.ToString("0.#")+"% of "+StorageStats.Size(total)+" cataloged"+(s.Group==2?" • Tags can overlap":"");
        }
        if(values.Count==0)extra.Children.Add(Small("No cataloged backup files yet."));
        Label("Capacity").ToolTip=s.Partial?"Some sizes unavailable":s.Group==2?"A file may have several tags.":"Space used on this drive";
    }
    TextBlock Small(string text){return new TextBlock{Text=text,Style=(Style)Window.FindResource("Small"),TextTrimming=TextTrimming.CharacterEllipsis};}
    void DrawOverview(){
        var s=lastStats;int k=Control<ComboBox>("Overview").SelectedIndex;
        Control<StackPanel>("ScanControls").Visibility=k==2?Visibility.Visible:Visibility.Collapsed;
        Control<Grid>("Analytics").Height=k==2?224:186;
        var panel=Control<StackPanel>("OverviewBody");panel.Children.Clear();
        panel.Visibility=k==3?Visibility.Collapsed:Visibility.Visible;
        Control<Grid>("HistoryBars").Visibility=Control<DockPanel>("HistoryDates").Visibility=k==3?Visibility.Visible:Visibility.Collapsed;
        var note=Label("TransferTotal");
        if(k==3){note.Text=StorageStats.Size(s.Days.Sum())+"   ·   Last 14 days";return;}
        if(k==1){
            note.Text="Watched folders";
            foreach(var e in changes.Take(3)){
                var line=new DockPanel{Height=30};var view=new Button{Content="View",Padding=new Thickness(7,2,7,2),FontSize=12};
                var selected=e;view.Click+=delegate{ActivityPage(selected);};DockPanel.SetDock(view,Dock.Right);line.Children.Add(view);
                line.Children.Add(Small(e.At+"    "+e.Kind+"    "+e.Name));panel.Children.Add(line);
            }
            if(changes.Count==0)panel.Children.Add(Small("Enable monitoring in Sources & schedules to see new changes."));
            return;
        }
        if(k==2){
            note.Text=(running?(scanControl.Paused?"Paused":"In progress"):"Idle")+"   "+elapsed.Elapsed.ToString(@"hh\:mm\:ss");
            ShowProgress();
            return;
        }
        long total=s.Covered+s.Pending+s.Held;
        note.Text="Last indexed versions";
        if(total==0){panel.Children.Add(Small("Run a scan to measure backup coverage."));return;}
        panel.Children.Add(Heading(String.Format("{0:N0} of {1:N0} have a backup record   ·   {2:P0}",s.Covered,total,(double)s.Covered/total),15));
        var stripe=new Grid{Height=11,Margin=new Thickness(0,8,0,7)};
        var legend=new System.Windows.Controls.Primitives.UniformGrid{Columns=3,Rows=1};
        var nums=new[]{s.Covered,s.Pending,s.Held};var colors=new[]{Brushes.SteelBlue,Brushes.DarkGoldenrod,Brushes.Firebrick};
        for(int i=0;i<3;i++){
            stripe.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(nums[i],GridUnitType.Star)});
            var block=new Border{Background=colors[i]};Grid.SetColumn(block,i);stripe.Children.Add(block);
            var col=new StackPanel();var key=Small(new[]{"Backed up","Uncopied","Held / excluded"}[i]);key.Foreground=colors[i];
            col.Children.Add(key);col.Children.Add(Heading(nums[i].ToString("N0"),14));legend.Children.Add(col);
        }
        panel.Children.Add(stripe);panel.Children.Add(legend);
        panel.ToolTip="Based on catalog records. Use Verify to check the stored bytes.";
    }
}
