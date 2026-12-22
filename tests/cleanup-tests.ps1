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
    # Process.Start wraps stdin in Console.InputEncoding; a UTF-8 console would send a BOM ahead of the request.
    try { [Console]::InputEncoding = New-Object Text.UTF8Encoding $false } catch {}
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

$tests['7 rescan keeps removed entries; copy/edit of removed entry'] = {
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
    # (R-4) Catalog-only edits of a removed entry are allowed.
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
    # (CR-10) Review for a removed Explicit entry no longer throws: it leaves Explicit for its usual category.
    $e3.category = 'Review'; $e3.reason = 'Manual review'
    $ed = Invoke-Engine @{ cmd = 'edit'; root = $fx.root; sources = @($fx.src); folders = @(); files = @($e3) }
    Check (-not (Errmsg $ed)) "Review of removed Explicit entry accepted ($(Errmsg $ed))"
    $again = Library $fx | Where-Object { $_.path -eq $e.path }
    Check ($again.category -eq 'Generic' -and $again.reason -eq 'Manual') "removed Explicit .bin lands in Generic/Manual (got $($again.category)/$($again.reason))"
    Check ($again.target -eq $e.target -and $again.verified -eq $true -and $again.removed -eq $true) 'edit left the copy link intact'
    # A removed entry does not count in later cleanchecks, and copies survive the rescan.
    $k2 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k2.ready -eq 0 -and $k2.blockedCount -eq 0) "later cleancheck: ready=0 blocked=0 (got $($k2.ready)/$($k2.blockedCount))"
    Check (@($ents | Where-Object { -not (Test-Path -LiteralPath (CopyPath $fx $_)) }).Count -eq 0) 'copies intact'
    # If a deleted original is restored with the same content, a rescan must not leave a stale removed entry.
    [IO.File]::WriteAllBytes((Join-Path $fx.src 'a.bin'), [IO.File]::ReadAllBytes((CopyPath $fx ($ents | Where-Object { $_.path -like '*\a.bin' }))))
    $s2 = Entries (Scan $fx)
    $a = @($s2 | Where-Object { $_.path -like '*\a.bin' })
    Check ($a.Count -eq 1 -and -not $a[0].removed) 'restored original is a normal (not removed) entry after rescan'
    Check (@($s2 | Where-Object { $_.path -like '*deleted original*' }).Count -eq 0) 'no "deleted original" entry after restore (CR-14)'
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

# ======================= skeptic round 2: CR-9, CR-10, CV-1, CR-12, CR-6, CR-11 =======================

function Edit-Files($fx, $files) { Invoke-Engine @{ cmd = 'edit'; root = $fx.root; sources = @($fx.src); folders = @(); files = @($files) } }
function Row($ents, [string]$leaf) { @($ents | Where-Object { (Split-Path -Leaf $_.path) -eq $leaf }) | Select-Object -First 1 }

$tests['17 CR-9 a new file at a cleaned original path does not evict the removed entry'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    $oldA = Row $ents 'a.bin'; $oldB = Row $ents 'b.bin'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ((Last (Clean $fx $k.files) 'cleaned').deleted -eq 2) 'two deleted'
    # New content at the old path (camera card reused).
    [IO.File]::WriteAllText((Join-Path $fx.src 'a.bin'), 'brand new different content')
    $s = Entries (Scan $fx)
    $new = Row $s 'a.bin'; $ret = Row $s 'a (deleted original).bin'
    Check ($s.Count -eq 3) "three entries: new a.bin, retired a, removed b (got $($s.Count): $(@($s | % { Split-Path -Leaf $_.path }) -join ', '))"
    Check ($new -and -not $new.removed -and $new.hash -ne $oldA.hash) 'new a.bin is a normal entry with its own hash'
    Check ($ret -and $ret.removed -eq $true -and $ret.hash -eq $oldA.hash -and $ret.target -eq $oldA.target -and $ret.verified -eq $true) 'retired entry keeps hash, target, verified, removed=true'
    Check ((Test-Path -LiteralPath (CopyPath $fx $oldA)) -and (Sha (CopyPath $fx $oldA)) -eq $oldA.hash) 'its copy is still on disk and intact'
    Check ((Row $s 'b.bin').removed -eq $true) 'untouched removed entry b stays'
    # Idempotent: more scans create no more renamed entries.
    $s2 = Entries (Scan $fx); $s3 = Entries (Scan $fx)
    Check ($s2.Count -eq 3 -and $s3.Count -eq 3) "rescans stay at 3 entries (got $($s2.Count), $($s3.Count))"
    Check (@($s3 | Where-Object { $_.path -like '*deleted original*' }).Count -eq 1) 'exactly one retired name after repeated scans'
    # Second collision: a live file already sits on the first retired name.
    [IO.File]::WriteAllText((Join-Path $fx.src 'a (deleted original).bin'), 'a live file that happens to use the retired name')
    $s4 = Entries (Scan $fx)
    $leaves = @($s4 | ForEach-Object { Split-Path -Leaf $_.path })
    Check ($s4.Count -eq 4) "four entries (got $($s4.Count): $($leaves -join ', '))"
    $live = Row $s4 'a (deleted original).bin'; $ret2 = Row $s4 'a (deleted original 2).bin'
    Check ($live -and -not $live.removed) 'the live file keeps the name'
    Check ($ret2 -and $ret2.removed -eq $true -and $ret2.hash -eq $oldA.hash -and $ret2.target -eq $oldA.target) 'second collision gets the " 2" name, same hash and target'
    Check ((Row $s4 'a.bin').removed -ne $true) 'live a.bin stays a normal entry'
    $s5 = Entries (Scan $fx)
    Check ($s5.Count -eq 4 -and $null -ne (Row $s5 'a (deleted original 2).bin') -and $null -eq (Row $s5 'a (deleted original 3).bin')) "idempotent after another scan (got $($s5.Count))"
    # A folder (not a file) at a removed path also forces a retired name.
    New-Item -ItemType Directory (Join-Path $fx.src 'b.bin') | Out-Null
    $s6 = Entries (Scan $fx)
    $rb = Row $s6 'b (deleted original).bin'
    Check ($null -ne $rb -and $rb.removed -eq $true) 'folder at the removed path: entry re-keyed'
    Check (@($s6 | Where-Object { $_.path -eq (Join-Path $fx.src 'b.bin') }).Count -eq 0) 'no entry left on the folder path'
}

