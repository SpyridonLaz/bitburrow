using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Markup;

sealed class Badge
{
    static readonly Dictionary<string,string> colors=new Dictionary<string,string> {
        {"Explicit","#B42336"},{"Images","#24669B"},{"Videos","#72469E"},
        {"Documents","#96500F"},{"Software","#465769"},{"Generic","#466455"},
        {"Motorcycles","#00776C"},{"Duplicate","#5745AC"},{"ID or contract","#915B00"},
        {"Review","#98501C"},{"Error","#912757"},{"Skipped","#566271"}
    };
    public string Label {get;private set;}
    public string Color {get;private set;}
    internal Badge(string label,string kind) { Label=label; Color=colors[kind]; }

    internal static Badge Icon(string type)
    {
        string glyph=type=="Images" ? "\uEB9F" : type=="Videos" ? "\uE714" :
            type=="Documents" ? "\uE8A5" : type=="Software" ? "\uE71D" : "\uE8B7";
        return new Badge(glyph,type);
    }

    internal static IEnumerable<Badge> For(Item file)
    {
        if (file.Status=="Skipped") yield break;
        if (file.Status=="Error") {
            yield return new Badge(file.Status,file.Status);
            yield break;
        }
        foreach (var reason in file.Reason.Split(new[]{" • "},StringSplitOptions.RemoveEmptyEntries)) {
            if (reason.StartsWith("Exact duplicate")) yield return new Badge("Duplicate","Duplicate");
            else if (reason.IndexOf("explicit",StringComparison.OrdinalIgnoreCase)>=0)
                yield return new Badge(reason.Replace("Possible explicit content","Explicit?"),"Explicit");
            else if (reason.Contains("ID or contract")) yield return new Badge("ID or contract","ID or contract");
            else if (colors.ContainsKey(reason)) yield return new Badge(reason,reason);
            else yield return new Badge(reason,"Review");
        }
    }

    static DataTemplate Template(string inner)
    {
        return (DataTemplate)XamlReader.Parse("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>"+inner+"</DataTemplate>");
    }

