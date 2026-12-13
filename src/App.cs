using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Threading;

sealed partial class App
{
    internal readonly Window Window;
    readonly DataGrid grid;
    readonly List<Item> items=new List<Item>();
    readonly ObservableCollection<Item> visibleRows=new ObservableCollection<Item>();
    readonly Dictionary<string,Item> shownFolders=new Dictionary<string,Item>(StringComparer.OrdinalIgnoreCase);
    int matchedFiles,folderCount;
    readonly ConcurrentQueue<Item> queue=new ConcurrentQueue<Item>();
    readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
    CancellationTokenSource cancellation;
    bool running;
    readonly HashSet<string> reviewing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim reviewSlots=new SemaphoreSlim(2);
    bool HasWork { get {return running || reviewing.Count!=0 || organizing!=null;} }
#if TEST
    internal Action<Item> ScanCheckpoint;
#endif
    int copied,verified,review,errors,skipped,excluded;
    volatile string current="";
    string filter="All";

    [STAThread]
    public static void Main()
    {
        try {
            var application=new Application();
            RunDesktop(application);
        } catch (Exception ex) { MessageBox.Show(ex.GetBaseException().Message,"BitBurrow"); }
    }

    T Control<T>(string name) where T:FrameworkElement { return (T)Window.FindName(name); }
    Button Button(string name) { return Control<Button>(name); }
    TextBlock Label(string name) { return Control<TextBlock>(name); }
    TextBox Field(string name) { return Control<TextBox>(name); }
    Item Selected { get { return grid.SelectedItem as Item; } }
    Item observedSelection;

