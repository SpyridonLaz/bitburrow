using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;

sealed partial class App
{
    sealed partial class Organizer
    {
        void AddFileCommands()
        {
            var rename=new MenuItem{Header="Rename",ToolTip="Set a virtual alias. The source keeps its original name."};
            var copy=new MenuItem{Header="Copy to…",ToolTip="Create verified copies using virtual names."};
            files.ContextMenu.Items.Add(rename);
            files.ContextMenu.Items.Add(copy);
            files.ContextMenu.Items.Add(new Separator());
            files.ContextMenu.Opened+=delegate {
                rename.IsEnabled=!working && files.SelectedItems.Count==1;
                copy.IsEnabled=!working && files.SelectedItems.Count>0;
            };
            rename.Click+=delegate {Guard(RenameVirtual);};
            copy.Click+=delegate {Guard(CopySelection);};
        }

        void RenameVirtual()
        {
            var f=One();
            if(f.Protection!="")throw new IOException("Resolve group protection before renaming a member.");
            var form=new Window{Owner=win,Title="Rename virtual file",Width=470,SizeToContent=SizeToContent.Height,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
            var panel=new StackPanel{Margin=new Thickness(18)};
            var input=new TextBox{Text=f.DisplayName,Padding=new Thickness(8),Margin=new Thickness(0,12,0,12)};
            panel.Children.Add(new TextBlock{Text="Physical copies will use this alias. Original file:\n"+f.Location,TextWrapping=TextWrapping.Wrap});
            panel.Children.Add(input);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var reset=new Button{Content="Use original name",Padding=new Thickness(9,5,9,5)};
            reset.Click+=delegate{input.Text=f.Name;};
            var cancel=new Button{Content="Cancel",IsCancel=true,Padding=new Thickness(9,5,9,5)};
            var save=new Button{Content="Save alias",IsDefault=true,Padding=new Thickness(9,5,9,5)};
            save.Click+=delegate{form.DialogResult=true;};
            buttons.Children.Add(reset);buttons.Children.Add(cancel);buttons.Children.Add(save);
            panel.Children.Add(buttons);form.Content=panel;
            form.Loaded+=delegate{input.Focus();input.SelectAll();};
            if(form.ShowDialog()!=true)return;
            Library.SetAlias(db,f,input.Text);
            Refresh();
            Note("Virtual name saved. The original file is unchanged.");
        }

        // This is a new-copy export only. It never executes a migration or removes a source.
        void CopySelection()
        {
            var selection=Selected();
            string branch=scope,destination;
            using(var picker=new Forms.FolderBrowserDialog{Description="Choose a destination for verified copies. Existing files are never replaced."}){
                if(picker.ShowDialog()!=Forms.DialogResult.OK)return;
                destination=Backup.Root(picker.SelectedPath);
            }
            Func<Registered,string> target=f=>{
                if(f.Protection!="")throw new IOException("Selection includes a protected or unresolved group.");
                string path=Library.CheckedAlias(f.DisplayName);
                if(branch!=""){
                    var paths=f.Branches.Where(p=>Library.Under(p,branch)).ToArray();
                    if(paths.Length!=1)throw new IOException("Select a single, unambiguous collection branch.");
                    path=Path.Combine(Library.Branch(paths[0]),path);
                }
                string output=Backup.Resolve(destination,path);
                if(output.Length>=260 || File.Exists(output) || Directory.Exists(output))
                    throw new IOException("Destination occupied or path too long: "+output);
                return output;
            };
            var outputs=selection.Select(target).ToArray();
            if(outputs.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=selection.Length)
                throw new IOException("Two items have the same output name. Change an alias first.");
            string summary=String.Join("\n",outputs.Take(5))+(outputs.Length>5?"\n…":"");
            if(MessageBox.Show(win,"Create "+outputs.Length+" verified copies?\n\n"+summary+
                "\n\nSources stay in place. This export does not authorize cleanup.","Copy to",MessageBoxButton.OKCancel,
                MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
            Work(token=>{
                var latest=Library.Read(db,root).ToDictionary(f=>f.Id);
                for(int i=0;i<selection.Length;i++){
                    token.ThrowIfCancellationRequested();
                    var f=selection[i];
                    Registered live;
                    if(!latest.TryGetValue(f.Id,out live)||live.Location!=f.Location||live.Hash!=f.Hash||target(live)!=outputs[i])
                        throw new IOException("Selection changed. Refresh and review the destinations.");
                }
                for(int i=0;i<selection.Length;i++){
                    token.ThrowIfCancellationRequested();
                    var f=selection[i];
                    string output=outputs[i];
                    using(var lease=new FileLease(f.Location,token))
                    using(var input=Recovery.Open(f,token)){
                        Backup.Root(destination);
                        string parent=Path.GetDirectoryName(output.Substring(destination.Length));
                        if(!String.IsNullOrEmpty(parent))Backup.Subfolder(destination,parent);
                        if(target(f)!=output)throw new IOException("Destination changed.");
                        Recovery.Publish(db,input,output,f.Hash,token);
                    }
                }
            },()=>Note("Created and verified "+selection.Length+" copies. Originals retained."));
        }
    }
}