    internal static DataGridTemplateColumn FileColumn(string property,bool hierarchy=false)
    {
        return new DataGridTemplateColumn {
            Header=hierarchy ? "Folders and files" : "Filename", SortMemberPath=property, MinWidth=hierarchy ? 180 : 130,Width=new DataGridLength(hierarchy ? 3 : 2,DataGridLengthUnitType.Star),
            CellTemplate=Template(@"<DockPanel VerticalAlignment='Center' "+(hierarchy ? "Margin='{Binding Indent}' ToolTip='{Binding Source}'" : "")+@">
              "+(hierarchy ? @"<Path Visibility='{Binding FolderVisibility}' VerticalAlignment='Center' Margin='0,0,8,0'
                   Fill='#F6BD49' Stroke='#A46B10' StrokeLineJoin='Round' Data='M1,3 H7 L10,6 H18 V17 H1 Z M1,8 H18'/>" : "")+@"
              <TextBlock FontFamily='Segoe MDL2 Assets' FontSize='17' Foreground='{Binding FileIcon.Color}' Text='{Binding FileIcon.Label}' Margin='0,0,8,0' "+(hierarchy ? "Visibility='{Binding FileVisibility}'" : "")+@"/>
              <TextBlock TextTrimming='CharacterEllipsis' Text='{Binding "+property+"}'/></DockPanel>")
        };
    }

    internal static DataGridTemplateColumn ReasonColumn()
    {
        return new DataGridTemplateColumn {
            Header="Types/reasons",SortMemberPath="Reason",MinWidth=155,Width=new DataGridLength(2.5,DataGridLengthUnitType.Star),
            CellTemplate=Template(@"<ItemsControl ItemsSource='{Binding Badges}' ToolTip='{Binding Reason}' VerticalAlignment='Center' HorizontalAlignment='Left'>
                <ItemsControl.ItemsPanel><ItemsPanelTemplate><WrapPanel/></ItemsPanelTemplate></ItemsControl.ItemsPanel>
                <ItemsControl.ItemTemplate><DataTemplate>
                  <Border Background='{Binding Color}' CornerRadius='2' Padding='9,3' Margin='0,2,4,2' MaxWidth='165'>
                    <TextBlock Text='{Binding Label}' FontSize='12' FontWeight='SemiBold' Foreground='White' TextTrimming='CharacterEllipsis'/>
                  </Border>
                </DataTemplate></ItemsControl.ItemTemplate>
              </ItemsControl>")
        };
    }

    internal static object ReasonLegend()
    {
        var list=new StackPanel();
        list.Children.Add(new TextBlock {Text="File types and reasons",FontWeight=FontWeights.SemiBold,Margin=new Thickness(4)});
        foreach (var pair in colors) {
            var label=new TextBlock {Text=pair.Key,Foreground=Brushes.White,Margin=new Thickness(9,3,9,3)};
            list.Children.Add(new Border {Background=(Brush)new BrushConverter().ConvertFromString(pair.Value),
                CornerRadius=new CornerRadius(8),Child=label,Margin=new Thickness(2)});
        }
        return list;
    }

    internal const string StatusLegend="Circle   Ready\nCircled ?   Review\nSpinner   Processing\nCheck   Backed up\nDouble check   Verified\nSlashed circle   Excluded\nDouble chevron   Skipped this run\nCircled x   Error\nHalf circle   Partially backed up";

    internal static void HeaderLegend(DataGridColumn column,Style baseStyle,object legend)
    {
        var type=typeof(System.Windows.Controls.Primitives.DataGridColumnHeader);
        var style=new Style(type,baseStyle);
        style.Setters.Add(new Setter(ToolTipService.ToolTipProperty,legend));
        style.Setters.Add(new Setter(ToolTipService.InitialShowDelayProperty,120));
        style.Setters.Add(new Setter(ToolTipService.ShowDurationProperty,60000));
        column.HeaderStyle=style;
    }

    internal static Image SidePane(Grid host,Button toggle,Border details=null,Image custom=null)
    {
        host.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(7,GridUnitType.Star),MinWidth=details==null ? 340 : 536});
        int gap=details==null ? 6 : 12;
        int minimum=details==null ? 150 : 235;
        var divider=new ColumnDefinition {Width=new GridLength(gap)};
        var right=new ColumnDefinition {Width=new GridLength(3,GridUnitType.Star),MinWidth=minimum};
        host.ColumnDefinitions.Add(divider);
        host.ColumnDefinitions.Add(right);
        var splitter=new GridSplitter {HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
            Background=details==null ? Brushes.Gainsboro : Brushes.Transparent,ToolTip="Drag to resize",ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext};
        FrameworkElement pane=details;
        var image=custom;
        if (pane==null) {
            var simple=new Grid {Background=Brushes.WhiteSmoke,ClipToBounds=true};
            var hint=new TextBlock {Text="Select a file to preview",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12),
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.SlateGray};
            image=new Image {Margin=new Thickness(8),Stretch=Stretch.Uniform};
            simple.Children.Add(hint);
            simple.Children.Add(image);
            image.IsVisibleChanged+=delegate {hint.Visibility=image.IsVisible ? Visibility.Collapsed : Visibility.Visible;};
            pane=simple;
            host.Children.Add(simple);
        }
        Grid.SetColumn(splitter,1);
        Grid.SetColumn(pane,2);
        host.Children.Add(splitter);
        GridLength previous=right.Width;
        toggle.Padding=new Thickness(9,5,9,5);
        var icon=new System.Windows.Shapes.Path{Stroke=toggle.Foreground,StrokeThickness=1.5};
        toggle.Content=icon;
        Action<bool> updateIcon=hidden=>{
            string action=hidden ? "Show preview" : "Hide preview";
            toggle.ToolTip=action;
            System.Windows.Automation.AutomationProperties.SetName(toggle,action);
            icon.Data=Geometry.Parse("M1,1 H19 V15 H1 Z M12,1 V15 "+
                (hidden ? "M8,5 L5,8 L8,11" : "M5,5 L8,8 L5,11"));
        };
        updateIcon(false);
        toggle.Click+=delegate {
            bool hide=pane.Visibility==Visibility.Visible;
            if (hide) previous=right.Width;
            pane.Visibility=splitter.Visibility=hide ? Visibility.Collapsed : Visibility.Visible;
            right.MinWidth=hide ? 0 : minimum;
            right.Width=hide ? new GridLength(0) : previous;
            divider.Width=new GridLength(hide ? 0 : gap);
            updateIcon(hide);
        };
        return image;
    }
}
