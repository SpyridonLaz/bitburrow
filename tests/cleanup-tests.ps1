# Source-cleanup engine tests (desktop/Engine.cs: cleancheck / clean).
#
# Run (from the repo root; builds the engine first, then drives target\BitBurrow.Engine.exe):
#   powershell -NoProfile -ExecutionPolicy Bypass -File tests\cleanup-tests.ps1
#   add -SkipBuild to reuse the existing target\BitBurrow.Engine.exe, -Keep to keep the temp fixtures.
#
# Every test builds a fresh disposable fixture under %TEMP%\bbclean-<guid> (source folder + backup root)
# and deletes it afterwards. Nothing outside %TEMP% is ever read or written. Exit code = number of failures.
param([switch]$SkipBuild, [switch]$Keep)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$engine = Join-Path $repo 'target\BitBurrow.Engine.exe'
if (-not $SkipBuild) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo 'build.ps1') -EngineOnly | Out-Null
    if ($LASTEXITCODE) { throw 'Engine build failed.' }
}
if (-not (Test-Path -LiteralPath $engine)) { throw "Missing $engine" }

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Sq {
  const string L="winsqlite3.dll";
  [DllImport(L,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_open16(string f,out IntPtr db);
  [DllImport(L)] static extern int sqlite3_close(IntPtr db);
  [DllImport(L,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_prepare16_v2(IntPtr db,string sql,int n,out IntPtr st,IntPtr tail);
  [DllImport(L)] static extern int sqlite3_step(IntPtr st);
  [DllImport(L)] static extern int sqlite3_column_count(IntPtr st);
  [DllImport(L)] static extern IntPtr sqlite3_column_text16(IntPtr st,int i);
  [DllImport(L)] static extern int sqlite3_finalize(IntPtr st);
  public static List<string[]> Query(string file,string sql){
    IntPtr db; if(sqlite3_open16(file,out db)!=0) throw new Exception("open");
    try{
      IntPtr st; if(sqlite3_prepare16_v2(db,sql,-1,out st,IntPtr.Zero)!=0) throw new Exception("prepare "+sql);
      var rows=new List<string[]>();
      try{ int n=sqlite3_column_count(st);
        while(sqlite3_step(st)==100){ var r=new string[n]; for(int i=0;i<n;i++) r[i]=Marshal.PtrToStringUni(sqlite3_column_text16(st,i)); rows.Add(r);} }
      finally{ sqlite3_finalize(st); }
      return rows;
    } finally { sqlite3_close(db); }
  }
  // Execute a statement that returns no rows (e.g. INSERT) via the same path.
  // Holds a write (RESERVED) lock on the catalog: other writers get SQLITE_BUSY, readers still work.
  public static IntPtr Hold(string file){
    IntPtr db; if(sqlite3_open16(file,out db)!=0) throw new Exception("open");
    IntPtr st; if(sqlite3_prepare16_v2(db,"BEGIN IMMEDIATE",-1,out st,IntPtr.Zero)!=0) throw new Exception("prepare");
    int rc=sqlite3_step(st); sqlite3_finalize(st);
    if(rc!=101) throw new Exception("lock rc="+rc);
    return db;
  }
  public static void Release(IntPtr db){
    IntPtr st; if(sqlite3_prepare16_v2(db,"ROLLBACK",-1,out st,IntPtr.Zero)==0){ sqlite3_step(st); sqlite3_finalize(st); }
    sqlite3_close(db);
  }
  public static void Exec(string file,string sql){ Query(file,sql); }
}
'@

# ---------------------------------------------------------------- helpers
$script:pass = 0; $script:fail = 0; $script:failures = @()
function Check([bool]$ok, [string]$what) {
    if ($ok) { $script:pass++; Write-Host "    ok   $what" }
    else { $script:fail++; $script:failures += "$($script:current): $what"; Write-Host "    FAIL $what" -ForegroundColor Red }
}
function Sha([string]$p) { (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant() }

# Runs the engine once and returns @{msgs; exit}. A hung engine is killed after $TimeoutSec and the call throws.
#  -CancelAfterProgress N : send "cancel" after N progress lines.
#  -CancelOnClean         : send "cancel" when the clean loop starts.
#  -OnClean {script}      : run once, inline, when the clean loop starts (second "index 0" progress line of
#                           a clean command: the first belongs to the verification plan). The engine keeps running.
function Invoke-Engine([hashtable]$req, [int]$CancelAfterProgress = -1, [int]$TimeoutSec = 90, [switch]$CancelOnClean, [scriptblock]$OnClean = $null) {
    $psi = New-Object Diagnostics.ProcessStartInfo $engine
    $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true; $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = New-Object Text.UTF8Encoding $false
    $p = [Diagnostics.Process]::Start($psi)
    $enc = New-Object Text.UTF8Encoding $false
    $in = New-Object IO.StreamWriter($p.StandardInput.BaseStream, $enc); $in.AutoFlush = $true
    $in.WriteLine(($req | ConvertTo-Json -Depth 8 -Compress))
    $msgs = New-Object Collections.ArrayList; $progress = 0; $cancelled = $false; $zero = 0; $hooked = $false
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSec)
    try {
        while ($true) {
            $task = $p.StandardOutput.ReadLineAsync()
            $left = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds
            if ($left -lt 0 -or -not $task.Wait($left)) { try { $p.Kill() } catch {}; throw "engine timeout after ${TimeoutSec}s ($($req.cmd))" }
            $line = $task.Result
            if ($line -eq $null) { break }
            if ($line.Trim() -eq '') { continue }
            $m = $line | ConvertFrom-Json
            [void]$msgs.Add($m)
            if ($m.kind -eq 'progress') {
                $progress++
                if ($m.index -eq 0 -and $m.total -gt 0) { $zero++ }
                if ($req.cmd -eq 'clean' -and $zero -eq 2 -and -not $hooked) {
                    $hooked = $true
                    if ($CancelOnClean -and -not $cancelled) { try { $in.WriteLine('cancel') } catch {}; $cancelled = $true }
                    if ($OnClean) { & $OnClean }
                }
                if ($CancelAfterProgress -ge 0 -and -not $cancelled -and $progress -gt $CancelAfterProgress) {
                    try { $in.WriteLine('cancel') } catch {}; $cancelled = $true
                }
            }
        }
    } finally {
        try { $in.Close() } catch {}
        if (-not $p.HasExited) { if (-not $p.WaitForExit(5000)) { try { $p.Kill() } catch {} } }
    }
    [pscustomobject]@{ msgs = $msgs; exit = $p.ExitCode; hooked = $hooked }
}
function Last($r, $kind) { @($r.msgs | Where-Object { $_.kind -eq $kind }) | Select-Object -Last 1 }
function Entries($r) { @($r.msgs | Where-Object { $_.kind -eq 'entry' } | ForEach-Object { $_.data }) }
function Errmsg($r) { $e = Last $r 'error'; if ($e) { $e.message } else { $null } }

$script:dirs = @()
function New-Fixture([string[]]$names, [int]$size = 2048, [hashtable]$sizes = @{}) {
    $base = Join-Path $env:TEMP ("bbclean-" + [guid]::NewGuid().ToString('N'))
    $src = Join-Path $base 'source'; $root = Join-Path $base 'root'
    New-Item -ItemType Directory -Force $src, $root | Out-Null
    $script:dirs += $base
    $rng = New-Object Random 12345
    foreach ($n in $names) {
        $f = Join-Path $src $n
        New-Item -ItemType Directory -Force (Split-Path -Parent $f) | Out-Null
        $sz = if ($sizes.ContainsKey($n)) { $sizes[$n] } else { $size }
        $b = New-Object byte[] $sz; $rng.NextBytes($b)
        [IO.File]::WriteAllBytes($f, $b)
    }
    [pscustomobject]@{ base = $base; src = $src; root = $root; db = Join-Path $root '.bitburrow\catalog.sqlite' }
}
function Scan($fx) { Invoke-Engine @{ cmd = 'scan'; root = $fx.root; sources = @($fx.src) } }
function Library($fx) { Entries (Invoke-Engine @{ cmd = 'load'; root = $fx.root; sources = @($fx.src) }) }
function CopyAll($fx, $entries) {
    $files = @($entries | Where-Object { -not $_.removed -and $_.category -ne 'Review' -and $_.category -ne 'Explicit' -and $_.group -eq '' })
    Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = @($files | ForEach-Object { Copyable $_ }) }
}
# What the desktop UI sends per file: path, hash and a placement (the content category).
function Copyable($e) { @{ path = $e.path; hash = $e.hash; placement = $e.category } }
function CleanCheck($fx) { Invoke-Engine @{ cmd = 'cleancheck'; root = $fx.root; sources = @($fx.src) } }
function Clean($fx, $files, [int]$CancelAfterProgress = -1, [switch]$CancelOnClean, [scriptblock]$OnClean = $null) {
    Invoke-Engine @{ cmd = 'clean'; root = $fx.root; sources = @($fx.src); files = @($files) } $CancelAfterProgress -CancelOnClean:$CancelOnClean -OnClean $OnClean
}
function Gone($ents) { @($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }) }
# Everything the engine said that may reach the UI log, minus the library dump and the confirm list (those carry paths by design).
function Visible($r) { ($r.msgs | Where-Object { $_.kind -notin @('entry','folder') } | ForEach-Object {
    $c = $_ | Select-Object * -ExcludeProperty files; $c | ConvertTo-Json -Depth 6 -Compress }) -join "`n" }
# Standard flow: scan + copy; returns library entries.
function Prepare($fx) {
    $s = Scan $fx; if (Errmsg $s) { throw "scan failed: $(Errmsg $s)" }
    $ents = Entries $s
    $c = CopyAll $fx $ents; if (Errmsg $c) { throw "copy failed: $(Errmsg $c)" }
    Library $fx
}
# Like Prepare but also copies standalone-group members (copy requires the whole group).
function PrepareAll($fx) {
    $ents = Entries (Scan $fx)
    $files = @($ents | Where-Object { $_.category -ne 'Review' -and $_.category -ne 'Explicit' } | ForEach-Object { Copyable $_ })
    $c = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = $files }
    if (Errmsg $c) { throw "copy failed: $(Errmsg $c)" }
    Library $fx
}
function CopyPath($fx, $e) { Join-Path $fx.root $e.target }
function Begin([string]$name) { $script:current = $name; Write-Host "`n== $name" }

# ---------------------------------------------------------------- tests
$tests = [ordered]@{}

$tests['1 happy path'] = {
    $fx = New-Fixture @('a.bin','b.bin','sub\c.bin') 4096
    $ents = Prepare $fx
    Check ($ents.Count -eq 3) "three entries scanned (got $($ents.Count))"
    Check (@($ents | Where-Object { $_.verified -and $_.target }).Count -eq 3) 'all verified with a target'
    $before = @{}; foreach ($e in $ents) { $before[$e.path] = Sha $e.path }
    $cc = CleanCheck $fx; $k = Last $cc 'cleancheck'
    Check ($null -ne $k) 'cleancheck reply present'
    Check ($k.ready -eq 3 -and $k.blockedCount -eq 0) "ready=3 blockedCount=0 (ready=$($k.ready) blocked=$($k.blockedCount))"
    Check ($k.bytes -eq 3 * 4096) "bytes=$($k.bytes)"
    Check ((Last $cc 'done') -ne $null) 'cleancheck followed by done'
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'cleancheck deleted nothing'
    $r = Clean $fx $k.files; $cl = Last $r 'cleaned'
    Check ($cl.deleted -eq 3 -and $cl.total -eq 3 -and $cl.stopped -eq '') "cleaned deleted=3 total=3 stopped='' (got $($cl.deleted)/$($cl.total) '$($cl.stopped)')"
    foreach ($e in $ents) {
        Check (-not (Test-Path -LiteralPath $e.path)) "original gone: $(Split-Path -Leaf $e.path)"
        $cp = CopyPath $fx $e
        Check ((Test-Path -LiteralPath $cp) -and (Sha $cp) -eq $before[$e.path]) "copy intact and hash-matches: $(Split-Path -Leaf $e.path)"
    }
    Check (Test-Path -LiteralPath $fx.src -PathType Container) 'source root folder kept'
    Check (Test-Path -LiteralPath (Join-Path $fx.src 'sub') -PathType Container) 'subfolder kept'
    $rows = [Sq]::Query($fx.db, 'SELECT path,result FROM desktop_cleanup')
    Check ($rows.Count -eq 3 -and @($rows | Where-Object { $_[1] -eq 'deleted' }).Count -eq 3) "3 desktop_cleanup rows with result=deleted (got $($rows.Count))"
    $lib = Library $fx
    Check (@($lib | Where-Object { $_.removed }).Count -eq 3) 'library entries marked removed'
    # A second check has nothing left.
    $k2 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k2.ready -eq 0) "second cleancheck ready=0 (got $($k2.ready))"
}

