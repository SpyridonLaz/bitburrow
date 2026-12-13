using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Data;
using System.Windows.Markup;
using System.Reflection;
using System.Windows.Threading;

sealed class Item {
 public string Name {get;set;}
 public string Status {get;set;}
 public string Reason {get;set;}
 public string Tags {get;set;}
 public string Source {get;set;}
 public string DisplaySize {get;set;}
 public string Type {get;set;}
 public Badge FileIcon {get{return Badge.Icon(Type);}}
 public IEnumerable<Badge> Badges {get{return Badge.For(this);}}
 public Item(string path,string kind,string size,string status,string tags="",string reason=""){
  Source=@"D:\Personal\"+path;Name=Path.GetFileName(path);Type=kind;Status=status;DisplaySize=size;Tags=tags;Reason=reason==""?kind:reason;
 }
}
sealed class Preview {
 Window w;
 Grid root,workspace;
 FrameworkElement pane;
 DockPanel nav;
 UIElement[] links;
 int tab;
 bool busy=true;
 string[] tabs={"Workspace","Sources & schedules","Activity","Archive","Organize","Drive & Explorer","Help"};
 string[] pages={"Workspace","Sources","Activity","Archive","Organize","Drive","Help"};
 List<Item> files=new List<Item>{
 new Item(@"Photos\Ioannina\Lake at dusk.jpg","Images","6.4 MB","Copied","Landscape"),
 new Item(@"Photos\Ioannina\Lakeside walk.mp4","Videos","1.2 GB","Scanning"),
 new Item(@"Documents\Invoice.pdf","Documents","186 KB","Review","","ID or contract"),
 new Item(@"Documents\Trip notes.txt","Documents","12 KB","Copied","Travel"),
 new Item(@"Projects\Portfolio.zip","Generic","142 MB","Verified"),
 new Item(@"Photos\Motorcycle trip.jpg","Images","8.3 MB","Copied","Travel","Motorcycles"),
 new Item(@"Photos\Ioannina\Sunrise.jpg","Images","3.6 MB","Verified","Landscape"),
 new Item(@"Projects\MementoZoe\app.exe","Software","35 MB","Copied"),
 new Item(@"Photos\Self portrait.jpg","Images","2.7 MB","Review","Selfie","Exact duplicate"),
 new Item(@"Photos\Friends.jpg","Images","4.1 MB","Copied","Group photo")};
 List<string> favorites=new List<string>{"Lake at dusk.jpg","Trip notes.txt"};
 List<string> protectedPaths=new List<string>{@"D:\Personal\Projects\MementoZoe"};
 string[] sources={@"D:\Personal",@"C:\Work\Projects",@"C:\Users\Alex\Pictures"};
 string[] destinations={@"F:\BitBurrow",@"F:\Work",@"G:\Photos"};
 string[] times={"09:00    21:00","10:00    22:00","08:00    20:00"};
 bool[] watch={true,true,false};
 bool notify=true,privacy=true,tray=true,menu=true;
 int change;
 List<string[]> events=new List<string[]>{
 new[]{"14:12:07","Added","Lake at dusk.jpg",@"D:\Personal\Photos\Ioannina"},
 new[]{"14:09:25","Modified","Trip notes.txt",@"D:\Personal\Documents"},
 new[]{"14:04:59","Renamed","Receipt.pdf → Invoice.pdf",@"D:\Personal\Documents"},
 new[]{"13:57:30","Removed","Draft.txt",@"D:\Personal\Documents"},
 new[]{"09:16:10","Backup","42 files copied",@"F:\BitBurrow"}};
 T Get<T>(string n) where T:class{return w.FindName(n) as T;}
 Brush Color(string c){return (Brush)new BrushConverter().ConvertFromString(c);}
 TextBlock Text(string s,double size=13,bool strong=false,string color="#182B3B"){
  return new TextBlock{Text=s,FontSize=size,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,Foreground=Color(color),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
 }
 Button Btn(string name,Action action,bool primary=false){
  var b=new Button{Content=name,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
  if(primary)b.Style=(Style)w.FindResource("Primary");
  b.Click+=delegate{action();};return b;
 }
 StackPanel Row(params UIElement[] elements){
  var row=new StackPanel{Orientation=Orientation.Horizontal};foreach(var e in elements)row.Children.Add(e);return row;
 }
 StackPanel Stack(params UIElement[] elements){
  var row=new StackPanel();foreach(var e in elements)row.Children.Add(e);return row;
 }
 void Msg(string s){Get<TextBlock>("Message").Text=s;}
 void Info(StackPanel panel,string title,string value){
  var t=Text(title,12,false,"#526C81");t.Margin=new Thickness(0,16,0,4);panel.Children.Add(t);panel.Children.Add(Text(value,13,true));
 }
 TextBox Field(StackPanel panel,string name,string value){
  var t=Text(name,12,false,"#526C81");t.Margin=new Thickness(0,14,0,4);panel.Children.Add(t);
  var f=new TextBox{Text=value,Padding=new Thickness(8,6,8,6),BorderBrush=Color("#CBD8E2")};panel.Children.Add(f);return f;
 }
 CheckBox Check(string label,bool value){return new CheckBox{Content=label,IsChecked=value,Margin=new Thickness(0,14,0,0)};}
 Border Box(string name,UIElement content){
  var body=new DockPanel();
  var h=new Border{Child=Text(name,13,true),Padding=new Thickness(12,9,10,9),BorderBrush=Color("#D6DFE5"),BorderThickness=new Thickness(0,0,0,1)};
  DockPanel.SetDock(h,Dock.Top);body.Children.Add(h);body.Children.Add(content);
  return new Border{Child=body,Style=(Style)w.FindResource("Card")};
 }
 ScrollViewer Scroll(StackPanel content){
  content.Margin=new Thickness(14,12,14,14);return new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};}
 void ActionRow(StackPanel p,params UIElement[] buttons){
  var r=new WrapPanel{Margin=new Thickness(0,20,0,4)};foreach(var b in buttons)r.Children.Add(b);p.Children.Add(r);
 }
 Grid Columns(UIElement left,UIElement center,UIElement right){
  var grid=new Grid();
  var parts=right==null?new[]{left,center}:new[]{left,center,right};
  for(int j=0;j<parts.Length;j++){
   if(j>0){
    grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(10)});
    var splitter=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,Background=Brushes.Transparent,ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext};
    Grid.SetColumn(splitter,2*j-1);grid.Children.Add(splitter);
   }
   grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(parts.Length==2?(j==0?6:4):j==0?22:j==1?50:28,GridUnitType.Star),MinWidth=170});
   Grid.SetColumn(parts[j],2*j);grid.Children.Add(parts[j]);
  }
  return grid;
 }
 DockPanel Page(string name,string subtitle,UIElement content,params UIElement[] controls){
  var page=new DockPanel{Margin=new Thickness(18,12,18,12)};
  var top=new DockPanel{Margin=new Thickness(0,0,0,12)};
  var tools=Row(controls);DockPanel.SetDock(tools,Dock.Right);top.Children.Add(tools);
  top.Children.Add(Stack(Text(name,22,true),Text(subtitle,12,false,"#516779")));
  DockPanel.SetDock(top,Dock.Top);page.Children.Add(top);page.Children.Add(content);return page;
 }
 DataGrid List(string[] labels,double[] widths){
  var g=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single,
   HeadersVisibility=DataGridHeadersVisibility.Column,Background=Brushes.White,BorderThickness=new Thickness(0),MinRowHeight=36,
   HorizontalGridLinesBrush=Color("#E2E9F0"),GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
  for(int j=0;j<labels.Length;j++)g.Columns.Add(new DataGridTextColumn{Header=labels[j],Binding=new Binding("["+j+"]"),Width=new DataGridLength(widths[j],DataGridLengthUnitType.Star)});
  return g;
 }
 TreeViewItem Node(ItemsControl parent,string name,string key,string glyph="\uE8B7",string color="#A56700"){
  var icon=Text(glyph,16,false,color);icon.FontFamily=new FontFamily("Segoe MDL2 Assets");icon.Margin=new Thickness(0,0,8,0);
  var item=new TreeViewItem{Header=Row(icon,Text(name,13,parent is TreeView)),Tag=key,Padding=new Thickness(3,6,8,6),IsExpanded=true};
  parent.Items.Add(item);return item;
 }
 TreeView Tree(){return new TreeView{BorderThickness=new Thickness(0),Padding=new Thickness(4,6,4,0)};}
 Image Lake(){
  var img=new Image{Height=154,Stretch=Stretch.Uniform};
  var group=new DrawingGroup();
  using(var dc=group.Open()){
   dc.DrawRectangle(new LinearGradientBrush(System.Windows.Media.Color.FromRgb(64,112,150),System.Windows.Media.Color.FromRgb(255,209,161),90),null,new Rect(0,0,320,95));
   dc.DrawEllipse(Color("#FFF3CA"),null,new Point(205,61),17,17);
   dc.DrawGeometry(Color("#65839A"),null,Geometry.Parse("M0,38 L64,22 148,70 220,78 275,50 320,64 320,100 0,100Z"));
   dc.DrawGeometry(Color("#284B64"),null,Geometry.Parse("M0,44 L95,76 196,88 262,70 320,41 320,104 0,104Z"));
   dc.DrawRectangle(Color("#6896AA"),null,new Rect(0,92,320,68));
   for(int i=0;i<9;i++)dc.DrawLine(new Pen(Color("#F4D6AF"),1.5),new Point(153+i*5,97+6*i),new Point(234-i%3*9,97+6*i));
   dc.DrawGeometry(Color("#132F40"),null,Geometry.Parse("M0,68 L102,96 0,106Z M320,80 L231,96 320,109Z M0,160 L0,128 131,160Z"));
  }
  img.Source=new DrawingImage(group);return img;
 }
 ComboBox leftChoice,rightChoice;
 ComboBox Selector(string[] names,string hint){
  return new ComboBox{ItemsSource=names,SelectedIndex=0,Padding=new Thickness(7,3,7,3),
   FontSize=12,Height=26,MinWidth=106,ToolTip=hint,VerticalAlignment=VerticalAlignment.Center};
 }
 DockPanel StatPanel(Border box,string label,ComboBox pick,TextBlock extra){
  var panel=new DockPanel();var top=new DockPanel{Margin=new Thickness(0,0,0,5)};
  var title=Text(label,13,true);title.Margin=new Thickness(0,0,9,0);
  top.Children.Add(title);top.Children.Add(pick);
  extra.HorizontalAlignment=HorizontalAlignment.Right;top.Children.Add(extra);
  DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);
  box.Padding=new Thickness(14,8,14,7);box.Child=panel;return panel;
 }
 void Statistics(){
  var panels=Get<Grid>("Analytics").Children.OfType<Border>().ToArray();
  var old=(DockPanel)panels[0].Child;
  var history=(Grid)old.Children[2];old.Children.Remove(history);
  var dates=(DockPanel)old.Children[1];old.Children.Remove(dates);
  leftChoice=Selector(new[]{"Backup coverage","Recent changes","Scan progress","Transfer history"},"Compare left-panel designs");
  rightChoice=Selector(new[]{"Type","Reason","Tag","Status","Source folder","Extension"},"Group backed-up bytes by");
  var note=Text("",12,false,"#516779");
  var left=StatPanel(panels[0],"Overview",leftChoice,note);
  var right=StatPanel(panels[1],@"F:\    ·    Group by",rightChoice,Text("1.26 TB used of 2 TB",12,false,"#516779"));
  var leftBody=new DockPanel();left.Children.Add(leftBody);
  var bars=new StackPanel();right.Children.Add(bars);
  string[][] names={
   new[]{"Videos","Images","Other files"},new[]{"Motorcycles","Exact duplicate","ID or contract"},
   new[]{"Travel","Landscape","Family"},new[]{"Verified","Awaiting verification","Needs attention"},
   new[]{@"D:\Personal",@"C:\Work\Projects",@"C:\Users\Alex\Pictures"},new[]{".mp4",".jpg","Other extensions"}};
  int[][] size={new[]{684,438,138},new[]{412,236,37},new[]{642,489,348},new[]{1130,112,18},new[]{839,290,131},new[]{586,342,332}};
  Action group=delegate{
   int k=rightChoice.SelectedIndex;bars.Children.Clear();
   bars.ToolTip=k==2?"Top three tags by storage. A file can have more than one tag.":"Storage used by files in the backup.";
   for(int i=0;i<3;i++){
    var labels=new DockPanel();var label=Text(names[k][i],12,false,"#516779");
    labels.Children.Add(label);
    if(k==1&&i==0)labels.Children.Add(Text("    ·    Top 3 classification reasons",11,false,"#657A8D"));
    if(k==2&&i==0)labels.Children.Add(Text("    ·    Tags can overlap",11,false,"#657A8D"));
    var value=Text(size[k][i]+" GB",12,false,"#516779");value.HorizontalAlignment=HorizontalAlignment.Right;
    labels.Children.Add(value);bars.Children.Add(labels);
    bars.Children.Add(new ProgressBar{Style=(Style)w.FindResource("Bar"),Maximum=1260,Value=size[k][i],Margin=new Thickness(0,3,0,6)});
   }
  };
  Action overview=delegate{
   leftBody.Children.Clear();int k=leftChoice.SelectedIndex;
   note.Text=new[]{"Last complete scan","Watched folders    ·    Today","Current job","38.4 GB    ·    Last 14 days"}[k];
   if(k==3){DockPanel.SetDock(dates,Dock.Bottom);leftBody.Children.Add(dates);leftBody.Children.Add(history);return;}
   if(k==0){
    var body=Stack(Text("11,845 of 12,875 files backed up    ·    92%",17,true));
    var stripe=new Grid{Height=12,Margin=new Thickness(0,8,0,8)};
    var legend=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=3};
    var counts=new[]{11845,772,258};var words=new[]{"Backed up","New or changed","Needs review"};
    var colors=new[]{"#1672B9","#DA942A","#A64939"};
    for(int i=0;i<3;i++){
     stripe.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(counts[i],GridUnitType.Star)});
     var segment=new Border{Background=Color(colors[i]),ToolTip=words[i]+"   "+counts[i].ToString("N0")};
     Grid.SetColumn(segment,i);stripe.Children.Add(segment);
     var line=Row(new Border{Width=9,Height=9,Background=Color(colors[i]),Margin=new Thickness(0,0,6,0)},Text(words[i],12,false,"#516779"));
     legend.Children.Add(Stack(line,Text(counts[i].ToString("N0"),15,true)));
    }
    body.Children.Add(stripe);body.Children.Add(legend);leftBody.Children.Add(body);
   }else if(k==1){
    var list=new StackPanel();leftBody.Children.Add(list);
    foreach(var entry in events.Take(3)){
     var e=entry;
     var row=new DockPanel{Height=31};var time=Text(e[0],12,false,"#516779");time.Width=78;row.Children.Add(time);
     var changeLabel=Text(e[1],12,true,e[1]=="Added"?"#08715F":e[1]=="Modified"?"#9B5B00":"#105B9D");
     changeLabel.Width=82;row.Children.Add(changeLabel);
     var open=Btn("View",()=>Switch(2));open.Padding=new Thickness(8,2,8,2);open.FontSize=12;
     DockPanel.SetDock(open,Dock.Right);row.Children.Add(open);
     var file=Text(e[2],13);file.TextWrapping=TextWrapping.NoWrap;file.TextTrimming=TextTrimming.CharacterEllipsis;row.Children.Add(file);list.Children.Add(row);
    }
   }else{
    var body=Stack(Text(busy?"Scanning    ·    8,240 of 12,875 files    ·    64%":"Scan stopped",17,true));
    body.Children.Add(new ProgressBar{Style=(Style)w.FindResource("Bar"),Height=10,Value=64,Margin=new Thickness(0,8,0,7)});
    body.Children.Add(Text(busy?@"Reading    D:\Personal\Photos\Ioannina\Lakeside walk.mp4":"No file is locked.",12));
    body.Children.Add(Text(busy?"4,635 remaining     ·     38 files/sec     ·     About 2 min left":"Completed copies are retained.",12,false,"#516779"));
    leftBody.Children.Add(body);
   }
  };
  leftChoice.SelectionChanged+=delegate{overview();};rightChoice.SelectionChanged+=delegate{group();};
  workspace.IsVisibleChanged+=delegate{if(workspace.IsVisible)overview();};
  foreach(var key in new[]{"Start","ScanVirtual"})Get<Button>(key).Click+=delegate{overview();};
  group();overview();
 }
 void InitWorkspace(){
  var rows=Get<DataGrid>("Rows");
  rows.Columns.RemoveAt(0);rows.Columns.Insert(0,Badge.FileColumn("Name"));
  rows.Columns.RemoveAt(2);rows.Columns.Insert(2,Badge.ReasonColumn());
  Badge.Legend(Get<Button>("Legend"));
  var img=Badge.SidePane(Get<Grid>("Split"),Get<Button>("TogglePreview"),Get<Border>("DetailPanel"),Get<Image>("PreviewImage"));
  Get<TextBox>("SourceFolder").Text=sources[0];Get<TextBox>("Destination").Text=destinations[0];
  Get<Button>("Setup").Content="Check models";Get<TextBlock>("ModelStatus").Text="Models ready";
  Get<StackPanel>("Empty").Visibility=Visibility.Collapsed;
  Get<TextBlock>("NoActivity").Visibility=Visibility.Collapsed;
  Get<TextBlock>("TransferTotal").Text="38.4 GB    ·    Last 14 days";Get<TextBlock>("FirstDay").Text="29 Nov";
  Get<TextBlock>("Capacity").Text="1.26 TB used of 2 TB";Get<TextBlock>("DriveTitle").Text=@"F:\    ·    Backup by type";
  var days=Get<System.Windows.Controls.Primitives.UniformGrid>("Days");
  foreach(var n in new[]{18,32,14,45,24,66,8,34,48,20,36,26,54,38})days.Children.Add(new Border{Background=Color("#1672B9"),Margin=new Thickness(5,0,5,0),Height=n,VerticalAlignment=VerticalAlignment.Bottom});
  foreach(var key in new[]{"Video","Image","Other"}){
   Get<TextBlock>(key+"Size").Text=key=="Video"?"684 GB":key=="Image"?"438 GB":"138 GB";
   Get<ProgressBar>(key+"Bar").Value=key=="Video"?54:key=="Image"?35:11;
  }
  Get<Button>("ChartToggle").Click+=delegate{
   var g=Get<Grid>("Analytics");g.Visibility=g.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
   Get<Button>("ChartToggle").Content=g.Visibility==Visibility.Visible?"⌃":"⌄";};
  rows.SelectionChanged+=delegate{
   var f=rows.SelectedItem as Item;Get<StackPanel>("Decisions").IsEnabled=f!=null&&f.Status=="Review";
   Get<TextBlock>("DetailName").Text=f==null?"":f.Name;Get<TextBlock>("DetailStatus").Text=f==null?"":f.Status;
   Get<TextBlock>("DetailMeta").Text=f==null?"":f.DisplaySize+"   ·   "+f.Reason;
   Get<TextBlock>("Detail").Text=f==null?"":"Source    "+f.Source;
   bool show=f==files[0];img.Source=show?Lake().Source:null;img.Visibility=show?Visibility.Visible:Visibility.Collapsed;
   Get<TextBlock>("PreviewHint").Text=show?"":"No preview for this sample";
  };
  var search=Get<TextBox>("Search");var reason=Get<ComboBox>("Reason");
  Action update=delegate{
   var query=search.Text;Get<TextBlock>("SearchHint").Visibility=query==""?Visibility.Visible:Visibility.Hidden;
   var type=((ComboBoxItem)reason.SelectedItem).Content.ToString();
   var list=files.Where(f=>f.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 &&
     (type=="All reasons"||f.Reason.Contains(type)||f.Type==type||f.Status==type)&&
     (Get<RadioButton>("All").IsChecked==true||Get<RadioButton>("Review").IsChecked==true&&f.Status=="Review"||
      Get<RadioButton>("Selfies").IsChecked==true&&f.Tags=="Selfie"||Get<RadioButton>("Groups").IsChecked==true&&f.Tags=="Group photo"||
      Get<RadioButton>("Duplicates").IsChecked==true&&f.Reason.Contains("duplicate"))).ToList();
   rows.ItemsSource=list;rows.SelectedIndex=list.Count>0?0:-1;
   Get<TextBlock>("MatchCount").Text=list.Count+" of "+files.Count+" files";
   Get<RadioButton>("Review").Content="Review ("+files.Count(f=>f.Status=="Review")+")";
  };
  foreach(var name in new[]{"All","Review","Selfies","Groups","Duplicates","Errors"})Get<RadioButton>(name).Checked+=delegate{update();};
  search.TextChanged+=delegate{update();};reason.SelectionChanged+=delegate{update();};
  Get<Button>("ClearSearch").Click+=delegate{search.Clear();reason.SelectedIndex=0;Get<RadioButton>("All").IsChecked=true;};
  Get<Button>("OnlyExplicit").Click+=delegate{reason.SelectedIndex=1;};
  foreach(var key in new[]{"Normal","Motorcycle","Explicit","Skip"}){
   string decision=key;Get<Button>(key).Click+=delegate{var f=rows.SelectedItem as Item;if(f!=null&&f.Status=="Review"){
    f.Status=decision=="Skip"?"Skipped":"Copied";update();Status();Msg("Sample decision recorded for "+f.Name);}};
  }
  foreach(var key in new[]{"PickSource","PickDestination","Setup","Reveal"})Get<Button>(key).Click+=delegate{Msg("Preview only    •    No files or settings will change.");};
  foreach(var key in new[]{"Start","ScanVirtual"})Get<Button>(key).Click+=delegate{busy=!busy;files[1].Status=busy?"Scanning":"Verified";update();Status();};
  update();Statistics();
 }
 void Status(){
  Get<Button>("Start").Content=busy?"Stop":"Start backup";
  Get<ProgressBar>("Busy").Visibility=busy?Visibility.Visible:Visibility.Collapsed;Get<ProgressBar>("Busy").Value=64;
  Get<TextBlock>("StorageFooter").Text="740 GB free";
  Get<TextBlock>("Counts").Text=files.Count(f=>f.Status=="Copied")+" copied    ·    "+files.Count(f=>f.Status=="Verified")+" verified    ·    "+files.Count(f=>f.Status=="Review")+" review";
  Msg(busy?"Scanning    •    Lakeside walk.mp4    •    64%":"Ready    •    Design preview with sample data");
 }

 FrameworkElement Organize(bool archive,string locate=null){
  var tree=Tree();var details=new StackPanel();
  var paths=new Dictionary<string,TreeViewItem>();
  var physical=Node(tree,archive?@"F:\BitBurrow":@"D:\Personal",@"D:\Personal","\uEDA2","#276A98");
  paths[@"D:\Personal"]=physical;
  foreach(var file in files){
   var dir=Path.GetDirectoryName(file.Source);
   var key=@"D:\Personal";
   foreach(var part in dir.Substring(key.Length).Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries)){
    var parent=key;key+="\\"+part;
    if(!paths.ContainsKey(key))paths[key]=Node(paths[parent],part,key);
   }
  }
  TreeViewItem fav=null;
  if(!archive){
   var virtuals=Node(tree,"Collections","All","\uE8B1","#106B9F");
   var content=Node(virtuals,"By content","All","\uE80A","#106B9F");
   foreach(string s in new[]{"Images","Videos","Documents","Software"})Node(content,s,s,"\uE8A5","#106B9F");
   Node(virtuals,"Timeline  /  2026","All","\uE787","#106B9F");
   fav=Node(virtuals,"Favorites","Favorites","\uE735","#A35F0A");
  }
  var list=List(new[]{"Name and original folder","Type","Size","State"},new[]{3.5,1.2,1.05,1.35});
  list.MinRowHeight=55;
  list.Columns.RemoveAt(0);
  list.Columns.Insert(0,new DataGridTemplateColumn{Header="Name and original folder",Width=new DataGridLength(3.5,DataGridLengthUnitType.Star),
   CellTemplate=(DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
    <StackPanel VerticalAlignment='Center'><TextBlock Text='{Binding [0]}' FontWeight='SemiBold' TextTrimming='CharacterEllipsis'/>
    <TextBlock Text='{Binding [4]}' ToolTip='{Binding [4]}' FontSize='12' Margin='0,3,0,0' Foreground='#516779' TextTrimming='CharacterEllipsis'/></StackPanel></DataTemplate>")});
  var title=Text("",13,true);
  var table=new DockPanel();var head=new Border{Child=title,Padding=new Thickness(12,10,12,10)};
  DockPanel.SetDock(head,Dock.Top);table.Children.Add(head);table.Children.Add(list);
  var selection=new Dictionary<string,string>();
  Action refresh=null;
  Action<string> show=delegate(string key){
   details.Children.Clear();
   var f=files.FirstOrDefault(x=>x.Source==key);
   var folder=f==null;
   bool locked=f==files[1]&&busy;
   if(f==files[0])details.Children.Add(Lake());
   details.Children.Add(Text(Path.GetFileName(key),17,true));
   Info(details,"Original location",key);
   if(folder){
    Info(details,"Contents",files.Count(x=>x.Source.StartsWith(key+"\\"))+" files in this folder and its subfolders");
    Info(details,"Organization",protectedPaths.Contains(key)?"Protected   •   Keep contents together":"Folder");
    ActionRow(details,Btn("Open folder",()=>{paths[key].IsSelected=true;paths[key].IsExpanded=true;},true));
    if(!archive)ActionRow(details,Btn(protectedPaths.Contains(key)?"Remove protection":"Treat as single item",()=>{
      if(!protectedPaths.Remove(key))protectedPaths.Add(key);refresh();
    }));
   } else {
    Info(details,"Status",locked?"In use by scanner   •   Read only":f.Status+"   ·   "+f.DisplaySize);
    if(archive){
     Info(details,"Backup location",destinations[0]+@"\Backup\"+f.Type+"\\"+f.Name);
     Info(details,"Choose a captured version","");
     var versions=new ListBox{ItemsSource=new[]{"Today     14:12     Latest","10 Dec    19:25","03 Dec    08:02"},SelectedIndex=0,Height=84};
     details.Children.Add(versions);var result=Text("",12,false,"#006859");
     ActionRow(details,Btn("Preview restore",()=>{result.Text="Selected   "+versions.SelectedItem+"\nRecover as a new file in D:\\Recovered\\"+f.Name+"\nNo originals will be replaced.";},true));
     details.Children.Add(result);
    }else{
     Info(details,"Virtual memberships","By content  /  "+f.Type+"\nTimeline  /  2026"+(favorites.Contains(f.Name)?"\nFavorites":""));
     ActionRow(details,Btn("Locate in source tree",()=>{paths[Path.GetDirectoryName(key)].IsSelected=true;list.SelectedItem=list.Items.Cast<string[]>().FirstOrDefault(r=>r[0]==f.Name);}));
     var capture=Btn(locked?"Waiting for this file":"Capture version",()=>Msg("Version preview    •    "+f.Name));
     capture.IsEnabled=!locked;ActionRow(details,capture);
    }
   }
   if(!archive)ActionRow(details,Btn(favorites.Contains(Path.GetFileName(key))?"Remove from Favorites":"Add to Favorites",()=>{
    if(!favorites.Remove(Path.GetFileName(key)))favorites.Add(Path.GetFileName(key));refresh();
   },true));
  };
  list.SelectionChanged+=delegate{var r=list.SelectedItem as string[];if(r!=null&&selection.ContainsKey(r[0]))show(selection[r[0]]);};
  list.MouseDoubleClick+=delegate{var r=list.SelectedItem as string[];if(r!=null&&selection.ContainsKey(r[0])&&paths.ContainsKey(selection[r[0]]))paths[selection[r[0]]].IsSelected=true;};
  refresh=delegate{
   var current=tree.SelectedItem as TreeViewItem;if(current==null)return;var key=(string)current.Tag;
   bool path=paths.ContainsKey(key);
   title.Text=path?(archive?key.Replace(@"D:\Personal",destinations[0]+"   /   Original folders"):key):"Collections    /    "+key;
   selection.Clear();var rows=new List<string[]>();
   foreach(var dir in paths.Keys.Where(d=>path?Path.GetDirectoryName(d)==key:key=="Favorites"&&favorites.Contains(Path.GetFileName(d)))){
    var name=Path.GetFileName(dir);selection[name]=dir;
    rows.Add(new[]{"▸   "+name,"Folder","—",protectedPaths.Contains(dir)?"Protected":busy&&files[1].Source.StartsWith(dir+"\\")?"1 busy":"Available",Path.GetDirectoryName(dir)});
    selection["▸   "+name]=dir;
   }
   foreach(var f in files.Where(x=>path?Path.GetDirectoryName(x.Source)==key:key=="All"||x.Type==key||key=="Favorites"&&favorites.Contains(x.Name))){
    if(archive&&f.Status!="Copied"&&f.Status!="Verified")continue;
    selection[f.Name]=f.Source;rows.Add(new[]{f.Name,f.Type,f.DisplaySize,archive?"3 versions":f.Status,Path.GetDirectoryName(f.Source)});
   }
   list.ItemsSource=rows;details.Children.Clear();
   if(rows.Count>0)list.SelectedIndex=0;else if(path)show(key);else details.Children.Add(Text("Select a folder or add files to this collection."));
  };
  tree.SelectedItemChanged+=delegate{refresh();};
  var first=locate==null?(archive?paths[@"D:\Personal\Photos\Ioannina"]:fav):paths[Path.GetDirectoryName(locate)];
  first.IsSelected=true;refresh();
  if(locate!=null)list.SelectedItem=list.Items.Cast<string[]>().FirstOrDefault(x=>x[0]==Path.GetFileName(locate));
  var main=Columns(Box(archive?"Browse by original folder":"Source folders & collections",tree),new Border{Style=(Style)w.FindResource("Card"),Child=table},Box(archive?"Version history":"Selection details",Scroll(details)));
  if(archive)return Page("Archive","Select a backup to inspect earlier versions and preview recovery.",main,Btn("View backup activity",()=>Switch(2)));
  return Page("Organize","Select a folder or collection. Double-click a folder to open it.",main,
   Btn("Source folders",()=>physical.IsSelected=true),Btn("Collections",()=>fav.IsSelected=true,true),
   Btn("Preview layout",()=>{
    var view=new List<string[]>();foreach(string[] x in list.Items)view.Add(new[]{x[0],x[1],x[2],x[3]=="Scanning"?"Busy":"Virtual",x[4]});
    title.Text="Proposed layout    /    "+((TreeViewItem)tree.SelectedItem).Tag;list.ItemsSource=view;
    details.Children.Clear();details.Children.Add(Text("Dry run",18,true));Info(details,"Items in view",view.Count+" items");
    foreach(var x in view)Info(details,x[0],@"F:\Organized\"+x[1]+"\\"+x[0]);
    ActionRow(details,Btn("Back to browser",refresh,true));Msg("Layout preview only    •    No files will move.");
   }));
 }
 FrameworkElement Plans(){
  var tree=Tree();
  var g=List(new[]{"Source folder","Backup folder","Daily times","Monitoring"},new[]{2.25,1.75,1.35,1.3});var p=new StackPanel();
  Action<int> populate=j=>{
   g.ItemsSource=Enumerable.Range(0,sources.Length).Select(i=>new[]{sources[i],destinations[i],times[i],watch[i]?"Watching":"Paused"}).ToList();g.SelectedIndex=j;
  };
  g.SelectionChanged+=delegate{
   var r=g.SelectedItem as string[];if(r==null)return;
   int n=Array.IndexOf(sources,r[0]);if(n<0)return;
   tree.Items.Clear();var branch=Node(tree,sources[n],null);
   foreach(string item in n==0?new[]{"Photos","Documents","Projects"}:n==1?new[]{"Websites","Design"}:n==2?new[]{"Camera Roll","Screenshots"}:new[]{"All subfolders"})Node(branch,item,null);
   p.Children.Clear();p.Children.Add(Text("Backup pair "+(n+1),17,true));
   var s=Field(p,"Source folder",sources[n]);var d=Field(p,"Physical backup folder",destinations[n]);
   var time=Field(p,"Run twice daily",times[n]);
   var on=Check("Monitor file changes while open",watch[n]);p.Children.Add(on);
   Info(p,"Virtual views","Content   /   Timeline   /   Favorites");
   p.Children.Add(Text("Collections reference originals. Changing a view does not change the backup destination.",12,false,"#526B80"));
   ActionRow(p,Btn("Save sample pair",()=>{sources[n]=s.Text;destinations[n]=d.Text;times[n]=time.Text;watch[n]=on.IsChecked==true;populate(n);Msg("Preview saved for this session only.");},true),Btn("Reset fields",()=>populate(n)));
  };populate(0);
  var panel=new DockPanel();var notes=Stack(Text("Selected source coverage",15,true),Text("Included folders and their subfolders",12,false,"#536C7F"));
  notes.Margin=new Thickness(12,15,12,8);DockPanel.SetDock(notes,Dock.Top);panel.Children.Add(notes);
  panel.Children.Add(tree);
  var left=new Grid();left.RowDefinitions.Add(new RowDefinition());left.RowDefinitions.Add(new RowDefinition());var lower=Box("Folder scope",panel);Grid.SetRow(lower,1);lower.Margin=new Thickness(0,10,0,0);left.Children.Add(Box("Saved backup pairs",g));left.Children.Add(lower);
  return Page("Sources & schedules","Choose a pair to edit its locations, schedule and monitoring.",Columns(left,Box("Plan settings",Scroll(p)),null),Btn("Explore collections",()=>Switch(4)),Btn("+  Add pair",()=>{
    sources=sources.Concat(new[]{@"D:\New source "+sources.Length}).ToArray();destinations=destinations.Concat(new[]{@"F:\Backup"}).ToArray();
    watch=watch.Concat(new[]{false}).ToArray();times=times.Concat(new[]{"09:00    21:00"}).ToArray();populate(sources.Length-1);
  },true));
 }
 FrameworkElement Activity(){
  var list=List(new[]{"Time","Change","Item","Folder"},new[]{1.1,1.25,2.4,2.9});
  var p=new StackPanel();var filter=new ComboBox{ItemsSource=new[]{"All events","Added","Modified","Renamed","Removed","Backup"},SelectedIndex=0,Width=136,Padding=new Thickness(7,5,7,5),Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
  var banner=new Border{Background=Color("#E3F3EF"),Padding=new Thickness(13,11,13,11),Visibility=Visibility.Collapsed};
  var center=new DockPanel();DockPanel.SetDock(banner,Dock.Top);center.Children.Add(banner);center.Children.Add(list);
  list.SelectionChanged+=delegate{
   var r=list.SelectedItem as string[];p.Children.Clear();if(r==null)return;
   p.Children.Add(Text(r[1],19,true,"#096BB1"));Info(p,"Item",r[2]);Info(p,"Folder",r[3]);Info(p,"Detected",r[0]);
   Info(p,"Result",r[1]=="Removed"?"Source missing. Existing backups retained.":r[1]=="Backup"?"Completed and verified":"Recorded in the change log. Originals stay in place.");
   var f=files.FirstOrDefault(x=>r[2].EndsWith(x.Name));
   if(f!=null)ActionRow(p,Btn("Locate in Organize",()=>Switch(4,f.Source),true));
   ActionRow(p,Btn("Notification settings",()=>Switch(5)));
  };
  Action update=delegate{list.ItemsSource=events.Where(e=>filter.SelectedIndex==0||e[1]==(string)filter.SelectedItem).ToList();list.SelectedIndex=list.Items.Count>0?0:-1;};
  filter.SelectionChanged+=delegate{update();};update();
  return Page("Activity","File changes and backup jobs    •    Today",Columns(Box("Event log",center),Box("Event details",Scroll(p)),null),filter,Btn("Simulate change",()=>{
   if(!watch[0]){Msg("Monitoring paused for the first backup pair.");return;}
   var e=(string[])events.Last(x=>x[1]==new[]{"Added","Modified","Renamed","Removed"}[change%4]).Clone();
   e[0]=DateTime.Now.ToString("HH:mm:ss");events.Insert(0,e);change++;filter.SelectedIndex=0;update();
   banner.Visibility=notify?Visibility.Visible:Visibility.Collapsed;banner.Child=Text("BitBurrow    •    "+e[1]+"    "+(privacy?"1 file    |    Review details below":e[3]+"\\"+e[2]),13,true,"#006452");
  },true));
 }

 FrameworkElement Drives(){
  var list=List(new[]{"Drive","Label","Free","Connection"},new[]{1,1.8,1.25,1.3});
  var p=new StackPanel();
  list.SelectionChanged+=delegate{
   var r=list.SelectedItem as string[];if(r==null)return;p.Children.Clear();p.Children.Add(Text(r[1],18,true));
   Info(p,"Repository",r[0]+"BitBurrow");Info(p,"Free space",r[2]);
   var bar=new ProgressBar{Height=8,Value=r[0]=="F:\\"?63:36,Margin=new Thickness(0,8,0,10),Style=(Style)w.FindResource("Bar")};
   p.Children.Add(bar);Info(p,"Drive identity",r[3]=="Online"?"Recognized   •   Local repository":"Offline   •   Scheduled jobs deferred");
   ActionRow(p,Btn("View backup pairs",()=>Switch(1),true));
  };
  list.ItemsSource=new[]{new[]{"F:\\","Vault","740 GB","Online"},new[]{"G:\\","Photo drive","1.28 TB","Offline"}};list.SelectedIndex=0;
  var left=new Grid();left.RowDefinitions.Add(new RowDefinition());left.RowDefinitions.Add(new RowDefinition());
  var disk=Box("Repository details",Scroll(p));Grid.SetRow(disk,1);disk.Margin=new Thickness(0,10,0,0);
  left.Children.Add(Box("Known drives",list));left.Children.Add(disk);
  var explorer=Check("Show the BitBurrow submenu in Explorer",menu);
  var notices=Check("Notify me when watched files change",notify);var hidden=Check("Hide filenames in notifications",privacy);
  var settings=Stack(Text("Windows Explorer",16,true),explorer);
  Info(settings,"Folder context menu","BitBurrow   ›   Back up here\n                     Treat as single item\n                     Open in Organize");
  var title=Text("Background activity",16,true);title.Margin=new Thickness(0,30,0,0);settings.Children.Add(title);
  var background=Check("Keep running in the system tray",tray);settings.Children.Add(background);settings.Children.Add(notices);settings.Children.Add(hidden);
  Info(settings,"Monitoring scope","Choose watched folders in Sources & schedules. See the change log in Activity.");
  ActionRow(settings,Btn("Save preview",()=>{menu=explorer.IsChecked==true;tray=background.IsChecked==true;notify=notices.IsChecked==true;privacy=hidden.IsChecked==true;Msg("Sample notification settings saved. Windows settings unchanged.");},true),Btn("View activity",()=>Switch(2)));
  return Page("Drive & Explorer","Storage, Windows integration and notifications",Columns(left,Box("Windows preferences",Scroll(settings)),null));
 }
 FrameworkElement Help(){
  var t=Tree();var p=new StackPanel();
  string[][] topics={
   new[]{"Explore collections","Organize","Choose Favorites to see references to files from different folders. Select a file and choose Locate in source tree to see where it lives.","Add a folder to Favorites, then return to Source folders. The physical folder stays in place.","4"},
   new[]{"Select a folder","Organize","Expand Personal in the folder tree. Select a folder row to see its full path. Double-click to open it.","Treat as single item keeps a folder together during organization.","4"},
   new[]{"Backup pairs","Sources & schedules","Choose a source and its physical destination. The edit pane stays alongside the pair list.","Virtual collections can overlap. They do not create extra copies.","1"},
   new[]{"File changes","Activity","Use Simulate change to try additions, edits, renames and removals. Choose a row to inspect the event.","Adjust notification privacy under Drive & Explorer.","2"},
   new[]{"Earlier versions","Archive","Browse by the original folder. Select a captured version, then choose Preview restore.","Recovery uses a new path and keeps the existing file intact.","3"},
   new[]{"Working during scans","Workspace","Switch tabs while the video is being read. Other files stay available. Select Invoice.pdf to try a review decision.","Only operations that conflict with an active file or group should wait.","0"}};
  TreeViewItem first=null;
  for(int j=0;j<topics.Length;j++){var n=Node(t,topics[j][0],j.ToString(),"\uE8A5","#096BB1");if(j==0)first=n;}
  t.SelectedItemChanged+=delegate{
   var a=topics[int.Parse((string)((TreeViewItem)t.SelectedItem).Tag)];p.Children.Clear();p.Children.Add(Text(a[0],21,true));
   Info(p,"Where to start",a[1]);Info(p,"Try it",a[2]);Info(p,"What to expect",a[3]);
   ActionRow(p,Btn("Open "+a[1],()=>Switch(int.Parse(a[4])),true));
   Info(p,"About this preview","Uses fictional data. No backups, Windows notifications, background jobs or changes to your configuration are performed.");
  };first.IsSelected=true;
  var columns=Columns(Box("Topics",t),Box("Quick guide",Scroll(p)),null);
  columns.ColumnDefinitions[0].Width=new GridLength(290);
  return Page("Help","Select a topic to see how the desktop controls work.",columns);
 }
 void Switch(int index,string locate=null){
  tab=index;workspace.Visibility=index==0?Visibility.Visible:Visibility.Collapsed;
  if(pane!=null){root.Children.Remove(pane);pane=null;}
  for(int i=0;i<links.Length;i++){
   var border=(Border)links[i];border.Background=Color(index==i?"#254457":"#122A3A");
   border.BorderBrush=Color(index==i?"#73DFC6":"#122A3A");
   var label=(TextBlock)border.Child;label.Foreground=Color(index==i?"#FFFFFF":"#D2E3ED");
  }
  if(index>0){
   pane=index==1?Plans():index==2?Activity():index==3?Organize(true):index==4?Organize(false,locate):index==5?Drives():Help();
   Grid.SetRow(pane,1);root.Children.Add(pane);
  }
  Status();
 }
 void Open(){
  using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))w=(Window)XamlReader.Load(s);
  w.Title="BitBurrow    •    Navigation study    /    Sample data only";
  root=(Grid)w.Content;workspace=(Grid)root.Children[1];nav=(DockPanel)root.Children[0];
  links=new UIElement[tabs.Length];
  for(int i=0;i<tabs.Length;i++){
   int index=i;
   var b=new Border{Child=Text(tabs[i],13,true),Padding=new Thickness(14,0,14,0),BorderThickness=new Thickness(0,0,0,3),
    Cursor=System.Windows.Input.Cursors.Hand,Focusable=true};
   b.MouseLeftButtonUp+=delegate{Switch(index);};
   b.KeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Enter)Switch(index);};
   nav.Children.RemoveAt(i+2);nav.Children.Insert(i+2,b);links[i]=b;
  }
  w.MinWidth=1060;w.Width=Math.Min(1340,SystemParameters.WorkArea.Width);w.Height=Math.Min(895,SystemParameters.WorkArea.Height);
  InitWorkspace();Switch(0);
 }
#if RENDER
 void Capture(){
  w.ShowInTaskbar=false;w.ShowActivated=false;w.Opacity=0;w.Show();
  for(int i=0;i<tabs.Length;i++){
   Switch(i);w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
   root.Measure(new Size(1320,855));root.Arrange(new Rect(0,0,1320,855));root.UpdateLayout();
   var bmp=new RenderTargetBitmap(1320,855,96,96,PixelFormats.Pbgra32);bmp.Render(root);
   var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
   using(var output=File.Create("Screens\\"+(i+1)+"-"+pages[i]+".png"))enc.Save(output);
  }
  Switch(0);
  for(int j=0;j<6;j++){
   leftChoice.SelectedIndex=j%4;rightChoice.SelectedIndex=j;
   w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
   root.Measure(new Size(1320,855));root.Arrange(new Rect(0,0,1320,855));root.UpdateLayout();
   var area=Get<Grid>("Analytics");
   var bmp=new RenderTargetBitmap(1320,855,96,96,PixelFormats.Pbgra32);
   bmp.Render(root);var enc=new PngBitmapEncoder();
   var origin=area.TranslatePoint(new Point(),root);
   enc.Frames.Add(BitmapFrame.Create(new CroppedBitmap(bmp,new Int32Rect((int)origin.X,(int)origin.Y,(int)area.ActualWidth,(int)area.ActualHeight))));
   using(var output=File.Create("Screens\\Stats-"+(j+1)+".png"))enc.Save(output);
  }
  w.Close();
 }
#endif
 [STAThread] public static void Main(){
  var app=new Application();var preview=new Preview();preview.Open();
#if RENDER
  preview.Capture();
#else
  app.Run(preview.w);
#endif
 }
}
