using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Xml.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

sealed class Pair
{
    public string Source {get;set;}
    public string Destination {get;set;}
    public string Result {get;set;}
    public string State {get {return Enabled ? "On" : "Paused";}}
    internal bool Watch;
    public string Monitoring {get;set;}
    internal string Id;
    internal bool Enabled=true;
    internal int Seconds;
    internal DateTime Last;

    internal string Locate()
    {
        if (DriveSetup.Id(Destination)==Id) return Backup.Root(Destination);
        foreach (var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed || d.DriveType==DriveType.Removable)) {
            string candidate=Path.Combine(drive.Name,Destination.Substring(3));
            try {
                if (DriveSetup.Id(candidate)==Id) return Backup.Root(candidate);
            } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
        throw new IOException("Destination offline");
    }

    internal string Run(string root,CancellationToken cancel,Action<string> progress=null,Action<int,int> counts=null,ScanControl controls=null)
    {
        if (String.IsNullOrEmpty(Id) || DriveSetup.Id(root)!=Id) throw new IOException("Destination changed");
        string path=DriveSetup.Decode(root,DriveSetup.Encode(Destination,Source));
        if (!Directory.Exists(path)) throw new IOException("Source offline");
        int copied=0,held=0,errors=0;
        using (var scanner=new Scanner(cancel,Seconds))
        using (var job=new Backup(path,root,cancel,scanner.Inspect,item=>{
            if (item.Status=="Copied") copied++;
            if (item.Status=="Review") held++;
            if (item.Status=="Error") errors++;
        },name=>{if(progress!=null)progress(name);})) {
            job.Progress=counts;
            job.Controls=scanner.Controls=controls;
            job.VideoChanged=file=>scanner.token=file==null ? cancel : file.Token;
            job.Run();
        }
        string result=String.Format("{0} copied, {1} review, {2} errors",copied,held,errors);
        if (DriveSetup.Id(root)!=Id) throw new IOException("Destination disconnected");
        using (var db=new Catalog(root))
            db.Query("INSERT INTO history VALUES(?,?,?)",DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),path,"Scheduled • "+result);
        return result;
    }
}

sealed class ScheduleBook
{
    internal bool Notify=true,HideNames=true;
    internal string First="09:00",Second="21:00";
    internal readonly List<Pair> Entries=new List<Pair>();
    readonly string file;
    internal ScheduleBook(string path)
    {
        file=path;
        if (!File.Exists(file)) return;
        var root=XDocument.Load(file).Root;
        Notify=(bool?)root.Attribute("notify")??true;
        HideNames=(bool?)root.Attribute("hideNames")??true;
        First=(string)root.Attribute("first");
        Second=(string)root.Attribute("second");
        foreach (var row in root.Elements("pair")) {
            Entries.Add(new Pair {
                Source=(string)row.Element("source"),Destination=(string)row.Element("destination"),
                Id=(string)row.Element("id"),Result=(string)row.Element("result"),
                Seconds=DriveSetup.Seconds((string)row.Element("sample")),
                Watch=(bool?)row.Element("watch")??false,Monitoring=((bool?)row.Element("watch")??false)?"Pending":"Off",
                Enabled=(bool)row.Element("enabled"),Last=new DateTime((long)row.Element("last"))
            });
        }
    }

    internal DateTime Slot(DateTime now)
    {
        var times=new[]{First,Second}.Select(s=>now.Date.Add(TimeSpan.ParseExact(s,@"hh\:mm",CultureInfo.InvariantCulture)));
        return times.Select(t=>t<=now ? t : t.AddDays(-1)).Max();
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        string temp=file+".tmp";
        var root=new XElement("schedule",new XAttribute("notify",Notify),new XAttribute("hideNames",HideNames),new XAttribute("first",First),new XAttribute("second",Second));
        foreach (var pair in Entries)
            root.Add(new XElement("pair",new XElement("source",pair.Source),new XElement("destination",pair.Destination),
                new XElement("id",pair.Id),new XElement("result",pair.Result),new XElement("sample",pair.Seconds),
                new XElement("watch",pair.Watch),new XElement("enabled",pair.Enabled),new XElement("last",pair.Last.Ticks)));
        root.Save(temp);
        if (File.Exists(file)) File.Replace(temp,file,null);
        else File.Move(temp,file);
    }
}

sealed partial class App
{
    ScheduleBook book;
    readonly DispatcherTimer clock=new DispatcherTimer {Interval=TimeSpan.FromSeconds(30)};
    CancellationTokenSource automated;
    DateTime retry;