$tests['2a blocker: copy corrupted (same length)'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    $victim = $ents | Select-Object -First 1
    $cp = CopyPath $fx $victim
    $b = [IO.File]::ReadAllBytes($cp); $b[100] = $b[100] -bxor 0xFF; [IO.File]::WriteAllBytes($cp, $b)
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.blockedCount -eq 1) "blockedCount=1 (got $($k.blockedCount))"
    Check ($k.blocked[0].reason -match 'damaged') "reason mentions damaged: $($k.blocked[0].reason)"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted'
}
$tests['2b blocker: copy truncated (different length)'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    $cp = CopyPath $fx ($ents | Select-Object -First 1)
    $b = [IO.File]::ReadAllBytes($cp); [IO.File]::WriteAllBytes($cp, $b[0..99])
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.blockedCount -eq 1) "blockedCount=1 (got $($k.blockedCount))"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted'
}
$tests['2c blocker: copy missing'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    Remove-Item -LiteralPath (CopyPath $fx ($ents | Select-Object -First 1))
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.blockedCount -eq 1 -and $k.ready -eq 1) "blockedCount=1 ready=1 (got $($k.blockedCount)/$($k.ready))"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted (the healthy one too)'
}
$tests['2d blocker: original modified after copy'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    $v = $ents | Select-Object -First 1
    [IO.File]::AppendAllText($v.path, 'more')
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.blockedCount -eq 1) "blockedCount=1 (got $($k.blockedCount))"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted'
}
$tests['2e blocker: new unscanned file in source'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    [IO.File]::WriteAllBytes((Join-Path $fx.src 'new.bin'), (New-Object byte[] 77))
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.blockedCount -eq 1 -and $k.blocked[0].name -eq 'new.bin') "blocked new.bin (got $($k.blockedCount) $($k.blocked[0].name))"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted'
}
$tests['2f blocker: scanned but not yet copied'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Entries (Scan $fx)
    Check ($ents.Count -eq 2) 'two entries scanned'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 0 -and $k.blockedCount -eq 2) "ready=0 blocked=2 (got $($k.ready)/$($k.blockedCount))"
    Check ($k.blocked[0].reason -match 'Not backed up') "reason: $($k.blocked[0].reason)"
    $r = Clean $fx @()
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted'
}
$tests['2g blocker: only some files copied'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Entries (Scan $fx)
    $c = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = @($ents | Select-Object -First 1 | ForEach-Object { Copyable $_ }) }
    Check (-not (Errmsg $c)) "one file copied ($(Errmsg $c))"
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 1 -and $k.blockedCount -eq 1) "ready=1 blocked=1 (got $($k.ready)/$($k.blockedCount))"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused whole run: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted'
}
$tests['2h blocker: held for review (Review category)'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    # Put one entry on hold, as the Edit command does from the UI.
    $e = $ents | Select-Object -First 1
    $e.category = 'Review'; $e.reason = 'Manual review'
    $ed = Invoke-Engine @{ cmd = 'edit'; root = $fx.root; sources = @($fx.src); folders = @(); files = @($e) }
    Check (-not (Errmsg $ed)) "edit ok ($(Errmsg $ed))"
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.blockedCount -eq 1 -and $k.blocked[0].reason -match 'review') "Review file blocked: $($k.blocked[0].reason)"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted'
}

