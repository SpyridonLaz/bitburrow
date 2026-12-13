using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Markup;
using System.Reflection;
[assembly:AssemblyTitle("BitBurrow Dashboard Preview 2")]
[assembly:AssemblyVersion("2.7.0.3")]
[assembly:AssemblyInformationalVersion("2.7.0-dashboard.2")]

class Preview : Window {
    const string Private="Explicit", General="General", Review="Review";
    class Item {
        public string Name {get;set;}
        public string Category {get;set;}
        public string Source,Year;
        public readonly HashSet<string> Groups=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool Eligible {get{return Category!=Private && Category!=Review;}}
        public IEnumerable<string> Paths {
            get {
                if(!Eligible)yield break;
                yield return "Content / "+Category;
                yield return "Timeline / "+Year;
                foreach(var name in Groups.OrderBy(x=>x))yield return name;
            }
        }
        public bool Copied;
        public double Size;
        public string Status {get{return Copied?"Copied":Category==Review?"On hold":"Ready";}}
        public string DisplaySize {get{return (Size*1000).ToString("0.0",CultureInfo.InvariantCulture)+" MB";}}
        public bool VisibleIn(string filter) {
            if(Category==Private || filter==Private)return Category==filter;
            if(filter.StartsWith("@"))return Eligible && Paths.Any(path=>path==filter.Substring(1)||path.StartsWith(filter.Substring(1)+" / ",StringComparison.OrdinalIgnoreCase));
            return filter==General || filter==Category;
        }
    }
    class Backup {
        public string Name, Root;
        public List<string> Collections=new List<string>{"Favorites","Personal / Trips"};
        public List<string> Sources=new List<string>();
        public HashSet<string> Scanned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<Item> Files=new List<Item>();
        public int Total {get{return Files.Count;}}
        public int Copied {get{return Files.Count(i=>i.Copied);}}
        public double Size {get{return Files.Sum(i=>i.Size);}}
        public double Used {get{return Files.Where(i=>i.Copied).Sum(i=>i.Size);}}
        public int Held {get{return Files.Count(i=>i.Category==Review);}}
        public int Pending {get{return Total-Copied;}}
        public int Ready {get{return Files.Count(i=>i.Status=="Ready" && i.Category!=Private);}}
        public int Isolated {get{return Files.Count(i=>i.Category==Private&&!i.Copied);}}
        public Backup(string name,string root,int total,int copied,double size,double used,int held){
            Name=name;Root=root;Append(root,total,copied,size,used,held);
        }
        public void Append(string source,int total,int copied,double size,double used,int held){
            string[] labels={"Ioannina","Lake walk","Receipt","Sunset","Trip notes","Hillside","Morning","Weekend","Tickets","Camera"};
            string[] cats={"Photos","Videos","Documents","Photos","Documents","Photos","Photos","Videos","Documents","Photos"};
            int count=Files.Count;
            for(int j=0;j<total;j++){
                int k=j%labels.Length;
                bool done=((long)(j+1)*copied/total)!=((long)j*copied/total);
                var category=j%37==6 ? Private:cats[k];
                if(held>0 && !done && category!=Private && j%13==2){category=Review;held--;}
                string id=(count+j+1).ToString("0000");
                var title=category==Private?"Protected item "+id:category==Review?"Unclassified "+id:labels[k]+"_"+id+(category=="Photos"?".jpg":category=="Videos"?".mp4":".pdf");
                var file=new Item{Year=(2026-j%4).ToString(),Name=title,Category=category,Source=source,Copied=done,Size=done?used/copied:(size-used)/(total-copied)};
                if(file.Eligible && j%9==0)file.Groups.Add("Favorites");
                if(file.Eligible && j%5==0)file.Groups.Add("Personal / Trips");
                Files.Add(file);
            }
        }
    }
    static Backup[] Sample(){
        return new[]{
            new Backup("Backup A",@"E:\",2045,35,24.8,0.6,6),
            new Backup("Family archive",@"F:\Family",13542,13542,86.2,86.2,0),
            new Backup("Laptop",@"E:\Laptop",4810,3642,43.5,29.3,0),
            new Backup("Downloads","Downloads",642,516,6.4,4.7,3)
        };
    }
    Backup[] data=Sample();
    int selected;
    bool collecting;
    Backup B {get{return data[selected];}}
    const string Ink="#142E40", Muted="#506A7C", Green="#006F61", Teal="#07947F", Blue="#4979AD", Line="#DAE3E8", Navy="#112B3B", White="#FFFFFF";
    static Brush ColorOf(string hex){return (Brush)new BrushConverter().ConvertFromString(hex);}
    static string N(int n){return n.ToString("N0",CultureInfo.InvariantCulture);}
    static string GB(double n){return n.ToString("0.##",CultureInfo.InvariantCulture)+" GB";}
    static TextBlock Text(string text,double size=14,string color=Ink,bool bold=false){
        return new TextBlock{Text=text,FontSize=size,Foreground=ColorOf(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
    }
    static StackPanel Stack(params UIElement[] children){
        var s=new StackPanel();foreach(var c in children)s.Children.Add(c);return s;
    }
    static Border Gap(double h){return new Border{Height=h};}
    static Border Box(UIElement child,string bg=White,int pad=20,bool line=true){
        return new Border{Child=child,Background=ColorOf(bg),Padding=new Thickness(pad),BorderThickness=new Thickness(line?1:0),BorderBrush=ColorOf(Line)};
    }
    static DockPanel Row(UIElement left,UIElement right){
        var d=new DockPanel();DockPanel.SetDock(right,Dock.Right);d.Children.Add(right);d.Children.Add(left);return d;
    }
    static Grid Pair(UIElement a,UIElement b){
        var g=new Grid();g.ColumnDefinitions.Add(new ColumnDefinition());g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(18)});g.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(b,2);g.Children.Add(a);g.Children.Add(b);return g;
    }
    static readonly ControlTemplate ButtonTemplate=(ControlTemplate)XamlReader.Parse(
        @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>
        <Border Name='Frame' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' Padding='{TemplateBinding Padding}'>
        <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/></Border>
        <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='#07947F'/><Setter TargetName='Frame' Property='Opacity' Value='0.82'/></Trigger>
        <Trigger Property='IsPressed' Value='True'><Setter TargetName='Frame' Property='Opacity' Value='0.6'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
    static Button Btn(string label,Action action,bool primary=false){
        var button=new Button{Content=label,Template=ButtonTemplate,Padding=new Thickness(16,10,16,10),FontWeight=FontWeights.SemiBold,
            Background=ColorOf(primary?Green:White),BorderBrush=ColorOf(primary?Green:"#B9CBD5"),Foreground=ColorOf(primary?White:Ink),
            BorderThickness=new Thickness(1),VerticalAlignment=VerticalAlignment.Center,Cursor=System.Windows.Input.Cursors.Hand};
        button.Click+=delegate{action();};return button;
    }
    Button Tab(string label,bool page){
        var b=Btn(label,delegate{collecting=page;filter=General;Render();});
        b.Background=ColorOf(collecting==page?"#204355":Navy);b.Foreground=Brushes.White;b.BorderBrush=ColorOf("#76DFC6");
        b.BorderThickness=new Thickness(0,0,0,collecting==page?3:0);b.Height=56;return b;
    }
    ComboBox Select(){
        var c=new ComboBox{ItemsSource=data.Select(b=>b.Name).ToArray(),SelectedIndex=selected,Width=182,Padding=new Thickness(10,6,10,6),FontSize=15,FontWeight=FontWeights.SemiBold};
        c.SelectionChanged+=delegate{if(c.SelectedIndex>=0){selected=c.SelectedIndex;filter=General;Render();}};return c;
    }
    UIElement Ring(){
        var g=new Grid{Width=184,Height=184,HorizontalAlignment=HorizontalAlignment.Center};
        double ratio=(double)B.Copied/B.Total;
        g.Children.Add(new Ellipse{Stroke=ColorOf(Blue),StrokeThickness=21});
        if(ratio>0)g.Children.Add(new Ellipse{Stroke=ColorOf(Teal),StrokeThickness=21,StrokeDashArray=new DoubleCollection{ratio*163*Math.PI/21,100},RenderTransformOrigin=new Point(.5,.5),RenderTransform=new RotateTransform(-90)});
        var label=Stack(Text(N(B.Total),34,Ink,true),Text("Virtually collected",13,Muted));
        label.HorizontalAlignment=HorizontalAlignment.Center;label.VerticalAlignment=VerticalAlignment.Center;
        foreach(TextBlock t in label.Children)t.TextAlignment=TextAlignment.Center;
        g.Children.Add(label);return g;
    }
    static UIElement Key(string label,string color){
        var s=new StackPanel{Orientation=Orientation.Horizontal};s.Children.Add(Text("■  ",16,color));s.Children.Add(Text(label,14,Muted));return s;
    }
    UIElement Progress(){
        var key=Stack(Key("Not yet copied",Blue),Text(N(B.Pending),26,Ink,true),Gap(16),Key("Copied",Teal),Text(N(B.Copied),26,Ink,true));
        key.VerticalAlignment=VerticalAlignment.Center;key.HorizontalAlignment=HorizontalAlignment.Center;
        return Box(Stack(Row(Text("Copy progress",19,Ink,true),Select()),Gap(22),Pair(Ring(),key),Gap(20),
            new Border{Height=1,Background=ColorOf(Line)},Gap(13),Row(Text("Location   "+B.Root,14,Muted),Text((100.0*B.Copied/B.Total).ToString("0.#",CultureInfo.InvariantCulture)+"% copied",14,Green,true))));
    }
    UIElement Storage(){
        var s=Stack(Text("Storage by backup",19,Ink,true),Gap(3),Text("Copied size / total collection size",14,Muted),Gap(12));
        var max=data.Max(b=>b.Size);
        foreach(var x in data){
            var track=new Grid();
            foreach(double part in new[]{x.Used,Math.Max(0,x.Size-x.Used),Math.Max(0,max-x.Size)})
                track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(part,GridUnitType.Star)});
            foreach(string color in new[]{Teal,Blue,"#E7EEF2"}){
                var rect=new Border{Background=ColorOf(color),Height=10};Grid.SetColumn(rect,track.Children.Count);track.Children.Add(rect);
            }
            var b=Btn("",delegate{selected=Array.IndexOf(data,x);Render();});
            b.Content=Stack(Row(Text(x.Name,14,Ink,true),Text(GB(x.Used)+" / "+GB(x.Size),14,Muted)),Gap(8),track);
            b.Background=ColorOf(B==x?"#EBF4F9":White);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.Padding=new Thickness(10,8,10,8);
            b.BorderThickness=new Thickness(3,0,0,0);b.BorderBrush=B==x?ColorOf(Blue):Brushes.Transparent;s.Children.Add(b);
        }
        s.Children.Add(Gap(10));s.Children.Add(Pair(Key("Copied",Teal),Key("Not yet copied",Blue)));return Box(s);
    }
    static UIElement Recommendation(string title,string subtitle,Button button){
        return Row(Stack(Text(title,16,Ink,true),Gap(3),Text(subtitle,14,Muted)),button);
    }
    UIElement Dashboard(){
        var actions=Stack(Text("Recommended actions  ·  "+B.Name,19,Ink,true),Gap(18));
        if(B.Held>0)actions.Children.Add(Recommendation("Review "+N(B.Held)+" uncertain files","These files stay on hold until you choose a category.",Btn("Review files",delegate{Open(Review);})));
        if(B.Ready>0){
            if(B.Held>0){actions.Children.Add(Gap(14));actions.Children.Add(new Border{Height=1,Background=ColorOf(Line)});actions.Children.Add(Gap(14));}
            actions.Children.Add(Recommendation(N(B.Ready)+" files ready to copy",@"Create a copy in "+System.IO.Path.Combine(B.Root,".bitburrow","Backup")+". Originals stay in place.",Btn("Back up ready files",Copy,true)));
        }
        if(B.Pending==0)actions.Children.Add(Recommendation("All files copied","You can collect more files whenever you’re ready.",Btn("Collect files",Collect)));
        actions.Children.Add(Gap(12));
        actions.Children.Add(Row(Text("Explicit   ·   "+N(B.Isolated)+" pending separately",14,"#87324F",true),Small("Open Explicit",delegate{Open(Private);})));
        return Stack(Row(Stack(Text("Backup dashboard",29,Ink,true),Gap(3),Text(GB(data.Sum(x=>x.Used))+" copied across "+data.Length+" backups",15,Muted)),Btn("＋  Collect files for "+B.Name,Collect,true)),
            Gap(21),Pair(Progress(),Storage()),Gap(18),Box(actions));
    }
    string filter=General;
    bool revealed;
    bool InCollections {get{return filter.StartsWith("@");}}
    string ViewName {get{return InCollections?filter.Substring(1):filter;}}
    DataGrid files;
    ContentControl detail;
    TextBox search;
    TextBlock matchCount;
    DockPanel shell;
    readonly System.Windows.Threading.DispatcherTimer timer=new System.Windows.Threading.DispatcherTimer();
    string[] roots;
    Item[] batch;
    ProgressBar progress;
    TextBlock live;
    Button suspend;
    int tick;
    bool paused;
    void Open(string group){
        filter=group;collecting=true;Render();
    }
    void Collect(){Open(General);}
    void Copy(){Open(General);StartCopy(true);}
    void StartCopy(bool general=false){
        bool restricted=!general && filter==Private;
        var list=B.Files.Where(i=>i.Status=="Ready" && (general?i.Category!=Private:i.VisibleIn(filter))).ToArray();
        if(list.Length==0){Render("Nothing ready in this view. Review held items before copying.");return;}
        string scope=restricted?"Explicit only":general?"General files only":ViewName+" only";
        if(MessageBox.Show(this,"Simulate backing up "+N(list.Length)+" files?  ·  "+scope+
            "\n\n"+(restricted?"Only the separate Explicit folder will be used.":"Explicit and held files are excluded.")+
            "\nNo changes will be made on disk.","BitBurrow  ·  Backup preview",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
        batch=list;Begin(false);
    }
    void Scan(){
        roots=(B.Sources.Count==0?new[]{B.Root}:B.Sources.ToArray()).Where(p=>!B.Scanned.Contains(p)).ToArray();
        batch=null;Begin(true);
    }
    void Begin(bool scan){
        if(timer.IsEnabled)return;
        
        tick=0;paused=false;
        progress=new ProgressBar{Maximum=100,Height=9,Foreground=ColorOf(Teal),Background=ColorOf("#E5EDF2"),BorderThickness=new Thickness(0)};
        live=Text("Starting simulation…",14,Muted);
        suspend=Btn("Pause",delegate{paused=!paused;suspend.Content=paused?"Resume":"Pause";UpdateProgress();});
        var tools=new StackPanel{Orientation=Orientation.Horizontal};
        tools.Children.Add(suspend);
        tools.Children.Add(Btn("Cancel",delegate{timer.Stop();Render("Simulation cancelled. No changes were applied.");}));
        var operation=Box(Stack(Row(Stack(Text(scan?"Scanning sources":filter==Private?"Backing up Explicit":"Backing up ready files",18,Ink,true),live),tools),Gap(10),progress),White,15);
        shell.IsEnabled=false;
        var overlay=new Grid();
        Content=null;overlay.Children.Add(shell);
        overlay.Children.Add(new Border{Background=ColorOf("#700C2434")});
        operation.Width=600;operation.VerticalAlignment=VerticalAlignment.Center;
        overlay.Children.Add(operation);Content=overlay;
        suspend.Focus();timer.Start();
    }
    void UpdateProgress(){
        int total=batch!=null?batch.Length:120*Math.Max(1,roots.Length);
        progress.Value=tick;
        live.Text=(paused?"Paused  ·  ":"")+tick+"%   ·   "+N(total*tick/100)+" / "+N(total)+" sample files";
    }
    void Tick(object sender,EventArgs e){
        if(paused)return;
        tick+=2;UpdateProgress();if(tick<100)return;
        timer.Stop();
        if(batch==null){
            foreach(var root in roots)if(B.Scanned.Add(root))B.Append(root,120,0,1.6,0,2);
            filter=General;
            Render(roots.Length==0?"Scan complete. No new sample files.":"Scan complete. "+N(roots.Length*120)+" virtual items added. Explicit files were isolated.");
        }else{
            foreach(var file in batch)file.Copied=true;
            Render("Simulation complete. "+N(batch.Length)+" marked as copied in "+(filter==Private?"Explicit":ViewName)+".");
        }
    }
    void AddFolders(IEnumerable<string> paths){
        int count=B.Sources.Count;
        foreach(var p in paths)if(System.IO.Directory.Exists(p)&&!B.Sources.Contains(p,StringComparer.OrdinalIgnoreCase))B.Sources.Add(p);
        if(count==B.Sources.Count){Render("Choose a new source folder.");return;}
        filter=General;Render();Scan();
    }
    void Browse(){
        
        using(var picker=new System.Windows.Forms.FolderBrowserDialog{Description="Choose a source folder. The preview simulates scanning without reading files.",ShowNewFolderButton=false}){
            if(picker.ShowDialog()==System.Windows.Forms.DialogResult.OK)AddFolders(new[]{picker.SelectedPath});
        }
    }
    void Sources(){
        
        var dialog=new Window{Owner=this,Title="Sources for "+B.Name,Width=570,Height=350,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontSize=14};
        var rows=Stack(Text("Source folders",20,Ink,true),Gap(12),Text("Removing a source stops future scans. Collected items stay in this demo.",14,Muted));
        var checks=new List<CheckBox>();
        foreach(var p in B.Sources){
            var box=new CheckBox{IsChecked=true,Content=Text(p),Margin=new Thickness(0,12,0,0)};
            rows.Children.Add(box);checks.Add(box);
        }
        rows.Children.Add(Gap(15));rows.Children.Add(Text("With no sources selected, the backup location ("+B.Root+") is used.",14,Muted));
        rows.Children.Add(Gap(15));rows.Children.Add(Btn("Apply",delegate{dialog.DialogResult=true;},true));
        dialog.Content=new ScrollViewer{Content=Box(rows),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        if(dialog.ShowDialog()==true){B.Sources=B.Sources.Where((p,i)=>checks[i].IsChecked==true).ToList();Render();}
    }
    static StackPanel Across(params FrameworkElement[] elements){
        var s=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var c in elements){c.Margin=new Thickness(0,0,7,0);s.Children.Add(c);}return s;
    }
    static Button Small(string label,Action a,bool primary=false){
        var b=Btn(label,a,primary);b.Padding=new Thickness(11,7,11,7);return b;
    }
    void FilterList(){
        
        var q=search.Text.Trim();
        var list=B.Files.Where(i=>i.VisibleIn(filter)&&i.Name.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
        files.ItemsSource=list;
        matchCount.Text=N(list.Length)+" files";
        if(list.Length==0)detail.Content=Text("No matching files.",14,Muted);
        else files.SelectedIndex=0;
    }
    static void Column(DataGrid list,string title,string property,double width){
        list.Columns.Add(new DataGridTextColumn{Header=title,Binding=new System.Windows.Data.Binding(property),
            Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
    }
    UIElement Collection(){
        var top=Row(Across(Text("Collect files",26,Ink,true),Select()),Across(Small("＋ Open folder…",Browse),Small("Sources ("+B.Sources.Count+")",Sources)));
        var source=B.Sources.Count==0?B.Root+"  (backup location)":B.Sources.Count==1?B.Sources[0]:B.Sources.Count+" selected folders";
        var drop=Box(Stack(top,Gap(7),Text("Source: "+source+"     ·     Drop folders here to simulate an automatic scan.",13,Muted)),White,14);
        drop.AllowDrop=true;
        drop.DragOver+=(s,e)=>{e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        drop.Drop+=(s,e)=>{if(e.Data.GetDataPresent(DataFormats.FileDrop))AddFolders((string[])e.Data.GetData(DataFormats.FileDrop));e.Handled=true;};
        int ready=B.Files.Count(i=>i.VisibleIn(filter)&&i.Status=="Ready");
        var backup=Small(filter==Private?"Back up Explicit":"Start backup",delegate{StartCopy();},true);
        backup.IsEnabled=ready>0;backup.ToolTip="All ready files in this category, regardless of search.";
        var status=Stack(Text(N(B.Total)+" collected   ·   "+N(B.Copied)+" copied   ·   "+N(B.Pending)+" pending",15,Ink,true),Gap(3),
            Text("Backup location: "+B.Root+"    /    "+N(ready)+" ready in "+ViewName,13,Muted));
        var track=new ProgressBar{Height=6,Maximum=B.Total,Value=B.Copied,BorderThickness=new Thickness(0),Background=ColorOf("#D7E4EA"),Foreground=ColorOf(Teal)};
        var ops=Box(Stack(Row(status,Across(Small("Scan only",Scan),backup)),Gap(11),track),White,14);
        var categories=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(string name in new[]{General,"Photos","Videos","Documents",Review}){
            var tab=Small(name+"  "+N(B.Files.Count(i=>i.VisibleIn(name))),delegate{Open(name);},filter==name);
            tab.Margin=new Thickness(0,0,5,0);tab.FontSize=13;

            categories.Children.Add(tab);
        }
        search=new TextBox{Width=142,FontSize=13,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5),ToolTip="Search within this category"};
        matchCount=Text("",13,Muted);
        var mode=Across(Small("Default folders",delegate{Open(General);},!InCollections&&filter!=Private),
            Small("Collections",delegate{Open("@Favorites");},InCollections));
        if(InCollections){
            categories.Children.Clear();
            var options=new List<string>{"Content","Content / Photos","Content / Videos","Content / Documents","Timeline"};
            options.AddRange(B.Files.Where(f=>f.Eligible).Select(f=>"Timeline / "+f.Year).Distinct().OrderByDescending(x=>x));
            foreach(string path in B.Collections){
                var parts=path.Split(new[]{" / "},StringSplitOptions.None);
                for(int i=1;i<=parts.Length;i++){string key=String.Join(" / ",parts.Take(i));if(!options.Contains(key))options.Add(key);}
            }
            var choice=new ComboBox{ItemsSource=options,SelectedItem=ViewName,Width=255,Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,0,8,0)};
            choice.SelectionChanged+=delegate{if(choice.SelectedItem!=null)Open("@"+choice.SelectedItem);};
            categories.Children.Add(choice);
            categories.Children.Add(Small("＋ New collection",NewCollection));
        }
        var explicitButton=Small("Explicit  "+N(B.Files.Count(i=>i.Category==Private)),delegate{Open(Private);});
        explicitButton.Background=ColorOf(filter==Private?"#87324F":"#FFF2F6");
        explicitButton.Foreground=ColorOf(filter==Private?White:"#872B4B");
        explicitButton.BorderBrush=ColorOf("#BE7892");mode.Children.Add(explicitButton);
        if(filter==Private){
            categories.Children.Clear();
            var toggle=Small(revealed?"Blur all":"Unblur all",delegate{});
            toggle.Click+=delegate{
                revealed=!revealed;toggle.Content=revealed?"Blur all":"Unblur all";
                ShowItem(files.SelectedItem as Item);
            };
            categories.Children.Add(toggle);
            categories.Children.Add(Text("   Applies to every Explicit preview across all backups.",13,Muted));
        }
        var controls=Stack(Row(mode,Across(Text("Search",13,Muted),search)),Gap(9),categories);
        files=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,
            BorderThickness=new Thickness(0),GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=ColorOf(Line),RowHeight=36,
            ColumnHeaderHeight=34,Background=Brushes.White,Foreground=ColorOf(Ink),FontSize=13,EnableRowVirtualization=true,CanUserReorderColumns=false};
        Column(files,"Filename","Name",0);Column(files,"Status","Status",85);Column(files,"Category","Category",105);Column(files,"Size","DisplaySize",84);
        detail=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Top};
        files.SelectionChanged+=delegate{ShowItem(files.SelectedItem as Item);};
        search.TextChanged+=delegate{FilterList();};
        var split=new Grid{Height=Math.Max(370,ActualHeight-461)};
        split.ColumnDefinitions.Add(new ColumnDefinition());split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(14)});split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(318)});
        split.Children.Add(Box(files,White,1));
        var side=Box(new ScrollViewer{Content=detail,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},White,14);
        Grid.SetColumn(side,2);split.Children.Add(side);
        FilterList();
        return Stack(drop,Gap(12),ops,Gap(14),controls,Gap(9),
            Row(Text(filter==Private?"Explicit only   ·   Separate backup destination.":"Explicit files are excluded from this view and its backup.",13,filter==Private?"#87324F":Muted),matchCount),Gap(9),split);
    }
    void NewCollection(){
        var dialog=new Window{Owner=this,Title="New virtual collection",Width=450,Height=245,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontSize=14};
        var name=new TextBox{Padding=new Thickness(7)};
        var note=Text("Use / for subfolders, for example Travel / Greece.",13,Muted);
        var save=Btn("Create",delegate{
            var parts=name.Text.Replace('\\','/').Split('/').Select(x=>x.Trim()).ToArray();
            var path=String.Join(" / ",parts);
            if(parts.Any(x=>x.Length==0 || x=="." || x==".." || String.Equals(x,Private,StringComparison.OrdinalIgnoreCase))||
                new[]{"Content","Timeline"}.Contains(parts[0],StringComparer.OrdinalIgnoreCase)||B.Collections.Contains(path,StringComparer.OrdinalIgnoreCase)){
                note.Text="Choose a unique name outside reserved categories.";return;
            }
            B.Collections.Add(path);filter="@"+path;dialog.DialogResult=true;
        },true);
        save.IsDefault=true;
        dialog.Content=Box(Stack(Text("Collection name",16,Ink,true),Gap(10),name,Gap(8),note,Gap(14),save));
        dialog.Loaded+=delegate{name.Focus();};
        if(dialog.ShowDialog()==true)Render("Collection created. Select a file in Default folders and choose Collections to add it.");
    }
    void Membership(Item item){
        if(!item.Eligible)return;
        var dialog=new Window{Owner=this,Title="Collections  ·  "+item.Name,Width=450,Height=380,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontSize=14};
        var rows=Stack(Text("Include in collections",19,Ink,true),Gap(6),Text("One file can belong to several collections without making extra copies.",14,Muted));
        var checks=new List<CheckBox>();
        foreach(var name in B.Collections){
            var box=new CheckBox{IsChecked=item.Groups.Contains(name),Content=Text(name),Margin=new Thickness(0,12,0,0)};
            rows.Children.Add(box);checks.Add(box);
        }
        rows.Children.Add(Gap(16));rows.Children.Add(Btn("Save membership",delegate{dialog.DialogResult=true;},true));
        dialog.Content=new ScrollViewer{Content=Box(rows),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        if(dialog.ShowDialog()==true&&item.Eligible){
            item.Groups.Clear();for(int i=0;i<checks.Count;i++)if(checks[i].IsChecked==true)item.Groups.Add(B.Collections[i]);
            Render("Virtual memberships updated. The file is counted only once.");
        }
    }
    void Isolate(Item item){
        if(item.Category==Private)return;
        if(MessageBox.Show(this,"Remove this sample item from all ordinary views and virtual collections? It will appear only in Explicit.","Mark as Explicit",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
        item.Groups.Clear();item.Category=Private;
        item.Name="Protected item "+(B.Files.IndexOf(item)+1).ToString("0000");
        Render("Item isolated in Explicit and removed from all collections.");
    }
    static UIElement Artwork(Item item,bool blur){
        var canvas=new Canvas{Width=280,Height=124,Background=ColorOf("#E5F0F6")};
        if(item.Category=="Documents"){
            canvas.Children.Add(new Rectangle{Width=90,Height=108,Fill=Brushes.White,Margin=new Thickness(95,8,0,0)});
            for(int j=0;j<7;j++)canvas.Children.Add(new Rectangle{Width=j==0?36:65,Height=j==0?7:3,Fill=ColorOf(j==0?Blue:"#C5D5DA"),Margin=new Thickness(106,24+10*j,0,0)});
        }else{
            int seed=Math.Abs(item.Name.GetHashCode()%100);
            canvas.Background=new LinearGradientBrush(((SolidColorBrush)ColorOf(seed%2==0?"#588DBA":"#9977B4")).Color,Colors.Bisque,90);
            canvas.Children.Add(new Ellipse{Width=33,Height=33,Fill=ColorOf("#FFDB91"),Margin=new Thickness(40+seed*1.7,18,0,0)});
            canvas.Children.Add(new Polygon{Points=PointCollection.Parse("0,86 64,31 122,75 177,48 225,83 280,53 280,124 0,124"),Fill=ColorOf("#3D6277")});
            canvas.Children.Add(new Polygon{Points=PointCollection.Parse("0,70 60,90 96,71 148,91 227,65 280,85 280,124 0,124"),Fill=ColorOf("#194C55")});
            canvas.Children.Add(new Rectangle{Width=280,Height=25,Fill=ColorOf("#4F9B9F"),Margin=new Thickness(0,99,0,0)});
            if(item.Category=="Videos")canvas.Children.Add(new Polygon{Points=PointCollection.Parse("130,44 130,80 158,62"),Fill=Brushes.White});
        }
        if(blur)canvas.Effect=new System.Windows.Media.Effects.BlurEffect{Radius=30};
        return new Viewbox{Height=118,Stretch=Stretch.UniformToFill,ClipToBounds=true,Child=canvas};
    }
    void ShowItem(Item item){
        if(item==null||!item.VisibleIn(filter)){detail.Content=Text("Select a file.",14,Muted);return;}
        var rows=Stack(Row(Text("Preview",16,Ink,true),Text(item.Status,13,Green,true)),Gap(9));
        if(item.Category==Review){
            rows.Children.Add(Box(Text("Content hidden until reviewed.",14,Muted),"#EFF3F6",18,false));
            var category=new ComboBox{ItemsSource=new[]{"Photos","Videos","Documents"},SelectedIndex=0,Padding=new Thickness(8,5,8,5)};
            rows.Children.Add(Gap(10));rows.Children.Add(category);rows.Children.Add(Gap(7));
            rows.Children.Add(Small("Approve category",delegate{item.Category=category.SelectedItem.ToString();Render("Sample file approved.");},true));
        }else{
            rows.Children.Add(Artwork(item,item.Category==Private&&!revealed));
        }
        rows.Children.Add(Gap(8));rows.Children.Add(Text(item.Name,15,Ink,true));rows.Children.Add(Gap(4));
        rows.Children.Add(Text(item.Category+"   ·   "+item.DisplaySize,13,Muted));rows.Children.Add(Gap(6));
        if(item.Category==Private){
            rows.Children.Add(Text(revealed?"All Explicit previews unblurred":"All Explicit previews blurred",14,"#87324F",true));
            rows.Children.Add(Gap(7));rows.Children.Add(Text("Isolated from ordinary folders, search and collections. Preview uses sample artwork.",13,Muted));
        }else{
            rows.Children.Add(Text("Source: "+item.Source,13,Muted));
            if(item.Eligible){
                rows.Children.Add(Gap(5));rows.Children.Add(Text(String.Join("   ·   ",item.Paths),13,Muted));
                rows.Children.Add(Gap(9));rows.Children.Add(Small("Collections…",delegate{Membership(item);}));
            }
            rows.Children.Add(Gap(7));rows.Children.Add(Small("Mark as Explicit",delegate{Isolate(item);}));
        }
        detail.Content=rows;
    }
    void Render(string message=""){
        var root=new DockPanel();shell=root;
        var nav=new StackPanel{Orientation=Orientation.Horizontal};
        nav.Children.Add(Text("◈",27,"#75DFC5",true));nav.Children.Add(Text("  BitBurrow     ",21,White,true));
        nav.Children.Add(Tab("Dashboard",false));nav.Children.Add(Tab("Collect files",true));
        var top=Box(Row(nav,Text("Dashboard Preview 2   ·   Sample data",14,"#C2D8E4")),Navy,0,false);
        top.Padding=new Thickness(26,0,26,0);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var page=Stack();page.Margin=new Thickness(26,21,26,10);page.MaxWidth=1230;
        if(message!=""){page.Children.Add(Box(Text(message,14,Green,true),"#E3F5EF",12,false));page.Children.Add(Gap(12));}
        page.Children.Add(collecting?Collection():Dashboard());page.Children.Add(Gap(12));
        page.Children.Add(Row(Text("Preview only. No files are scanned, copied or moved. Changes last until you close this window.",13,Muted),
            Btn("Reset demo",delegate{data=Sample();selected=0;collecting=false;filter=General;revealed=false;Render();})));
        root.Children.Add(new ScrollViewer{Content=page,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalContentAlignment=HorizontalAlignment.Stretch});
        Content=root;
    }
    Preview(){
        timer.Interval=TimeSpan.FromMilliseconds(85);timer.Tick+=Tick;Closed+=delegate{timer.Stop();};
        Title="BitBurrow — Dashboard Preview 2 (sample data)";
        FontFamily=new FontFamily("Segoe UI");FontSize=14;Background=ColorOf("#F3F6F8");
        UseLayoutRounding=true;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Width=Math.Min(1180,SystemParameters.WorkArea.Width);Height=Math.Min(850,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(970,Width);MinHeight=Math.Min(560,Height);
        Render();
    }
    [STAThread] static void Main(){
        var app=new Application();app.Run(new Preview());
    }
}