$tests['18 CR-10 removed Explicit entries can leave Explicit; mixed batch to Review succeeds'] = {
    $fx = New-Fixture @('a.bin','b.bin','s.exe','q.bin') 4096
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 4) "ready=4 (got $($k.ready))"
    Check ((Last (Clean $fx $k.files) 'cleaned').deleted -eq 4) 'four deleted'
    $lib = Library $fx
    $targets = @{}; foreach ($e in $lib) { $targets[(Split-Path -Leaf $e.path)] = $e.target }
    foreach ($n in 'a.bin','s.exe','b.bin') {
        $e = Row $lib $n; $e.category = 'Explicit'; $e.reason = 'Explicit'
        $ed = Edit-Files $fx @($e); Check (-not (Errmsg $ed)) "$n -> Explicit ok ($(Errmsg $ed))"
    }
    $priv = @([Sq]::Query($fx.db, 'SELECT hash FROM desktop_private') | ForEach-Object { $_[0] })
    Check (($priv -contains (Row $lib 'a.bin').hash) -and ($priv -contains (Row $lib 's.exe').hash)) 'their hashes are in desktop_private'
    $lib = Library $fx
    # Direct Explicit -> Generic for a removed entry: no "Review isolated items first."
    $b = Row $lib 'b.bin'; $b.category = 'Generic'; $b.reason = 'Manual'
    $ed = Edit-Files $fx @($b)
    Check (-not (Errmsg $ed)) "removed Explicit -> Generic directly accepted ($(Errmsg $ed))"
    $b2 = Row (Entries $ed) 'b.bin'
    Check ($b2.category -eq 'Generic' -and $b2.removed -eq $true -and $b2.target -eq $targets['b.bin']) 'b is Generic, still removed, target kept'
    Check (@([Sq]::Query($fx.db, 'SELECT hash FROM desktop_private') | ForEach-Object { $_[0] }) -notcontains $b2.hash) 'b hash left desktop_private'
    # Explicit -> Review for removed .bin and .exe: usual category by extension, reason Manual.
    $lib = Library $fx
    $a = Row $lib 'a.bin'; $p = Row $lib 's.exe'
    $a.category = 'Review'; $a.reason = 'Manual review'; $p.category = 'Review'; $p.reason = 'Manual review'
    $ed = Edit-Files $fx @($a, $p)
    Check (-not (Errmsg $ed)) "removed Explicit -> Review accepted ($(Errmsg $ed))"
    $r = Entries $ed
    $a2 = Row $r 'a.bin'; $p2 = Row $r 's.exe'
    Check ($a2.category -eq 'Generic' -and $a2.reason -eq 'Manual') "a.bin -> Generic/Manual (got $($a2.category)/$($a2.reason))"
    Check ($p2.category -eq 'Software' -and $p2.reason -eq 'Manual') "s.exe -> Software/Manual (got $($p2.category)/$($p2.reason))"
    Check ($a2.target -eq $targets['a.bin'] -and $p2.target -eq $targets['s.exe'] -and $a2.removed -and $p2.removed -and $a2.verified -and $p2.verified) 'targets, verified and removed unchanged'
    $priv = @([Sq]::Query($fx.db, 'SELECT hash FROM desktop_private') | ForEach-Object { $_[0] })
    Check ($priv -notcontains $a2.hash -and $priv -notcontains $p2.hash) 'hashes removed from desktop_private'
    # Non-Explicit removed -> Review: category and reason stay, target kept.
    $lib = Library $fx
    $q = Row $lib 'q.bin'; $qcat = $q.category; $qreason = $q.reason
    $q.category = 'Review'; $q.reason = 'Manual review'
    $ed = Edit-Files $fx @($q)
    Check (-not (Errmsg $ed)) "non-Explicit removed -> Review accepted ($(Errmsg $ed))"
    $q2 = Row (Entries $ed) 'q.bin'
    Check ($q2.category -eq $qcat -and $q2.reason -eq $qreason -and $q2.target -eq $targets['q.bin'] -and $q2.removed) "q.bin keeps $qcat/'$qreason', target and removed (got $($q2.category)/'$($q2.reason)')"
    # Mixed batch: a normal file and removed files (Explicit and not) all sent to Review.
    $rng = New-Object Random 31; $nb = New-Object byte[] 300; $rng.NextBytes($nb)
    [IO.File]::WriteAllBytes((Join-Path $fx.src 'n.bin'), $nb)
    $s = Entries (Scan $fx); $c = CopyAll $fx $s; Check (-not (Errmsg $c)) 'normal file scanned and copied'
    $lib = Library $fx
    $n = Row $lib 'n.bin'; Check ($n -and -not $n.removed -and $n.verified) 'n.bin is a live verified entry'
    $x = Row $lib 'a.bin'; $x.category = 'Explicit'; $x.reason = 'Explicit'
    Check (-not (Errmsg (Edit-Files $fx @($x)))) 'a.bin removed -> Explicit again'
    $lib = Library $fx
    $batch = @((Row $lib 'n.bin'), (Row $lib 'a.bin'), (Row $lib 'q.bin'))
    foreach ($e in $batch) { $e.category = 'Review'; $e.reason = 'Manual review' }
    $ed = Edit-Files $fx $batch
    Check (-not (Errmsg $ed)) "mixed batch to Review succeeds ($(Errmsg $ed))"
    if (-not (Errmsg $ed)) {
        $m = Entries $ed
        $n2 = Row $m 'n.bin'; $a3 = Row $m 'a.bin'; $q3 = Row $m 'q.bin'
        Check ($n2.category -eq 'Review' -and $n2.target -eq '' -and -not $n2.verified) 'normal file went to Review (target cleared)'
        Check ($a3.category -eq 'Generic' -and $a3.removed -and $a3.target -eq $targets['a.bin']) 'removed Explicit went to Generic, target kept'
        Check ($q3.category -eq $qcat -and $q3.removed -and $q3.target -eq $targets['q.bin']) 'removed non-Explicit kept its category'
    }
    # Live (not removed) Explicit files keep the old rules.
    $fx2 = New-Fixture @('live.bin') 2048
    $e = (Entries (Scan $fx2)) | Select-Object -First 1
    $e.category = 'Explicit'; $e.reason = 'Explicit'
    Check (-not (Errmsg (Edit-Files $fx2 @($e)))) 'live file -> Explicit ok'
    $e = (Library $fx2) | Select-Object -First 1; $e.category = 'Generic'; $e.reason = 'Manual'
    Check ((Errmsg (Edit-Files $fx2 @($e))) -match 'Review isolated items first') 'live Explicit -> Generic still refused'
    $e = (Library $fx2) | Select-Object -First 1; $e.category = 'Review'; $e.reason = 'Manual review'
    Check (-not (Errmsg (Edit-Files $fx2 @($e)))) 'live Explicit -> Review accepted'
    $e = (Library $fx2) | Select-Object -First 1
    Check ($e.category -eq 'Review' -and $e.target -eq '') 'live Review clears target'
}

