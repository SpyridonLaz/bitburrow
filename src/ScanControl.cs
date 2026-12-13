using System;
using System.Threading;

// One worker per run. A delayed click must never cancel the following file.
sealed class ScanControl
{
    readonly ManualResetEventSlim resume=new ManualResetEventSlim(true);
    readonly object sync=new object();
    internal sealed class ActiveFile {
        internal string Path;
        internal CancellationTokenSource Cancellation;
    }
    ActiveFile active;
    internal ActiveFile Current {get {lock(sync) return active;}}
    internal bool Paused {get {return !resume.IsSet;}}
    internal void Pause(bool pause) {
        if (pause) resume.Reset(); else resume.Set();
    }
    internal void Wait(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!resume.IsSet) resume.Wait(token);
    }
    internal void Begin(string path,CancellationTokenSource source) {
        lock(sync) active=new ActiveFile{Path=path,Cancellation=source};
    }
    internal void Skip(ActiveFile displayed) {
        lock(sync) {
            if (displayed==null || displayed!=active) return;
            active.Cancellation.Cancel();
            active=null;
        }
    }
    internal void Commit(CancellationToken token) {
        Wait(token);
        lock(sync) {
            token.ThrowIfCancellationRequested();
            active=null;
        }
    }
    internal void End() {lock(sync) active=null;}
}
