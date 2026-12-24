using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

// A Windows notification with buttons. Presses come back only while this process runs.
static class Notice
{
    const string App="BitBurrow.Desktop",Key=@"Software\Classes\AppUserModelId\"+App;
    static ToastNotification shown; // its events stop once it is collected

    internal static string Xml(string text,string open,IEnumerable<KeyValuePair<string,string>> buttons)
    {
        return "<toast launch=\""+SecurityElement.Escape(open)+"\"><visual><binding template=\"ToastGeneric\"><text>BitBurrow</text><text>"+
            SecurityElement.Escape(text)+"</text></binding></visual><actions>"+String.Concat(buttons.Select(b=>
            "<action content=\""+SecurityElement.Escape(b.Value)+"\" arguments=\""+SecurityElement.Escape(b.Key)+"\"/>"))+"</actions></toast>";
    }

    // Replaces the previous one. False when Windows can't show it, so the caller can use the tray icon instead.
    internal static bool Show(string text,string open,IEnumerable<KeyValuePair<string,string>> buttons,Action<string> pressed)
    {
        try {
            // Windows only shows notifications of programs it has a name for.
            using (var key=Registry.CurrentUser.CreateSubKey(Key)) key.SetValue("DisplayName","BitBurrow");
            var xml=new XmlDocument();
            xml.LoadXml(Xml(text,open,buttons));
            var toast=new ToastNotification(xml) {Tag="changes",Group="bitburrow"};
            toast.Activated+=(sender,e)=>{
                var press=e as ToastActivatedEventArgs;
                if (press!=null) pressed(press.Arguments);
            };
            var notifier=ToastNotificationManager.CreateToastNotifier(App);
            notifier.Show(toast);
            shown=toast;
            // Only known once something was shown.
            return notifier.Setting==NotificationSetting.Enabled;
        } catch (Exception) { return false; }
    }

    // Nothing is left to answer a button once BitBurrow has quit.
    internal static void Clear()
    {
        if (shown==null) return;
        try { ToastNotificationManager.History.Clear(App); } catch (Exception) {}
        shown=null;
    }
}