$tests['3 clean with tampered or stale files list'] = {
    $fx = New-Fixture @('a.bin','b.bin','c.bin') 4096
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'
    $good = @($k.files | ForEach-Object { @{ path = $_.path; hash = $_.hash } })
    $variants = [ordered]@{
        'extra path'  = @($good) + @(@{ path = (Join-Path $fx.src 'ghost.bin'); hash = ('0' * 64) })
        'wrong hash'  = @(@{ path = $good[0].path; hash = ('f' * 64) }) + @($good[1..2])
        'missing one' = @($good[0..1])
        'empty list'  = @()
    }
    foreach ($name in $variants.Keys) {
        $r = Clean $fx $variants[$name]
        Check ((Errmsg $r) -match 'Something changed since the check\. Nothing was deleted\.') "$name refused: $(Errmsg $r)"
        Check ($null -eq (Last $r 'cleaned')) "$name emitted no cleaned"
        Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) "$name deleted nothing"
    }
    $r = Clean $fx $good
    Check ((Last $r 'cleaned').deleted -eq 3) 'untampered list still works afterwards'
}

$tests['4a excluded files are never deleted'] = {
    $fx = New-Fixture @('a.bin','skipme.bin') 4096
    # Exclude 'skipme.bin' the way the app records it: a catalog row with empty target.
    $s = Scan $fx   # creates the catalog
    $skip = Join-Path $fx.src 'skipme.bin'
    $h = Sha $skip
    [Sq]::Exec($fx.db, "INSERT OR REPLACE INTO items(source,hash,target,tags,category) VALUES('$($skip.Replace("'","''"))','$h','','','Files')")
    $ents = Entries (Scan $fx)
    Check (@($ents | Where-Object { $_.path -eq $skip }).Count -eq 0) 'excluded file is not in the library'
    $c = CopyAll $fx $ents; Check (-not (Errmsg $c)) 'copy ok'
    $ents = Library $fx
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 1 -and $k.blockedCount -eq 0 -and $k.kept -eq 1) "ready=1 blocked=0 kept=1 (got $($k.ready)/$($k.blockedCount)/$($k.kept))"
    Check (@($k.files | Where-Object { $_.path -eq $skip }).Count -eq 0) 'excluded file not in files list'
    $r = Clean $fx $k.files
    Check ((Last $r 'cleaned').deleted -eq 1) 'one file deleted'
    Check (Test-Path -LiteralPath $skip) 'excluded file still exists'
}
$tests['4b .burrowignore folder is never deleted'] = {
    $fx = New-Fixture @('a.bin','ign\x.bin','ign\deeper\y.bin') 4096
    New-Item -ItemType File (Join-Path $fx.src 'ign\.burrowignore') | Out-Null
    $ents = Prepare $fx
    Check (@($ents | Where-Object { $_.path -like '*\ign\*' }).Count -eq 0) 'ignored folder not catalogued'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 1 -and $k.blockedCount -eq 0) "ready=1 blocked=0 (got $($k.ready)/$($k.blockedCount))"
    $r = Clean $fx $k.files
    Check ((Last $r 'cleaned').deleted -eq 1) 'one file deleted'
    Check ((Test-Path -LiteralPath (Join-Path $fx.src 'ign\x.bin')) -and (Test-Path -LiteralPath (Join-Path $fx.src 'ign\deeper\y.bin'))) 'ignored folder files untouched'
    Check (Test-Path -LiteralPath (Join-Path $fx.src 'ign\.burrowignore')) '.burrowignore marker untouched'
}