    ScheduleBook GetBook()
    {
        if (book==null) book=new ScheduleBook(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BitBurrow","schedule.xml"));
        return book;
    }

    async void TickSchedule()
    {
        if (quitting || HasWork || automated!=null || !Window.IsEnabled || DateTime.Now<retry) return;
        try {
            var schedule=GetBook();
            var slot=schedule.Slot(DateTime.Now);
            var due=schedule.Entries.Where(p=>p.Enabled && p.Last<slot).ToList();
            if (due.Count==0) return;
            automated=new CancellationTokenSource();
            var token=automated.Token;
            Busy(true);
            timer.Start();
            Button("Start").IsEnabled=true;
            Label("Message").Text="Scheduled backup in progress";
            tray.Text="BitBurrow • Scheduled backup";
            foreach (var pair in due) {
                token.ThrowIfCancellationRequested();
                try {
                    string result=await Task.Run(()=>pair.Run(pair.Locate(),token,path=>current=Path.GetFileName(path),ReportProgress,scanControl));
                    pair.Result=DateTime.Now.ToString("g")+" • "+result;
                    pair.Last=slot;
                } catch (OperationCanceledException) {throw;}
                  catch (Exception ex) {
                    pair.Result="Retry pending • "+ex.GetBaseException().Message;
                    retry=DateTime.Now.AddMinutes(5);
                }
                schedule.Save();
                Label("Message").Text=pair.Result;
                Label("Message").ToolTip=pair.Result;
            }
        } catch (OperationCanceledException) {
            if (!quitting && book!=null) {
                foreach (var pair in book.Entries.Where(p=>p.Enabled && p.Last<book.Slot(DateTime.Now))) {
                    pair.Last=book.Slot(DateTime.Now);
                    pair.Result="Stopped for this time slot";
                }
                try {book.Save();} catch (IOException) {}
            }
            Label("Message").Text="Scheduled backup stopped";
        } catch (Exception ex) {
            retry=DateTime.Now.AddMinutes(5);
            Label("Message").Text=ex.GetBaseException().Message;
        } finally {
            if (automated!=null) {
                timer.Stop();
                automated.Dispose();
                automated=null;
                tray.Text="BitBurrow";
                Busy(false);
            }
        }
    }


    void Schedules()
    {
        try {
            var schedule=GetBook();
            var g=List(new[]{"Source folder","Backup folder","Schedule","Monitor"},new[]{2.1,2.1,1.1,1.2});
            g.CanUserSortColumns=false;
            var p=new StackPanel();
            var tree=Tree();
            Action<int> populate=j=>{
                g.ItemsSource=schedule.Entries.Select(x=>new[]{x.Source,x.Destination,x.State,x.Watch?x.Monitoring??"Pending":"Off"}).ToList();
                g.SelectedIndex=j;
            };
            Action<Pair> edit=null;
            edit=pair=>{
                tree.Items.Clear();p.Children.Clear();
                p.Children.Add(Heading(pair==null?"New backup pair":"Plan settings",17));
                var source=Input(p,"Source folder",pair==null?SourceFolder:pair.Source);
                var dest=Input(p,"Physical backup folder",pair==null?Destination:pair.Destination);
                Action<TextBox> pick=box=>{
                    using(var choose=new System.Windows.Forms.FolderBrowserDialog{SelectedPath=box.Text})
                        if(choose.ShowDialog()==System.Windows.Forms.DialogResult.OK)box.Text=choose.SelectedPath;
                };
                ActionRow(p,Btn("Choose source…",()=>pick(source)),Btn("Choose backup…",()=>pick(dest)));
                var first=Input(p,"First backup   •   All pairs, local time",schedule.First);
                var second=Input(p,"Second backup   •   All pairs, local time",schedule.Second);
                var enabled=Check("Enable scheduled backups",pair!=null&&pair.Enabled);
                var watch=Check("Monitor file changes while open",pair!=null&&pair.Watch);
                p.Children.Add(enabled);p.Children.Add(watch);
                Info(p,"Video sampling",(pair==null?Sampling:pair.Seconds)+" seconds");
                var interval=new ComboBox{ItemsSource=new[]{"1 second","5 seconds","15 seconds"},SelectedIndex=Array.IndexOf(new[]{1,5,15},pair==null?Sampling:pair.Seconds),Padding=new Thickness(6)};
                p.Children.Add(interval);
                if(pair!=null)Info(p,"Last result",pair.Result??"No backups yet");
                ActionRow(p,Btn("Save pair",()=>{
                    if(automated!=null)throw new IOException("Wait for the scheduled job to finish before editing its plan.");
                    string from=Backup.Root(source.Text.Trim()),to=Backup.Root(dest.Text.Trim());
                    TimeSpan a,b;
                    if(!TimeSpan.TryParseExact(first.Text,@"hh\:mm",CultureInfo.InvariantCulture,out a)||
                       !TimeSpan.TryParseExact(second.Text,@"hh\:mm",CultureInfo.InvariantCulture,out b)||a==b)
                       throw new IOException("Use two different times such as 09:00 and 21:00.");
                    if(!from.Equals(to,StringComparison.OrdinalIgnoreCase)&&Library.Under(to,from))throw new IOException("Choose a destination outside the source.");
                    if(schedule.Entries.Any(x=>x!=pair&&x.Source.Equals(from,StringComparison.OrdinalIgnoreCase)&&x.Destination.Equals(to,StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("This pair already exists.");
                    if(pair!=null && pair.Destination.Equals(to,StringComparison.OrdinalIgnoreCase) && DriveSetup.Id(to)!=pair.Id)
                        throw new IOException("Backup drive identity changed. Reconnect the original drive.");
                    string id=DriveSetup.Initialize(to);
                    using(var check=new Backup(from,to,CancellationToken.None,null,null,null)){}
                    var saved=pair??new Pair();
                    if(pair==null)schedule.Entries.Add(saved);
                    if(schedule.First!=first.Text||schedule.Second!=second.Text)
                        foreach(var entry in schedule.Entries)entry.Last=DateTime.Now;
                    schedule.First=first.Text;schedule.Second=second.Text;
                    saved.Id=id;saved.Source=from;saved.Destination=to;saved.Seconds=new[]{1,5,15}[interval.SelectedIndex];
                    saved.Enabled=enabled.IsChecked==true;saved.Watch=watch.IsChecked==true;saved.Last=DateTime.Now;
                    saved.Result=saved.Enabled?"Waiting for next time":"Schedule paused";
                    schedule.Save();UpdateWatches();populate(schedule.Entries.IndexOf(saved));Msg("Saved backup pair.");
                },true),Btn("Load in Workspace",()=>{
                    RequireIdle();
                    if(pair==null)throw new IOException("Save the pair first.");
                    var root=pair.Locate();
                    SourceFolder=DriveSetup.Decode(root,DriveSetup.Encode(pair.Destination,pair.Source));
                    Destination=root;Sampling=pair.Seconds;Home();
                }));
                if(pair!=null)ActionRow(p,Btn("Remove pair",()=>{
                    if(automated!=null)throw new IOException("Wait for the scheduled job to finish.");
                    if(MessageBox.Show(Window,"Remove this pair and its schedule? All files are retained.","Remove pair",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
                    schedule.Entries.Remove(pair);schedule.Save();UpdateWatches();populate(schedule.Entries.Count-1);
                    if(schedule.Entries.Count==0)edit(null);
                }));
                var entryNode=Node(tree,source.Text==""?"Choose a source folder":source.Text,null);
                Node(entryNode,"All subfolders except managed and reserved paths",null);
                Node(tree,"Backup    "+dest.Text,null,"\uEDA2","#276A98");
            };
            g.SelectionChanged+=delegate{if(g.SelectedIndex>=0)edit(schedule.Entries[g.SelectedIndex]);};
            populate(schedule.Entries.Count>0?0:-1);if(schedule.Entries.Count==0)edit(null);
            var left=new Grid();left.RowDefinitions.Add(new RowDefinition{Height=new GridLength(2,GridUnitType.Star)});left.RowDefinitions.Add(new RowDefinition());
            var lower=Box("Folder scope",tree);Grid.SetRow(lower,1);lower.Margin=new Thickness(0,10,0,0);
            left.Children.Add(Box("Saved backup pairs",g));left.Children.Add(lower);
            Present("Schedule",Page("Sources & schedules","Scheduled pairs run while BitBurrow is open or in the tray. Saving initializes the backup folder.",Columns(left,Box("Plan settings",Scroll(p)),null),
                Btn("Open collections",()=>Navigate(4)),Btn("+  Add pair",()=>{g.SelectedIndex=-1;edit(null);},true)));
        }catch(Exception ex){EmptyPage("Schedule",ex.Message);}
    }
}
