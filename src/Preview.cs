using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Interop;

static class Preview
{
    [ComImport,Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ImageFactory {
        void GetImage(System.Drawing.Size size, uint flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out ImageFactory factory);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

    internal static BitmapSource Load(string path)
    {
        if (!File.Exists(path)) return null;
        if (Scanner.Category(path)=="Images") {
            try {
                using (var file=File.OpenRead(path)) {
                    var image=new BitmapImage();
                    image.BeginInit();
                    image.CacheOption=BitmapCacheOption.OnLoad;
                    image.StreamSource=file;
                    image.DecodePixelWidth=400;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            } catch (Exception) { /* Fall back to the installed Windows thumbnail provider. */ }
        }
        var iid=typeof(ImageFactory).GUID;
        ImageFactory factory;
        SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out factory);
        IntPtr handle=IntPtr.Zero;
        try {
            factory.GetImage(new System.Drawing.Size(400,280),0,out handle);
            var result=Imaging.CreateBitmapSourceFromHBitmap(handle,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            result.Freeze();
            return result;
        } finally {
            if (handle!=IntPtr.Zero) DeleteObject(handle);
            Marshal.ReleaseComObject(factory);
        }
    }

    internal static void Attach(DataGrid grid,Image image,Func<object,string> pathFor)
    {
        int generation=0;
        Action<string> open=path=>{
            if (path==null) return;
            try {
                if (!File.Exists(path)) throw new IOException("File unavailable. Check the drive and path.");
                string ext=" "+Path.GetExtension(path).TrimStart('.').ToLowerInvariant()+" ";
                const string safe=" jpg jpeg png gif bmp heic heif avif tiff tif webp jfif dng raw cr2 cr3 arw nef mp4 mov mkv webm avi m4v 3gp mpg mpeg wmv mts m2ts mp3 m4a wav flac ogg pdf docx xlsx pptx txt csv rtf odt zip ";
                if (safe.Contains(ext)) Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
                else Process.Start("explorer.exe","/select,\""+path+"\"");
            } catch (Exception ex) { MessageBox.Show(Window.GetWindow(grid),ex.Message,"BitBurrow"); }
        };
        var pane=(Grid)image.Parent;
        Action refresh=async delegate {
            int request=++generation;
            image.Source=null;
            image.Visibility=Visibility.Collapsed;
            if (grid.SelectedItem==null || !pane.IsVisible) return;
            string path=pathFor(grid.SelectedItem);
            if (path==null) return;
            await Task.Delay(100);
            if (request!=generation || !grid.IsLoaded) return;
            try {
                var thumbnail=await Task.Run(()=>Load(path));
                if (request!=generation || thumbnail==null) return;
                image.Source=thumbnail;
                image.Visibility=Visibility.Visible;
                image.ToolTip="Double-click to open "+Path.GetFileName(path);
            } catch (Exception) { /* An unavailable preview must not interrupt backup. */ }
        };
        grid.SelectionChanged+=delegate {refresh();};
        pane.IsVisibleChanged+=delegate {refresh();};
        grid.MouseDoubleClick+=(sender,e)=>{
            var source=e.OriginalSource as DependencyObject;
            if (source==null || e.ChangedButton!=MouseButton.Left) return;
            var row=ItemsControl.ContainerFromElement(grid,source) as DataGridRow;
            if (row!=null) open(pathFor(row.Item));
        };
        grid.PreviewKeyDown+=(sender,e)=>{
            if (e.Key==Key.Enter && grid.SelectedItem!=null) {
                e.Handled=true;
                open(pathFor(grid.SelectedItem));
            }
        };
        image.MouseLeftButtonDown+=(sender,e)=>{
            if (e.ClickCount==2 && grid.SelectedItem!=null) open(pathFor(grid.SelectedItem));
        };
    }
}
