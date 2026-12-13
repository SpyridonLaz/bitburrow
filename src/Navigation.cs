using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Data;
using System.Collections.Generic;

sealed partial class App {
 Brush Color(string c){return (Brush)new BrushConverter().ConvertFromString(c);}
 TextBlock Text(string s,double size=13,bool strong=false,string color="#182B3B"){
  return new TextBlock{Text=s,FontSize=size,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,Foreground=Color(color),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
 }
 Button Btn(string name,Action action,bool primary=false){
  var b=new Button{Content=name,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
  if(primary)b.Style=(Style)Window.FindResource("Primary");
  b.Click+=delegate{try{action();}catch(Exception ex){Msg(ex.GetBaseException().Message);}};return b;
 }
 StackPanel Row(params UIElement[] elements){
  var row=new StackPanel{Orientation=Orientation.Horizontal};foreach(var e in elements)row.Children.Add(e);return row;
 }
 StackPanel Stack(params UIElement[] elements){
  var row=new StackPanel();foreach(var e in elements)row.Children.Add(e);return row;
 }
 void Msg(string s){Label("Message").Text=s;}
 void Info(StackPanel panel,string title,string value){
  var t=Text(title,12,false,"#526C81");t.Margin=new Thickness(0,16,0,4);panel.Children.Add(t);panel.Children.Add(Text(value,13,true));
 }
 TextBox Input(StackPanel panel,string name,string value){
  var t=Text(name,12,false,"#526C81");t.Margin=new Thickness(0,14,0,4);panel.Children.Add(t);
  var f=new TextBox{Text=value,Padding=new Thickness(8,6,8,6),BorderBrush=Color("#CBD8E2")};panel.Children.Add(f);return f;
 }
 CheckBox Check(string label,bool value){return new CheckBox{Content=label,IsChecked=value,Margin=new Thickness(0,14,0,0)};}
 Border Box(string name,UIElement content){
  var body=new DockPanel();
  var h=new Border{Child=Text(name,13,true),Padding=new Thickness(12,9,10,9),BorderBrush=Color("#D6DFE5"),BorderThickness=new Thickness(0,0,0,1)};
  DockPanel.SetDock(h,Dock.Top);body.Children.Add(h);body.Children.Add(content);
  return new Border{Child=body,Style=(Style)Window.FindResource("Card")};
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

 void HelpPage(){
  var t=Tree();var p=new StackPanel();
  string[][] topics={
   new[]{"Explore collections","Organize","Use Add to Favorites to group references from different folders. Select a file and choose Locate in source tree to see where it lives.","Select a folder and add its indexed members to Favorites. The physical folder stays in place.","4"},
   new[]{"Select a folder","Organize","Expand Source folders. Select a folder to highlight all its indexed members. Use Ctrl+click to adjust the selection.","Treat as single item keeps a folder together during organization.","4"},
   new[]{"Backup pairs","Sources & schedules","Choose a source and its physical destination. The edit pane stays alongside the pair list.","Virtual collections can overlap. They do not create extra copies.","1"},
   new[]{"File changes","Activity","Enable monitoring on a saved pair. Activity lists changes detected while the app runs. Choose a row to inspect the event.","Adjust notification privacy under Drive & Explorer.","2"},
   new[]{"Earlier versions","Archive","Browse by the original folder. Select a captured version, then choose Restore as new file.","Recovery uses a new path and keeps the existing file intact.","3"},
   new[]{"Working during scans","Workspace","Switch tabs during a scan. Use Review in Workspace to decide on completed files.","Only operations that conflict with an active file or group should wait.","0"}};
  TreeViewItem first=null;
  for(int j=0;j<topics.Length;j++){var n=Node(t,topics[j][0],j.ToString(),"\uE8A5","#096BB1");if(j==0)first=n;}
  t.SelectedItemChanged+=delegate{
   var a=topics[int.Parse((string)((TreeViewItem)t.SelectedItem).Tag)];p.Children.Clear();p.Children.Add(Text(a[0],21,true));
   Info(p,"Where to start",a[1]);Info(p,"Try it",a[2]);Info(p,"What to expect",a[3]);
   ActionRow(p,Btn("Open "+a[1],()=>Navigate(int.Parse(a[4])),true));
   Info(p,"Recovery","Restore to a new name. Physical relocation remains disabled. Keep independent backup copies on another device.");
  };first.IsSelected=true;
  var columns=Columns(Box("Topics",t),Box("Quick guide",Scroll(p)),null);
  columns.ColumnDefinitions[0].Width=new GridLength(290);
  Present("Help",Page("Help","Select a topic to see how the desktop controls work.",columns,Btn("Offline guide",Help)));
 }

 readonly string[] pages={"Workspace","Schedule","Activity","BrowseIndex","Organize","Drive","Help"};
 string pageName;
 Action leavePage;
 TextBlock Heading(string text,double size){return Text(text,size,true);}
 void InitNavigation(){
    Button("Workspace").Click+=delegate{Home();};
    Button("Activity").Click+=delegate{ActivityPage(null);};
    Window.Closed+=delegate{if(leavePage!=null)leavePage();StopWatching();};
    Home();
 }
 void Navigate(int index){Button(pages[index]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));}
 void Home(){Present("Workspace",null);}
 void EmptyPage(string name,string message){
   var p=Stack(Heading(message,16));ActionRow(p,Btn("Return to Workspace",Home,true));
   Present(name,Page(Button(name).Content.ToString(),"Select a repository in Workspace.",Box("Getting started",Scroll(p))));
 }
 void Present(string name,FrameworkElement page,Action leave=null){
   if(leavePage!=null)leavePage();
   leavePage=leave;pageName=name;
   var host=Control<ContentControl>("PageHost");
   host.Content=page;host.Visibility=page==null?Visibility.Collapsed:Visibility.Visible;
   Control<Grid>("WorkArea").Visibility=page==null?Visibility.Visible:Visibility.Collapsed;
   foreach(string s in pages){
    var b=Button(s);
    b.Background=Color(s==name?"#254457":"#122A3A");b.BorderBrush=Color(s==name?"#73DFC6":"#122A3A");
    b.BorderThickness=new Thickness(0,0,0,s==name?3:0);
   }
 }
 void RequireIdle(){
    if(HasWork)throw new IOException("The current job uses this pair. Wait for it to finish before changing the active paths or starting another scan.");
 }
}