$tests['5a mid-run change: copy corrupted after cleancheck'] = {
    $fx = New-Fixture @('a.bin','b.bin','c.bin') 4096
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 3) 'check was clean'
    $cp = CopyPath $fx ($ents | Select-Object -Last 1)
    $b = [IO.File]::ReadAllBytes($cp); $b[5] = $b[5] -bxor 1; [IO.File]::WriteAllBytes($cp, $b)
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) 'no original deleted'
}
$tests['5b per-file failure stops the run and reports earlier deletions'] = {
    $fx = New-Fixture @('a.bin','b.bin','c.bin','d.bin') 4096
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 4) 'check was clean'
    # Plan order = library order (path, case-insensitive). Hold the 3rd file open without delete sharing:
    # reading/hashing still succeeds, so the plan is ready, but File.Delete on it must fail.
    $order = @($k.files | ForEach-Object { $_.path })
    $held = New-Object IO.FileStream($order[2], [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try {
        $k2 = Last (CleanCheck $fx) 'cleancheck'
        Check ($k2.ready -eq 4) "still ready while held (got $($k2.ready))"
        $r = Clean $fx $k2.files; $cl = Last $r 'cleaned'
    } finally { $held.Dispose() }
    Check ($null -ne $cl) "cleaned reply present (error: $(Errmsg $r))"
    if ($cl) {
        $gone = @($order | Where-Object { -not (Test-Path -LiteralPath $_) }).Count
        Check ($cl.deleted -eq 2 -and $gone -eq 2) "stopped after 2 deletions (reported $($cl.deleted), actually gone $gone)"
        Check ($cl.total -eq 4) "total=4 (got $($cl.total))"
        Check ($cl.stopped -match 'kept|changed|used|access') "stopped message set: '$($cl.stopped)'"
        Check (Test-Path -LiteralPath $order[2]) 'held file kept'
        Check (Test-Path -LiteralPath $order[3]) '4th file not attempted (kept)'
        $rows = [Sq]::Query($fx.db, 'SELECT path,result FROM desktop_cleanup')
        Check ($rows.Count -eq 3 -and @($rows | Where-Object { $_[1] -like 'kept:*' }).Count -eq 1) "3 rows (2 deleted + 1 'kept: ...') (got $($rows.Count))"
    }
}

$tests['6 cancel'] = {
    # Many files so the engine is busy hashing; cancel arrives while it works.
    $names = 1..40 | ForEach-Object { "f$_.bin" }
    $fx = New-Fixture $names 1500000
    $ents = Prepare $fx
    Check ($ents.Count -eq 40) 'forty entries'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 40) "ready=40 (got $($k.ready))"
    # (a) cancel during the plan/verification phase.
    $r = Clean $fx $k.files 2
    $err = Errmsg $r; $cl = Last $r 'cleaned'
    $gone = @($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count
    Write-Host "    info cancel@2 progress: error='$err' cleaned=$(if($cl){"deleted=$($cl.deleted) stopped='$($cl.stopped)'"}else{'none'}) actuallyGone=$gone exit=$($r.exit)"
    Check ($cl -ne $null -or $err -eq 'Cancelled. Nothing was deleted.') 'cancel produced either cleaned{stopped} or the cancel message'
    if ($cl) { Check ($cl.deleted -eq $gone) "reported deleted ($($cl.deleted)) equals files actually gone ($gone)" }
    else { Check ($gone -eq 0) "cancel message is true: nothing deleted (gone=$gone)" }
    # (b) cancel as late as possible: after most of the progress lines. The message must not claim
    #     'Nothing was deleted' if files were removed.
    $fx2 = New-Fixture $names 200000
    $ents2 = Prepare $fx2
    $k2 = Last (CleanCheck $fx2) 'cleancheck'
    $r2 = Clean $fx2 $k2.files 45
    $err2 = Errmsg $r2; $cl2 = Last $r2 'cleaned'
    $gone2 = @($ents2 | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count
    Write-Host "    info cancel@45 progress: error='$err2' cleaned=$(if($cl2){"deleted=$($cl2.deleted) stopped='$($cl2.stopped)'"}else{'none'}) actuallyGone=$gone2"
    if ($err2 -eq 'Cancelled. Nothing was deleted.') { Check ($gone2 -eq 0) "message 'Nothing was deleted' is accurate (gone=$gone2)" }
    elseif ($cl2) { Check ($cl2.deleted -eq $gone2) "reported deleted equals actually gone ($gone2)" }
    else { Check $false "neither a cleaned reply nor the cancel error (error='$err2', exit=$($r2.exit))" }
    # (c) cancel right after the deletion loop starts: partial deletions are possible.
    $fx3 = New-Fixture $names 3000000
    $ents3 = Prepare $fx3
    $k3 = Last (CleanCheck $fx3) 'cleancheck'
    $r3 = Clean $fx3 $k3.files -CancelOnClean
    $err3 = Errmsg $r3; $cl3 = Last $r3 'cleaned'
    $gone3 = @($ents3 | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count
    Write-Host "    info cancel-on-clean-start: error='$err3' cleaned=$(if($cl3){"deleted=$($cl3.deleted) total=$($cl3.total) stopped='$($cl3.stopped)'"}else{'none'}) actuallyGone=$gone3 exit=$($r3.exit)"
    if ($cl3) {
        Check ($cl3.deleted -eq $gone3) "reported deleted ($($cl3.deleted)) equals actually gone ($gone3)"
        Check ($cl3.deleted -lt 40 -and $cl3.stopped -ne '') "run stopped early with a stopped message"
        $rows3 = [Sq]::Query($fx3.db, "SELECT count(*) FROM desktop_cleanup WHERE result='deleted'")
        Check ([int]$rows3[0][0] -eq $gone3) 'desktop_cleanup rows match deletions'
    } else {
        Check ($gone3 -eq 0 -or $err3 -ne 'Cancelled. Nothing was deleted.') "error message must not claim 'Nothing was deleted' when $gone3 were deleted"
    }
    Check (@($ents3 | Where-Object { -not (Test-Path -LiteralPath (CopyPath $fx3 $_)) }).Count -eq 0) 'all copies still present (c)'
    # Copies of anything not deleted are still all intact in either case.
    Check (@($ents2 | Where-Object { -not (Test-Path -LiteralPath (CopyPath $fx2 $_)) }).Count -eq 0) 'all copies still present'
}

$tests['7 rescan keeps removed entries; copy/edit of removed entry errors'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'
    $r = Clean $fx $k.files
    Check ((Last $r 'cleaned').deleted -eq 2) 'two deleted'
    $s = Scan $fx
    Check (-not (Errmsg $s)) "rescan ok ($(Errmsg $s))"
    $after = Entries $s
    Check (@($after | Where-Object { $_.removed }).Count -eq 2) "rescan keeps both removed entries (got $(@($after | Where-Object { $_.removed }).Count) removed of $($after.Count))"
    Check (@($after | Where-Object { $_.removed -and $_.verified -and $_.target }).Count -eq 2) 'removed entries keep verified copy link'
    $e = $after | Where-Object { $_.removed } | Select-Object -First 1
    $c = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = @(Copyable $e) }
    Check ((Errmsg $c) -match 'deleted after backup') "copy of removed entry refused: $(Errmsg $c)"
    # (R-4) Catalog-only edits of a removed entry are allowed; only Review is refused.
    $e.tags = 'kept-tag'
    $ed = Invoke-Engine @{ cmd = 'edit'; root = $fx.root; sources = @($fx.src); folders = @(); files = @($e) }
    Check (-not (Errmsg $ed)) "tag edit of removed entry accepted ($(Errmsg $ed))"
    $e2 = Entries $ed | Where-Object { $_.path -eq $e.path }
    Check ($e2.tags -eq 'kept-tag' -and $e2.removed -eq $true -and $e2.verified -eq $true -and $e2.target -eq $e.target) 'tag stored; still removed with copy link'
    $e2.category = 'Explicit'; $e2.reason = 'Explicit'
    $ed = Invoke-Engine @{ cmd = 'edit'; root = $fx.root; sources = @($fx.src); folders = @(); files = @($e2) }
    Check (-not (Errmsg $ed)) "marking removed entry Explicit accepted ($(Errmsg $ed))"
    $e3 = Entries $ed | Where-Object { $_.path -eq $e.path }
    Check ($e3.category -eq 'Explicit' -and $e3.removed -eq $true -and $e3.verified -eq $true -and $e3.target -eq $e.target) "Explicit keeps target and verified (target='$($e3.target)' verified=$($e3.verified))"
    $e3.category = 'Review'; $e3.reason = 'Manual review'
    $ed = Invoke-Engine @{ cmd = 'edit'; root = $fx.root; sources = @($fx.src); folders = @(); files = @($e3) }
    Check ((Errmsg $ed) -match "can't go back to review") "Review of removed entry refused: $(Errmsg $ed)"
    $again = Library $fx | Where-Object { $_.path -eq $e.path }
    Check ($again.target -eq $e.target -and $again.verified -eq $true) 'refused edit left the copy link intact'
    # A removed entry does not count in later cleanchecks, and copies survive the rescan.
    $k2 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k2.ready -eq 0 -and $k2.blockedCount -eq 0) "later cleancheck: ready=0 blocked=0 (got $($k2.ready)/$($k2.blockedCount))"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath (CopyPath $fx $_)) }).Count -eq 0) 'copies intact'
    # If a deleted original is restored with the same content, a rescan must not leave a stale removed entry.
    [IO.File]::WriteAllBytes((Join-Path $fx.src 'a.bin'), [IO.File]::ReadAllBytes((CopyPath $fx ($ents | Where-Object { $_.path -like '*\a.bin' }))))
    $s2 = Entries (Scan $fx)
    $a = @($s2 | Where-Object { $_.path -like '*\a.bin' })
    Check ($a.Count -eq 1 -and -not $a[0].removed) 'restored original is a normal (not removed) entry after rescan'
}