$tests['19 CV-1 unreadable folder: blocked by name, nothing leaks, cleancheck succeeds'] = {
    $fx = New-Fixture @('open.bin','Private Diary\diary.bin','Private Diary\Secret Plans\plan.bin','Open Stuff\x.bin','Open Stuff\Plain Sub\y.bin') 4096
    New-Item -ItemType File (Join-Path $fx.src 'Private Diary\.burrowstandalone') | Out-Null
    $ents = PrepareAll $fx
    Check ($ents.Count -eq 5) "five entries (got $($ents.Count))"
    $deny1 = Join-Path $fx.src 'Private Diary\Secret Plans'; $deny2 = Join-Path $fx.src 'Open Stuff\Plain Sub'
    $who = "$env:USERDOMAIN\$env:USERNAME"
    try {
        foreach ($d in $deny1, $deny2) { & icacls $d /deny "${who}:(RD)" | Out-Null }
        $cc = CleanCheck $fx; $k = Last $cc 'cleancheck'
        Check ((-not (Errmsg $cc)) -and $null -ne $k) "cleancheck succeeds, no error ('$(Errmsg $cc)')"
        if ($k) {
            $rows = @($k.blocked | ForEach-Object { $_.name + ' => ' + $_.reason })
            Write-Host "    info ready=$($k.ready) blocked=$($k.blockedCount): $($rows -join ' | ')"
            Check ($k.ready -eq 3) "ready=3 (open.bin, diary.bin, x.bin) (got $($k.ready))"
            Check (@($k.blocked | Where-Object { $_.name -eq 'Protected folder' -and $_.reason -eq "Folder can't be read. Nothing can be deleted until it can." }).Count -eq 1) 'standalone-group folder reported as "Protected folder"'
            Check (@($k.blocked | Where-Object { $_.name -eq 'Plain Sub\' -and $_.reason -eq "Folder can't be read. Nothing can be deleted until it can." }).Count -eq 1) 'ordinary folder reported by its own name with a trailing backslash'
        }
        $vis = Visible $cc
        Check ($vis -notmatch 'Secret' -and $vis -notmatch 'diary' -and $vis -notmatch 'Private Diary' -and $vis -notmatch 'plan\.bin') 'no protected folder/file name in the output'
        Check ($vis -notmatch [regex]::Escape($env:TEMP.Replace('\','\\')) -and $vis -notmatch 'bbclean' -and $vis -notmatch ':\\\\') 'no full path in the output'
        # Clean preflight refuses and leaks nothing.
        $r = Clean $fx @(if ($k) { $k.files })
        Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
        Check ((Visible $r) -notmatch 'Secret|diary|Private Diary|bbclean') 'clean output leaks no name or path'
        Check ((Gone $ents).Count -eq 0) 'nothing deleted'
        # Main catch-all: any clean/cleancheck error with a backslash is replaced.
        $bad = Invoke-Engine @{ cmd = 'cleancheck'; root = $fx.root; sources = @((Join-Path $fx.base 'does\not\exist')) }
        $bm = Errmsg $bad
        Write-Host "    info cleancheck on a missing source: error='$bm'"
        Check ($null -eq $bm -or $bm -notmatch '\\') 'error text for a bad source contains no backslash/path'
    } finally {
        foreach ($d in $deny1, $deny2) { & icacls $d /remove:d "${who}" | Out-Null }
    }
    $k3 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k3.ready -eq 5 -and $k3.blockedCount -eq 0) "after restoring access: ready=5 blocked=0 (got $($k3.ready)/$($k3.blockedCount))"
}

$tests['19b CV-1 cleancheck skips other burrows folders passed in exclude'] = {
    $fx = New-Fixture @('a.bin','other\o.bin') 2048
    $other = Join-Path $fx.src 'other'
    $sc = Invoke-Engine @{ cmd = 'scan'; root = $fx.root; sources = @($fx.src); exclude = @($other) }
    Check (@(Entries $sc | Where-Object { $_.path -like '*\other\*' }).Count -eq 0) 'scan with exclude does not catalogue the other burrow folder'
    $files = @(Entries $sc | ForEach-Object { Copyable $_ })
    $c = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = $files; exclude = @($other) }
    Check (-not (Errmsg $c)) "copy ok ($(Errmsg $c))"
    $r = Invoke-Engine @{ cmd = 'cleancheck'; root = $fx.root; sources = @($fx.src); exclude = @($other) }
    $k = Last $r 'cleancheck'
    Check ($k -ne $null -and $k.ready -eq 1 -and $k.blockedCount -eq 0) "with exclude: ready=1 blocked=0 (got $($k.ready)/$($k.blockedCount) $(Errmsg $r))"
    $k2 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k2.blockedCount -eq 1 -and $k2.blocked[0].name -eq 'o.bin') "without exclude the other folder's file is an unscanned blocker (got $($k2.blockedCount))"
    $cl = Invoke-Engine @{ cmd = 'clean'; root = $fx.root; sources = @($fx.src); exclude = @($other); files = @($k.files) }
    Check ((Last $cl 'cleaned').deleted -eq 1 -and (Test-Path -LiteralPath (Join-Path $other 'o.bin'))) 'clean with exclude deletes a.bin only; the other burrow file survives'
}

$tests['20 CR-12 files with named data streams are kept; Zone.Identifier alone is fine'] = {
    $fx = New-Fixture @('a.bin','b.bin','c.bin') 4096
    Set-Content -LiteralPath (Join-Path $fx.src 'a.bin') -Stream notes -Value 'USER NOTES ONLY IN THIS STREAM'
    Set-Content -LiteralPath (Join-Path $fx.src 'b.bin') -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"
    $ents = Prepare $fx
    Check ($ents.Count -eq 3) 'three entries'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 2 -and $k.blockedCount -eq 1) "ready=2 blocked=1 (got $($k.ready)/$($k.blockedCount))"
    Check ($k.blocked[0].name -eq 'a.bin' -and $k.blocked[0].reason -eq 'Has extra data streams. Kept.') "a.bin blocked: $($k.blocked[0].name) / $($k.blocked[0].reason)"
    $r = Clean $fx $k.files
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused while a stream is present: $(Errmsg $r)"
    Check ((Gone $ents).Count -eq 0) 'nothing deleted'
    Remove-Item -LiteralPath (Join-Path $fx.src 'a.bin') -Stream notes
    $k2 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k2.ready -eq 3 -and $k2.blockedCount -eq 0) "after removing the stream ready=3 (got $($k2.ready)/$($k2.blockedCount))"
    $cl = Last (Clean $fx $k2.files) 'cleaned'
    Check ($cl.deleted -eq 3 -and $cl.stopped -eq '') "all three deleted incl. Zone.Identifier-only file (got $($cl.deleted) '$($cl.stopped)')"
}

$tests['20b CR-12 stream appearing between check and delete stops the run'] = {
    $fx = New-Fixture @('a_big.bin','b.bin','c.bin','d.bin') 4096 @{ 'a_big.bin' = 60MB }
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'; Check ($k.ready -eq 4) 'ready=4'
    $c = $ents | Where-Object { $_.path -like '*\c.bin' }
    $hook = { Set-Content -LiteralPath $c.path -Stream late -Value 'appeared after the check' }
    $r = Clean $fx $k.files -OnClean $hook
    $cl = Last $r 'cleaned'
    Check ($r.hooked -and $cl) "run reached the clean loop (error '$(Errmsg $r)')"
    if ($cl) {
        Check ($cl.deleted -eq 2 -and $cl.stopped -eq 'c.bin: Original has extra data streams.') "stopped at c.bin (deleted=$($cl.deleted), '$($cl.stopped)')"
        Check ((Test-Path -LiteralPath $c.path) -and (Test-Path -LiteralPath ($ents | Where-Object { $_.path -like '*\d.bin' }).path)) 'c.bin kept, d.bin not attempted'
        Check ((Get-Content -LiteralPath $c.path -Stream late) -eq 'appeared after the check') 'the stream data is still there'
        Check (-not (Library $fx | Where-Object { $_.path -eq $c.path }).removed) 'c.bin not marked removed (mark comes after the stream check)'
        Check (@([Sq]::Query($fx.db, 'SELECT result FROM desktop_cleanup') | Where-Object { $_[0] -like 'kept:*' }).Count -eq 1) 'one kept: row logged'
    }
}

$tests['21a CR-6 two entries sharing one copy are both cleaned (catalog edited by hand)'] = {
    # The engine sends exact duplicates to Review, and "keep both" gives each its own physical copy, so
    # two entries never share a copy by themselves. Only a hand-edited catalog can, so this test edits it.
    $fx = New-Fixture @('a.bin') 4096
    Copy-Item (Join-Path $fx.src 'a.bin') (Join-Path $fx.src 'dup.bin')
    $ents = Prepare $fx
    $d = Row $ents 'dup.bin'; Check ($d.category -eq 'Review') 'dup.bin is held for review as an exact duplicate'
    $d.category = 'Generic'; $d.reason = 'Manual'
    Check (-not (Errmsg (Edit-Files $fx @($d)))) 'dup.bin released from review'
    $s = Library $fx
    $c = CopyAll $fx $s; Check (-not (Errmsg $c)) "copy ok ($(Errmsg $c))"
    $lib = Library $fx; $a = Row $lib 'a.bin'; $d = Row $lib 'dup.bin'
    Check ($a.target -ne $d.target -and $a.verified -and $d.verified) 'each duplicate has its own copy'
    $from = '"target":"' + $d.target.Replace('\','\\') + '"'; $to = '"target":"' + $a.target.Replace('\','\\') + '"'
    [Sq]::Exec($fx.db, "UPDATE desktop_files SET payload=replace(payload,'$from','$to') WHERE path='$($d.path.Replace("'","''"))'")
    $lib = Library $fx
    Check ((Row $lib 'dup.bin').target -eq $a.target) 'catalog edit applied: both entries point at one copy'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ($k.ready -eq 2 -and $k.blockedCount -eq 0) "both ready (got $($k.ready)/$($k.blockedCount) $(@($k.blocked | % { $_.name + ': ' + $_.reason }) -join '; '))"
    $cl = Last (Clean $fx $k.files) 'cleaned'
    Check ($cl.deleted -eq 2 -and $cl.stopped -eq '') "both deleted (got $($cl.deleted) '$($cl.stopped)')"
    Check ((Gone $ents).Count -eq 2) 'both originals gone'
    Check ((Test-Path -LiteralPath (CopyPath $fx $a)) -and (Sha (CopyPath $fx $a)) -eq $a.hash) 'the shared copy is intact'
}

$tests['21b CR-6 a catalogued file that is some entrys backup copy is blocked (targets.Contains)'] = {
    # The engine never catalogues a file under .bitburrow, so the only way to point an entry's copy at a
    # source file is a hand-edited catalog whose target climbs out of .bitburrow\Backup with "..".
    $base = Join-Path $env:TEMP ("bbclean-" + [guid]::NewGuid().ToString('N')); $script:dirs += $base
    $root = Join-Path $base 'root'; $src = Join-Path $root 'mysrc'
    New-Item -ItemType Directory -Force $src | Out-Null
    $rng = New-Object Random 99
    foreach ($n in 'a.bin','b.bin') { $b = New-Object byte[] 3000; $rng.NextBytes($b); [IO.File]::WriteAllBytes((Join-Path $src $n), $b) }
    $fx = [pscustomobject]@{ base = $base; src = $src; root = $root; db = Join-Path $root '.bitburrow\catalog.sqlite' }
    $ents = Prepare $fx
    Check ($ents.Count -eq 2 -and (Row $ents 'a.bin').verified) 'two entries, backed up'
    $k0 = Last (CleanCheck $fx) 'cleancheck'; Check ($k0.ready -eq 2) "baseline ready=2 (got $($k0.ready))"
    $a = Row $ents 'a.bin'; $b = Row $ents 'b.bin'
    $evil = '.bitburrow\Backup\..\..\mysrc\b.bin'
    $from = '"target":"' + $a.target.Replace('\','\\') + '"'; $to = '"target":"' + $evil.Replace('\','\\') + '"'
    [Sq]::Exec($fx.db, "UPDATE desktop_files SET payload=replace(payload,'$from','$to') WHERE path='$($a.path.Replace("'","''"))'")
    $k = Last (CleanCheck $fx) 'cleancheck'
    $rows = @($k.blocked | ForEach-Object { $_.name + ': ' + $_.reason })
    Write-Host "    info ready=$($k.ready) blocked: $($rows -join ' | ')"
    Check (@($k.blocked | Where-Object { $_.name -eq 'b.bin' -and $_.reason -eq 'This file is itself a backup copy.' }).Count -eq 1) 'b.bin blocked: "This file is itself a backup copy."'
    Check (@($k.files | Where-Object { $_.path -eq $b.path }).Count -eq 0) 'b.bin is not offered for deletion'
    $r = Clean $fx @($k.files)
    Check ((Errmsg $r) -match 'Nothing was deleted') "clean refused: $(Errmsg $r)"
    Check ((Gone $ents).Count -eq 0) 'nothing deleted'
}

$tests['21c CR-6 multi-source scope: clean only touches the sources asked for'] = {
    $fx = New-Fixture @('one\a.bin','one\b.bin') 4096
    $s2 = Join-Path $fx.base 'two'; New-Item -ItemType Directory $s2 | Out-Null
    $rng = New-Object Random 5
    foreach ($n in 'c.bin','d.bin') { $b = New-Object byte[] 4096; $rng.NextBytes($b); [IO.File]::WriteAllBytes((Join-Path $s2 $n), $b) }
    $s1 = Join-Path $fx.src 'one'
    $src = @($s1, $s2)
    $sc = Invoke-Engine @{ cmd = 'scan'; root = $fx.root; sources = $src }
    Check (-not (Errmsg $sc)) "scan both sources ok ($(Errmsg $sc))"
    $files = @(Entries $sc | Where-Object { $_.category -notin 'Review','Explicit' } | ForEach-Object { Copyable $_ })
    Check ($files.Count -eq 4) "four files over two sources (got $($files.Count))"
    $c = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = $src; destination = ''; restricted = $false; files = $files }
    Check (-not (Errmsg $c)) "copy ok ($(Errmsg $c))"
    $k1 = Last (Invoke-Engine @{ cmd = 'cleancheck'; root = $fx.root; sources = @($s1) }) 'cleancheck'
    Check ($k1.ready -eq 2 -and $k1.blockedCount -eq 0) "scope one: ready=2 (got $($k1.ready)/$($k1.blockedCount))"
    Check (@($k1.files | Where-Object { $_.path -like "$s2*" }).Count -eq 0) 'no file of source two is offered'
    $r1 = Invoke-Engine @{ cmd = 'clean'; root = $fx.root; sources = @($s1); files = @($k1.files) }
    Check ((Last $r1 'cleaned').deleted -eq 2) 'two deleted from source one'
    Check ((Test-Path -LiteralPath (Join-Path $s2 'c.bin')) -and (Test-Path -LiteralPath (Join-Path $s2 'd.bin'))) 'source two untouched'
    $kBoth = Last (Invoke-Engine @{ cmd = 'cleancheck'; root = $fx.root; sources = $src }) 'cleancheck'
    Check ($kBoth.ready -eq 2) "both-scope check now sees only source two's 2 live files (got $($kBoth.ready))"
    $rWrong = Invoke-Engine @{ cmd = 'clean'; root = $fx.root; sources = @($s2); files = @($k1.files) }
    Check ((Errmsg $rWrong) -match 'Something changed') "list for scope one refused for scope two: $(Errmsg $rWrong)"
    Check ((Test-Path -LiteralPath (Join-Path $s2 'c.bin'))) 'still untouched'
    [IO.File]::WriteAllBytes((Join-Path $s2 'new.bin'), (New-Object byte[] 50))
    $kn = Last (Invoke-Engine @{ cmd = 'cleancheck'; root = $fx.root; sources = @($s1) }) 'cleancheck'
    Check ($kn.blockedCount -eq 0) "unscanned file in the other source does not block scope one (blocked=$($kn.blockedCount))"
    $kb = Last (Invoke-Engine @{ cmd = 'cleancheck'; root = $fx.root; sources = $src }) 'cleancheck'
    Check ($kb.blockedCount -eq 1 -and $kb.blocked[0].name -eq 'new.bin') 'but it blocks the run that covers source two'
    $r2 = Invoke-Engine @{ cmd = 'clean'; root = $fx.root; sources = $src; files = @($kb.files) }
    Check ((Errmsg $r2) -match 'Nothing was deleted' -and (Test-Path -LiteralPath (Join-Path $s2 'c.bin'))) 'clean refused, source two intact'
}

$tests['22 CR-11 write-ahead revert: delete fails after the catalog mark'] = {
    $fx = New-Fixture @('a_big.bin','b.bin','c.bin') 4096 @{ 'a_big.bin' = 60MB }
    $ents = Prepare $fx
    $k = Last (CleanCheck $fx) 'cleancheck'; Check ($k.ready -eq 3) 'ready=3'
    $first = $k.files[0].path
    Check ($first -like '*\a_big.bin') "first original is a_big.bin ($first)"
    # Read-only appears after the plan: the engine marks removed, then DeleteOpened is refused.
    $hook = { (Get-Item -LiteralPath $first).IsReadOnly = $true }
    try { $r = Clean $fx $k.files -OnClean $hook } finally { (Get-Item -LiteralPath $first).IsReadOnly = $false }
    $cl = Last $r 'cleaned'
    Check ($r.hooked -and $cl) "run reached the clean loop (error '$(Errmsg $r)')"
    if ($cl) {
        Write-Host "    info deleted=$($cl.deleted) stopped='$($cl.stopped)'"
        Check ($cl.deleted -eq 0 -and $cl.stopped -ne '') "nothing deleted, stopped with a reason ('$($cl.stopped)')"
        Check (Test-Path -LiteralPath $first) 'original file is still present'
        $m = Library $fx | Where-Object { $_.path -eq $first }
        Check ($m -and $m.removed -eq $false) 'catalog reverted: removed=False'
        Check ($m.verified -eq $true -and $m.target -ne '') 'copy link intact'
        $rows = @([Sq]::Query($fx.db, 'SELECT path,result FROM desktop_cleanup'))
        Check ($rows.Count -eq 1 -and $rows[0][0] -eq $first -and $rows[0][1] -like 'kept:*') "one kept: row in desktop_cleanup ($($rows | ForEach-Object { $_[1] }))"
        Check ((Gone $ents).Count -eq 0) 'no original deleted'
        Check (@(Library $fx | Where-Object { $_.removed }).Count -eq 0) 'no entry is marked removed'
    }
    $k2 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k2.ready -eq 3) "later check ready=3 (got $($k2.ready))"
}

$tests['23 CR-13 removed entries survive untrack of their folder and removal of their source'] = {
    # Probe 1: untrack the folder.
    $fx = New-Fixture @('sub\a.bin','b.bin') 4096
    $ents = Prepare $fx
    $oldA = Row $ents 'a.bin'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ((Last (Clean $fx $k.files) 'cleaned').deleted -eq 2) 'two deleted'
    $u = Invoke-Engine @{ cmd = 'untrack'; root = $fx.root; sources = @($fx.src); paths = @((Join-Path $fx.src 'sub')) }
    Check (-not (Errmsg $u)) "untrack ok ('$(Errmsg $u)')"
    $lib = Library $fx
    $a = Row $lib 'a.bin'
    Check ($a -and $a.removed -eq $true -and $a.target -eq $oldA.target -and $a.verified -eq $true) 'removed sub\a.bin still listed after untrack of sub, link intact'
    Check ((Row $lib 'b.bin').removed -eq $true) 'removed b.bin still listed'
    Check ((Test-Path -LiteralPath (CopyPath $fx $oldA)) -and (Sha (CopyPath $fx $oldA)) -eq $oldA.hash) 'copy intact'
    # Probe 2: remove the source (scan without it, with it in drop).
    $fy = New-Fixture @('a.bin','b.bin') 4096
    $other = Join-Path $fy.base 'other'; New-Item -ItemType Directory $other | Out-Null
    [IO.File]::WriteAllText((Join-Path $other 'keep.txt'), 'keep me')
    $ents2 = Prepare $fy
    $k2 = Last (CleanCheck $fy) 'cleancheck'
    Check ((Last (Clean $fy $k2.files) 'cleaned').deleted -eq 2) 'two deleted (second fixture)'
    $rm = Invoke-Engine @{ cmd = 'scan'; root = $fy.root; sources = @($other); drop = @($fy.src) }
    Check (-not (Errmsg $rm)) "source removal scan ok ('$(Errmsg $rm)')"
    $lib2 = Entries $rm
    $ra = Row $lib2 'a.bin'; $oa = Row $ents2 'a.bin'
    Check ($ra -and $ra.removed -eq $true -and $ra.target -eq $oa.target -and $ra.verified -eq $true) 'removed a.bin still listed after its source was removed'
    Check ((Row $lib2 'b.bin').removed -eq $true) 'removed b.bin still listed after source removal'
    Check ((Sha (CopyPath $fy $oa)) -eq $oa.hash) 'copy intact after source removal'
}

$tests['24 CR-14 restored original (same bytes, same path) drops the removed entry'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    $oldA = Row $ents 'a.bin'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ((Last (Clean $fx $k.files) 'cleaned').deleted -eq 2) 'two deleted'
    [IO.File]::WriteAllBytes($oldA.path, [IO.File]::ReadAllBytes((CopyPath $fx $oldA)))
    $s = Entries (Scan $fx)
    $as = @($s | Where-Object { (Split-Path -Leaf $_.path) -eq 'a.bin' })
    Check ($as.Count -eq 1 -and $as[0].removed -eq $false) 'exactly one a.bin, not removed'
    Check (@($s | Where-Object { $_.path -like '*deleted original*' }).Count -eq 0) 'no "deleted original" entry'
    Check ((Row $s 'b.bin').removed -eq $true) 'untouched removed b.bin stays'
    $s2 = Entries (Scan $fx)
    Check (@($s2 | Where-Object { $_.path -like '*deleted original*' }).Count -eq 0 -and $s2.Count -eq 2) 'stable after another scan'
    Check ((Sha (CopyPath $fx $oldA)) -eq $oldA.hash) 'copy intact'
}

$tests['25 CV-2 unreadable top folder of a standalone group is "Protected folder"'] = {
    $fx = New-Fixture @('open.bin','Private Diary\diary.bin','Private Diary\Secret Plans\plan.bin') 4096
    New-Item -ItemType File (Join-Path $fx.src 'Private Diary\.burrowstandalone') | Out-Null
    $ents = PrepareAll $fx
    Check ($ents.Count -eq 3) "three entries (got $($ents.Count))"
    $deny = Join-Path $fx.src 'Private Diary'
    $who = "$env:USERDOMAIN\$env:USERNAME"
    try {
        & icacls $deny /deny "${who}:(RD)" | Out-Null
        $cc = CleanCheck $fx; $k = Last $cc 'cleancheck'
        Check ((-not (Errmsg $cc)) -and $null -ne $k) "cleancheck succeeds ('$(Errmsg $cc)')"
        if ($k) {
            Write-Host "    info ready=$($k.ready) blocked=$($k.blockedCount): $(@($k.blocked | ForEach-Object { $_.name + ' => ' + $_.reason }) -join ' | ')"
            Check (@($k.blocked | Where-Object { $_.name -eq 'Protected folder' }).Count -eq 1) 'blocked row says "Protected folder"'
        }
        $vis = Visible $cc
        Check ($vis -notmatch 'Private Diary|Secret|diary|plan\.bin|bbclean') 'output has no "Private Diary" or other names/paths'
        $r = Clean $fx @(if ($k) { $k.files })
        Check ((Visible $r) -notmatch 'Private Diary|Secret|diary|bbclean') 'clean output leaks nothing'
        Check ((Gone $ents).Count -eq 0) 'nothing deleted'
    } finally { & icacls $deny /remove:d "${who}" | Out-Null }
    $k3 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k3.ready -eq 3 -and $k3.blockedCount -eq 0) "after restoring access: ready=3 blocked=0 (got $($k3.ready)/$($k3.blockedCount))"
}

$tests['26 CR-15 catch-all hides engine error text that contains a path'] = {
    # Reachable input: a catalog payload whose copy target holds a double quote. The payload JSON is no longer valid,
    # and the parser's message carries path text (a backslash). Main must replace it for clean and cleancheck.
    foreach ($cmd in 'cleancheck','clean') {
        $fx = New-Fixture @('a.bin') 2048
        $ents = Prepare $fx
        $from = '"target":"' + $ents[0].target.Replace('\','\\') + '"'
        $to = '"target":"' + ('.bitburrow\Backup\x"y').Replace('\','\\') + '"'
        [Sq]::Exec($fx.db, "UPDATE desktop_files SET payload=replace(payload,'$from','$to')")
        $r = if ($cmd -eq 'clean') { Clean $fx @() } else { CleanCheck $fx }
        $m = Errmsg $r
        Check ($m -eq "A file or folder couldn't be read. Scan again and check again.") "$cmd error is the generic text (got '$m')"
        Check ($m -notmatch '\\') "$cmd error has no backslash"
        Check ((Gone $ents).Count -eq 0) "$cmd deleted nothing"
    }
}

# ---- CR-16 numbered copy names
function Mutate([string]$path, [int]$seed) { $b = New-Object byte[] 4096; (New-Object Random $seed).NextBytes($b); [IO.File]::WriteAllBytes($path, $b) }
function CopyOne($fx, $e, [bool]$restricted = $false, [string]$placement = '') {
    $p = if ($placement) { $placement } else { $e.category }
    Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $restricted; files = @(@{ path = $e.path; hash = $e.hash; placement = $p }) }
}
function Tgt($e) { ($e.target -replace '^.*?Backup\\', '') }

$tests['27 CR-16 changed file at a copied path gets the next numbered name'] = {
    $fx = New-Fixture @('a.bin') 4096
    $e0 = Row (Prepare $fx) 'a.bin'
    $orig = [IO.File]::ReadAllBytes($e0.path)
    $oldCopy = CopyPath $fx $e0
    Check ((Tgt $e0) -eq 'Generic\a.bin') "first copy is Generic\a.bin (got $(Tgt $e0))"
    Mutate $e0.path 1
    $e1 = Row (Entries (Scan $fx)) 'a.bin'
    Check ($e1.hash -ne $e0.hash) 'rescan sees new bytes'
    $c = CopyOne $fx $e1; Check (-not (Errmsg $c)) "copy ok ('$(Errmsg $c)')"
    $e1 = Row (Library $fx) 'a.bin'
    Check ((Tgt $e1) -eq 'Generic\a (1).bin' -and $e1.verified -eq $true) "second target Generic\a (1).bin verified (got $(Tgt $e1)/$($e1.verified))"
    Check ((Sha $oldCopy) -eq $e0.hash) 'old copy intact with old bytes'
    Check ((Sha (CopyPath $fx $e1)) -eq $e1.hash) 'new copy has new bytes'
    Mutate $e1.path 2
    $e2 = Row (Entries (Scan $fx)) 'a.bin'
    $c = CopyOne $fx $e2; Check (-not (Errmsg $c)) "third copy ok ('$(Errmsg $c)')"
    $e2 = Row (Library $fx) 'a.bin'
    Check ((Tgt $e2) -eq 'Generic\a (2).bin' -and $e2.verified -eq $true) "third target Generic\a (2).bin (got $(Tgt $e2))"
    Check ((Sha $oldCopy) -eq $e0.hash -and (Sha (CopyPath $fx $e1)) -eq $e1.hash) 'earlier copies still intact'
    # Revert to the original bytes: re-linked to a.bin by scan recovery, or reused by copy; never a new file.
    [IO.File]::WriteAllBytes($e0.path, $orig)
    $e3 = Row (Entries (Scan $fx)) 'a.bin'
    if (-not ($e3.verified -eq $true)) { $c = CopyOne $fx $e3; Check (-not (Errmsg $c)) "reuse copy ok ('$(Errmsg $c)')"; $e3 = Row (Library $fx) 'a.bin' }
    Check ((Tgt $e3) -eq 'Generic\a.bin' -and $e3.verified -eq $true -and $e3.hash -eq $e0.hash) "reverted bytes link to Generic\a.bin (got $(Tgt $e3))"
    $n = @(Get-ChildItem -LiteralPath (Split-Path -Parent $oldCopy) -File).Count
    Check ($n -eq 3) "no new file for reverted bytes (3 copies, got $n)"
}

$tests['28 CR-16 same name in one batch or one at a time gets p and p (1)'] = {
    $fx = New-Fixture @('x\p.bin','y\p.bin') 4096
    $s = Entries (Scan $fx)
    $c = CopyAll $fx $s; Check (-not (Errmsg $c)) "batch copy ok ('$(Errmsg $c)')"
    $t = @(Library $fx | ForEach-Object { Tgt $_ } | Sort-Object)
    Check (($t -join '|') -eq 'Generic\p (1).bin|Generic\p.bin') "batch targets (got $($t -join '|'))"
    Check (@(Library $fx | Where-Object { $_.verified -ne $true }).Count -eq 0) 'both verified'
    $fy = New-Fixture @('x\p.bin','y\p.bin') 4096
    $s = Entries (Scan $fy)
    foreach ($e in $s) { $c = CopyOne $fy $e; Check (-not (Errmsg $c)) "single copy ok ('$(Errmsg $c)')" }
    $lib = Library $fy
    $t = @($lib | ForEach-Object { Tgt $_ } | Sort-Object)
    Check (($t -join '|') -eq 'Generic\p (1).bin|Generic\p.bin') "one-at-a-time targets (got $($t -join '|'))"
    foreach ($e in $lib) { Check ((Sha (CopyPath $fy $e)) -eq $e.hash) "copy of $($e.path) holds its own bytes" }
}

$tests['29 CR-16 a literal "a (1).bin" with other bytes is skipped'] = {
    $fx = New-Fixture @('a.bin') 4096
    $e0 = Row (Prepare $fx) 'a.bin'
    $dir = Split-Path -Parent (CopyPath $fx $e0)
    [IO.File]::WriteAllText((Join-Path $dir 'a (1).bin'), 'someone elses file')
    Mutate $e0.path 7
    $e1 = Row (Entries (Scan $fx)) 'a.bin'
    $c = CopyOne $fx $e1; Check (-not (Errmsg $c)) "copy ok ('$(Errmsg $c)')"
    $e1 = Row (Library $fx) 'a.bin'
    Check ((Tgt $e1) -eq 'Generic\a (2).bin' -and $e1.verified -eq $true) "goes to a (2).bin (got $(Tgt $e1))"
    Check ([IO.File]::ReadAllText((Join-Path $dir 'a (1).bin')) -eq 'someone elses file') 'literal a (1).bin untouched'
    Check ((Sha (Join-Path $dir 'a.bin')) -eq $e0.hash) 'a.bin untouched'
}

$tests['30 CR-16 standalone group moves whole to "Name (1)" when one file changed'] = {
    $fx = New-Fixture @('grp\x.bin','grp\y.bin','open.bin') 4096
    New-Item -ItemType File (Join-Path $fx.src 'grp\.burrowstandalone') | Out-Null
    $ents = PrepareAll $fx
    $g0 = @($ents | Where-Object { $_.group -ne '' })
    Check ($g0.Count -eq 2) 'two group members'
    $old = @{}; foreach ($g in $g0) { $old[$g.path] = @{ hash = $g.hash; copy = CopyPath $fx $g; target = $g.target } }
    Check (@($g0 | Where-Object { $_.target -notlike '*Standalone\grp\*' }).Count -eq 0) 'first backup under Standalone\grp\'
    Mutate (Join-Path $fx.src 'grp\x.bin') 9
    $s = Entries (Scan $fx)
    $g1 = @($s | Where-Object { $_.group -ne '' })
    $files = @($g1 | ForEach-Object { Copyable $_ })
    $c = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = $files }
    Check (-not (Errmsg $c)) "group copy ok ('$(Errmsg $c)')"
    $g2 = @(Library $fx | Where-Object { $_.group -ne '' })
    Check (@($g2 | Where-Object { $_.target -notlike '*Standalone\grp (1)\*' -or $_.verified -ne $true }).Count -eq 0) "all members under Standalone\grp (1)\ and verified ($(@($g2 | % { Tgt $_ }) -join ', '))"
    foreach ($k in $old.Keys) { Check ((Test-Path -LiteralPath $old[$k].copy) -and (Sha $old[$k].copy) -eq $old[$k].hash) "original group copy of $(Split-Path -Leaf $k) untouched" }
    foreach ($g in $g2) { Check ((Sha (CopyPath $fx $g)) -eq $g.hash) "new group copy of $(Split-Path -Leaf $g.path) correct" }
}

$tests['31 CR-16 camera case: clean, new file at the path, copy to a (1), clean again'] = {
    $fx = New-Fixture @('a.bin','b.bin') 4096
    $ents = Prepare $fx
    $oldA = Row $ents 'a.bin'
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ((Last (Clean $fx $k.files) 'cleaned').deleted -eq 2) 'two deleted'
    Mutate (Join-Path $fx.src 'a.bin') 11
    $s = Entries (Scan $fx)
    $new = @($s | Where-Object { (Split-Path -Leaf $_.path) -eq 'a.bin' -and -not $_.removed })[0]
    $c = CopyOne $fx $new; Check (-not (Errmsg $c)) "copy of new a.bin ok ('$(Errmsg $c)')"
    $lib = Library $fx
    $new = @($lib | Where-Object { (Split-Path -Leaf $_.path) -eq 'a.bin' -and -not $_.removed })[0]
    Check ((Tgt $new) -eq 'Generic\a (1).bin' -and $new.verified -eq $true) "new a.bin copied to a (1).bin (got $(Tgt $new))"
    $k2 = Last (CleanCheck $fx) 'cleancheck'
    Check ($k2.ready -eq 1 -and $k2.blockedCount -eq 0) "new a.bin is ready (ready=$($k2.ready) blocked=$($k2.blockedCount))"
    $r = Clean $fx $k2.files
    Check ((Last $r 'cleaned').deleted -eq 1 -and -not (Test-Path -LiteralPath $new.path)) "clean deleted the new original ($(Errmsg $r))"
    Check ((Sha (CopyPath $fx $oldA)) -eq $oldA.hash) 'old copy a.bin intact'
    Check ((Sha (CopyPath $fx $new)) -eq $new.hash) 'new copy a (1).bin intact'
    $lib = Library $fx
    $rem = @($lib | Where-Object { $_.removed })
    Check ($rem.Count -eq 3) "three removed entries (got $($rem.Count))"
    Check ($null -ne (Row $lib 'a.bin') -and (Row $lib 'a.bin').removed -eq $true) 'listing has a.bin (removed)'
    $ret = Row $lib 'a (deleted original).bin'
    Check ($ret -and $ret.removed -eq $true -and (Tgt $ret) -eq 'Generic\a.bin' -and $ret.hash -eq $oldA.hash) 'listing has the "(deleted original)" entry linked to the old copy'
}

$tests['32 CR-16 restricted Explicit copy collision goes to Explicit\name (1)'] = {
    $fx = New-Fixture @('e.bin') 4096
    $s = Entries (Scan $fx); $e = Row $s 'e.bin'; $e.category = 'Explicit'; $e.reason = 'Explicit'
    $ed = Edit-Files $fx @($e); Check (-not (Errmsg $ed)) "mark Explicit ok ($(Errmsg $ed))"
    $e = Row (Entries $ed) 'e.bin'
    $c = CopyOne $fx $e $true 'Explicit'; Check (-not (Errmsg $c)) "restricted copy ok ('$(Errmsg $c)')"
    $e = Row (Library $fx) 'e.bin'
    Check ((Tgt $e) -eq 'Explicit\e.bin') "first target Explicit\e.bin (got $(Tgt $e))"
    $oldCopy = CopyPath $fx $e; $oldHash = $e.hash
    Mutate $e.path 13
    $s = Entries (Scan $fx); $e2 = Row $s 'e.bin'
    $e2.category = 'Explicit'; $e2.reason = 'Explicit'
    $ed = Edit-Files $fx @($e2); Check (-not (Errmsg $ed)) "re-mark Explicit ok ($(Errmsg $ed))"
    $e2 = Row (Entries $ed) 'e.bin'
    $c = CopyOne $fx $e2 $true 'Explicit'; Check (-not (Errmsg $c)) "second restricted copy ok ('$(Errmsg $c)')"
    $e2 = Row (Library $fx) 'e.bin'
    Check ((Tgt $e2) -eq 'Explicit\e (1).bin' -and $e2.verified -eq $true) "second target Explicit\e (1).bin (got $(Tgt $e2))"
    Check ((Sha $oldCopy) -eq $oldHash) 'old Explicit copy intact'
}

$tests['33 CR-17 a file where a parent folder is needed moves the whole group to "Name (1)"'] = {
    $fx = New-Fixture @('grp\keep.bin','grp\sub') 4096
    New-Item -ItemType File (Join-Path $fx.src 'grp\.burrowstandalone') | Out-Null
    $ents = PrepareAll $fx
    $g0 = @($ents | Where-Object { $_.group -ne '' })
    Check ($g0.Count -eq 2) 'two group members'
    $oldSub = Row $g0 'sub'; $oldKeep = Row $g0 'keep.bin'
    Check ((Tgt $oldSub) -eq 'Standalone\grp\sub') "first backup has a FILE Standalone\grp\sub (got $(Tgt $oldSub))"
    # Replace the file "sub" with a folder "sub" holding x.bin (.bin, not .txt, so it is not held for Review).
    Remove-Item -LiteralPath (Join-Path $fx.src 'grp\sub') -Force
    New-Item -ItemType Directory (Join-Path $fx.src 'grp\sub') | Out-Null
    Mutate (Join-Path $fx.src 'grp\sub\x.bin') 21
    $g1 = @((Entries (Scan $fx)) | Where-Object { $_.group -ne '' -and -not $_.removed })
    Check ($g1.Count -eq 2) "group is keep.bin + sub\x.bin (got $($g1.Count))"
    $c = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = @($g1 | ForEach-Object { Copyable $_ }) }
    Check (-not (Errmsg $c)) "group copy ok ('$(Errmsg $c)')"
    $g2 = @(Library $fx | Where-Object { $_.group -ne '' -and -not $_.removed })
    Check ($g2.Count -eq 2 -and @($g2 | Where-Object { $_.target -notlike '*Standalone\grp (1)\*' -or $_.verified -ne $true }).Count -eq 0) "all members under Standalone\grp (1)\ verified ($(@($g2 | % { Tgt $_ }) -join ', '))"
    Check ($null -ne (Row $g2 'keep.bin') -and $null -ne (Row $g2 'x.bin')) 'keep.bin and sub\x.bin both moved'
    $oldSubPath = CopyPath $fx $oldSub
    Check ((Test-Path -LiteralPath $oldSubPath -PathType Leaf) -and (Sha $oldSubPath) -eq $oldSub.hash) 'old Standalone\grp\sub file untouched'
    Check ((Sha (CopyPath $fx $oldKeep)) -eq $oldKeep.hash) 'old Standalone\grp\keep.bin untouched'
    foreach ($g in $g2) { Check ((Sha (CopyPath $fx $g)) -eq $g.hash) "new copy of $(Split-Path -Leaf $g.path) correct" }
}

$tests['33b CR-17 non-group: a FILE at Backup\Generic\x blocks placement Generic\x\p.bin'] = {
    $fx = New-Fixture @('p.bin') 4096
    $s = Entries (Scan $fx); $e = Row $s 'p.bin'
    New-Item -ItemType Directory -Force (Join-Path $fx.root '.bitburrow\Backup\Generic') | Out-Null
    [IO.File]::WriteAllText((Join-Path $fx.root '.bitburrow\Backup\Generic\x'), 'a file where a folder is needed')
    $r = Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = @(@{ path = $e.path; hash = $e.hash; placement = 'Generic\x' }) } -TimeoutSec 30
    $m = Errmsg $r
    Write-Host "    info copy with a file in the way: error='$m' timedOut=$($r.timedOut)"
    $lib = Row (Library $fx) 'p.bin'
    Check ($r.timedOut -ne $true) 'engine does not hang'
    Check ((Get-Content -LiteralPath (Join-Path $fx.root '.bitburrow\Backup\Generic\x') -Raw) -eq 'a file where a folder is needed') 'the blocking file is untouched'
    if (-not $m) { Check ($lib.verified -eq $true -and (Tgt $lib) -ne 'Generic\x' -and (Sha (CopyPath $fx $lib)) -eq $lib.hash) "copy landed somewhere valid (got $(Tgt $lib))" }
    else { Check ($lib.verified -ne $true) 'refused copy leaves the entry unverified' }
}

