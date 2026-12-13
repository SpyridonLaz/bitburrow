using System;
using System.Collections.Generic;
using System.ComponentModel;

sealed partial class Item
{
    internal List<Item> Parents;
    internal bool Excluded;
    string activity;
    internal void SetActivity(string value) {
        if (activity==value) return;
        activity=value;
        NotifyStatus();
    }
    internal void ResetCounts() {total=complete=held=failed=excluded=skipped=processing=0;}
    int total,complete,held,failed,excluded,skipped,processing;
    internal void Adjust(string before,string after) {
        Count(before,-1);
        Count(after,1);
        NotifyStatus();
    }
    void Count(string state,int delta) {
        if (state==null) return;
        total+=delta;
        switch(state) {
            case "Backed up": case "Verified": complete+=delta;break;
            case "Review": held+=delta;break;
            case "Error": failed+=delta;break;
            case "Excluded": excluded+=delta;break;
            case "Skipped": skipped+=delta;break;
            case "Processing": processing+=delta;break;
        }
    }
    void NotifyStatus() {
        var changed=PropertyChanged;
        if (changed==null) return;
        foreach (var name in new[]{"Status","StatusLabel","StatusIcon","StatusHint","StatusColor","StatusPath","Badges"})
            changed(this,new PropertyChangedEventArgs(name));
    }
    public string StatusLabel {
        get {
            if (IsFolder) {
                if (activity!=null && held==0 && failed==0) return activity;
                if (total==0) return "Empty";
                if (failed>0) return failed.ToString();
                if (held>0) return held.ToString();
                if (excluded==total) return "Excluded";
                return complete+" / "+(total-excluded);
            }
            switch(Status) {
                case "Planned": return "Ready";
                case "Copied": return "Backed up";
                case "Skipped": return Excluded ? "Excluded" : "Skipped";
                case "Saving": case "Skipping": return "Processing";
                default: return Status;
            }
        }
    }
    public string StatusHint {
        get {
            if (IsFolder) return String.Format("{0} listed files\n{1} backed up\n{2} ready or queued\n{3} processing\n{4} review\n{5} errors\n{6} skipped this run\n{7} excluded",
                total,complete,total-complete-processing-held-failed-skipped-excluded,processing,held,failed,skipped,excluded);
            if (StatusLabel=="Skipped") return "Skipped for this run only";
            if (StatusLabel=="Excluded") return "Excluded for this path and file version";
            if (StatusLabel=="Ready") return "Ready for backup";
            return StatusLabel;
        }
    }
    public string StatusIcon {
        get {
            if (!IsFolder) return StatusLabel;
            if (failed>0) return "Error";
            if (held>0) return "Review";
            if (activity!=null) return activity;
            if (total==0) return "Empty";
            if (total==excluded) return "Excluded";
            if (complete==total-excluded) return "Backed up";
            return complete>0 ? "Partial" : "Ready";
        }
    }
    public string StatusColor {
        get {
            switch(StatusIcon) {
                case "Backed up": case "Verified": return "#067354";
                case "Error": return "#B42336";
                case "Review": return "#A05A00";
                case "Processing": case "Partial": return "#17649C";
                case "Skipped": return "#466B89";
                default: return "#586A78";
            }
        }
    }
    const string Circle="M10,1.5 A8.5,8.5 0 1 1 10,18.5 A8.5,8.5 0 1 1 10,1.5 ";
    public string StatusPath {
        get {
            switch(StatusIcon) {
                case "Review": return Circle+"M7.5,7 C7.5,3.8 13,3.8 13,7 C13,9.3 10,9 10,11.3 M10,14.4 V14.6";
                case "Backed up": return "M3,10 L8,15 L17,5";
                case "Verified": return "M1,10 L6,15 L15,5 M10,13 L12,15 L20,6";
                case "Processing": return "M10,2 A8,8 0 1 1 2,10";
                case "Partial": return Circle+"M10,2 V18";
                case "Skipped": return "M3,5 L8,10 L3,15 M11,5 L16,10 L11,15";
                case "Excluded": return Circle+"M4,16 L16,4";
                case "Error": return Circle+"M7,7 L13,13 M7,13 L13,7";
                default: return Circle;
            }
        }
    }
}