$tests['8 same-drive flag'] = {
    $fx = New-Fixture @('a.bin') 1024
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.same -eq $true) "same=true when source and backup share a drive (got $($k.same))"
    # NOT COVERED: same=false needs a second physical volume; not available for disposable data.
}

$tests['9 exact-duplicate content is handled safely'] = {
    # Exact duplicate content in two files: both need their own copy link or be blocked; nothing may be deleted unsafely.
    $fx = New-Fixture @('a.bin') 4096
    Copy-Item (Join-Path $fx.src 'a.bin') (Join-Path $fx.src 'dup.bin')
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'
    Write-Host "    info duplicates: entries=$($ents.Count) ready=$($k.ready) blocked=$($k.blockedCount) reasons=$(@($k.blocked | ForEach-Object { $_.reason }) -join ';')"
    $r = Clean $fx $k.files
    $cl = Last $r 'cleaned'
    if ($cl) {
        foreach ($e in $ents) {
            if (-not (Test-Path -LiteralPath $e.path)) {
                Check ((Test-Path -LiteralPath (CopyPath $fx $e)) -and (Sha (CopyPath $fx $e)) -eq $e.hash) "deleted original $(Split-Path -Leaf $e.path) has an intact copy"
            }
        }
    } else { Check (@($ents | Where-Object { -not (Test-Path -LiteralPath $_.path) }).Count -eq 0) "refused ($(Errmsg $r)); nothing deleted" }
}

$tests['10 hard-linked copy is not trusted'] = {
    $fx = New-Fixture @('a.bin') 4096
    $ents = Prepare $fx
    $e = $ents[0]; $cp = CopyPath $fx $e
    # Replace the copy by a hard link to the original: deleting the "original" would not lose data, but identity check must block it.
    Remove-Item -LiteralPath $cp
    cmd /c mklink /H "$cp" "$($e.path)" | Out-Null
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 0 -and $k.blockedCount -eq 1) "hardlinked copy blocked (ready=$($k.ready) blocked=$($k.blockedCount) $($k.blocked[0].reason))"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check (Test-Path -LiteralPath $e.path) 'original kept'
}


# ======================= skeptic round: R-1 .. R-6, V-1 =======================