    internal App()
    {
        using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            Window=(Window)XamlReader.Load(stream);
        Window.Height=Math.Min(Window.Height,SystemParameters.WorkArea.Height);
        Window.Width=Math.Min(Window.Width,SystemParameters.WorkArea.Width);
        grid=Control<DataGrid>("Rows");
        grid.ItemsSource=visibleRows;
        Field("Search").TextChanged+=delegate {Label("SearchHint").Visibility=Field("Search").Text.Length==0 ? Visibility.Visible : Visibility.Collapsed; Refresh();};
        Control<ComboBox>("Reason").SelectionChanged+=delegate {Refresh();};
        Button("OnlyExplicit").Click+=delegate {
            Control<RadioButton>("ExplicitFiles").IsChecked=true;
            Control<ComboBox>("Reason").SelectedIndex=2;
        };
        Button("ClearSearch").Click+=delegate {
            Field("Search").Clear();
            Control<ComboBox>("Reason").SelectedIndex=0;
            Control<RadioButton>("All").IsChecked=true;
        };
        Button("Schedule").Click+=delegate {Schedules();};
        grid.Columns.RemoveAt(0);
        grid.Columns.Insert(0,Badge.FileColumn("Name",true));
        grid.Columns.RemoveAt(2);
        grid.Columns.Insert(2,Badge.ReasonColumn());
        var headerStyle=(Style)Window.FindResource(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        Badge.HeaderLegend(grid.Columns[1],headerStyle,Badge.StatusLegend);
        Badge.HeaderLegend(grid.Columns[2],headerStyle,Badge.ReasonLegend());
        var image=Badge.SidePane(Control<Grid>("Split"),Button("TogglePreview"),Control<Border>("DetailPanel"),Control<Image>("PreviewImage"));
        image.IsVisibleChanged+=delegate {Label("PreviewHint").Visibility=image.IsVisible ? Visibility.Collapsed : Visibility.Visible;};
        Preview.Attach(grid,image,value=>{
            var entry=(Item)value;
            if (entry.IsFolder) return null;
            return String.IsNullOrEmpty(entry.Target) ? entry.Source : entry.Target;
        });
        Button("SkipCurrent").Click+=delegate {
            scanControl.Skip(Button("SkipCurrent").Tag as ScanControl.ActiveFile);
            ShowProgress();
        };
        Button("PauseScan").Click+=delegate {
            scanControl.Pause(!scanControl.Paused);
            if (scanControl.Paused) elapsed.Stop(); else elapsed.Start();
            DrawOverview();
            ShowProgress();
        };
        grid.SelectionChanged+=delegate { Selection(); };
        foreach (string name in new[]{"All","Review","ExplicitFiles","Selfies","Groups","Duplicates","Errors"})
            Control<RadioButton>(name).Checked+=(sender,e)=> {
                filter=((RadioButton)sender).Name;
                Refresh();
            };
        Button("PickSource").Click+=delegate { Browse("SourceFolder"); };
        Button("PickDestination").Click+=delegate { Browse("Destination"); };
        Field("SourceFolder").TextChanged+=delegate { Reset(); };
        Field("Destination").TextChanged+=delegate { Reset(); };
        Button("Help").Click+=delegate { HelpPage(); };
        Button("Drive").Click+=delegate { Manage(""); };
        Button("Organize").Click+=delegate {
            try { Organize(null); }
            catch (Exception ex) { EmptyPage("Organize",ex.Message); }
        };
        Button("Start").Click+=delegate { Start(); };
        Button("ScanVirtual").Click+=delegate { Start("scan"); };
        Button("BrowseIndex").Click+=delegate {
            try { OpenArchive(); }
            catch (Exception ex) { EmptyPage("BrowseIndex",ex.Message); }
        };
        Button("Setup").Click+=delegate { Setup(); };
        Button("Normal").Click+=delegate { Decide("Files"); };
        Button("Motorcycle").Click+=delegate { Decide("Motorcycles"); };
        Button("Explicit").Click+=delegate { Decide("Explicit"); };
        Button("Skip").Click+=delegate { Decide("Skip"); };
        Button("Reveal").Click+=delegate {
            if (Selected==null) return;
            try {
                string path=Selected.Target=="" ? Selected.Source : Selected.Target;
                Process.Start("explorer.exe","/select,\""+path+"\"");
            } catch (Exception ex) { ShowError(ex); }
        };
        timer.Tick+=delegate {
            if (automated==null) Drain(500);
            else if(Control<ComboBox>("Overview").SelectedIndex==2) DrawOverview();
            else ShowProgress();
        };
        InitializeAnalytics();
        InitNavigation();
        if (Window.Height<750) Button("ChartToggle").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        ModelStatus();
        Selection();
    }

    void ModelStatus()
    {
        bool installed=false;
        try { installed=Models.Installed; } catch (IOException) {}
        catch (UnauthorizedAccessException) {}
        Label("ModelStatus").Text=installed ? "Local models installed" : "Media will wait for review until setup";
        Button("Setup").Content=installed ? "Check models" : "Set up models";
    }

    void Browse(string name)
    {
        using (var dialog=new System.Windows.Forms.FolderBrowserDialog()) {
            dialog.Description=name=="Destination" ? "Select a backup folder on your drive" : "Select the folder to back up";
            dialog.SelectedPath=Field(name).Text;
            if (dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK) Field(name).Text=dialog.SelectedPath;
        }
    }

    internal static bool MatchesReason(Item item,string reason)
    {
        switch (reason) {
            case "All reasons": return true;
            case "Possible explicit": return item.Reason.IndexOf("possible explicit",StringComparison.OrdinalIgnoreCase)>=0;
            case "Explicit": return item.Route=="Explicit" || item.Reason=="Explicit" ||
                item.Reason.Contains("Explicit suggested") || item.Reason.IndexOf("possible explicit",StringComparison.OrdinalIgnoreCase)>=0;
            case "Duplicates": return item.Reason.StartsWith("Exact duplicate");
            case "Incomplete scan": return item.Reason.Contains("Scan incomplete") || item.Reason.Contains("Multiple frames");
            case "Errors": return item.Status=="Error";
            case "Ready": case "Backed up": case "Verified": case "Excluded": case "Skipped": return item.StatusLabel==reason;
            default: return item.Reason.IndexOf(reason,StringComparison.OrdinalIgnoreCase)>=0;
        }
    }

    bool Visible(object value)
    {
        Item item=(Item)value;
        if (item.Name.IndexOf(Field("Search").Text.Trim(),StringComparison.OrdinalIgnoreCase)<0) return false;
        string reason=((ComboBoxItem)Control<ComboBox>("Reason").SelectedItem).Content.ToString();
        if (!MatchesReason(item,reason)) return false;
        switch(filter) {
            case "Review": return item.Status=="Review" || item.Status=="Saving" || item.Status=="Skipping" || item.Status=="Queued";
            case "ExplicitFiles": return MatchesReason(item,"Explicit");
            case "Errors": return item.Status=="Error";
            case "Selfies": return item.Tags.Contains("Selfie");
            case "Groups": return item.Tags.Contains("Group photo");
            case "Duplicates": return item.Reason.StartsWith("Exact duplicate");
            default: return true;
        }
    }

    bool CanDecide(Item item)
    {
        return !quitting && item!=null && (item.Status=="Review" || item.Status=="Planned") &&
            !reviewing.Contains(item.Source) && (!running || cancellation!=null || automated!=null);
    }

    List<Item> DecisionTargets(Item selected)
    {
        var targets=new List<Item>();
        if (selected==null) return targets;
        if (!selected.IsFolder) {
            if (CanDecide(selected)) targets.Add(selected);
            return targets;
        }
        string prefix=selected.Source.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        foreach (var file in visibleRows)
            if (CanDecide(file) && file.Source.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                targets.Add(file);
        return targets;
    }

    void Selection()
    {
        Item item=Selected;
        if (observedSelection!=item) {
            if (observedSelection!=null && !observedSelection.IsFolder)
                observedSelection.PropertyChanged-=SelectedStatusChanged;
            observedSelection=item;
            if (item!=null && !item.IsFolder) item.PropertyChanged+=SelectedStatusChanged;
        }
        Button("Reveal").IsEnabled=item!=null;
        int eligible=DecisionTargets(item).Count;
        Control<StackPanel>("Decisions").IsEnabled=eligible>0;
        Label("DecisionHint").Text=eligible>0 ? "" : DecisionHint(item);
        bool folder=item!=null && item.IsFolder;
        Button("Skip").Content=folder ? "Exclude ("+eligible+")" : "Exclude";
        Label("DetailName").Text=item==null ? "" : item.Name;
        Label("DetailStatus").Text=item==null ? "" : item.StatusLabel;
        if (item!=null) Label("DetailStatus").Foreground=(System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(item.StatusColor);
        Label("DetailMeta").Text=item==null ? "" : item.DisplaySize+"   \u00b7   "+item.Reason+
            (String.IsNullOrEmpty(item.Tags) ? "" : "   \u00b7   "+item.Tags);
        Label("PreviewHint").Text=item==null ? "Select a file to preview" : "No preview available";
        if (folder) {
            Label("DetailStatus").Text="Folder";
            Label("DetailMeta").Text="Actions apply to "+eligible+" matching Ready or Review files, including subfolders.";
            Label("PreviewHint").Text=item.Name;
        }
        string text=item==null ? "Select a row to see its size, reason and paths." :
            "Source    "+item.Source+(item.Target=="" ? "" : Environment.NewLine+"Backup    "+item.Target);
        Label("Detail").Text=text;
        Label("Detail").ToolTip=text;
    }

    string DecisionHint(Item item)
    {
        if (item==null) return "Select a Ready or Review file to copy or exclude it.";
        if (item.IsFolder) return "This folder has no matching Ready or Review files.";
        switch (item.StatusLabel) {
            case "Verified": return "Verified against the existing backup. Select a Ready or Review file.";
            case "Backed up": return "This file is already backed up. Select a Ready or Review file.";
            case "Excluded": return "This version of the file is already excluded.";
            case "Skipped": return "Skipped for this run. Scan again to include this file.";
            case "Error": return "Check the error in File details and scan this file again.";
            case "Processing": case "Queued": return "Saving your decision…";
            default: return "Actions are temporarily unavailable while BitBurrow is busy.";
        }
    }

    void SelectedStatusChanged(object sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName=="Status") Selection();
    }

    void Busy(bool state)
    {
        running=state;
        if (state) scanControl=new ScanControl();
        ChangeOverview(state);
        if (!state) LoadStats();
        UpdateControls();
    }

    void UpdateControls()
    {
        bool state=HasWork;
        Button("ScanVirtual").IsEnabled=!state;
        foreach (string name in new[]{"PickSource","PickDestination","SourceFolder","Destination","Sampling","Setup"})
            Control<FrameworkElement>(name).IsEnabled=!state;
        Button("Start").Content=running ? "Stop" : state ? "Saving…" : "Start backup";
        Button("Start").IsEnabled=!state || (cancellation!=null && !cancellation.IsCancellationRequested)
            || (automated!=null && !automated.IsCancellationRequested);
        var bar=Control<ProgressBar>("Busy");
        bar.Visibility=state ? Visibility.Visible : Visibility.Collapsed;
        ShowProgress();
        Selection();
    }

    void Reset()
    {
        if (!running) {ReportProgress(0,-1);ShowProgress();}
        items.Clear();
        folderCount=0;
        ClearRows();
        Label("MatchCount").Text="";
        Field("Search").Clear();
        Control<ComboBox>("Reason").SelectedIndex=0;
        copied=verified=review=errors=skipped=excluded=0;
        Label("Counts").Text="";
        Control<RadioButton>("Review").Content="Review";
        Control<RadioButton>("Errors").Content="Errors";
        Label("Message").Text="Choose a source and a backup folder to begin.";
        Control<RadioButton>("All").IsChecked=true;
        Control<StackPanel>("Empty").Visibility=Visibility.Visible;
        Label("EmptyTitle").Text="Ready for your first backup";
        Label("EmptyText").Text="Files needing a decision will appear in Review before they’re copied.";
    }

    void ClearRows()
    {
        foreach (var row in visibleRows) row.Parents=null;
        visibleRows.Clear();
        shownFolders.Clear();
        matchedFiles=0;
    }

    // Backup.Run visits directories depth first. Append each matching branch
    // once, including ancestors whose names don't match the search.
    void AppendVisible(Item file)
    {
        if (file.IsFolder) {
            file.ResetCounts();
            if (filter!="All" || Control<ComboBox>("Reason").SelectedIndex!=0 ||
                file.Name.IndexOf(Field("Search").Text.Trim(),StringComparison.OrdinalIgnoreCase)<0) return;
        } else if (!Visible(file)) return;
        int depth=0;
        string root=file.RootPath;
        if (filter=="All" && root!=null && file.Source.StartsWith(root,StringComparison.OrdinalIgnoreCase)) {
            string folder=root;
            string[] parts=file.Source.Substring(root.Length).Split('\\');
            for (int i=0;i<parts.Length-1;i++) {
                folder=Path.Combine(folder,parts[i]);
                Item parent;
                if (!shownFolders.TryGetValue(folder,out parent)) {
                    parent=new Item(folder){IsFolder=true,Status="",Indent=new Thickness(depth*16,0,0,0)};
                    shownFolders.Add(folder,parent);
                    visibleRows.Add(parent);
                }
                if (!file.IsFolder) {
                    if (file.Parents==null) file.Parents=new List<Item>();
                    file.Parents.Add(parent);
                    parent.Adjust(null,file.StatusLabel);
                }
                depth++;
            }
        }
        if (file.IsFolder) {
            if (shownFolders.ContainsKey(file.Source)) return;
            shownFolders.Add(file.Source,file);
        }
        file.Indent=new Thickness(depth*16,0,0,0);
        visibleRows.Add(file);
        if (!file.IsFolder) matchedFiles++;
    }

    void Refresh()
    {
        var selected=Selected;
        ClearRows();
        foreach (var file in items) AppendVisible(file);
        if (selected!=null) {
            if (selected.IsFolder) {
                foreach (var row in visibleRows)
                    if (row.IsFolder && row.Source==selected.Source) {grid.SelectedItem=row;break;}
            } else if (visibleRows.Contains(selected)) grid.SelectedItem=selected;
        }
        Summary();
        Selection();
    }

    void Summary()
    {
        Label("MatchCount").Text=matchedFiles+" of "+(items.Count-folderCount)+" files";
        Control<StackPanel>("Empty").Visibility=grid.Items.Count==0 ? Visibility.Visible : Visibility.Collapsed;
        Control<TextBlock>("PendingActions").Text=reviewing.Count==0 ? "" : "Saving " + reviewing.Count + "   ";
        Label("EmptyTitle").Text=running ? "Working…" : "No files in this view";
        Label("EmptyText").Text="";
        Label("Counts").Text=String.Format("{0} copied   ·   {1} verified   ·   {2} review   ·   {3} skipped   ·   {4} errors   \u00b7   {5} excluded",copied,verified,review,skipped,errors,excluded);
        Control<RadioButton>("Review").Content="Review ("+review+")";
        Control<RadioButton>("Errors").Content="Errors ("+errors+")";
    }

    void Drain(int limit)
    {
        Item item;
        int before=matchedFiles;
        while (limit-->0 && queue.TryDequeue(out item)) {
            items.Add(item);
            if (item.IsFolder) folderCount++;
            AppendVisible(item);
            switch (item.Status) {
                case "Copied": copied++; break;
                case "Verified": verified++; break;
                case "Review": review++; break;
                case "Skipped": if (item.Excluded) excluded++; else skipped++; break;
                case "Error": errors++; break;
            }
        }
        if (matchedFiles!=before && Selected!=null && Selected.IsFolder) Selection();
        Label("Message").Text=current;
        Summary();
        if(Control<ComboBox>("Overview").SelectedIndex==2) DrawOverview();
        else ShowProgress();
    }

    void ShowError(Exception ex)
    {
        Label("Message").Text="Operation interrupted";
        MessageBox.Show(Window,ex.GetBaseException().Message,"BitBurrow",MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    async void Setup()
    {
        if (HasWork) return;
        Busy(true);
        Label("Message").Text="Preparing and testing both local models…";
        try {
            await Task.Run((Action)Models.Install);
            ModelStatus();
            Label("Message").Text="Both models passed a test run. Start a backup to scan your files.";
        } catch (Exception ex) { ShowError(ex); }
        finally { Busy(false); }
    }

    async void Start(string mode="start")
    {
        if (running) {
            if (cancellation!=null) cancellation.Cancel();
            if (automated!=null) automated.Cancel();
            Button("Start").IsEnabled=false;
            ShowProgress();
            return;
        }
        if (reviewing.Count!=0) return;
        string source=Field("SourceFolder").Text.Trim();
        string destination=Field("Destination").Text.Trim();
        int interval=new[]{1,5,15}[Control<ComboBox>("Sampling").SelectedIndex];
        // Preserve only completed analysis. Backup.Process still validates hashes,
        // recorded decisions, duplicate matches and existing targets on every run.
        var parsed=new Dictionary<string,Item>(StringComparer.OrdinalIgnoreCase);
        if (mode=="start")
            foreach (var prior in items)
                if (prior.AnalysisReason!=null && prior.AnalysisInterval==interval)
                    parsed[prior.Source]=prior;
        Reset();
        previewOnly=mode=="scan";
        cancellation=new CancellationTokenSource();
        var token=cancellation.Token;
        Busy(true);
        current="Checking folders…";
        timer.Start();
        string message=previewOnly ? "Scan complete. Select a Ready or Review file to copy or exclude it." : mode=="verify" ? "Verification finished" : "Backup finished";
        Exception failure=null;
        try {
            await Task.Run(()=> {
                string root=Backup.Root(destination);
                if ((mode=="start" || mode=="scan") && Backup.Root(source).Equals(root,StringComparison.OrdinalIgnoreCase))
                    DriveSetup.Initialize(root);
                var jobs=mode=="all" ? DriveSetup.Profiles(root) :
                    new System.Collections.Generic.List<string[]> {new[]{mode=="verify" ? root : source,interval.ToString()}};
                if (jobs.Count==0) throw new IOException("Register a source first.");
                foreach (var job in jobs) {
                    token.ThrowIfCancellationRequested();
                    int total=0,problems=0,held=0;
                    string result="Finished";
                    try {
                        using (var scanner=new Scanner(token,DriveSetup.Seconds(job[1])))
                        using (var backup=new Backup(job[0],root,token,entry=>{
                            Item prior;
                            if (parsed.TryGetValue(entry.Source,out prior) && prior.Hash==entry.Hash) {
                                entry.Reason=prior.AnalysisReason;
                                entry.Route=prior.AnalysisRoute;
                                entry.Tags=prior.AnalysisTags;
                            } else {
#if TEST
                                if (ScanCheckpoint!=null) ScanCheckpoint(entry);
#endif
                                scanner.Inspect(entry);
                            }
                            if (!entry.Reason.Contains("Scan incomplete")) {
                                entry.AnalysisReason=entry.Reason;
                                entry.AnalysisRoute=entry.Route;
                                entry.AnalysisTags=entry.Tags;
                                entry.AnalysisInterval=DriveSetup.Seconds(job[1]);
                            }
                        },entry=>{
                            total++;
                            if (entry.Status=="Error") problems++;
                            if (entry.Status=="Review") held++;
                            queue.Enqueue(entry);
                        },path=>current=Path.GetFileName(path))) {
                            scanner.VideoProgress=fraction=>videoPermille=(int)(fraction*1000);
                            backup.FolderFound=folder=>queue.Enqueue(folder);
                            backup.Progress=ReportProgress;
                            backup.ScanOnly=previewOnly;
                            backup.Controls=scanner.Controls=scanControl;
                            backup.VideoChanged=file=>scanner.token=file==null ? token : file.Token;
                            if (mode=="verify") backup.VerifyAll();
                            else backup.Run();
                        }
                    } catch (OperationCanceledException) {result="Stopped";throw;}
                      catch (Exception ex) {
                        result=ex.GetBaseException().Message;
                        if (mode!="all") throw;
                        queue.Enqueue(new Item(job[0]){Status="Error",Reason=result});
                    } finally {
                        if (File.Exists(Path.Combine(root,".bitburrow","catalog.sqlite"))) {
                            using (var db=new Catalog(root))
                                db.Query("INSERT INTO history VALUES(?,?,?)",DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),job[0],
                                    mode+" • "+result+" • "+total+" checked, "+held+" review, "+problems+" errors");
                        }
                    }
                }
            });
        } catch (OperationCanceledException) { message="Stopped • completed copies kept"; }
          catch (Exception ex) { failure=ex; }
        finally {
            timer.Stop();
            cancellation.Dispose();
            cancellation=null;
            Busy(false);
            Drain(Int32.MaxValue);
            if (failure!=null) ShowError(failure);
            else Label("Message").Text=message+(review+errors>0 ? " • check pending items" : "");
        }
    }

    async void Decide(string route)
    {
        var targets=DecisionTargets(Selected);
        if (targets.Count==0) return;
        string destination=Destination;
        var previous=new Dictionary<Item,string>();
        foreach (var file in targets) {
            previous[file]=file.Status;
            reviewing.Add(file.Source);
            file.Status="Queued";
        }
        UpdateControls();
        Summary();
        int failed=0;
        string error="";
        foreach (var file in targets) {
            try {
                await SaveDecision(file,route,destination,previous[file]);
            } catch (Exception ex) {
                file.Status=previous[file];
                if (failed++==0) error=file.Name+" • "+ex.GetBaseException().Message;
            } finally {
                reviewing.Remove(file.Source);
            }
        }
        if (!HasWork) LoadStats();
        Refresh();
        UpdateControls();
        if (failed>0) {
            if (targets.Count>1) error=failed+" of "+targets.Count+" failed. "+error;
            if (Window.IsVisible && !quitting) MessageBox.Show(Window,error,"BitBurrow • Review",MessageBoxButton.OK,MessageBoxImage.Warning);
            else Label("Message").Text=error;
        } else if (!running) Label("Message").Text=targets.Count==1 ? targets[0].StatusLabel+" • "+targets[0].Name :
            "Finished processing "+targets.Count+" files.";
    }

    async Task SaveDecision(Item item,string route,string destination,string previousStatus)
    {
        string source=item.RootPath ?? SourceFolder;
        var work=new Item(item.Source) {Hash=item.Hash,Route=item.Route,Tags=item.Tags,Reason=item.Reason};
        await reviewSlots.WaitAsync();
        try {
            item.Status=route=="Skip" ? "Skipping" : "Saving";
            await Task.Run(()=> {
                using (var backup=new Backup(source,destination,CancellationToken.None,null,null,null))
                    backup.Process(work,route);
            });
        } finally {reviewSlots.Release();}
        item.Target=work.Target;
        item.Route=work.Route;
        item.Reason=work.Reason;
        item.Tags=work.Tags;
        item.Excluded=work.Excluded;
        item.Status=work.Status;
        if (previousStatus=="Review") review--;
        if (item.Status=="Copied") copied++;
        else if (item.Status=="Verified") verified++;
        else if (item.Excluded) excluded++;
        else skipped++;
    }
}