$tests['34 CR-18 restored original takes over the decisions of its dropped removed entry'] = {
    $fx = New-Fixture @('a.bin') 4096
    $s = Entries (Scan $fx); $e = Row $s 'a.bin'
    $e.alias = 'renamed.bin'; $e.collections = @('Trip'); $e.tags = 'beach'
    $ed = Edit-Files $fx @($e); Check (-not (Errmsg $ed)) "edit ok ('$(Errmsg $ed)')"
    $ents = Entries $ed
    $c = CopyAll $fx $ents; Check (-not (Errmsg $c)) "copy ok ('$(Errmsg $c)')"
    $e0 = Row (Library $fx) 'renamed.bin'
    if (-not $e0) { $e0 = Row (Library $fx) 'a.bin' }
    Check ($e0.alias -eq 'renamed.bin' -and (Tgt $e0) -eq 'Generic\renamed.bin') "backed up under the alias (alias=$($e0.alias) target=$(Tgt $e0))"
    $k = Last (CleanCheck $fx) 'cleancheck'
    Check ((Last (Clean $fx $k.files) 'cleaned').deleted -eq 1) 'cleaned'
    [IO.File]::WriteAllBytes($e0.path, [IO.File]::ReadAllBytes((CopyPath $fx $e0)))
    $s2 = @(Entries (Scan $fx))
    $as = @($s2 | Where-Object { (Split-Path -Leaf $_.path) -eq 'a.bin' })
    Check ($s2.Count -eq 1 -and $as.Count -eq 1 -and $as[0].removed -eq $false) "single a.bin entry, not removed (entries=$($s2.Count))"
    $a = $as[0]
    Check ($a.alias -eq 'renamed.bin') "alias kept (got '$($a.alias)')"
    Check ((@($a.collections) -join ',') -eq 'Trip') "collections kept (got '$(@($a.collections) -join ',')')"
    Check ($a.tags -eq 'beach') "tags kept (got '$($a.tags)')"
    Check ((Tgt $a) -eq 'Generic\renamed.bin' -and $a.verified -eq $true) "target still the old copy (got $(Tgt $a))"
    Check ((Sha (CopyPath $fx $a)) -eq $a.hash) 'copy intact'
    $lib = @(Library $fx)
    Check ($lib.Count -eq 1 -and $lib[0].alias -eq 'renamed.bin' -and $lib[0].removed -eq $false) 'load shows the same'
}

