# End-to-end checks of Engine.cs commands (scan drop/exclude, probe, untrack, retire) in temp folders only.
# Run after: .\build.ps1 -EngineOnly      Usage: powershell -NoProfile -File tests\engine-e2e.ps1
$ErrorActionPreference='Stop'
$exe=(Resolve-Path (Join-Path $PSScriptRoot '..\target\BitBurrow.Engine.exe')).Path
$tmp=Join-Path ([IO.Path]::GetTempPath()) ("bb-e2e-"+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp|Out-Null
$script:fail=0; $script:count=0
function Run($obj){
  # The pipe to the engine takes Console.InputEncoding; a UTF-8 console would send a BOM ahead of the request.
  try { [Console]::InputEncoding = New-Object Text.UTF8Encoding $false } catch {}
  @(($obj|ConvertTo-Json -Compress)|& $exe 2>&1|ForEach-Object{"$_"}) }
function Check($ok,$name){ $script:count++; if($ok){"OK $name"}else{"FAIL $name";$script:fail++} }
function Fresh($name){ $p=Join-Path $tmp $name; New-Item -ItemType Directory $p|Out-Null; $p }
function Has($out,$kind){ @($out|Where-Object{$_ -match ('"kind":"'+$kind+'"')}).Count -gt 0 }
function Entries($out){ @($out|Where-Object{$_ -match '"kind":"entry"'}).Count }
function Scan($dest,$srcs,$drop=@(),$exclude=@()){ Run @{cmd='scan';root=$dest;sources=@($srcs);exclude=@($exclude);drop=@($drop)} }
function Load($dest){ Run @{cmd='load';root=$dest;sources=@();exclude=@();drop=@()} }
function Probe($dest,$srcs,$exclude=@()){ Run @{cmd='probe';root=$dest;sources=@($srcs);exclude=@($exclude);drop=@()} }
function Retire($dest){ Run @{cmd='retire';root=$dest} }
function Seed($d){ $x=Join-Path $d '.bitburrow\Backup\Documents'; New-Item -ItemType Directory $x -Force|Out-Null; Set-Content (Join-Path $x 'a.txt') 'a' }
# session.lock is a transient lock file (deleted on close), so it is not part of the comparison.
function Snapshot($dir){ (Get-ChildItem $dir -Recurse -Force|Where-Object{$_.Name -ne 'session.lock'}|Sort-Object FullName|ForEach-Object{$_.FullName+'|'+$_.Length}) -join "`n" }
try{
  # --- probe / retire without a burrow
  $d=Fresh 'd0'
  $out=Probe $d @()
  Check ((($out -join "`n") -match '"found":0')) 'probe without catalog replies found 0'
  Check (!(Test-Path (Join-Path $d '.bitburrow'))) 'probe without catalog does not create .bitburrow'
  Check ((Has (Retire $d) 'done')) 'retire with no .bitburrow replies done'

  # --- untrack: a source itself is refused (R-13: match only kind=error)
  $d=Fresh 'd1'; $s=Fresh 's1'; $sub=New-Item -ItemType Directory (Join-Path $s 'sub'); Set-Content (Join-Path $s 'a.txt') 'a'
  $null=Scan $d @($s)
  $out=Run @{cmd='untrack';root=$d;sources=@($s);exclude=@();paths=@($s)}
  Check ((Has $out 'error') -and !(Has $out 'done')) 'untrack of a source itself replies kind=error'
  Check (!(Test-Path (Join-Path $s '.burrowignore'))) 'untrack of a source writes no marker'

  # --- untrack inside a source writes marker and drops items
  Set-Content (Join-Path $sub 'b.txt') 'b'
  $null=Scan $d @($s)
  Check ((Entries (Load $d)) -eq 2) 'scan lists both files before untrack'
  $out=Run @{cmd='untrack';root=$d;sources=@($s);exclude=@();paths=@($sub.FullName)}
  Check (Test-Path (Join-Path $sub '.burrowignore')) 'untrack inside a source writes .burrowignore'
  Check ((Entries (Load $d)) -eq 1) 'untrack inside a source drops its items'

  # --- untrack outside every source: items drop, no marker
  $d=Fresh 'd2'; $a=Fresh 'a2'; $b=Fresh 'b2'; Set-Content (Join-Path $a 'a.txt') 'a'; Set-Content (Join-Path $b 'b.txt') 'b'
  $null=Scan $d @($a,$b)
  Check ((Entries (Load $d)) -eq 2) 'scan of two sources lists both'
  $out=Run @{cmd='untrack';root=$d;sources=@($a);exclude=@();paths=@($b)}
  Check ((Has $out 'done') -and !(Has $out 'error')) 'untrack outside every source succeeds'
  Check (!(Test-Path (Join-Path $b '.burrowignore'))) 'untrack outside every source writes no marker'
  Check ((Entries (Load $d)) -eq 1) 'untrack outside every source drops its items'

  # --- scan drop
  $d=Fresh 'd3'; $a=Fresh 'a3'; $b=Fresh 'b3'; Set-Content (Join-Path $a 'a.txt') 'a'; Set-Content (Join-Path $b 'b.txt') 'b'
  $null=Scan $d @($a,$b)
  $null=Scan $d @($a)
  Check ((Entries (Load $d)) -eq 2) 'scan without drop keeps items outside every source'
  $null=Scan $d @($a) @($b)
  Check ((Entries (Load $d)) -eq 1) 'scan with drop removes the dropped folder items'

  # --- Under: exclude <src>\Photos must not skip <src>\Photos2
  $d=Fresh 'd4'; $s=Fresh 's4'
  $p1=New-Item -ItemType Directory (Join-Path $s 'Photos'); $p2=New-Item -ItemType Directory (Join-Path $s 'Photos2')
  Set-Content (Join-Path $p1 'one.txt') '1'; Set-Content (Join-Path $p2 'two.txt') '2'; Set-Content (Join-Path $s 'top.txt') 't'
  $out=Scan $d @($s) @() @($p1.FullName)
  $text=$out -join "`n"
  Check (($text -match 'two\.txt') -and ($text -match 'top\.txt') -and ($text -notmatch 'one\.txt')) 'exclude of Photos skips Photos but not Photos2'
  # exclude equal to / containing the own source is ignored
  $d=Fresh 'd4b'; $out=Scan $d @($s) @() @($s,(Split-Path $s))
  Check ((Entries $out) -eq 3) 'exclude equal to or containing an own source is ignored'

  # --- probe counts new files; rejected files count as known
  $d=Fresh 'd5'; $s=Fresh 's5'; Set-Content (Join-Path $s 'ok.txt') 'ok'
  $locked=Join-Path $s 'locked.txt'; Set-Content $locked 'x'
  # A file changed or made in the last 30 s waits, so these are dated back.
  function Age($path){ $then=(Get-Date).ToUniversalTime().AddHours(-1); [IO.File]::SetLastWriteTimeUtc($path,$then); [IO.File]::SetCreationTimeUtc($path,$then) }
  Age $locked
  $fs=[IO.File]::Open($locked,'Open','ReadWrite','None')
  try{ $out=Scan $d @($s) } finally { $fs.Dispose() }
  Check ((($out -join "`n") -match '"errors":1')) 'scan reports the locked file as an error (errors:1)'
  Check ((($(Probe $d @($s)) -join "`n") -match '"found":0')) 'probe counts a rejected file as known (found 0)'
  Set-Content (Join-Path $s 'new.txt') 'n'
  Check ((($(Probe $d @($s)) -join "`n") -match '"found":0')) 'probe leaves a file that was just written for later'
  Age (Join-Path $s 'new.txt')
  Check ((($(Probe $d @($s)) -join "`n") -match '"found":1,"fresh":1,"changed":0,"gone":0,"print":"[0-9A-F]{64}"')) 'probe counts one new file'

  # --- retire a real burrow, no unknown file
  $d=Fresh 'd6'; $s=Fresh 's6'; Set-Content (Join-Path $s 'a.txt') 'a'
  $null=Scan $d @($s)
  $bb=Join-Path $d '.bitburrow'; Seed $d
  Check ((Test-Path "$bb\catalog.sqlite") -and (Test-Path "$bb\drive.id") -and (Test-Path "$bb\Backup")) 'scan creates catalog, drive.id and Backup'
  $outside=Join-Path $tmp 'outside-target.txt'; Set-Content $outside 'keep me'
  foreach($n in '.snapshots','.manifests','Index'){ New-Item -ItemType Directory "$bb\$n"|Out-Null; Set-Content "$bb\$n\f.txt" 'x' }
  $linked=$false
  try{ New-Item -ItemType SymbolicLink -Path "$bb\Index\link.txt" -Target $outside -ErrorAction Stop|Out-Null; $linked=$true }catch{ "SKIP symlink not permitted: $($_.Exception.Message)" }
  # A hard link in Index is removed without touching the other name; a junction in Index must not be followed.
  $hard=Join-Path $tmp 'hard-target.txt'; Set-Content $hard 'hard'
  New-Item -ItemType HardLink -Path "$bb\Index\hard.txt" -Target $hard|Out-Null
  $jt=Fresh 'index-junction-target'; Set-Content "$jt\j.txt" 'j'
  cmd /c mklink /J "$bb\Index\jlink" $jt | Out-Null
  New-Item -ItemType Directory "$bb\.versions\sub"|Out-Null; Set-Content "$bb\.versions\sub\old.txt" 'old'
  $out=Retire $d
  Check ((Has $out 'done') -and !(Has $out 'error')) 'retire of a real burrow succeeds'
  Check (!(Test-Path $bb)) 'retire leaves no .bitburrow when there is no unknown file'
  Check ((Get-ChildItem "$d\BitBurrow files" -Recurse -Filter a.txt -Force)) 'retire keeps the backed up file'
  Check (Test-Path "$d\BitBurrow files\Older versions\sub\old.txt") 'retire puts .versions in BitBurrow files\Older versions'
  Check (((Get-Content $hard) -eq 'hard') -and (Test-Path "$jt\j.txt")) 'retire removes Index links without touching their targets'
  Check ((Get-Content $outside) -eq 'keep me') 'retire never follows a link into its target'
  Check ((Get-Content (Join-Path $s 'a.txt')) -eq 'a') 'retire leaves the source untouched'

  # --- retire with an unknown file keeps only that file
  $d=Fresh 'd7'; $s=Fresh 's7'; Set-Content (Join-Path $s 'a.txt') 'a'
  $null=Scan $d @($s); $bb=Join-Path $d '.bitburrow'; Seed $d
  Set-Content "$bb\unknown.dat" 'u'
  $null=Retire $d
  $left=@(Get-ChildItem $bb -Force|ForEach-Object{$_.Name})
  Check (($left.Count -eq 1) -and ($left[0] -eq 'unknown.dat')) 'retire keeps only the unknown file in .bitburrow'
  Check (Test-Path "$d\BitBurrow files") 'retire still moves the backup when an unknown file exists'

  # --- retire refuses when the catalog is held open exclusively
  $d=Fresh 'd8'; $s=Fresh 's8'; Set-Content (Join-Path $s 'a.txt') 'a'
  $null=Scan $d @($s); $bb=Join-Path $d '.bitburrow'; Seed $d
  $before=Snapshot $d
  $fs=[IO.File]::Open("$bb\catalog.sqlite",'Open','ReadWrite','None')
  try{ $out=Retire $d } finally { $fs.Dispose() }
  $after=Snapshot $d
  Check ((Has $out 'error') -and !(Has $out 'done')) 'retire refuses when catalog.sqlite is open exclusively'
  Check (($before -replace '\|\d+','') -eq ($after -replace '\|\d+','') -and !(Test-Path "$d\BitBurrow files")) 'refused retire (locked catalog) changes nothing'

  # --- retire refuses when Backup is a junction
  $d=Fresh 'd9'; $s=Fresh 's9'; Set-Content (Join-Path $s 'a.txt') 'a'
  $null=Scan $d @($s); $bb=Join-Path $d '.bitburrow'; Seed $d
  $target=Fresh 'junction-target'; Set-Content "$target\t.txt" 't'
  Remove-Item "$bb\Backup" -Recurse -Force
  cmd /c mklink /J "$bb\Backup" $target | Out-Null
  $out=Retire $d
  Check ((Has $out 'error') -and !(Has $out 'done')) 'retire refuses when Backup is a junction'
  Check ((Test-Path "$bb\catalog.sqlite") -and (Test-Path "$target\t.txt") -and !(Test-Path "$d\BitBurrow files")) 'refused retire (junction) changes nothing'
  cmd /c rmdir "$bb\Backup" | Out-Null

  # --- R-11 rollback: Backup rename fails because a file inside is held open
  $d=Fresh 'd10'; $s=Fresh 's10'; Set-Content (Join-Path $s 'a.txt') 'a'
  $null=Scan $d @($s); $bb=Join-Path $d '.bitburrow'; Seed $d
  New-Item -ItemType Directory "$bb\.versions"|Out-Null; Set-Content "$bb\.versions\old.txt" 'old'
  $held=Get-ChildItem "$bb\Backup" -Recurse -File|Select-Object -First 1
  $fs=[IO.File]::Open($held.FullName,'Open','Read','None')
  try{ $out=Retire $d } finally { $fs.Dispose() }
  Check ((Has $out 'error') -and !(Has $out 'done')) 'retire errors when the Backup rename fails'
  Check (Test-Path "$bb\.versions\old.txt") 'failed retire puts .versions back in place'
  Check (!(Test-Path "$d\BitBurrow files") -and !(Test-Path "$bb\Backup\Older versions")) 'failed retire leaves no BitBurrow files folder or moved versions'
  Check ((Test-Path "$bb\catalog.sqlite") -and (Test-Path $held.FullName)) 'failed retire keeps the catalog and the held copy'
}finally{
  # Our own fresh folder only; remove junctions first so nothing outside is followed.
  Get-ChildItem $tmp -Recurse -Force -Attributes ReparsePoint -ErrorAction SilentlyContinue|ForEach-Object{ cmd /c rmdir "$($_.FullName)" 2>$null|Out-Null }
  if(Test-Path $tmp){Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue}
}
"checks: $script:count, failed: $script:fail"
if($script:fail){exit 1}