$tests['11 R-1 rename + replace of a big original during clean never loses data'] = {
    $fx = New-Fixture @('big.bin') 1024 @{ 'big.bin' = 120MB }
    $ents = Prepare $fx; $e = $ents[0]
    $orig = $e.path; $moved = $orig + '.moved'
    $origHash = $e.hash; $newBytes = [Text.Encoding]::ASCII.GetBytes('NEW FILE THAT MUST SURVIVE')
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 1) 'big file ready'
    $script:renamed = $false; $script:blocked = 0
    $hook = {
        # Try for up to 4 s to move the original away and drop a different file at its path.
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.ElapsedMilliseconds -lt 4000 -and -not $script:renamed) {
            try {
                [IO.File]::Move($orig, $moved); $script:renamed = $true
                [IO.File]::WriteAllBytes($orig, $newBytes)
            } catch [IO.FileNotFoundException] { break } catch [IO.DirectoryNotFoundException] { break }
            catch { $script:blocked++; Start-Sleep -Milliseconds 20 }
        }
    }
    $r = Clean $fx $k.files -OnClean $hook
    $cl = Last $r 'cleaned'
    Write-Host "    info rename succeeded=$($script:renamed) blockedAttempts=$($script:blocked) deleted=$($cl.deleted) stopped='$($cl.stopped)' error='$(Errmsg $r)'"
    Check ($r.hooked) 'hook ran during the clean loop'
    if ($script:renamed) {
        # Rename won the race before the engine opened the file: the NEW file must be untouched, the old bytes intact.
        Check ((Test-Path -LiteralPath $orig) -and ((Sha $orig) -ne $origHash) -and ([IO.File]::ReadAllBytes($orig).Length -eq $newBytes.Length)) 'NEW file at the original path was NOT deleted'
        Check ((Test-Path -LiteralPath $moved) -and (Sha $moved) -eq $origHash) 'renamed original survives intact'
        Check ($cl.deleted -eq 0) "nothing reported deleted (got $($cl.deleted))"
    } else {
        Check ($script:blocked -gt 0) "rename attempts were rejected while the engine held the file ($($script:blocked) tries)"
        Check ($cl -ne $null -and $cl.deleted -eq 1 -and -not (Test-Path -LiteralPath $orig) -and -not (Test-Path -LiteralPath $moved)) 'verified original deleted exactly once, no stray file'
    }
    Check ((Test-Path -LiteralPath (CopyPath $fx $e)) -and (Sha (CopyPath $fx $e)) -eq $origHash) 'copy intact'
}

$tests['12 R-2 nested source inside an ignored folder is blocked'] = {
    $base = Join-Path $env:TEMP ("bbclean-" + [guid]::NewGuid().ToString('N')); $script:dirs += $base
    $data = Join-Path $base 'Data'; $sub = Join-Path $data 'X\Sub'; $root = Join-Path $base 'root'
    New-Item -ItemType Directory -Force $sub, $root | Out-Null
    $rng = New-Object Random 7
    foreach ($n in 'p.bin','q.bin') { $b = New-Object byte[] 3000; $rng.NextBytes($b); [IO.File]::WriteAllBytes((Join-Path $sub $n), $b) }
    $fx = [pscustomobject]@{ base = $base; src = $sub; root = $root; db = Join-Path $root '.bitburrow\catalog.sqlite' }
    $ents = Prepare $fx
    Check ($ents.Count -eq 2) 'two entries in Data\X\Sub'
    $k0 = Last (CleanCheck $fx) 'cleancheck'; Check ($k0.ready -eq 2) 'ready before the ignore marker'
    New-Item -ItemType File (Join-Path $data 'X\.burrowignore') | Out-Null
    $req = @{ root = $root; sources = @($data, $sub) }
    $c = Invoke-Engine ($req + @{ cmd = 'cleancheck' }); $k = Last $c 'cleancheck'
    Check ($k.blockedCount -ge 1 -and $k.ready -eq 0) "blocked (ready=$($k.ready) blocked=$($k.blockedCount))"
    Check (($k.blocked | Where-Object { $_.reason -match 'ignored or linked folder' }).Count -eq 2) "reason 'Inside an ignored or linked folder' for both ($(@($k.blocked | ForEach-Object { $_.reason }) -join ' | '))"
    $r = Invoke-Engine ($req + @{ cmd = 'clean'; files = @($k0.files) })
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check ((Gone $ents).Count -eq 0) 'nothing deleted'
    # Same through the plain sources=[Sub] scope: the ignore marker is above the scope root, so it is allowed to proceed or refuse, but never delete wrongly.
}

$tests['13 R-3 write-ahead: catalog write lock never leaves a deleted file unmarked'] = {
    $fx = New-Fixture @('a_big.bin','b.bin','c.bin','d.bin') 4096 @{ 'a_big.bin' = 60MB }
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'; Check ($k.ready -eq 4) 'ready=4'
    $script:lock = [IntPtr]::Zero
    $hook = { $script:lock = [Sq]::Hold($fx.db) }
    try { $r = Clean $fx $k.files -OnClean $hook }
    finally { if ($script:lock -ne [IntPtr]::Zero) { [Sq]::Release($script:lock) } }
    $cl = Last $r 'cleaned'
    $gone = Gone $ents
    Write-Host "    info error='$(Errmsg $r)' cleaned=$(if($cl){"deleted=$($cl.deleted) stopped='$($cl.stopped)'"}else{'none'}) gone=$($gone.Count)"
    Check ($r.hooked) 'lock was taken at the start of the clean loop'
    $lib = Library $fx
    foreach ($e in $gone) {
        $m = $lib | Where-Object { $_.path -eq $e.path }
        Check ($m -and $m.removed -eq $true) "deleted $(Split-Path -Leaf $e.path) is removed=true in the catalog"
    }
    foreach ($m in $lib | Where-Object { $_.removed }) { Check (-not (Test-Path -LiteralPath $m.path)) "removed=true only where the file is really gone: $(Split-Path -Leaf $m.path)" }
    if ($cl) { Check ($cl.deleted -eq $gone.Count) "reported deleted ($($cl.deleted)) equals gone ($($gone.Count))" }
    Check ($gone.Count -lt 4) 'the run stopped before deleting everything (lock was effective)'
    Check ($cl -eq $null -or $cl.stopped -ne '') 'a stopped reason is reported'
    # After a rescan the same invariant holds.
    $after = Entries (Scan $fx)
    foreach ($e in $gone) { $m = $after | Where-Object { $_.path -eq $e.path }; Check ($m -and $m.removed -eq $true) "after rescan $(Split-Path -Leaf $e.path) still removed=true" }
    foreach ($e in $ents | Where-Object { Test-Path -LiteralPath $_.path }) { $m = $after | Where-Object { $_.path -eq $e.path }; Check ($m -and -not $m.removed) "after rescan surviving $(Split-Path -Leaf $e.path) not marked removed" }
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath (CopyPath $fx $_)) }).Count -eq 0) 'all copies intact'
}