function GroupFx() {
    $fx = New-Fixture @('A\Photos\one.bin','B\Photos\two.bin') 4096
    foreach ($g in 'A\Photos','B\Photos') { New-Item -ItemType File (Join-Path $fx.src "$g\.burrowstandalone") | Out-Null }
    $fx
}
function GroupFiles($ents, [string]$top) { @($ents | Where-Object { $_.group -ne '' -and $_.path -like "*\$top\Photos\*" }) }
function CopyGroup($fx, $members) { Invoke-Engine @{ cmd = 'copy'; root = $fx.root; sources = @($fx.src); destination = ''; restricted = $false; files = @($members | ForEach-Object { Copyable $_ }) } }
function BackupFileCount($fx) { @(Get-ChildItem -LiteralPath (Join-Path $fx.root '.bitburrow\Backup') -Recurse -File -ErrorAction SilentlyContinue).Count }

$tests['35 CR-19 two standalone groups with the same folder name stay in separate folders'] = {
    # Sequential: A then B.
    $fx = GroupFx
    $ents = Entries (Scan $fx)
    Check (@(GroupFiles $ents 'A').Count -eq 1 -and @(GroupFiles $ents 'B').Count -eq 1) 'one member per group'
    $c = CopyGroup $fx (GroupFiles $ents 'A'); Check (-not (Errmsg $c)) "copy A ok ('$(Errmsg $c)')"
    $c = CopyGroup $fx (GroupFiles $ents 'B'); Check (-not (Errmsg $c)) "copy B ok ('$(Errmsg $c)')"
    $lib = Library $fx
    $a = GroupFiles $lib 'A'; $b = GroupFiles $lib 'B'
    Check ((Tgt $a[0]) -eq 'Standalone\Photos\one.bin' -and $a[0].verified -eq $true) "A in Standalone\Photos (got $(Tgt $a[0]))"
    Check ((Tgt $b[0]) -eq 'Standalone\Photos (1)\two.bin' -and $b[0].verified -eq $true) "B in Standalone\Photos (1) (got $(Tgt $b[0]))"
    Check ((Sha (CopyPath $fx $a[0])) -eq $a[0].hash -and (Sha (CopyPath $fx $b[0])) -eq $b[0].hash) 'both copies hold their own bytes'
    # Single batch.
    $fy = GroupFx
    $ey = Entries (Scan $fy)
    $c = CopyGroup $fy @(@(GroupFiles $ey 'A') + @(GroupFiles $ey 'B')); Check (-not (Errmsg $c)) "batch copy ok ('$(Errmsg $c)')"
    $ly = Library $fy
    $a = GroupFiles $ly 'A'; $b = GroupFiles $ly 'B'
    $ta = Tgt $a[0]; $tb = Tgt $b[0]
    Check ($ta -like 'Standalone\Photos*' -and $tb -like 'Standalone\Photos*' -and ($ta -replace '\\[^\\]+$','') -ne ($tb -replace '\\[^\\]+$','')) "batch: different folders (A=$ta B=$tb)"
    Check ($ta -eq 'Standalone\Photos\one.bin' -and $tb -eq 'Standalone\Photos (1)\two.bin') "batch: A in Photos, B in Photos (1)"
}

