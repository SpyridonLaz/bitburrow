using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

sealed partial class StorageStats
{
    internal static readonly string[] TypeNames={"Videos","Images","Other files","Explicit"};
    internal readonly long[] Days=new long[14], Types=new long[TypeNames.Length];
    internal readonly DateTime First=DateTime.Today.AddDays(-13);
    internal string Title="Backup by type", Capacity="", Footer="", Note="Choose a backup folder";
    internal bool Partial;

    internal static string Size(long bytes)
    {
        if (bytes<0) return "\u2014";
        double value=bytes;
        int n=0;
        while (value>=1024 && n<5) { value/=1024; n++; }
        return value.ToString("0.#")+" "+new[]{"B","KB","MB","GB","TB","PB"}[n];
    }

    // Older catalogs do not have lengths. Read only their known targets outside
    // the database lock and save each batch once. Never infer past transfer dates.
    void FillMissing(Catalog db,string root,CancellationToken cancel)
    {
        var rows=db.Query("SELECT DISTINCT target FROM items WHERE target<>'' AND NOT EXISTS (SELECT 1 FROM sizes s WHERE s.target=items.target)");
        for (int i=0;i<rows.Count;i+=128) {
            var batch=rows.Skip(i).Take(128).ToArray();
            long[] sizes=new long[batch.Length];
            for (int j=0;j<batch.Length;j++) {
                cancel.ThrowIfCancellationRequested();
                try {
                    var file=new FileInfo(Backup.Resolve(root,batch[j][0]));
                    if ((file.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException();
                    sizes[j]=file.Length;
                } catch (IOException) { sizes[j]=-1; Partial=true; }
                  catch (UnauthorizedAccessException) { sizes[j]=-1; Partial=true; }
            }
            db.Transaction(delegate {
                for (int j=0;j<batch.Length;j++)
                    if (sizes[j]>=0) db.Measure(batch[j][0],sizes[j]);
            });
        }
    }

    internal void Read(string folder,CancellationToken cancel)
    {
        string root=Backup.Root(folder);
        var drive=new DriveInfo(Path.GetPathRoot(root));
        Title=drive.Name+"   \u00b7   Backup by type";
        long total=drive.TotalSize;
        Capacity=Size(total-drive.TotalFreeSpace)+" used of "+Size(total);
        Footer=Size(drive.AvailableFreeSpace)+" free";
        Note="No transfers recorded in the last 14 days";
        if (!File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))) return;
        using (var db=new Catalog(root)) {
            FillMissing(db,root,cancel);
            Breakdown(db,root,cancel);
            // Count each physical target once, including catalogs measured by extension.
            foreach (var row in db.Query(@"SELECT CASE WHEN target IN
                    (SELECT target FROM routed WHERE route='Explicit' AND target<>'') THEN 'Explicit'
                    WHEN kind IN ('Videos','Images') THEN kind ELSE 'Other files' END AS category,
                    sum(bytes) FROM sizes GROUP BY category"))
                Types[Array.IndexOf(TypeNames,row[0])]=Int64.Parse(row[1],CultureInfo.InvariantCulture);
            foreach (var row in db.Query("SELECT day,bytes FROM transfers WHERE day>=?",First.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture))) {
                int index=(DateTime.ParseExact(row[0],"yyyy-MM-dd",CultureInfo.InvariantCulture)-First).Days;
                if (index>=0 && index<14) Days[index]=Int64.Parse(row[1],CultureInfo.InvariantCulture);
            }
        }
        if (Partial) Title+=" (partial)";
    }
}

sealed partial class App
{
    CancellationTokenSource statsRequest;

    void InitializeAnalytics()
    {
        Button("ChartToggle").Click+=delegate {
            var panel=Control<Grid>("Analytics");
            bool hide=panel.Visibility==Visibility.Visible;
            panel.Visibility=hide ? Visibility.Collapsed : Visibility.Visible;
            Button("ChartToggle").Content=hide ? "\u2304" : "\u2303";
            Button("ChartToggle").ToolTip=hide ? "Expand analytics" : "Collapse analytics";
        };
        Control<ComboBox>("Overview").SelectionChanged+=delegate{if(!automatic) manualOverview=true; DrawOverview();};
        Control<ComboBox>("GroupBy").SelectionChanged+=delegate{LoadStats();};
        Field("Destination").TextChanged+=delegate {LoadStats();};
        Window.Closed+=delegate {if (statsRequest!=null) statsRequest.Cancel();};
        DrawStats(new StorageStats());
    }

    async void LoadStats()
    {
        if (statsRequest!=null) statsRequest.Cancel();
        string folder=Destination;
        if (folder=="") {DrawStats(new StorageStats());return;}
        using (var request=new CancellationTokenSource()) {
            statsRequest=request;
            var token=request.Token;
            var stats=new StorageStats {Group=Control<ComboBox>("GroupBy").SelectedIndex};
            try {
                await Task.Delay(350,token);
                await Task.Run(()=>stats.Read(folder,token),token);
            } catch (OperationCanceledException) {return;}
              catch (Exception) {stats=new StorageStats {Note="Backup statistics unavailable",Capacity="Unavailable"};}
            finally { if (statsRequest==request) statsRequest=null; }
            if (!token.IsCancellationRequested) DrawStats(stats);
        }
    }

    void DrawStats(StorageStats stats)
    {
        lastStats=stats;
        Label("Capacity").Text=stats.Capacity;
        Label("StorageFooter").Text=stats.Footer;
        DrawBars();
        Label("FirstDay").Text=stats.First.ToString("dd MMM");
        long max=stats.Days.Max();
        Label("TransferTotal").Text=StorageStats.Size(stats.Days.Sum())+"   \u00b7   Last 14 days";
        Label("NoActivity").Text=stats.Note;
        Label("NoActivity").Visibility=max==0 ? Visibility.Visible : Visibility.Collapsed;
        var days=Control<Panel>("Days");
        days.Children.Clear();
        for (int day=0;day<14;day++) {
            long value=stats.Days[day];
            var bar=new Border {VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(4,0,4,0),
                Height=value==0 ? 0 : Math.Max(2,57.0*value/max),
                Background=new SolidColorBrush(System.Windows.Media.Color.FromRgb(25,112,180))};
            days.Children.Add(new Border {Background=Brushes.Transparent,Child=bar,
                ToolTip=stats.First.AddDays(day).ToString("ddd, d MMM")+"   "+StorageStats.Size(value)});
        }
        DrawOverview();
    }
}