$tests['14 V-1 protected files never leak a name or path (standalone group + Explicit)'] = {
    $fx = New-Fixture @('open.bin','secretgrp\secret-name.bin','secretgrp\other-hidden.bin','priv-file.bin') 4096
    New-Item -ItemType File (Join-Path $fx.src 'secretgrp\.burrowstandalone') | Out-Null
    # Mark priv-file.bin Explicit through the engine, then copy it with restricted=true.
    $ents = Entries (Scan $fx)
    $pv = $ents | Where-Object { $_.path -like '*\priv-file.bin' }
    $pv.category = 'Explicit'; $pv.reason = 'Explicit'
    $ed = Invoke-Engine @{ cmd = 'edit'; root = $fx.root; sources = @($fx.src); folders = @(); files = @($pv) }
    Check (-not (Errmsg $ed)) "mark Explicit ok ($(Errmsg $ed))"
    $ents = Entries $ed
    Check (@($ents | Where-Object { $_.group -ne '' }).Count -eq 2) 'two standalone-group members'
    $plain = @($ents | Where-Object { $_.category -notin 'Explicit','Review' } | ForEach-Object { Copyable $_ })
    $c1 = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = $plain }
    Check (-not (Errmsg $c1)) "plain+group copy ok ($(Errmsg $c1))"
    $ex = @($ents | Where-Object { $_.category -eq 'Explicit' } | ForEach-Object { @{ path = $_.path; hash = $_.hash; placement = 'Explicit' } })
    $c2 = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $true; files = $ex }
    Check (-not (Errmsg $c2)) "restricted copy ok ($(Errmsg $c2))"
    $ents = Library $fx
    # --- clean path: happy run with protected files, no name may appear in the visible output
    $cc = CleanCheck $fx; $k = Last $cc 'cleancheck'
    Check ($k.ready -eq 4 -and $k.blockedCount -eq 0 -and $k.hidden -eq 3) "ready=4 hidden=3 (got $($k.ready)/$($k.hidden)/blocked $($k.blockedCount))"
    $vis = Visible $cc
    Check ($vis -notmatch 'secret|other-hidden|priv-file') 'cleancheck output carries no protected name'
    # --- blocked path: hold a group file and the Explicit file exclusively (FileShare.None) so the check itself fails
    $hg = New-Object IO.FileStream((Join-Path $fx.src 'secretgrp\secret-name.bin'), 'Open', 'Read', 'None')
    $hp = New-Object IO.FileStream((Join-Path $fx.src 'priv-file.bin'), 'Open', 'Read', 'None')
    try { $cb = CleanCheck $fx; $kb = Last $cb 'cleancheck' } finally { $hg.Dispose(); $hp.Dispose() }
    Check ($kb.blockedCount -ge 2) "held protected files are blocked (blocked=$($kb.blockedCount))"
    $visb = Visible $cb
    Check ($visb -notmatch 'secret|other-hidden|priv-file|secretgrp') "blocked reasons contain no protected name or path: $(($kb.blocked | ForEach-Object { $_.name + ': ' + $_.reason }) -join ' | ')"
    Check (@($kb.blocked | Where-Object { $_.name -eq 'Protected file' }).Count -ge 2) "blocked entries are labelled 'Protected file'"
    # --- clean path: file held with a share mode that passes the plan but fails the delete
    $k = Last (CleanCheck $fx) 'cleancheck'
    $held = New-Object IO.FileStream((Join-Path $fx.src 'secretgrp\secret-name.bin'), 'Open', 'Read', 'ReadWrite')
    try { $r = Clean $fx $k.files } finally { $held.Dispose() }
    $cl = Last $r 'cleaned'
    Check ($cl -ne $null) "cleaned reply present (error '$(Errmsg $r)')"
    if ($cl) {
        Check ($cl.stopped -ne '' -and $cl.stopped -notmatch '\\' -and $cl.stopped -notmatch 'secret|other-hidden|priv-file') "stopped message has no path/name: '$($cl.stopped)'"
        $log = [Sq]::Query($fx.db, 'SELECT result FROM desktop_cleanup') | ForEach-Object { $_[0] }
        Check (@($log | Where-Object { $_ -match 'secret|other-hidden|priv-file|\\' }).Count -eq 0) "desktop_cleanup results carry no path/name: $($log -join ' | ')"
    }
    Check ((Visible $r) -notmatch 'secret|other-hidden|priv-file') 'clean output has no protected name anywhere (progress, cleaned, errors)'
    Check (Test-Path -LiteralPath (Join-Path $fx.src 'secretgrp\secret-name.bin')) 'the held protected file was kept'
}

$tests['15 R-5 copy corrupted between plan and per-file recheck stops the run'] = {
    $fx = New-Fixture @('a_big.bin','b.bin','c.bin','d.bin') 4096 @{ 'a_big.bin' = 60MB }
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'; Check ($k.ready -eq 4) 'ready=4'
    $c = $ents | Where-Object { $_.path -like '*\c.bin' }
    $cp = CopyPath $fx $c
    $hook = { $b = [IO.File]::ReadAllBytes($cp); $b[10] = $b[10] -bxor 0xFF; [IO.File]::WriteAllBytes($cp, $b) }
    $r = Clean $fx $k.files -OnClean $hook
    $cl = Last $r 'cleaned'
    Check ($r.hooked -and $cl) "run reached the clean loop (error '$(Errmsg $r)')"
    if ($cl) {
        Check ($cl.deleted -eq 2 -and $cl.total -eq 4) "stopped at the corrupted copy: deleted=2 total=4 (got $($cl.deleted)/$($cl.total))"
        Check ($cl.stopped -match 'c\.bin.*damaged') "stopped names file and reason: '$($cl.stopped)'"
        Check ((Test-Path -LiteralPath $c.path)) 'original whose copy broke was kept'
        Check ((Test-Path -LiteralPath ($ents | Where-Object { $_.path -like '*\d.bin' }).path)) 'later file not attempted'
        Check ((Gone $ents).Count -eq $cl.deleted) 'reported deleted equals gone'
        $rows = [Sq]::Query($fx.db, 'SELECT result FROM desktop_cleanup')
        Check (@($rows | Where-Object { $_[0] -like 'kept:*' }).Count -eq 1) 'one kept: row logged'
        $m = Library $fx | Where-Object { $_.path -eq $c.path }
        Check (-not $m.removed) 'kept file is not marked removed (write-ahead reverted or never set)'
    }
}
$tests['15b R-5 original modified between plan and per-file recheck stops the run'] = {
    $fx = New-Fixture @('a_big.bin','b.bin','c.bin','d.bin') 4096 @{ 'a_big.bin' = 60MB }
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'; Check ($k.ready -eq 4) 'ready=4'
    $c = $ents | Where-Object { $_.path -like '*\c.bin' }
    $hook = { [IO.File]::AppendAllText($c.path, 'edited after the check') }
    $before = $null
    $r = Clean $fx $k.files -OnClean $hook
    $cl = Last $r 'cleaned'
    Check ($r.hooked -and $cl) "run reached the clean loop (error '$(Errmsg $r)')"
    if ($cl) {
        Check ($cl.deleted -eq 2 -and $cl.stopped -match 'c\.bin') "stopped at the edited original (deleted=$($cl.deleted), '$($cl.stopped)')"
        Check ((Test-Path -LiteralPath $c.path) -and ([IO.File]::ReadAllText($c.path).EndsWith('edited after the check'))) 'edited original kept with its new content'
        Check ((Gone $ents).Count -eq $cl.deleted) 'reported deleted equals gone'
    }
}

