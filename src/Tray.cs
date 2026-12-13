using System;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

sealed partial class App
{
    Forms.NotifyIcon tray;
    bool quitting;
    static readonly SecurityIdentifier Account=WindowsIdentity.GetCurrent().User;
    static readonly string Channel="BitBurrow-"+Account.Value+"-"+System.Diagnostics.Process.GetCurrentProcess().SessionId;

    static void RunDesktop(Application application)
    {
        bool first;
        using (var mutex=new Mutex(true,@"Local\"+Channel,out first)) {
            if (!first) {
                using (var pipe=new NamedPipeClientStream(".",Channel,PipeDirection.Out))
                using (var writer=new BinaryWriter(pipe)) {
                    pipe.Connect(3000);
                    var args=Environment.GetCommandLineArgs();
                    writer.Write(args.Length);
                    foreach (var arg in args) writer.Write(arg);
                }
                return;
            }
            var app=new App();
            app.InstallTray();
            application.SessionEnding+=delegate {app.quitting=true;app.clock.Stop();};
            application.Exit+=delegate {app.tray.Dispose();};
            bool launched=false;
            app.Window.Loaded+=delegate {
                if (launched) return;
                launched=true;
                app.Launch(Environment.GetCommandLineArgs());
                app.BeginWatching();
                app.clock.Start();
            };
            Task.Run((Action)app.Listen);
            application.Run(app.Window);
        }
    }

    void Listen()
    {
        var security=new PipeSecurity();
        security.SetAccessRuleProtection(true,false);
        security.AddAccessRule(new PipeAccessRule(Account,PipeAccessRights.FullControl,AccessControlType.Allow));
        while (!quitting) {
            try {
                using (var pipe=new NamedPipeServerStream(Channel,PipeDirection.In,1,PipeTransmissionMode.Byte,
                    PipeOptions.None,4096,4096,security))
                using (var reader=new BinaryReader(pipe)) {
                    pipe.WaitForConnection();
                    int count=reader.ReadInt32();
                    if (count!=1 && count!=3) continue;
                    var args=new string[count];
                    for (int i=0;i<count;i++) args[i]=reader.ReadString();
                    Window.Dispatcher.BeginInvoke(new Action(delegate {
                        if (quitting) return;
                        Restore();
                        if (args.Length==1) return;
                        if (HasWork || !Window.IsEnabled) {
                            tray.ShowBalloonTip(4000,"BitBurrow","Finish the current operation before starting another.",Forms.ToolTipIcon.Info);
                            return;
                        }
                        Launch(args);
                    }));
                }
            } catch (IOException) {Thread.Sleep(250);}
        }
    }

    void Restore()
    {
        Window.Show();
        if (Window.WindowState==WindowState.Minimized) Window.WindowState=WindowState.Normal;
        Window.Activate();
    }

#if TEST
    internal bool TestTray()
    {
        InstallTray();
        Window.Close();
        bool hidden=!Window.IsVisible && tray.Visible;
        Restore();
        bool restored=Window.IsVisible && tray.ContextMenuStrip.Items[3].Text=="Close BitBurrow";
        tray.Dispose();
        quitting=true;
        return hidden && restored;
    }
#endif

    void InstallTray()
    {
        var menu=new Forms.ContextMenuStrip();
        tray=new Forms.NotifyIcon {
            Text="BitBurrow",Icon=System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location),
            ContextMenuStrip=menu,Visible=true
        };
        menu.Items.Add("Open BitBurrow",null,delegate {Restore();});
        menu.Items.Add("Sources && schedules",null,delegate {Restore();if (Window.IsEnabled) Schedules();});
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Close BitBurrow",null,delegate {Quit();});
        tray.BalloonTipClicked+=delegate{Restore();if(Window.IsEnabled)ActivityPage(null);};
        tray.DoubleClick+=delegate {Restore();};
        Window.Closing+=(sender,e)=>{
            if (!quitting) {e.Cancel=true;Window.Hide();}
        };
        clock.Tick+=delegate {UpdateWatches();TickSchedule();};
    }

    async void Quit()
    {
        if (quitting) return;
        quitting=true;
        clock.Stop();StopWatching();
        if (organizing!=null) organizing.Cancel();
        if (cancellation!=null) cancellation.Cancel();
        if (automated!=null) automated.Cancel();
        tray.Text="BitBurrow • Closing";
        while (HasWork) await Task.Delay(100);
        tray.Visible=false;
        Application.Current.Shutdown();
    }
}
