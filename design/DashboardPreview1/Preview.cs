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
[assembly:AssemblyTitle("BitBurrow Dashboard Preview 1")]
[assembly:AssemblyVersion("2.7.0.2")]
[assembly:AssemblyInformationalVersion("2.7.0-dashboard.1")]

class Preview : Window {
    class Backup {
        public string Name, Root;
        public int Total, Copied, Held;
        public double Size, Used;
        public List<string> Sources = new List<string>();
        public int Pending { get {return Total-Copied;} }
        public int Ready { get {return Pending-Held;} }
        public Backup(string name,string root,int total,int copied,double size,double used,int held){
            Name=name;Root=root;Total=total;Copied=copied;Size=size;Used=used;Held=held;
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
        var b=Btn(label,delegate{collecting=page;Render();});
        b.Background=ColorOf(collecting==page?"#204355":Navy);b.Foreground=Brushes.White;b.BorderBrush=ColorOf("#76DFC6");
        b.BorderThickness=new Thickness(0,0,0,collecting==page?3:0);b.Height=56;return b;
    }
    ComboBox Select(){
        var c=new ComboBox{ItemsSource=data.Select(b=>b.Name).ToArray(),SelectedIndex=selected,Width=182,Padding=new Thickness(10,6,10,6),FontSize=15,FontWeight=FontWeights.SemiBold};
        c.SelectionChanged+=delegate{if(c.SelectedIndex>=0){selected=c.SelectedIndex;Render();}};return c;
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
        if(B.Held>0)actions.Children.Add(Recommendation("Review "+N(B.Held)+" uncertain files","These files stay on hold until you choose a category.",Btn("Review files",Review)));
        if(B.Ready>0){
            if(B.Held>0){actions.Children.Add(Gap(14));actions.Children.Add(new Border{Height=1,Background=ColorOf(Line)});actions.Children.Add(Gap(14));}
            actions.Children.Add(Recommendation(N(B.Ready)+" files ready to copy",@"Create a copy in "+System.IO.Path.Combine(B.Root,".bitburrow","Backup")+". Originals stay in place.",Btn("Back up ready files",Copy,true)));
        }
        if(B.Pending==0)actions.Children.Add(Recommendation("All files copied","You can collect more files whenever you’re ready.",Btn("Collect files",Collect)));
        return Stack(Row(Stack(Text("Backup dashboard",29,Ink,true),Gap(3),Text(GB(data.Sum(x=>x.Used))+" copied across "+data.Length+" backups",15,Muted)),Btn("＋  Collect files for "+B.Name,Collect,true)),
            Gap(21),Pair(Progress(),Storage()),Gap(18),Box(actions));
    }
    void Copy(){
        int n=B.Ready;
        if(MessageBox.Show(this,"Simulate copying "+N(n)+" files to "+B.Name+"?\n\nOnly the preview counts will change. No files will be written.","BitBurrow · Simulated backup",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
        B.Used+=(B.Size-B.Used)*n/B.Pending;B.Copied+=n;Render("Simulation complete. "+N(n)+" files marked as copied.");
    }
    void Review(){
        var dialog=new Window{Owner=this,Title="Review files · Sample data",Width=460,Height=480,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontSize=14};
        var rows=Stack(Text("Review uncertain files",20,Ink,true),Gap(8),Text("Sample files only. Previews are hidden.",14,Muted));
        var choices=new List<ComboBox>();
        for(int i=1;i<=B.Held;i++){
            var c=new ComboBox{ItemsSource=new[]{"On hold","Private","Photos","Documents","Other"},SelectedIndex=0,Width=170,Padding=new Thickness(8,5,8,5)};
            choices.Add(c);rows.Children.Add(Gap(10));rows.Children.Add(Row(Text("File "+i),c));
        }
        rows.Children.Add(Gap(16));rows.Children.Add(Btn("Save decisions",delegate{dialog.DialogResult=true;},true));
        dialog.Content=new ScrollViewer{Content=Box(rows),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        if(dialog.ShowDialog()==true){int n=choices.Count(x=>x.SelectedIndex>0);B.Held-=n;Render(N(n)+" files released for backup. No files copied.");}
    }
    void Collect(){collecting=true;Render();}
    void AddFolders(IEnumerable<string> paths){
        foreach(var p in paths)if(System.IO.Directory.Exists(p)&&!B.Sources.Contains(p,StringComparer.OrdinalIgnoreCase))B.Sources.Add(p);
        Render();
    }
    void Browse(){
        using(var picker=new System.Windows.Forms.FolderBrowserDialog{Description="Choose a source folder for this preview. No files will be scanned.",ShowNewFolderButton=false}){
            if(picker.ShowDialog()==System.Windows.Forms.DialogResult.OK)AddFolders(new[]{picker.SelectedPath});
        }
    }
    UIElement Collection(){
        var drop=Box(Stack(Btn("Open folder…",Browse),Gap(10),Text("Or drop one or more folders here.",14,Muted)),"#F3F9FA");
        drop.AllowDrop=true;
        drop.DragOver+=(s,e)=>{e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        drop.Drop+=(s,e)=>{if(e.Data.GetDataPresent(DataFormats.FileDrop))AddFolders((string[])e.Data.GetData(DataFormats.FileDrop));e.Handled=true;};
        var sources=Stack(Text("Source folders",19,Ink,true),Gap(16),drop,Gap(16));
        if(B.Sources.Count==0)sources.Children.Add(Text("No additional sources. Use the backup folder itself ("+B.Root+").",14,Muted));
        foreach(var path in B.Sources){
            sources.Children.Add(Row(Text(path),Btn("Remove",delegate{B.Sources.Remove(path);Render();})));sources.Children.Add(Gap(10));
        }
        int n=Math.Max(1,B.Sources.Count);
        var preview=Stack(Text("Virtual collection preview",19,Ink,true),Gap(5),Text(B.Name+"  ·  "+B.Root,14,Muted),Gap(20));
        foreach(var item in new[]{new {Name="Photos",Count=78},new {Name="Videos",Count=24},new {Name="Documents",Count=16},new {Name="Needs review",Count=2}}){
            preview.Children.Add(Row(Text(item.Name,15),Text(N(n*item.Count),15,Ink,true)));preview.Children.Add(Gap(14));
        }
        preview.Children.Add(Box(Text(N(n*120)+" sample files   ·   "+GB(n*1.6),16,Green,true),"#EEF8F5",16,false));preview.Children.Add(Gap(16));
        preview.Children.Add(Btn("Add to virtual collection",delegate{
            B.Total+=120*n;B.Size+=1.6*n;B.Held+=2*n;collecting=false;
            Render(N(120*n)+" sample files added to "+B.Name+" virtually. No files copied.");
        },true));
        return Stack(Row(Stack(Text("Collect files",29,Ink,true),Gap(5),Text("Choose folders for a virtual collection. This preview uses sample counts.",15,Muted)),Select()),
            Gap(20),Pair(Box(sources),Box(preview)),Gap(18),Btn("←  Back to dashboard",delegate{collecting=false;Render();}));
    }
    void Render(string message=""){
        var root=new DockPanel();
        var nav=new StackPanel{Orientation=Orientation.Horizontal};
        nav.Children.Add(Text("◈",27,"#75DFC5",true));nav.Children.Add(Text("  BitBurrow     ",21,White,true));
        nav.Children.Add(Tab("Dashboard",false));nav.Children.Add(Tab("Collect files",true));
        var top=Box(Row(nav,Text("Dashboard Preview 1   ·   Sample data",14,"#C2D8E4")),Navy,0,false);
        top.Padding=new Thickness(26,0,26,0);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var page=Stack();page.Margin=new Thickness(26,21,26,10);page.MaxWidth=1230;
        if(message!=""){page.Children.Add(Box(Text(message,14,Green,true),"#E3F5EF",12,false));page.Children.Add(Gap(12));}
        page.Children.Add(collecting?Collection():Dashboard());page.Children.Add(Gap(12));
        page.Children.Add(Row(Text("Preview only. No files are scanned, copied or moved. Changes last until you close this window.",13,Muted),
            Btn("Reset demo",delegate{data=Sample();selected=0;collecting=false;Render();})));
        root.Children.Add(new ScrollViewer{Content=page,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalContentAlignment=HorizontalAlignment.Stretch});
        Content=root;
    }
    Preview(){
        Title="BitBurrow — Dashboard Preview 1 (sample data)";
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

