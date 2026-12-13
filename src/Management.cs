using System;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

sealed partial class App
{
    bool previewOnly;
    internal static string GuidePath()
    {
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BitBurrow","Help");
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"bitburrow-organize.html");
        string temp=file+"."+Guid.NewGuid().ToString("N");
        using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Guide.html"))
        using (var output=File.Create(temp)) stream.CopyTo(output);
        if (File.Exists(file)) File.Replace(temp,file,null);
        else File.Move(temp,file);
        return file;
    }
    void Help()
    {
        try {Process.Start(new ProcessStartInfo(GuidePath()){UseShellExecute=true});}
        catch (Exception ex) {ShowError(ex);}
    }

    string Destination {get{return Field("Destination").Text.Trim();} set{Field("Destination").Text=value;}}
    string SourceFolder {get{return Field("SourceFolder").Text.Trim();} set{Field("SourceFolder").Text=value;}}
    int Sampling {
        get {return new[]{1,5,15}[Control<ComboBox>("Sampling").SelectedIndex];}
        set {Control<ComboBox>("Sampling").SelectedIndex=value==1 ? 0 : value==15 ? 2 : 1;}
    }

    void InitializeDrive()
    {
        string root=Backup.Root(Destination);
        DriveSetup.Initialize(root);
        DriveSetup.Remember(root);
        Destination=root;
    }

    void Here(string path)
    {
        Destination=SourceFolder=Backup.Root(path);
        InitializeDrive();
        Sampling=DriveSetup.Interval(Destination,SourceFolder,Sampling);
        DriveSetup.Save(Destination,SourceFolder,Sampling,false);
        Start();
    }

    internal void Launch(string[] args)
    {
        try {
            if (args.Length==1) { Destination=DriveSetup.DefaultRoot(); return; }
            if (args.Length!=3 || !args[1].StartsWith("--")) return;
            Home();
            string action=args[1].Substring(2);
            string path=Backup.Root(args[2]);
            if (action=="here") {Here(path);return;}
            if (new[]{"init","all","archive","index","verify","manage"}.Contains(action)) {
                Destination=path;
                if (action=="init") {InitializeDrive(); Manage("Initialized. Add a source or choose Back up here.");}
                else if (action=="archive") OpenArchive();
                else if (action=="index") Archive.Rebuild(Window,path);
                else if (action=="manage") Manage("");
                else {
                    if (DriveSetup.Id(path)=="") throw new IOException("Initialize this destination first.");
                    Start(action);
                }
                return;
            }
            SourceFolder=path;
            Destination=DriveSetup.DefaultRoot();
            if (action=="protect") {
                if (Destination=="") throw new IOException("Set a default backup destination first, or use Organize in BitBurrow.");
                Organize(path);
                return;
            }
            if (Destination=="") {Manage("Choose and initialize a destination, then select your action.");return;}
            Sampling=DriveSetup.Interval(Destination,path,Sampling);
            if (action=="start" || action=="scan") Start(action);
            else if (action=="add") {
                DriveSetup.Save(Destination,path,Sampling,false);
                Manage("Source registered.");
            } else if (action=="history") History(Window);
            else Manage(action=="remove" ? "Select the source and click Remove source." : "Choose the sampling interval and save this source.");
        } catch (Exception ex) {ShowError(ex);}
    }

    void History(Window owner) {ActivityPage(null);}

    static void AddAction(Panel panel,string title,Action action)
    {
        var control=new Button {Content=title,Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,4,8,4)};
        control.Click+=delegate {
            try {action();}
            catch (Exception ex) {MessageBox.Show(System.Windows.Window.GetWindow(panel),ex.GetBaseException().Message,"BitBurrow");}
        };
        panel.Children.Add(control);
    }

    void Manage(string note)
    {
        var content=new StackPanel {Margin=new Thickness(20)};
        var dialog=Window;
        var preferences=new StackPanel();
        var known=List(new[]{"Drive","Label","Free"},new[]{1.0,1.8,1.3});
        var drives=new System.Collections.Generic.List<string[]>();
        foreach(var d in DriveInfo.GetDrives().Where(x=>x.DriveType==DriveType.Fixed||x.DriveType==DriveType.Removable)){
            try{if(d.IsReady)drives.Add(new[]{d.Name,d.VolumeLabel,StorageStats.Size(d.AvailableFreeSpace)});}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        known.ItemsSource=drives;
        var driveList=Box("Available local drives",known);
        driveList.Height=152;preferences.Children.Add(driveList);
        ActionRow(preferences,Btn("Use selected drive",()=>{
            RequireIdle();var row=known.SelectedItem as string[];
            if(row==null)throw new IOException("Select a drive.");
            Destination=row[0];Manage("Drive selected. Initialize only if this is your intended repository.");
        }));
        Info(preferences,"Background activity","Closing the main window keeps jobs running in the tray. Choose Close BitBurrow there to exit.");
        try{
            var config=GetBook();
            var alerts=Check("Notify me when watched folders change",config.Notify);
            var privacy=Check("Hide filenames in notifications",config.HideNames);
            preferences.Children.Add(alerts);preferences.Children.Add(privacy);
            ActionRow(preferences,Btn("Save preferences",()=>{config.Notify=alerts.IsChecked==true;config.HideNames=privacy.IsChecked==true;config.Save();Msg("Notification settings saved.");},true),Btn("Watched folders",Schedules));
        }catch(Exception ex){preferences.Children.Add(Text(ex.Message));}
        var info=new TextBlock {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
        var sourceInfo=new TextBlock {TextWrapping=TextWrapping.Wrap};
        var status=new TextBlock {Text=note,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,4)};
        var profiles=new ListBox {Height=123,Margin=new Thickness(0,6,0,8)};
        var interval=new ComboBox {ItemsSource=new[]{"Every 1 sec","Every 5 sec","Every 15 sec"},
            SelectedIndex=Control<ComboBox>("Sampling").SelectedIndex,Padding=new Thickness(6),Width=130,Margin=new Thickness(0,4,8,4)};
        var explorer=new CheckBox {Content="Enable BitBurrow in Windows Explorer for this account",IsChecked=DriveSetup.Enabled(),Margin=new Thickness(0,8,0,8)};
        explorer.Click+=delegate {
            try { DriveSetup.Integration(explorer.IsChecked==true); status.Text=explorer.IsChecked==true ? "Right-click empty space in a folder. On Windows 11 check Show more options." : "Explorer integration disabled."; }
            catch (Exception ex) {explorer.IsChecked=DriveSetup.Enabled();status.Text=ex.Message;}
        };
        preferences.Children.Add(explorer);
        content.Children.Add(new TextBlock {Text="Back up here scans the destination itself. Copies go into .bitburrow\\Backup. Originals stay in place. Both copies share the same drive.",TextWrapping=TextWrapping.Wrap});
        content.Children.Add(info);
        var driveTools=new WrapPanel();
        content.Children.Add(driveTools);
        content.Children.Add(sourceInfo);
        content.Children.Add(profiles);
        var sourceTools=new WrapPanel();
        content.Children.Add(sourceTools);
        var actions=new WrapPanel();
        content.Children.Add(actions);
        content.Children.Add(status);
        Action refresh=delegate {
            info.Text="Backup root • "+(Destination=="" ? "Choose a drive or folder" : Destination);
            sourceInfo.Text="Source • "+(SourceFolder=="" ? "Select a folder or registered source" : SourceFolder);
            profiles.Items.Clear();
            if (Destination!="" && DriveSetup.Id(Destination)!="") {
                foreach (var row in DriveSetup.Profiles(Destination))
                    profiles.Items.Add(new ListBoxItem {Content=row[0]+"   •   "+row[1]+" sec",Tag=row});
            }
        };
        profiles.SelectionChanged+=delegate {
            var selected=profiles.SelectedItem as ListBoxItem;
            if (selected==null) return;
            var row=(string[])selected.Tag;
            if(HasWork){status.Text="Active source is in use. Select after the job finishes.";return;}
            SourceFolder=row[0];
            sourceInfo.Text="Source • "+SourceFolder;
            interval.SelectedIndex=row[1]=="1"?0:row[1]=="15"?2:1;
        };
        AddAction(driveTools,"Choose root",()=>{RequireIdle();Browse("Destination");refresh();});
        AddAction(driveTools,"Initialize / set default",()=>{RequireIdle();InitializeDrive();refresh();status.Text="Drive ready for Explorer actions.";});
        AddAction(driveTools,"Back up here",()=>{
            RequireIdle();string root=Backup.Root(Destination);
            Sampling=new[]{1,5,15}[interval.SelectedIndex];
            Home(); Here(root);
        });
        AddAction(sourceTools,"Choose source",()=>{RequireIdle();Browse("SourceFolder");refresh();});
        sourceTools.Children.Add(interval);
        AddAction(sourceTools,"Save source",()=>{
            RequireIdle();
            Sampling=new[]{1,5,15}[interval.SelectedIndex];
            DriveSetup.Save(Destination,SourceFolder,Sampling,false);
            refresh();status.Text="Saved on this drive.";
        });
        AddAction(sourceTools,"Remove source",()=>{
            RequireIdle();
            DriveSetup.Save(Destination,SourceFolder,5,true);
            refresh();status.Text="Registration removed. Files retained.";
        });
        Action<string> run=mode=>{
            RequireIdle();
            if (DriveSetup.Id(Backup.Root(Destination))=="") throw new IOException("Initialize this drive first.");
            Sampling=new[]{1,5,15}[interval.SelectedIndex];
            Home();Start(mode);
        };
        AddAction(actions,"Scan only",()=>run("scan"));
        AddAction(actions,"Start backup",()=>run("start"));
        AddAction(actions,"Back up all",()=>run("all"));
        AddAction(actions,"Verify",()=>run("verify"));
        AddAction(actions,"History",()=>{if (DriveSetup.Id(Destination)!="") History(dialog); else status.Text="Initialize a drive first.";});
        AddAction(actions,"Rebuild index",()=>Archive.Rebuild(dialog,Destination));
        AddAction(actions,"Help",HelpPage);
        AddAction(actions,"Workspace",Home);
        try {refresh();} catch (Exception ex) {status.Text=ex.Message;}
        Present("Drive",Page("Drive & Explorer","Storage, registered sources and Windows integration",Columns(Box("Repository",new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}),Box("Windows preferences",Scroll(preferences)),null)));
    }
}