$tests['36 CR-19 a changed group skips folders owned by another group; an unchanged one reuses its own'] = {
    $fx = GroupFx
    $ents = Entries (Scan $fx)
    $null = CopyGroup $fx (GroupFiles $ents 'A'); $null = CopyGroup $fx (GroupFiles $ents 'B')
    $lib = Library $fx
    $oldA = (GroupFiles $lib 'A')[0]; $oldB = (GroupFiles $lib 'B')[0]
    $n0 = BackupFileCount $fx
    # Unchanged A re-copy reuses Photos and writes nothing.
    $c = CopyGroup $fx (GroupFiles $lib 'A'); Check (-not (Errmsg $c)) "unchanged A re-copy ok ('$(Errmsg $c)')"
    $a = (GroupFiles (Library $fx) 'A')[0]
    Check ((Tgt $a) -eq 'Standalone\Photos\one.bin') "unchanged A still in Standalone\Photos (got $(Tgt $a))"
    Check ((BackupFileCount $fx) -eq $n0) 'no new files for unchanged A'
    # Unchanged B reuses Photos (1).
    $c = CopyGroup $fx (GroupFiles (Library $fx) 'B'); Check (-not (Errmsg $c)) "unchanged B re-copy ok ('$(Errmsg $c)')"
    Check ((Tgt (GroupFiles (Library $fx) 'B')[0]) -eq 'Standalone\Photos (1)\two.bin' -and (BackupFileCount $fx) -eq $n0) 'unchanged B reuses Photos (1), no new files'
    # Changed A: Photos has A's old bytes (conflict), Photos (1) belongs to B, so Photos (2).
    Mutate (Join-Path $fx.src 'A\Photos\one.bin') 31
    $s = Entries (Scan $fx)
    $c = CopyGroup $fx (GroupFiles $s 'A'); Check (-not (Errmsg $c)) "changed A copy ok ('$(Errmsg $c)')"
    $lib = Library $fx
    $a = (GroupFiles $lib 'A' | Where-Object { -not $_.removed })[0]; $b = (GroupFiles $lib 'B')[0]
    Check ((Tgt $a) -eq 'Standalone\Photos (2)\one.bin' -and $a.verified -eq $true) "changed A goes to Photos (2) (got $(Tgt $a))"
    Check ((Tgt $b) -eq 'Standalone\Photos (1)\two.bin' -and (Sha (CopyPath $fx $b)) -eq $b.hash) 'B untouched in Photos (1)'
    Check ((Sha (CopyPath $fx $oldA)) -eq $oldA.hash) 'old A copy in Photos intact with old bytes'
    Check ((Sha (CopyPath $fx $a)) -eq $a.hash) 'new A copy correct'
}