$tests['16 R-6 special files: System, ReadOnly, sparse, junction'] = {
    $fx = New-Fixture @('plain.bin','sys.bin','ro.bin','sparse.bin') 4096
    $out = Join-Path $fx.base 'outside'; New-Item -ItemType Directory $out | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $out 'precious.bin'), (New-Object byte[] 500))
    $ents = Prepare $fx
    Check ($ents.Count -eq 4) 'four entries'
    $path = @{}; foreach ($e in $ents) { $path[(Split-Path -Leaf $e.path)] = $e.path }
    # Junction in the source pointing outside: the walk must neither follow nor touch it.
    cmd /c mklink /J "$($fx.src)\jn" "$out" | Out-Null
    $jn = Test-Path -LiteralPath (Join-Path $fx.src 'jn')
    Check $jn 'junction created'
    (Get-Item -LiteralPath $path['sys.bin']).Attributes = 'System'
    (Get-Item -LiteralPath $path['ro.bin']).IsReadOnly = $true
    $sparse = $false
    try { & fsutil sparse setflag $path['sparse.bin'] | Out-Null; $sparse = ((Get-Item -LiteralPath $path['sparse.bin']).Attributes -band [IO.FileAttributes]::SparseFile) -ne 0 } catch {}
    Write-Host "    info sparse flag set=$sparse"
    $k = Last (CleanCheck $fx) 'cleancheck'
    $names = @($k.blocked | ForEach-Object { $_.name + ': ' + $_.reason })
    Write-Host "    info ready=$($k.ready) blocked: $($names -join ' | ')"
    Check (@($k.files | Where-Object { $_.path -eq $path['sys.bin'] }).Count -eq 0) 'System-attribute file is not offered for deletion'
    if ($sparse) { Check (@($k.files | Where-Object { $_.path -eq $path['sparse.bin'] }).Count -eq 0) 'Sparse file is not offered for deletion' }
    Check (@($k.files | Where-Object { $_.path -like '*\jn\*' -or $_.path -like '*precious*' }).Count -eq 0) 'nothing behind the junction is offered'
    $r = Clean $fx $k.files
    # Whatever the plan did, nothing blocked may be deleted and refusal must delete nothing.
    Check ((Test-Path -LiteralPath $path['sys.bin'])) 'System file kept'
    if ($sparse) { Check ((Test-Path -LiteralPath $path['sparse.bin'])) 'Sparse file kept' }
    Check ((Test-Path -LiteralPath (Join-Path $out 'precious.bin'))) 'file behind the junction untouched'
    Check ((Test-Path -LiteralPath (Join-Path $fx.src 'jn'))) 'junction itself untouched'
    if ($k.blockedCount -gt 0) {
        Check ((Errmsg $r) -match 'Nothing was deleted') "blocked plan: clean refused ($(Errmsg $r))"
        Check ((Gone $ents).Count -eq 0) 'nothing deleted'
    }
    # ReadOnly on its own: must end kept (either plan blocks it, or the delete fails and the run stops), never marked removed while present.
    (Get-Item -LiteralPath $path['sys.bin']).Attributes = 'Normal'
    if ($sparse) { & fsutil sparse setflag $path['sparse.bin'] 0 | Out-Null }
    $k2 = Last (CleanCheck $fx) 'cleancheck'
    $r2 = Clean $fx $k2.files
    $cl2 = Last $r2 'cleaned'
    $roLive = Test-Path -LiteralPath $path['ro.bin']
    Write-Host "    info readonly: ready=$($k2.ready) blocked=$($k2.blockedCount) deleted=$(if($cl2){$cl2.deleted}else{'n/a'}) roExists=$roLive err='$(Errmsg $r2)' stopped='$(if($cl2){$cl2.stopped})'"
    $lib = Library $fx
    foreach ($m in $lib | Where-Object { $_.removed }) { Check (-not (Test-Path -LiteralPath $m.path)) "removed=true only for really-gone files ($(Split-Path -Leaf $m.path))" }
    foreach ($e in $ents) { Check ((Test-Path -LiteralPath (CopyPath $fx $e))) "copy intact: $(Split-Path -Leaf $e.path)" }
    Check ((Test-Path -LiteralPath (Join-Path $out 'precious.bin'))) 'file behind the junction still untouched'
    (Get-Item -LiteralPath $path['ro.bin']).IsReadOnly = $false
}

# ---------------------------------------------------------------- run
foreach ($name in $tests.Keys) {
    Begin $name
    try { & $tests[$name] }
    catch { $script:fail++; $script:failures += "$name : EXCEPTION $($_.Exception.Message)"; Write-Host "    EXCEPTION $($_.Exception.Message)" -ForegroundColor Red }
}
if (-not $Keep) {
    foreach ($d in $script:dirs) {
        if ($d.StartsWith($env:TEMP, [StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Leaf $d) -like 'bbclean-*') {
            Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
Write-Host "`n$($script:pass) checks passed, $($script:fail) failed"
$script:failures | ForEach-Object { Write-Host "  FAILED: $_" -ForegroundColor Red }
exit $script:fail