function SeqGroups([string]$nameA, [string]$nameB) {
    $fx = New-Fixture @("A\$nameA\one.bin", "B\$nameB\two.bin") 4096
    foreach ($g in "A\$nameA", "B\$nameB") { New-Item -ItemType File (Join-Path $fx.src "$g\.burrowstandalone") | Out-Null }
    $ents = Entries (Scan $fx)
    $ga = @($ents | Where-Object { $_.group -ne '' -and $_.path -like '*\A\*' }); $gb = @($ents | Where-Object { $_.group -ne '' -and $_.path -like '*\B\*' })
    $c = CopyGroup $fx $ga; if (Errmsg $c) { throw "copy A: $(Errmsg $c)" }
    $c = CopyGroup $fx $gb; if (Errmsg $c) { throw "copy B: $(Errmsg $c)" }
    $lib = @(Library $fx)
    [pscustomobject]@{ fx = $fx; a = @($lib | Where-Object { $_.path -like '*\A\*' })[0]; b = @($lib | Where-Object { $_.path -like '*\B\*' })[0] }
}

$tests['37 CR-20 same-named standalone groups stay separate for non-ASCII and case-different names'] = {
    $cam = [char]::ConvertFromUtf32(0x1F4F7)
    $r = SeqGroups "$cam Pics" "$cam Pics"
    Check ((Tgt $r.a) -eq "Standalone\$cam Pics\one.bin" -and $r.a.verified -eq $true) "emoji A in its own folder (got $(Tgt $r.a))"
    Check ((Tgt $r.b) -eq "Standalone\$cam Pics (1)\two.bin" -and $r.b.verified -eq $true) "emoji B in '$cam Pics (1)' (got $(Tgt $r.b))"
    Check ((Sha (CopyPath $r.fx $r.a)) -eq $r.a.hash -and (Sha (CopyPath $r.fx $r.b)) -eq $r.b.hash) 'emoji: each copy holds its own bytes'
    $O = [string][char]0xD6; $o = [string][char]0xF6
    $q = SeqGroups "${O}l" "${o}l"
    $ta = Tgt $q.a; $tb = Tgt $q.b
    Check ($ta -eq "Standalone\${O}l\one.bin") "Oel A in its own folder (got $ta)"
    Check ($tb -eq "Standalone\${o}l (1)\two.bin") "Oel B gets ' (1)' and does not land in A's folder (got $tb)"
    Check ((Sha (CopyPath $q.fx $q.a)) -eq $q.a.hash -and (Sha (CopyPath $q.fx $q.b)) -eq $q.b.hash) 'Oel: each copy holds its own bytes'
    $n = @(Get-ChildItem -LiteralPath (Join-Path $q.fx.root '.bitburrow\Backup\Standalone') -Directory).Count
    Check ($n -eq 2) "two folders on disk (got $n)"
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
