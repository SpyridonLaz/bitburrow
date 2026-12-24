# Safety behaviour of Engine.cs: deleted and renamed originals, restore, per-file copy failures, unplugged drives.
# Temp folders only. Run after: .\build.ps1 -EngineOnly      Usage: powershell -NoProfile -File tests\safety-tests.ps1
# -Part n -Of m runs one of m parts; the parts can run side by side and together run every block once.
param([int]$Part=1,[int]$Of=1)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path (Join-Path $PSScriptRoot '..\target\BitBurrow.Engine.exe')).Path
$tmp=Join-Path ([IO.Path]::GetTempPath()) ("bb-safety-"+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp|Out-Null
$utf8=New-Object Text.UTF8Encoding $false
$script:fail=0; $script:count=0; $script:n=0
function Check($ok,$name){ $script:count++; if($ok){"OK $name"}else{"FAIL $name";$script:fail++} }

# --- engine
function Start-Engine($req){
  $psi=New-Object Diagnostics.ProcessStartInfo $exe
  $psi.UseShellExecute=$false; $psi.CreateNoWindow=$true; $psi.RedirectStandardInput=$true; $psi.RedirectStandardOutput=$true
  $psi.StandardOutputEncoding=$utf8
  # Process.Start wraps stdin in Console.InputEncoding; a UTF-8 console would send a BOM ahead of the request.
  try{[Console]::InputEncoding=$utf8}catch{}
  $p=[Diagnostics.Process]::Start($psi)
  $in=New-Object IO.StreamWriter($p.StandardInput.BaseStream,$utf8); $in.AutoFlush=$true
  $in.WriteLine((ConvertTo-Json -InputObject $req -Depth 8 -Compress))
  @{p=$p;in=$in}
}
function Run($req){
  $e=Start-Engine $req
  $read=$e.p.StandardOutput.ReadToEndAsync()
  if(-not $read.Wait(60000)){ $e.p.Kill(); throw "engine timeout ($($req.cmd))" }
  $e.in.Close(); $e.p.WaitForExit()
  @($read.Result -split "`r?`n"|Where-Object{$_.Trim()}|ForEach-Object{$_|ConvertFrom-Json})
}
function Msg($r,$kind){ @($r|Where-Object{$_.kind -eq $kind})|Select-Object -Last 1 }
function Err($r){ $m=Msg $r 'error'; if($m){$m.message}else{''} }
function Entries($r){ @($r|Where-Object{$_.kind -eq 'entry'}|ForEach-Object{$_.data}) }
function At($entries,$path){ @($entries|Where-Object{$_.path -eq $path})|Select-Object -First 1 }

# --- fixtures
function New-Fx([string[]]$files){
  $script:n++; $base=Join-Path $tmp "t$($script:n)"; $src=Join-Path $base 'source'; $root=Join-Path $base 'root'
  New-Item -ItemType Directory $src,$root -Force|Out-Null
  foreach($f in $files){ Put (Join-Path $src $f) "content of $f in test $($script:n)" }
  @{base=$base;src=$src;root=$root;sources=@($src)}
}
function Put($path,$text){ New-Item -ItemType Directory (Split-Path $path) -Force|Out-Null; [IO.File]::WriteAllText($path,$text,$utf8) }
function Text($path){ [IO.File]::ReadAllText($path) }
function Sha($path){ (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Req($fx,$cmd,$extra=@{}){ $r=@{cmd=$cmd;root=$fx.root;sources=@($fx.sources);exclude=@();drop=@()}; foreach($k in $extra.Keys){$r[$k]=$extra[$k]}; $r }
function Scan($fx,$extra=@{}){ Run (Req $fx 'scan' $extra) }
function Load($fx){ Entries (Run (Req $fx 'load')) }
function Items($entries){ @($entries|ForEach-Object{@{path=$_.path;hash=$_.hash;placement=$_.category}}) }
function Copy-Files($fx,$entries,$restricted=$false,$destination=''){ Run (Req $fx 'copy' @{files=@(Items $entries);destination=$destination;restricted=$restricted}) }
function Restore($fx,$entries,$destination='',$restricted=$false){
  Run (Req $fx 'restore' @{files=@($entries|ForEach-Object{@{path=$_.path;hash=$_.hash}});destination=$destination;restricted=$restricted}) }
# Scan, back up every ready file, return the library.
function Prepare($fx){
  $e=Entries (Scan $fx)
  $r=Copy-Files $fx @($e|Where-Object{$_.category -ne 'Review'})
  if(Err $r){throw "prepare: $(Err $r)"}
  Load $fx
}
# The app's "Back up" sends files that are not yet verified, have a display name, or are in a standalone folder.
function BackUp($fx,$entries){ Copy-Files $fx @($entries|Where-Object{!$_.removed -and (!$_.verified -or $_.alias -or $_.group)}) }
function CopyOf($fx,$e){ Join-Path $fx.root $e.target }
function Backups($fx){ $d=Join-Path $fx.root '.bitburrow\Backup'; if(Test-Path $d){@(Get-ChildItem $d -Recurse -File -Force)}else{@()} }
function Lock($path){ [IO.File]::Open($path,'Open','ReadWrite','None') }
function Edit($fx,$entry){ Run (Req $fx 'edit' @{files=@($entry);folders=@()}) }

# Each block names its measured seconds and goes to the part with the least time so far, in file order.
if($Of -lt 1 -or $Part -lt 1 -or $Part -gt $Of){throw 'Part must be between 1 and Of.'}
$script:load=@(0)*$Of
function Mine($seconds){ $p=0; for($i=1;$i -lt $Of;$i++){if($script:load[$i] -lt $script:load[$p]){$p=$i}}; $script:load[$p]+=$seconds; $p -eq $Part-1 }
# --- helpers shared by the blocks
function Group-Case($how){
  $fx=New-Fx 'pack-s\a.txt','pack-s\b.txt','pack-s\c.txt','free.txt'
  Put (Join-Path $fx.src 'pack-s\.burrowstandalone') ''
  $e=Entries (Scan $fx); $c=Join-Path $fx.src 'pack-s\c.txt'; $h=$null
  if($how -eq 'deleted'){Remove-Item $c}elseif($how -eq 'changed'){Put $c 'changed after the scan'}else{$h=Lock $c}
  try{ $r=Copy-Files $fx $e }finally{if($h){$h.Dispose()}}
  $m=Msg $r 'copied'
  Check ($m.failedCount -eq 3 -and @($m.failed).Count -eq 1) "standalone, member ${how}: one failure line counting 3 files (failed=$($m.failedCount), lines=$(@($m.failed).Count))"
  Check ($m.copied -eq 1) "standalone, member ${how}: only the free file is copied (copied=$($m.copied))"
  $left=@(Backups $fx|Where-Object{$_.FullName -like '*pack-s*'}).Count
  Check ($left -eq 0 -and @(Entries $r|Where-Object{$_.group -and $_.verified}).Count -eq 0) "standalone, member ${how}: the folder is not copied partially (files left=$left)"
}
function Decide($fx,$p){
  $o=At (Entries (Scan $fx)) $p
  $o.alias='nice.txt';$o.tags='beach';$o.collections=@('Trip');$o.category='Images';$o.reason='Manual'; $null=Edit $fx $o
  $null=BackUp $fx (Load $fx); At (Load $fx) $p
}
function Same-Decisions($x,$o){ $x.category -eq $o.category -and $x.alias -eq $o.alias -and $x.tags -eq $o.tags -and @($x.collections) -contains 'Trip' }
function Held($x,$o){ $x -and !$x.removed -and $x.verified -and $x.target -eq $o.target -and $x.hash -eq $o.hash }
function Deny($path,$rights,$inherit){
  $acl=Get-Acl -LiteralPath $path
  $rule=New-Object Security.AccessControl.FileSystemAccessRule([Security.Principal.WindowsIdentity]::GetCurrent().User,$rights,$inherit,'None','Deny')
  $acl.AddAccessRule($rule); Set-Acl -LiteralPath $path $acl; $rule
}
function Allow($path,$rule){ $acl=Get-Acl -LiteralPath $path; $null=$acl.RemoveAccessRule($rule); Set-Acl -LiteralPath $path $acl }
function Recase($from,$to){
  if(Test-Path -LiteralPath $from -PathType Container){[IO.Directory]::Move($from,"$from.tmp");[IO.Directory]::Move("$from.tmp",$to)}
  else{[IO.File]::Move($from,$to)}
}
function Spelled($entries,$path,$o){ $x=@($entries|Where-Object{$_.path -ceq $path}); $x.Count -eq 1 -and (Held $x[0] $o) }
function In-Catalog($fx,[scriptblock]$body){
  $asm=[Reflection.Assembly]::LoadFrom($exe); $flags=[Reflection.BindingFlags]'Instance,Static,Public,NonPublic'
  $catalog=[Activator]::CreateInstance($asm.GetType('Catalog'),$flags,$null,[object[]]@([string]($fx.root+'\')),$null)
  try{
    $query=$catalog.GetType().GetMethod('Query',$flags)
    function Sql($sql,[string[]]$values=@()){ ,$query.Invoke($catalog,[object[]]@([string]$sql,$values)) }
    & $body
  }finally{ $catalog.Dispose() }
}
function Unique($entries){ @($entries|ForEach-Object{$_.path.ToUpperInvariant()}|Sort-Object -Unique).Count -eq @($entries).Count }
$ae=[string][char]0x00E4; $AE2=[string][char]0x00C4; $phi=[string][char]0x03C6; $Phi2=[string][char]0x03A6
function Version($fx,$p,$text,$restricted=$false){
  Put $p $text
  # A mark made by hand holds for those bytes only, so new bytes are marked again.
  if($restricted){ $x=At (Entries (Scan $fx)) $p; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x }
  $null=Copy-Files $fx @((Entries (Scan $fx))|Where-Object{!$_.removed -and !$_.verified}) $restricted; At (Load $fx) $p }
function Hold($copy,$how){
  if($how -eq 'locked'){Lock $copy}
  elseif($how -eq 'open for writing'){[IO.File]::Open($copy,'Open','ReadWrite','ReadWrite')}
  else{Deny $copy 'ReadData' 'None'}
}
function Release($copy,$held){ if($held -is [IO.FileStream]){$held.Dispose()}elseif($held){Allow $copy $held} }
$me="*$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)"
function Away($fx,$category,$how,[scriptblock]$body){
  $d=Join-Path $fx.root ".bitburrow\Backup\$category"
  try{
    if($how -eq 'denied'){$null=icacls $d /deny "${me}:(OI)(CI)(RX)"}else{Move-Item -LiteralPath $d "$d.away"}
    & $body
  }finally{
    if($how -eq 'denied'){$null=icacls $d /remove:d $me}elseif(Test-Path -LiteralPath "$d.away"){Move-Item -LiteralPath "$d.away" $d}
  }
}
function Lose-One($fx){ $p=Join-Path $fx.src 'one\a.txt'; $o=At (Load $fx) $p; Remove-Item $p,(CopyOf $fx $o); $null=Scan $fx; $o }
function Change($fx,$p,$kind){
  if($kind -eq 'held'){ $x=At (Load $fx) $p; $x.category='Review';$x.reason='Manual'; $null=Edit $fx $x }else{ Put $p 'edited, never backed up' }
  $null=Scan $fx
}
function One-Stays($fx,$p,$o,$s,$w){
  $x=At $s $p; $at=CopyOf $fx $o; $now=Sha $at
  $m=Msg (Restore $fx @($x)) 'restored'
  Check ($x.removed -and $x.target -eq $o.target -and $x.hash -eq $o.hash -and $m.restored -eq 0 -and $m.failedCount -eq 1 -and (ConvertTo-Json -InputObject $m.failed -Depth 4) -match 'damaged or was replaced' -and !(Test-Path $p) -and (Sha $at) -eq $now) "${w}: the entry of the missing copy stays listed, its restore fails and writes nothing"
}
function Approve-Two($fx,$p){
  $null=Scan $fx; $x=At (Load $fx) $p; $held="$($x.category)/$($x.reason)"; $x.category='Documents';$x.reason='Manual'; $null=Edit $fx $x
  $null=BackUp $fx (Load $fx); $y=At (Load $fx) $p; @{held=$held;entry=$y}
}
function Holds($x,$o){ $x -and $x.removed -and $x.verified -and $x.target -eq $o.target -and $x.hash -eq $o.hash }
# Runs a scan and kills or cancels it $ms after its first file; true when it did not finish.
# $script:span is the time from that first file to the end.
function Stop-Scan($fx,$how,$ms){
  $w=Start-Engine (Req $fx 'scan'); $done=$false; $sent=$false; $clock=New-Object Diagnostics.Stopwatch
  try{
    while($null -ne ($line=$w.p.StandardOutput.ReadLine())){
      if($line -match '"kind":"done"'){$done=$true}
      if(!$sent -and $line -match '"kind":"progress","index":[0-9]+,"total":[1-9]'){
        $sent=$true; $clock.Start(); Start-Sleep -Milliseconds $ms
        if($how -eq 'cancelled'){ $w.in.WriteLine('cancel') }elseif($how -eq 'killed' -and !$w.p.HasExited){ $w.p.Kill(); return $true }
      }
    }
  }finally{ if(!$w.p.HasExited){$w.p.Kill()}; $w.p.WaitForExit(); $w.in.Close() }
  $script:span=$clock.ElapsedMilliseconds
  !$done
}
function Trip-Fx($count){
  $fx=New-Fx @(1..$count|ForEach-Object{"Trip\f$_.bin"})
  foreach($i in 1..$count){ $b=New-Object byte[] (2MB); $b[0]=$i; [IO.File]::WriteAllBytes((Join-Path $fx.src "Trip\f$i.bin"),$b) }
  $null=Prepare $fx
  $h=At (Load $fx) (Join-Path $fx.src 'Trip\f1.bin'); $h.category='Review';$h.reason='Manual'; $null=Edit $fx $h; $null=Scan $fx
  $fx.targets=@{}; foreach($x in (Load $fx)){ $fx.targets[(Split-Path $x.path -Leaf)]=$x.target }
  $fx.held=At (Load $fx) (Join-Path $fx.src 'Trip\f1.bin')
  $fx
}
function All-Back($fx,$s){
  @($s).Count -eq $fx.targets.Count -and @($s|Where-Object{
    $n=Split-Path $_.path -Leaf
    $_.removed -or (Split-Path (Split-Path $_.path) -Leaf) -ne 'Trip' -or ($n -ne 'f1.bin' -and (!$_.verified -or $_.target -ne $fx.targets[$n]))
  }).Count -eq 0
}
function All-Listed($fx,$s){
  @($s).Count -eq $fx.targets.Count -and @($s|Where-Object{
    $n=Split-Path $_.path -Leaf
    !$_.removed -or !$_.verified -or !$_.target -or !(Test-Path -LiteralPath (CopyOf $fx $_)) -or ($n -ne 'f1.bin' -and $_.target -ne $fx.targets[$n])
  }).Count -eq 0
}

try{
  if(Mine 4){
  '# deleted originals'
  $fx=New-Fx 'keep.txt','gone.txt','sub\deep.txt'
  $e=Prepare $fx
  $gone=Join-Path $fx.src 'gone.txt'; $deep=Join-Path $fx.src 'sub\deep.txt'
  $before=At $e $gone
  Put (Join-Path $fx.src 'never.txt') 'never backed up'; $null=Scan $fx
  Remove-Item $gone,(Join-Path $fx.src 'never.txt'); Remove-Item (Join-Path $fx.src 'sub') -Recurse
  $s=Entries (Scan $fx); $g=At $s $gone
  Check ($g -and $g.removed -and $g.verified -and $g.target -eq $before.target) 'deleted original stays listed as removed with its copy link'
  Check ((At $s $deep).removed) 'original in a deleted subfolder stays listed as removed'
  Check ($null -eq (At $s (Join-Path $fx.src 'never.txt'))) 'never backed up file that was deleted leaves the list'
  $s=Entries (Scan $fx)
  Check ((At $s $gone).removed -and (At $s $gone).target -eq $before.target) 'removed entry survives a second scan'
  $s=Entries (Scan $fx @{drop=@((Join-Path $fx.src 'sub'))})
  Check ($null -ne (At $s $deep)) 'drop keeps an already removed entry (its original can never come back)'

  $fx=New-Fx 'copylost.txt','sub\dropped.txt','ig\ignored.txt','locked.txt'
  $e=Prepare $fx
  $lost=Join-Path $fx.src 'copylost.txt'; $dropped=Join-Path $fx.src 'sub\dropped.txt'; $ign=Join-Path $fx.src 'ig\ignored.txt'; $lk=Join-Path $fx.src 'locked.txt'
  $lostCopy=CopyOf $fx (At $e $lost); $lostText=Text $lost; Move-Item $lostCopy "$($fx.base)\kept-aside"; Remove-Item $lost,$dropped
  Put (Join-Path $fx.src 'ig\.burrowignore') ''
  $h=Lock $lk; try{ $s=Entries (Scan $fx @{drop=@((Join-Path $fx.src 'sub'))}) }finally{$h.Dispose()}
  $x=At $s $lost
  Check ($x.removed -and $x.target -eq (At $e $lost).target) 'deleted original whose copy is also gone stays listed with its target'
  $m=Msg (Restore $fx @($x)) 'restored'
  Check ($m.restored -eq 0 -and $m.failedCount -eq 1 -and (ConvertTo-Json -InputObject $m.failed -Depth 4) -match 'backup copy is missing' -and !(Test-Path $lost)) 'putting it back reports the missing copy and writes nothing'
  Move-Item "$($fx.base)\kept-aside" $lostCopy; $m=Msg (Restore $fx @($x)) 'restored'
  Check ($m.restored -eq 1 -and (Text $lost) -ceq $lostText) 'it can be put back once the copy is there again'
  Remove-Item $lost
  Check ($null -eq (At $s $dropped)) 'deleted original under a drop folder is not listed'
  Check ($null -eq (At $s $ign)) 'ignored file that still exists is not listed as removed'
  $was=At $e $lk; $m=At $s $lk
  Check ($m -and !$m.removed -and $m.verified -and $m.target -eq $was.target) 'locked file stays listed, verified, with its copy link'
  Remove-Item $lk; $m=At (Entries (Scan $fx)) $lk
  Check ($m -and $m.removed -and $m.target -eq $was.target) 'locked file deleted later is listed as Backup only'
  }

  if(Mine 6){
  '# rename and move'
  $fx=New-Fx 'old.txt'
  $e=Prepare $fx; $old=Join-Path $fx.src 'old.txt'; $o=At $e $old
  $o.alias='nice.txt';$o.tags='beach';$o.collections=@('Trip');$o.category='Images';$o.reason='Manual'
  $null=Edit $fx $o
  $o=At (Load $fx) $old; $copies=@(Backups $fx).Count
  $new=Join-Path $fx.src 'folder\new.txt'; New-Item -ItemType Directory (Split-Path $new)|Out-Null; Move-Item $old $new
  $s=Entries (Scan $fx); $m=At $s $new
  Check ($m -and $m.verified -and $m.target -eq $o.target -and !$m.removed) 'moved file takes over the verified copy'
  Check ($m.category -eq 'Images' -and $m.alias -eq $o.alias -and $m.tags -eq 'beach' -and @($m.collections) -contains 'Trip') 'moved file takes over category, alias, tags and collections'
  Check (@($s).Count -eq 1) 'a move leaves no phantom removed entry'
  $s=Entries (Scan $fx); $m=At $s $new
  Check (@($s).Count -eq 1 -and $m.verified -and $m.category -eq 'Images' -and $m.target -eq $o.target) 'moved file is still Verified on the next scan'
  Check (@(Backups $fx).Count -eq $copies) 'a move creates no second physical copy'

  $fx=New-Fx 'plain.txt'; $null=Prepare $fx; $new=Join-Path $fx.src 'renamed.txt'
  Move-Item (Join-Path $fx.src 'plain.txt') $new
  $s=Entries (Scan $fx)
  Check (@($s).Count -eq 1 -and (At $s $new).verified) 'renaming an unedited backed-up file leaves one Verified entry'

  $uni=[string][char]0x03C6+[char]0x03C9+' '+[char]0x00E9+[char]0x00FC+' '+[char]0x2014
  $fx=New-Fx "$uni\$uni.txt"
  $e=Prepare $fx; $p=Join-Path $fx.src "$uni\$uni.txt"
  Check ((At $e $p).verified) 'non-ASCII file is backed up'
  $p2=Join-Path $fx.src "$uni\renamed $uni.txt"; Move-Item -LiteralPath $p $p2
  $s=Entries (Scan $fx)
  Check (@($s).Count -eq 1 -and (At $s $p2).verified) 'non-ASCII rename takes over the copy'
  Remove-Item -LiteralPath (Join-Path $fx.src $uni) -Recurse
  $s=Entries (Scan $fx); $r=Restore $fx $s
  Check ((Msg $r 'restored').restored -eq 1 -and (Test-Path -LiteralPath $p2)) 'non-ASCII file and folder are restored under the same names'

  $fx=New-Fx 'secret.txt','pack\a.txt'
  Put (Join-Path $fx.src 'pack\.burrowstandalone') ''
  $e=Entries (Scan $fx); $sec=Join-Path $fx.src 'secret.txt'
  $x=At $e $sec; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
  $e=Load $fx
  $null=Copy-Files $fx @(At $e $sec) $true
  $null=Copy-Files $fx @($e|Where-Object{$_.group})
  Move-Item $sec (Join-Path $fx.src 'secret2.txt'); Move-Item (Join-Path $fx.src 'pack\a.txt') (Join-Path $fx.src 'pack\b.txt')
  $s=Entries (Scan $fx)
  $sec2=Join-Path $fx.src 'secret2.txt'; $m=At $s $sec2
  Check ($null -eq (At $s $sec) -and $m.category -eq 'Explicit' -and $m.verified -and !$m.removed -and $m.target -like '.bitburrow\Backup\Explicit\*') 'renamed Explicit file is handed over to the new path'
  $s2=Entries (Scan $fx); $m=At $s2 $sec2
  Check ($null -eq (At $s2 $sec) -and $m.category -eq 'Explicit' -and $m.verified -and !$m.removed) 'handed-over Explicit file is still Verified on the next scan'
  Check ((At $s (Join-Path $fx.src 'pack\a.txt')).removed -and !(At $s (Join-Path $fx.src 'pack\b.txt')).verified) 'standalone rename is not handed over'
  }

  if(Mine 11){
  '# restore'
  $fx=New-Fx 'a.txt','sub\inner\b.txt'
  $date=[datetime]::SpecifyKind([datetime]'2001-02-03T04:05:06','Utc')
  $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'sub\inner\b.txt'
  [IO.File]::SetLastWriteTimeUtc($a,$date); [IO.File]::SetLastWriteTimeUtc($b,$date)
  $e=Prepare $fx; $textA=Text $a; $textB=Text $b
  Check ([IO.File]::GetLastWriteTimeUtc((CopyOf $fx (At $e $a))) -eq $date) 'new backup copy keeps the original modified date'
  Remove-Item $a; Remove-Item (Join-Path $fx.src 'sub') -Recurse
  $s=Entries (Scan $fx)
  [IO.File]::SetLastWriteTimeUtc((CopyOf $fx (At $s $a)),[datetime]::UtcNow)
  $snap=(Backups $fx|Sort-Object FullName|ForEach-Object{$_.FullName+(Sha $_.FullName)}) -join ';'
  $r=Restore $fx $s; $m=Msg $r 'restored'
  Check ($m.restored -eq 2 -and $m.already -eq 0 -and $m.failedCount -eq 0 -and $m.stopped -eq '') 'restore to original folders reports 2 restored'
  Check ((Text $a) -ceq $textA -and (Text $b) -ceq $textB) 'restore recreates deleted subfolders with the same bytes'
  Check ([IO.File]::GetLastWriteTimeUtc($a) -eq $date) 'restore uses the scanned modified date, not the copy date'
  Check ($snap -eq ((Backups $fx|Sort-Object FullName|ForEach-Object{$_.FullName+(Sha $_.FullName)}) -join ';')) 'restore leaves the backup unchanged'
  $m=Msg (Restore $fx $s) 'restored'
  Check ($m.already -eq 2 -and $m.restored -eq 0) 'restoring again reports already and writes nothing'
  $s=Entries (Scan $fx)
  Check (@($s).Count -eq 2 -and @($s|Where-Object{$_.removed -or !$_.verified}).Count -eq 0) 'after restore and scan there are only live verified entries'
  Put $a 'something else'
  $m=Msg (Restore $fx @(At $s $a)) 'restored'
  Check ($m.restored -eq 1 -and (Text $a) -eq 'something else' -and (Text (Join-Path $fx.src 'a (1).txt')) -ceq $textA) 'different file in the way is kept and the restore gets a numbered name'
  $m=Msg (Restore $fx @(At $s $a)) 'restored'
  Check ($m.already -eq 1 -and !(Test-Path (Join-Path $fx.src 'a (2).txt'))) 'numbered restore is recognised as already there'
  $out=Join-Path $fx.base 'out'; New-Item -ItemType Directory $out|Out-Null
  $m=Msg (Restore $fx $s $out) 'restored'
  Check ($m.restored -eq 2 -and (Text "$out\a.txt") -ceq $textA -and (Text "$out\sub\inner\b.txt") -ceq $textB) 'restore to another folder recreates subfolders relative to the source'
  $out2=Join-Path $fx.base 'out2'; New-Item -ItemType Directory $out2|Out-Null
  Put (CopyOf $fx (At $s $a)) 'damaged'; Remove-Item (CopyOf $fx (At $s $b))
  $r=Restore $fx $s $out2; $m=Msg $r 'restored'
  Check ($m.restored -eq 0 -and $m.failedCount -eq 2 -and @($m.failed).Count -eq 2) 'damaged and missing copies are per-file failures'
  Check (@(Get-ChildItem $out2 -Recurse -File -Force).Count -eq 0) 'nothing is written for a damaged or missing copy'
  Check (((@($m.failed)|ForEach-Object{$_.reason}) -join ' ') -match 'damaged' -and ((@($m.failed)|ForEach-Object{$_.reason}) -join ' ') -match 'missing') 'failure reasons say damaged and missing'
  Check ((Err (Restore $fx $s $out2 $true)) -ne '') 'restricted restore of an ordinary file is an error'
  Check ((Err (Restore $fx @(@{path=$a;hash=('0'*64)}) $out2)) -ne '') 'restore with a stale hash is an error'
  $m=Msg (Restore $fx @() $out2) 'restored'
  Check ($m.restored -eq 0 -and $m.failedCount -eq 0) 'empty restore selection reports zeros'

  $fx=New-Fx 'n.txt'
  $e=Entries (Scan $fx)
  $m=Msg (Restore $fx $e) 'restored'
  Check ($m.failedCount -eq 1 -and $m.restored -eq 0) 'file that was never backed up cannot be restored'
  $e=Prepare $fx; $textN=Text (Join-Path $fx.src 'n.txt')
  Remove-Item $fx.src -Recurse
  $m=Msg (Restore $fx $e) 'restored'
  Check ($m.failedCount -eq 1 -and !(Test-Path $fx.src)) 'restore to a vanished source folder fails and does not recreate it'
  $out=Join-Path $fx.base 'out'; New-Item -ItemType Directory $out|Out-Null
  $m=Msg (Restore $fx $e $out) 'restored'
  Check ($m.restored -eq 1 -and (Text "$out\n.txt") -ceq $textN) 'vanished source can still be restored to another folder'

  $fx=New-Fx 'private-name.txt','holiday-pack\inside-name.txt'
  Put (Join-Path $fx.src 'holiday-pack\.burrowstandalone') ''
  $e=Entries (Scan $fx); $sec=Join-Path $fx.src 'private-name.txt'; $in=Join-Path $fx.src 'holiday-pack\inside-name.txt'
  $x=At $e $sec; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
  $e=Load $fx
  $null=Copy-Files $fx @(At $e $sec) $true
  $null=Copy-Files $fx @(At $e $in)
  $e=Load $fx
  Check ((At $e $sec).verified -and (At $e $in).verified) 'Explicit and standalone fixtures are backed up'
  $textIn=Text $in
  Remove-Item $sec; Remove-Item (Join-Path $fx.src 'holiday-pack') -Recurse
  $s=Entries (Scan $fx)
  Check ((At $s $sec).removed -and (At $s $sec).category -eq 'Explicit' -and (At $s $in).removed) 'deleted Explicit and standalone originals stay listed'
  Check ((Err (Restore $fx @(At $s $sec))) -ne '') 'unrestricted restore of an Explicit file is an error'
  Check (!(Test-Path $sec)) 'refused Explicit restore writes nothing'
  $r=Restore $fx @(At $s $in)
  Check ((Msg $r 'restored').restored -eq 1 -and (Text $in) -ceq $textIn -and (Test-Path (Join-Path $fx.src 'holiday-pack\.burrowstandalone'))) 'restoring a deleted standalone folder recreates its marker'
  $s2=Entries (Scan $fx)
  Check ((At $s2 $in).group -ne '' -and !(At $s2 $in).removed -and @($s2|Where-Object{$_.path -like '*deleted original*'}).Count -eq 0) 'restored standalone file is grouped again with no leftover entry'
  [IO.File]::Delete((At $s2 $sec|ForEach-Object{CopyOf $fx $_}))
  $r=Restore $fx @(At $s2 $sec) '' $true; $m=Msg $r 'restored'
  Check ($m.failedCount -eq 1 -and @($m.failed)[0].name -eq 'Protected file' -and (ConvertTo-Json -InputObject $m -Depth 5) -notmatch 'private-name') 'Explicit restore failure never shows the name'
  $inCopy=CopyOf $fx (At $s2 $in); Put $inCopy 'damaged'
  $m=Msg (Restore $fx @(At $s2 $in)) 'restored'
  Check ($m.failedCount -eq 1 -and @($m.failed)[0].name -eq 'Protected file' -and (ConvertTo-Json -InputObject $m -Depth 5) -notmatch 'inside-name|holiday-pack') 'standalone restore failure never shows the name'

  # CR-14 / CR-18: a removed Explicit file the user released, then restored.
  $fx=New-Fx 'x.txt'
  $p=Join-Path $fx.src 'x.txt'; $e=Entries (Scan $fx); $x=At $e $p; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
  $null=Copy-Files $fx (Load $fx) $true
  Remove-Item $p; $s=Entries (Scan $fx)
  $x=At $s $p; $x.category='Review'; $null=Edit $fx $x
  $textX=Text (CopyOf $fx $x)
  $x=At (Load $fx) $p
  Check ($x.removed -and $x.category -ne 'Explicit' -and $x.category -ne 'Review' -and $x.target) 'released removed Explicit entry keeps its copy link'
  $m=Msg (Restore $fx @($x)) 'restored'
  $s=Entries (Scan $fx)
  Check ($m.restored -eq 1 -and @($s).Count -eq 1 -and !(At $s $p).removed -and (At $s $p).verified) 'released file is restored as one live verified entry'
  # Existing privacy rule: automatic hiding wins over an earlier release (the prior category was not Review).
  Check ((At $s $p).category -eq 'Explicit' -and (At $s $p).target -like '.bitburrow\Backup\Explicit\*' -and (Text $p) -ceq $textX) 'released file restored from the Explicit folder stays private with the right bytes'

  # A new file took the deleted original's name.
  $fx=New-Fx 'r.txt'
  $p=Join-Path $fx.src 'r.txt'; $textR=Text $p; $e=Prepare $fx; $t=(At $e $p).target
  Remove-Item $p; $null=Scan $fx; Put $p 'a brand new file'
  $s=Entries (Scan $fx); $old=@($s|Where-Object{$_.removed})[0]
  $m=Msg (Restore $fx @($old)) 'restored'
  $p1=Join-Path $fx.src 'r (1).txt'
  Check ($m.restored -eq 1 -and (Text $p) -eq 'a brand new file' -and (Test-Path $p1) -and (Text $p1) -ceq $textR) 'restore of a retired entry keeps the new file and uses the numbered real name'
  $s=Entries (Scan $fx); $x=At $s $p1
  Check ($x -and !$x.removed -and $x.verified -and $x.target -eq $t -and @($s).Count -eq 2) 'after the rescan the restored file holds the copy and no entry is left over'
  }

  if(Mine 3){
  '# copy: one bad file does not stop the rest'
  $fx=New-Fx 'ok1.txt','del.txt','chg.txt','lock.txt','badname.txt','ok2.txt'
  $src2=Join-Path $fx.base 'second'; Put "$src2\far.txt" 'far'; $fx.sources=@($fx.src,$src2)
  $e=Entries (Scan $fx)
  $files=@(Items $e); @($files|Where-Object{$_.path -like '*badname.txt'})[0].placement='bad:name'
  Remove-Item (Join-Path $fx.src 'del.txt'); Put (Join-Path $fx.src 'chg.txt') 'changed after the scan'
  Rename-Item $src2 'second-away'
  $h=Lock (Join-Path $fx.src 'lock.txt')
  try{ $r=Run (Req $fx 'copy' @{files=$files;destination='';restricted=$false}) }finally{$h.Dispose()}
  $m=Msg $r 'copied'
  Check ($m -and (Err $r) -eq '' -and $m.copied -eq 2 -and $m.failedCount -eq 5 -and $m.stopped -eq '') "bad files are reported and the good ones copied (copied=$($m.copied) failed=$($m.failedCount))"
  Check ((@($m.failed|ForEach-Object{$_.name}|Sort-Object) -join ',') -eq 'badname.txt,chg.txt,del.txt,far.txt,lock.txt') 'each failed file is named once'
  $l=Entries $r
  Check ((At $l (Join-Path $fx.src 'ok1.txt')).verified -and (At $l (Join-Path $fx.src 'ok2.txt')).verified -and !(At $l (Join-Path $fx.src 'chg.txt')).verified) 'only copied files are marked verified'
  Check (@(Backups $fx).Count -eq 2) 'failed files leave nothing in the backup folder'

  Group-Case 'deleted'
  Group-Case 'changed'
  Group-Case 'locked'
  }

  if(Mine 2){
  '# copy: still refused as a whole'
  $fx=New-Fx 'a.txt','dup.txt','pack\a.txt','pack\b.txt'
  Put (Join-Path $fx.src 'dup.txt') (Text (Join-Path $fx.src 'a.txt'))
  Put (Join-Path $fx.src 'pack\.burrowstandalone') ''
  $e=Entries (Scan $fx); $a=At $e (Join-Path $fx.src 'a.txt'); if($a.category -eq 'Review'){$a=At $e (Join-Path $fx.src 'dup.txt')}
  $held=@($e|Where-Object{$_.category -eq 'Review'})
  Check ((Err (Copy-Files $fx $held)) -ne '') 'held file is refused'
  Check ((Err (Copy-Files $fx @($a) $true)) -ne '') 'restricted mismatch is refused'
  Check ((Err (Run (Req $fx 'copy' @{files=@(@{path=$a.path;hash=('0'*64);placement='Documents'});destination='';restricted=$false}))) -ne '') 'stale hash is refused'
  Check ((Err (Run (Req $fx 'copy' @{files=@(@{path=$a.path;hash=$a.hash;placement='Explicit'});destination='';restricted=$false}))) -match 'Reserved') 'reserved Explicit destination is refused'
  Check ((Err (Copy-Files $fx @(At $e (Join-Path $fx.src 'pack\a.txt')))) -match 'entire standalone') 'partial standalone selection is refused'
  $out=Join-Path $fx.base 'out'; New-Item -ItemType Directory $out|Out-Null; Put "$out\Documents" 'a file'
  Check ((Err (Copy-Files $fx @($a) $false $out)) -match 'in the way') 'file in the way of a branch folder is refused'
  $null=Copy-Files $fx @($a); Remove-Item $a.path; $s=Entries (Scan $fx)
  Check ((Err (Copy-Files $fx @(At $s $a.path))) -match 'deleted') 'copy of a removed entry is refused'
  }

  if(Mine 7){
  '# takeover after my-run changes'
  $fx=New-Fx 'dec.txt'
  $old=Join-Path $fx.src 'dec.txt'; $o=At (Entries (Scan $fx)) $old
  $o.alias='kept.txt';$o.tags='beach';$o.collections=@('Trip'); $null=Edit $fx $o
  $null=BackUp $fx (Load $fx)
  $o=At (Load $fx) $old; $copies=@(Backups $fx).Count
  $new=Join-Path $fx.src 'dec-renamed.txt'; Move-Item $old $new
  $s=Entries (Scan $fx)
  $null=BackUp $fx $s
  $s=Entries (Scan $fx); $m=At $s $new
  Check (@($s).Count -eq 1 -and $m.verified -and $m.target -eq $o.target -and $m.alias -eq $o.alias -and $m.tags -eq 'beach' -and @($m.collections) -contains 'Trip') 'renamed file with a saved decision keeps decisions and target through a new backup'
  Check (@(Backups $fx).Count -eq $copies) 'a new backup after the rename makes no second physical copy'

  foreach($edited in $false,$true){
    $kind=if($edited){'edited'}else{'unedited'}
    $fx=New-Fx 'trip.txt'
    $old=Join-Path $fx.src 'trip.txt'; $o=At (Entries (Scan $fx)) $old
    if($edited){ $o.alias='nice.txt';$o.tags='beach';$o.collections=@('Trip'); $null=Edit $fx $o }
    $null=BackUp $fx (Load $fx); $o=At (Load $fx) $old
    $copies=@(Backups $fx).Count
    $outside=Join-Path $fx.base 'outside.txt'; Move-Item $old $outside
    $s=Entries (Scan $fx)
    Check ((At $s $old).removed) "$kind file moved outside the sources is listed as removed"
    $new=Join-Path $fx.src 'back\trip-back.txt'; New-Item -ItemType Directory (Split-Path $new)|Out-Null; Move-Item $outside $new
    $s=Entries (Scan $fx); $m=At $s $new
    Check (@($s).Count -eq 1 -and $m.verified -and !$m.removed -and $m.target -eq $o.target) "$kind file coming back under a new name leaves one Verified entry"
    if($edited){ Check ($m.alias -eq $o.alias -and $m.tags -eq 'beach' -and @($m.collections) -contains 'Trip') 'file coming back keeps its decisions' }
    $null=BackUp $fx $s; $s=Entries (Scan $fx)
    Check (@($s).Count -eq 1 -and (At $s $new).verified -and @(Backups $fx).Count -eq $copies) "$kind returned file stays one entry with one physical copy"
  }

  # An old copy outside the Explicit folder never counts for an Explicit file.
  $fx=New-Fx 'plain.txt'
  $null=Prepare $fx; $old=Join-Path $fx.src 'plain.txt'; $outside=Join-Path $fx.base 'outside.txt'
  Move-Item $old $outside; $s=Entries (Scan $fx); $x=At $s $old; $target=$x.target
  $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
  $new=Join-Path $fx.src 'again.txt'; Move-Item $outside $new
  $s=Entries (Scan $fx); $o=At $s $old; $m=At $s $new
  Check ($o.removed -and $o.target -eq $target -and $target -notlike '.bitburrow\Backup\Explicit\*') 'Explicit entry with a copy outside the Explicit folder stays listed with its target'
  Check ($m.category -eq 'Explicit' -and !$m.verified -and !$m.removed) 'its returned file is Explicit and unverified'
  }

  if(Mine 2){
  '# standalone folders are checked before anything is written'
  foreach($how in 'changed','locked'){
    $fx=New-Fx 'pack-bad\a.txt','pack-bad\b.txt','pack-bad\c.txt','pack-good\d.txt','pack-good\e.txt','free1.txt','free2.txt'
    Put (Join-Path $fx.src 'pack-bad\.burrowstandalone') ''; Put (Join-Path $fx.src 'pack-good\.burrowstandalone') ''
    $e=Entries (Scan $fx)
    $mixed=@('pack-bad\a.txt','free1.txt','pack-good\d.txt','pack-bad\b.txt','pack-good\e.txt','free2.txt','pack-bad\c.txt'|ForEach-Object{At $e (Join-Path $fx.src $_)})
    $c=Join-Path $fx.src 'pack-bad\c.txt'; $h=$null
    if($how -eq 'changed'){Put $c 'changed after the scan'}else{$h=Lock $c}
    try{ $r=Copy-Files $fx $mixed }finally{if($h){$h.Dispose()}}
    $m=Msg $r 'copied'
    Check ($m.copied -eq 4 -and $m.failedCount -eq 3 -and @($m.failed).Count -eq 1 -and $m.stopped -eq '') "mixed selection, member ${how}: 4 copied, 3 failed on one line (copied=$($m.copied) failed=$($m.failedCount))"
    $names=(@(Backups $fx|ForEach-Object{$_.Name}|Sort-Object) -join ',')
    Check ($names -eq 'd.txt,e.txt,free1.txt,free2.txt') "mixed selection, member ${how}: only the good folder and loose files are on disk ($names)"
    $v=@(Entries $r|Where-Object{$_.verified}|ForEach-Object{Split-Path $_.path -Leaf}|Sort-Object) -join ','
    Check ($v -eq 'd.txt,e.txt,free1.txt,free2.txt') "mixed selection, member ${how}: only those are Verified ($v)"
    $asm=[Reflection.Assembly]::LoadFrom($exe); $flags=[Reflection.BindingFlags]'Instance,Static,Public,NonPublic'
    $db=[Activator]::CreateInstance($asm.GetType('Catalog'),$flags,$null,[object[]]@([string]($fx.root+'\')),$null)
    try{ $rows=$db.GetType().GetMethod('Query',$flags).Invoke($db,[object[]]@('SELECT target FROM journal',[string[]]@())) }finally{ $db.Dispose() }
    Check ($rows.Count -eq 4 -and @($rows|Where-Object{$_[0] -like '*pack-bad*'}).Count -eq 0) "mixed selection, member ${how}: no write was ever started for the failing folder"
  }
  }

  if(Mine 2){
  '# restore validates the whole selection first'
  $fx=New-Fx 'a.txt','b.txt','x.txt'
  $e=Entries (Scan $fx); $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'b.txt'; $p=Join-Path $fx.src 'x.txt'
  $x=At $e $p; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
  $e=Load $fx; $null=Copy-Files $fx @(At $e $p) $true; $null=Copy-Files $fx @((At $e $a),(At $e $b))
  $e=Load $fx; Remove-Item $a,$b,$p
  $out=Join-Path $fx.base 'out'; New-Item -ItemType Directory $out|Out-Null
  foreach($case in @(
      @{name='stale hash';last=@{path=(At $e $b).path;hash=('0'*64)};restricted=$false;first=(At $e $a)},
      @{name='restricted mismatch';last=(At $e $p);restricted=$false;first=(At $e $a)},
      @{name='ordinary file in a restricted restore';last=(At $e $a);restricted=$true;first=(At $e $p)})){
    foreach($dest in $out,''){
      $where=if($dest){'another folder'}else{'original folders'}
      $r=Restore $fx @($case.first,$case.last) $dest $case.restricted
      Check ((Err $r) -ne '' -and $null -eq (Msg $r 'restored') -and @(Get-ChildItem $out -Recurse -Force).Count -eq 0 -and !(Test-Path $a) -and !(Test-Path $p)) "$($case.name) as the last item writes nothing to $where"
    }
  }
  }

  if(Mine 3){
  '# cleanup after the user deleted originals'
  $fx=New-Fx 'keep.txt','gone.txt'
  $null=Prepare $fx; $keep=Join-Path $fx.src 'keep.txt'; $gone=Join-Path $fx.src 'gone.txt'
  Remove-Item $gone; $s=Entries (Scan $fx); $goneCopy=CopyOf $fx (At $s $gone)
  $k=Msg (Run (Req $fx 'cleancheck')) 'cleancheck'
  Check ($k.ready -eq 1 -and $k.blockedCount -eq 0 -and @($k.files)[0].path -eq $keep) 'cleancheck ignores removed entries'
  $r=Restore $fx @(At $s $gone); $m=Msg $r 'restored'
  $k2=Msg (Run (Req $fx 'cleancheck')) 'cleancheck'
  Check ($m.restored -eq 1 -and $k2.blockedCount -eq 0 -and $k2.ready -eq 2) 'a restored file is verified at once and ready for cleanup'
  $bytes=[IO.File]::ReadAllBytes($goneCopy); Put $goneCopy 'GONE.TXT'
  $r=Run (Req $fx 'clean' @{files=@($k2.files)})
  Check ((Test-Path $gone) -and (Test-Path $goneCopy) -and !((Msg $r 'cleaned').deleted -gt 0 -and !(Test-Path $gone))) 'clean re-hashes the copy and never deletes the original of a damaged one'
  [IO.File]::WriteAllBytes($goneCopy,$bytes)
  if(!(Test-Path $keep)){ Put $keep 'keep.txt' }
  $null=Scan $fx; $k2=Msg (Run (Req $fx 'cleancheck')) 'cleancheck'
  Remove-Item $gone
  $r=Run (Req $fx 'clean' @{files=@($k2.files)})
  Check ((Err $r) -ne '' -and (Test-Path $keep) -and (Test-Path $goneCopy)) 'clean refuses a confirmation that lists a file the user deleted meanwhile'
  $null=Scan $fx; $k3=Msg (Run (Req $fx 'cleancheck')) 'cleancheck'
  $r=Run (Req $fx 'clean' @{files=@($k3.files)}); $c=Msg $r 'cleaned'
  Check ($c.deleted -eq 1 -and !(Test-Path $keep)) 'clean deletes only the live original'
  Check ((Test-Path $goneCopy) -and (At (Entries $r) $gone).removed) 'clean keeps the copy and entry of a user-deleted file'
  }

  if(Mine 5){
  '# backup copies made read-only (the app does that when it opens or shows one)'
  function Frozen($p){ (Get-Item -LiteralPath $p -Force).IsReadOnly }
  function Freeze($fx,$entries){ foreach($x in $entries){ $c=CopyOf $fx $x; (Get-Item -LiteralPath $c -Force).IsReadOnly=$true; $c } }
  $fx=New-Fx 'a.txt','sub\b.txt'
  $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'sub\b.txt'
  $e=Prepare $fx; $textA=Text $a; $textB=Text $b
  $copies=@(Freeze $fx $e)
  foreach($how in @{},@{quick=$true}){
    $r=Scan $fx $how; $s=Entries $r; $w=if($how.quick){'quick'}else{'full'}
    Check ((Err $r) -eq '' -and @($s|Where-Object{$_.verified -and !$_.removed -and $_.target -eq (At $e $_.path).target}).Count -eq 2) "read-only copies: a $w scan keeps the entries verified"
  }
  $r=Copy-Files $fx (Load $fx); $m=Msg $r 'copied'
  Check ((Err $r) -eq '' -and $m.failedCount -eq 0 -and @(Backups $fx).Count -eq 2 -and @((Load $fx)|Where-Object{$_.verified}).Count -eq 2) 'read-only copies: backing up the same content again works and adds no file'
  Put $a 'changed'; $old=CopyOf $fx (At $e $a)
  $r=BackUp $fx (Entries (Scan $fx)); $x=At (Load $fx) $a
  Check ((Err $r) -eq '' -and (Msg $r 'copied').failedCount -eq 0 -and $x.verified -and $x.target -like '*a (1).txt' -and (Text (CopyOf $fx $x)) -ceq 'changed') 'read-only copy: a changed source gets its numbered copy'
  Check ((Text $old) -ceq $textA -and (Frozen $old)) 'read-only copy: the older version is left as it was'
  $copies=@(Freeze $fx (Load $fx))
  Remove-Item $a; Remove-Item (Split-Path $b) -Recurse
  $s=Entries (Scan $fx)
  $out=Join-Path $fx.base 'out'; New-Item -ItemType Directory $out|Out-Null
  foreach($to in $out,''){
    $r=Restore $fx $s $to; $m=Msg $r 'restored'; $w=if($to){'to another folder'}else{'put back'}
    $into=if($to){$to}else{$fx.src}
    Check ((Err $r) -eq '' -and $m.restored -eq 2 -and $m.failedCount -eq 0 -and (Text "$into\a.txt") -ceq 'changed' -and (Text "$into\sub\b.txt") -ceq $textB) "read-only copies: restore $w works"
    Check (!(Frozen "$into\a.txt") -and !(Frozen "$into\sub\b.txt")) "read-only copies: the files restored $w are not read-only"
  }
  Check (@($copies|Where-Object{Frozen $_}).Count -eq 2) 'read-only copies: restoring leaves the copies read-only'

  $fx=New-Fx 'clean.txt'; $p=Join-Path $fx.src 'clean.txt'; $text=Text $p
  $e=Prepare $fx; $copy=Freeze $fx $e
  $k=Msg (Run (Req $fx 'cleancheck')) 'cleancheck'
  $r=Run (Req $fx 'clean' @{files=@($k.files)})
  Check ($k.ready -eq 1 -and $k.blockedCount -eq 0 -and (Msg $r 'cleaned').deleted -eq 1 -and !(Test-Path $p) -and (Text $copy) -ceq $text -and (Frozen $copy)) 'read-only copy: cleanup deletes the original and keeps the copy'
  $x=At (Load $fx) $p; $x.category='Explicit';$x.reason='Manual'; $r=Edit $fx $x; $x=At (Load $fx) $p
  Check ((Err $r) -eq '' -and $x.category -eq 'Explicit' -and $x.removed -and $x.target -eq $e[0].target -and (Text $copy) -ceq $text) 'read-only copy: a Backup only file can be marked Explicit and keeps its copy'

  $fx=New-Fx 'mark.txt'; $p=Join-Path $fx.src 'mark.txt'; $text=Text $p
  $e=Prepare $fx; $copy=Freeze $fx $e
  $x=At $e $p; $x.category='Explicit';$x.reason='Manual'; $r=Edit $fx $x
  $c=Copy-Files $fx (Load $fx) $true; $x=At (Load $fx) $p
  Check ((Err $r) -eq '' -and (Err $c) -eq '' -and (Msg $c 'copied').failedCount -eq 0 -and $x.verified -and $x.target -like '.bitburrow\Backup\Explicit\*' -and (Text (CopyOf $fx $x)) -ceq $text -and (Text $copy) -ceq $text) 'read-only copy: marking the file Explicit and backing it up works'

  $null=Freeze $fx @($x)
  $r=Run @{cmd='retire';root=$fx.root}
  $kept=@(Get-ChildItem (Join-Path $fx.root 'BitBurrow files') -Recurse -File -Force)
  Check ((Err $r) -eq '' -and (Msg $r 'done') -and !(Test-Path (Join-Path $fx.root '.bitburrow')) -and $kept.Count -eq 2 -and @($kept|Where-Object{(Text $_.FullName) -ceq $text -and $_.IsReadOnly}).Count -eq 2) 'read-only copies: removing the burrow works and keeps the files'
  }

  if(Mine 4){
  '# unplugged drives'
  $fx=New-Fx 'here.txt'
  $away=Join-Path $fx.base 'usb'; Put "$away\sub\far.txt" 'far'; Put "$away\sub\new.txt" 'not copied'
  $fx.sources=@($fx.src,$away)
  $e=Entries (Scan $fx); $null=Copy-Files $fx @($e|Where-Object{$_.path -notlike '*new.txt'})
  $before=Load $fx
  Rename-Item $away 'usb-off'
  $r=Scan $fx
  Check ((Err $r) -eq '' -and @((Msg $r 'done').missing) -contains $away) 'scan reports the missing source in done'
  $s=Entries $r; $farB=At $before "$away\sub\far.txt"; $farA=At $s "$away\sub\far.txt"
  Check (@($s).Count -eq 3 -and $farA -and !$farA.removed -and $farA.target -eq $farB.target -and $farA.verified) 'entries below a missing source stay unchanged'
  $r=Run (Req $fx 'probe')
  Check ((Err $r) -eq '' -and (Msg $r 'probe').found -eq 0) 'probe skips a missing source'
  $sa=Join-Path $fx.src 'folder'; New-Item -ItemType Directory $sa|Out-Null
  $r=Run (Req $fx 'standalone' @{path=$sa;enable=$true})
  Check ((Err $r) -eq '' -and @((Msg $r 'done').missing) -contains $away) 'standalone works with another source missing'
  $r=Run (Req $fx 'untrack' @{paths=@($sa)})
  Check ((Err $r) -eq '') 'untrack works with another source missing'
  $r=Run (Req $fx 'untrack' @{paths=@("$away\sub")})
  Check ((Err $r) -ne '' -and @(Load $fx|Where-Object{$_.path -like "$away\*"}).Count -eq 2) 'untrack below a missing source is an error and keeps its items'
  $r=Run (Req $fx 'cleancheck')
  Check ((Err $r) -match "source folder can't be found" -and !(Msg $r 'cleancheck')) 'cleancheck refuses with a missing source'
  $here=At (Load $fx) (Join-Path $fx.src 'here.txt')
  $r=Run (Req $fx 'clean' @{files=@(@{path=$here.path;hash=$here.hash})})
  Check ((Err $r) -match "source folder can't be found" -and (Test-Path $here.path)) 'clean refuses with a missing source and deletes nothing'
  $only=$fx.sources; $fx.sources=@($away)
  Check ((Err (Scan $fx)) -match 'None of the source folders') 'scan with every source missing is an error'
  Check (@(Load $fx).Count -eq 3) 'the failed scan changes nothing'
  $fx.sources=$only; Rename-Item (Join-Path $fx.base 'usb-off') 'usb'
  $r=Scan $fx
  Check (@((Msg $r 'done').missing).Count -eq 0 -and (At (Entries $r) "$away\sub\far.txt").verified) 'reconnected source is scanned again'
  $nowhere=Join-Path $tmp 'no-such-drive'
  $msg=Err (Run @{cmd='load';root=$nowhere;sources=@();exclude=@();drop=@()})
  Check ($msg.Contains($nowhere) -and $msg -match "can't be found") 'missing backup root is named in the error'
  Check (!(Test-Path $nowhere)) 'missing backup root is not created'
  Check ((Err (Run @{cmd='scan';root='  ';sources=@($fx.src);exclude=@();drop=@()})) -eq 'Choose a backup location first.') 'blank backup root asks for a location'
  }

  if(Mine 31){
  '# watch reconnects'
  $fx=New-Fx 'w.txt'
  $late=Join-Path $fx.base 'late'; $fx.sources=@($fx.src,$late)
  $w=Start-Engine (Req $fx 'watch')
  try{
    $script:pending=$null
    function Changed($ms){
      $end=[datetime]::UtcNow.AddMilliseconds($ms)
      while([datetime]::UtcNow -lt $end){
        if(!$script:pending){$script:pending=$w.p.StandardOutput.ReadLineAsync()}
        if(!$script:pending.Wait([int][Math]::Max(1,($end-[datetime]::UtcNow).TotalMilliseconds))){break}
        $line=$script:pending.Result; $script:pending=$null
        if($line -eq $null){break}
        if($line -match '"kind":"changed"'){return $true}
      }
      $false
    }
    Check (!(Changed 2500) -and !$w.p.HasExited) 'watch starts with a missing source and stays quiet'
    Put (Join-Path $late 'l.txt') 'l'
    Check (Changed 9000) 'watch sends changed when a missing source appears'
    $null=Changed 1500
    Put (Join-Path $late 'l2.txt') 'l'
    Check (Changed 4000) 'watch sees new files in the attached source'
    $null=Changed 1500
    Rename-Item $late 'late-off'
    Check (Changed 9000) 'watch sends changed when a source disappears'
    $null=Changed 6000
    Rename-Item (Join-Path $fx.base 'late-off') 'late'
    Check (Changed 9000) 'watch sends changed when the source comes back'
    $null=Changed 1500
    Put (Join-Path $late 'l3.txt') 'l'
    Check (Changed 4000) 'watch sees new files after reconnecting'
    $w.in.WriteLine('quit')
    Check ($w.p.WaitForExit(5000)) 'watch quits on request'
  }finally{ if(!$w.p.HasExited){$w.p.Kill()} }
  }

  if(Mine 1){
  '# failed staging leaves no partial file'
  $asm=[Reflection.Assembly]::LoadFrom($exe)
  $flags=[Reflection.BindingFlags]'Instance,Static,Public,NonPublic'
  $root=(Join-Path $tmp 'publish')+'\'; New-Item -ItemType Directory $root|Out-Null
  $db=[Activator]::CreateInstance($asm.GetType('Catalog'),$flags,$null,[object[]]@($root),$null)
  $source=Join-Path $root 'in.bin'; Put $source 'payload'
  $target=Join-Path $root 'out.bin'
  $stream=[IO.File]::OpenRead($source); $threw=$false
  try{
    $publish=$asm.GetType('Recovery').GetMethod('Publish',$flags)
    try{ $null=$publish.Invoke($null,[object[]]@($db.PSObject.BaseObject,$stream,[string]$target,[string]('0'*64),[Threading.CancellationToken]::None)) }catch{$threw="$($_.Exception.InnerException.Message)" -match 'failed verification'}
    $rows=$db.GetType().GetMethod('Query',$flags).Invoke($db,[object[]]@('SELECT state,stage FROM journal',[string[]]@()))
  }finally{ $stream.Dispose(); $db.Dispose() }
  Check ($threw -and !(Test-Path $target)) 'publish with a wrong hash fails and writes no target'
  Check (@(Get-ChildItem $root -File -Force|Where-Object{$_.Name -ne 'in.bin'}).Count -eq 0) 'publish removes its partial staging file'
  Check ($rows.Count -eq 1 -and $rows[0][0] -ne 'COMPLETED') 'the journal row of the failed publish stays'
  }

  if(Mine 11){
  '# restored file takes the removed entry over at once'
  # Scan, set decisions on one path, back up, return that entry.

  $fx=New-Fx 'i.txt'; $p=Join-Path $fx.src 'i.txt'; $o=Decide $fx $p; $text=Text $p
  Remove-Item $p; $s=Entries (Scan $fx)
  $out=Join-Path $fx.base 'out'; New-Item -ItemType Directory $out|Out-Null
  $r=Restore $fx $s $out
  Check ((Msg $r 'restored').restored -eq 1 -and (At (Entries $r) $p).removed -and (At (Entries (Scan $fx)) $p).removed) 'restore to another folder leaves the entry removed'
  $r=Restore $fx $s; $x=At (Entries $r) $p
  Check ((Held $x $o) -and @(Entries $r).Count -eq 1 -and (Text $p) -ceq $text) 'restore to the original folder makes the removed entry the live file at once'
  Check ($x.identity -ne '' -and (Same-Decisions $x $o)) 'the restored entry has the new file identity and keeps its decisions'
  $s=Entries (Scan $fx); $x=At $s $p
  Check ((Held $x $o) -and (Same-Decisions $x $o) -and @($s).Count -eq 1) 'the restored entry is unchanged by a rescan'
  Remove-Item $p; $s=Entries (Scan $fx); $x=At $s $p
  Check (@($s).Count -eq 1 -and $x.removed -and $x.target -eq $o.target -and (Same-Decisions $x $o)) 'deleting a restored file gives one Backup only entry again'

  $fx=New-Fx 'IMG_1.txt'; $p=Join-Path $fx.src 'IMG_1.txt'; $o=Decide $fx $p; $text=Text $p
  Remove-Item $p; $null=Scan $fx; Put $p 'the newer picture'; $null=BackUp $fx (Entries (Scan $fx))
  $s=Entries (Scan $fx); $old=@($s|Where-Object{$_.removed})[0]; $newer=At $s $p
  $out=Join-Path $fx.base 'out'; New-Item -ItemType Directory $out|Out-Null
  $null=Restore $fx @($old) $out
  Check ((Test-Path "$out\IMG_1.txt") -and @(Get-ChildItem $out -File).Count -eq 1) 'retired entry restores to another folder under its real name'
  $r=Restore $fx @($old); $p1=Join-Path $fx.src 'IMG_1 (1).txt'; $x=At (Entries $r) $p1
  Check ((Held $x $o) -and (Same-Decisions $x $o) -and @(Entries $r).Count -eq 2 -and (Text $p1) -ceq $text) 'retired entry becomes the numbered file beside the newer one, with no leftover'
  Check ((Held (At (Entries $r) $p) $newer)) 'the newer file and its entry are untouched by that restore'
  $s=Entries (Scan $fx); $x=At $s $p1
  Check ((Held $x $o) -and (Same-Decisions $x $o) -and @($s).Count -eq 2) 'the numbered restored file is unchanged by a rescan'
  Remove-Item $p1; $s=Entries (Scan $fx); $x=At $s $p1
  Check (@($s).Count -eq 2 -and $x.removed -and $x.target -eq $o.target) 'deleting the numbered restore gives Backup only again'
  Remove-Item $p; $s=Entries (Scan $fx)
  Check (@($s|Where-Object{$_.removed}).Count -eq 2) 'both versions are listed as Backup only'
  $r=Restore $fx @($x); $s=Entries (Scan $fx)
  Check ((Msg $r 'restored').restored -eq 1 -and (Held (At $s $p1) $o) -and (At $s $p).removed -and @($s).Count -eq 2) 'a numbered Backup only entry restores to its own name and leaves the other one removed'

  # Camera reuse, both versions deleted, "restore all" in the listing order.
  $fx=New-Fx 'IMG_2.txt'; $p=Join-Path $fx.src 'IMG_2.txt'; $o=Decide $fx $p; $text=Text $p
  Remove-Item $p; $null=Scan $fx; Put $p 'the newer picture'; $null=BackUp $fx (Entries (Scan $fx))
  $newer=At (Load $fx) $p; Remove-Item $p; $s=Entries (Scan $fx)
  $r=Restore $fx $s; $m=Msg $r 'restored'
  Check ($m.restored -eq 2 -and $m.failedCount -eq 0 -and @(Get-ChildItem $fx.src -File).Count -eq 2) 'both deleted versions of one name are restored side by side'
  $now=Entries $r
  Check (@($now|Where-Object{$_.removed}).Count -eq 0 -and @($now).Count -eq 2) "restoring both versions leaves no removed entry (entries: $((@($now)|ForEach-Object{(Split-Path $_.path -Leaf)+' removed='+$_.removed}) -join '; '))"
  $s=Entries (Scan $fx)
  Check (@($s|Where-Object{$_.removed}).Count -eq 0 -and @($s).Count -eq 2) 'after a rescan both restored versions are live entries and nothing is left over'
  $mine=@($s|Where-Object{$_.target -eq $o.target -and !$_.removed})
  Check ($mine.Count -eq 1 -and (Same-Decisions $mine[0] $o)) 'the older version keeps its own decisions after restoring both'

  $fx=New-Fx 'x.txt'; $p=Join-Path $fx.src 'x.txt'; $textX=Text $p
  $x=At (Entries (Scan $fx)) $p; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
  $null=Copy-Files $fx (Load $fx) $true; $o=At (Load $fx) $p
  Remove-Item $p; $null=Scan $fx; Put $p 'something newer'; $s=Entries (Scan $fx)
  $r=Restore $fx @($s|Where-Object{$_.removed}) '' $true; $p1=Join-Path $fx.src 'x (1).txt'; $x=At (Entries $r) $p1
  Check ((Held $x $o) -and $x.category -eq 'Explicit' -and @(Entries $r).Count -eq 2 -and (Text $p1) -ceq $textX) 'retired Explicit entry becomes the numbered Explicit file'
  $s=Entries (Scan $fx); $x=At $s $p1
  Check ((Held $x $o) -and $x.category -eq 'Explicit' -and @($s).Count -eq 2) 'restored Explicit file is unchanged by a rescan'
  Remove-Item $p1; $x=At (Entries (Scan $fx)) $p1
  Check ($x.removed -and $x.category -eq 'Explicit' -and $x.target -eq $o.target) 'deleting it again gives an Explicit Backup only entry'
  }

  if(Mine 3){
  '# same bytes at a removed path'
  $fx=New-Fx 'm.txt'; $p=Join-Path $fx.src 'm.txt'; $o=Decide $fx $p; $text=Text $p
  Remove-Item $p; $null=Scan $fx; Put $p $text; $s=Entries (Scan $fx); $x=At $s $p
  Check (@($s).Count -eq 1 -and (Held $x $o) -and (Same-Decisions $x $o)) 'a file put back by hand takes the removed entry, copy and decisions'
  $fx=New-Fx 'h.txt'; $p=Join-Path $fx.src 'h.txt'; $text=Text $p; $e=Prepare $fx; $t=(At $e $p).target
  Remove-Item $p; $x=At (Entries (Scan $fx)) $p; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
  Put $p $text; $s=Entries (Scan $fx)
  Check (@($s|Where-Object{$_.removed -and $_.target -eq $t}).Count -eq 1 -and !(At $s $p).removed -and !(At $s $p).verified) 'same bytes that cannot hold the copy leave the removed entry and its copy link listed'
  Remove-Item $p; $s=Entries (Scan $fx)
  Check (@($s|Where-Object{$_.removed -and $_.target -eq $t -and $_.category -eq 'Explicit'}).Count -ge 1) 'deleting that file again still lists the copy, as Explicit'
  }

  if(Mine 8){
  '# listed files that could not be read'
  $fx=New-Fx 'shut\a.txt','b.txt'; $p=Join-Path $fx.src 'shut\a.txt'; $dir=Split-Path $p
  $e=Prepare $fx; $o=At $e $p
  $rule=Deny $dir 'ListDirectory,ReadAttributes' 'ContainerInherit,ObjectInherit'
  try{
    $denied=$false; try{$null=[IO.File]::GetAttributes($p)}catch{$denied="$($_.Exception.InnerException.GetType().Name)" -eq 'UnauthorizedAccessException'}
    Check $denied 'fixture: Windows refuses to say whether the file is there'
    $s=Entries (Scan $fx)
  }finally{ Allow $dir $rule }
  Check ((Held (At $s $p) $o) -and @($s).Count -eq 2) 'a file in a folder with access denied stays listed unchanged, not Backup only'
  Remove-Item $p; $x=At (Entries (Scan $fx)) $p
  Check ($x.removed -and $x.target -eq $o.target) 'access denied file deleted later is Backup only'

  $fx=New-Fx 'small.txt'
  $big=Join-Path $fx.src 'big.bin'; $f=[IO.File]::Create($big); $f.SetLength(300MB); $f.Close()
  $e=Prepare $fx; $o=At $e $big
  $w=Start-Engine (Req $fx 'scan'); $lines=@()
  try{
    while($null -ne ($line=$w.p.StandardOutput.ReadLine())){
      $lines+=$line
      $j=$line|ConvertFrom-Json
      if($j.kind -eq 'progress' -and $j.skip -and $j.file -eq 'big.bin'){ $w.in.WriteLine("skip $($j.seq)") }
    }
  }finally{ if(!$w.p.HasExited){$w.p.Kill()}; $w.in.Close() }
  $r=@($lines|ForEach-Object{$_|ConvertFrom-Json})
  Check ((Msg $r 'done').skips -eq 1 -and (Held (At (Entries $r) $big) $o)) "a listed file skipped during a scan stays listed unchanged (skips=$((Msg $r 'done').skips))"
  Remove-Item $big; $x=At (Entries (Scan $fx)) $big
  Check ($x.removed -and $x.target -eq $o.target) 'skipped file deleted later is Backup only'

  foreach($how in 'ignored','excluded','nested burrow'){
    $fx=New-Fx 'out\a.txt','b.txt'; $null=Prepare $fx; $p=Join-Path $fx.src 'out\a.txt'; $extra=@{}
    if($how -eq 'ignored'){Put (Join-Path $fx.src 'out\.burrowignore') ''}
    elseif($how -eq 'excluded'){$extra=@{exclude=@((Join-Path $fx.src 'out'))}}
    else{New-Item -ItemType Directory (Join-Path $fx.src 'out\.bitburrow')|Out-Null}
    $s=Entries (Scan $fx $extra)
    Check (@($s).Count -eq 1 -and $null -eq (At $s $p)) "$how folder: its files leave the list"
  }
  }

  if(Mine 11){
  '# held or changed files deleted afterwards'
  $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $text=Text $p; $e=Prepare $fx; $o=At $e $p; $usual=$o.category
  $x=At $e $p; $x.category='Review';$x.reason='Manual'; $null=Edit $fx $x
  Remove-Item $p; $s=Entries (Scan $fx); $x=At $s $p
  Check ($x.removed -and $x.verified -and $x.target -eq $o.target -and $x.hash -eq $o.hash) 'file sent to Review then deleted is Backup only through its copy'
  Check ($x.category -eq $usual -and !$x.manual) "it returns to its usual category, not as a user decision ($($x.category))"
  $r=Restore $fx @($x)
  Check ((Msg $r 'restored').restored -eq 1 -and (Text $p) -ceq $text) 'it can be restored'

  $fx=New-Fx 'v.txt'; $p=Join-Path $fx.src 'v.txt'; $null=Prepare $fx
  Put $p 'version two'; $null=BackUp $fx (Entries (Scan $fx)); $v2=At (Load $fx) $p
  Put $p 'version three, never backed up'; $s=Entries (Scan $fx)
  Check (!(At $s $p).verified) 'fixture: the edited file is not verified'
  Remove-Item $p; $s=Entries (Scan $fx); $x=At $s $p
  Check (@($s).Count -eq 1 -and $x.removed -and $x.target -eq $v2.target -and $x.hash -eq $v2.hash -and $x.bytes -eq $v2.bytes) 'edited then deleted file lists its newest backed-up version'
  $null=Restore $fx @($x)
  Check ((Text $p) -ceq 'version two') 'restore brings that version back'

  $fx=New-Fx 'e.txt'; $p=Join-Path $fx.src 'e.txt'; $x=At (Entries (Scan $fx)) $p
  $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x; $null=Copy-Files $fx (Load $fx) $true; $o=At (Load $fx) $p
  Put $p 'changed private bytes'; $null=Scan $fx; Remove-Item $p
  $x=At (Entries (Scan $fx)) $p
  Check ($x.removed -and $x.category -eq 'Explicit' -and $x.target -eq $o.target -and $x.hash -eq $o.hash) 'edited Explicit file stays Explicit when deleted'

  foreach($how in 'on hold','changed'){
    $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $e=Prepare $fx; $o=At $e $p
    if($how -eq 'on hold'){$x=At $e $p; $x.category='Review';$x.reason='Manual'; $null=Edit $fx $x}
    else{Put $p 'changed, never backed up'; $null=Scan $fx}
    $q=Join-Path $fx.src 'moved.txt'; Move-Item $p $q
    $s=Entries (Scan $fx)
    Check (@($s).Count -eq 1 -and !(At $s $q).removed) "moved while ${how}: one live entry, no phantom"
    Remove-Item $q; $s=Entries (Scan $fx); $x=At $s $q
    Check (@($s).Count -eq 1 -and $x.removed -and $x.target -eq $o.target -and $x.hash -eq $o.hash) "moved while ${how}, deleted later: Backup only through the backed-up version"
  }

  # A file that was never backed up must not inherit an earlier file's copy.
  $fx=New-Fx 'IMG_3.txt'; $p=Join-Path $fx.src 'IMG_3.txt'; $null=Prepare $fx
  Remove-Item $p; $null=Scan $fx; Put $p 'newer, never backed up'; $null=Scan $fx; Remove-Item $p
  $s=Entries (Scan $fx)
  Check (@($s).Count -eq 1) "deleting a never backed up file at a reused name adds no second entry for the older copy (entries=$(@($s).Count): $((@($s)|ForEach-Object{Split-Path $_.path -Leaf}) -join '; '))"
  $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $null=Prepare $fx
  $q=Join-Path $fx.src 'b.txt'; Move-Item $p $q; $null=Scan $fx
  Put $p 'unrelated, never backed up'; $null=Scan $fx; Remove-Item $p
  $s=Entries (Scan $fx)
  Check (@($s).Count -eq 1 -and $null -eq (At $s $p)) "deleting a never backed up file at a renamed file's old name adds no Backup only entry (entries=$(@($s).Count))"
  }

  if(Mine 2){
  '# rename with a damaged copy'
  $fx=New-Fx 'c.txt'; $p=Join-Path $fx.src 'c.txt'; $e=Prepare $fx; $copy=CopyOf $fx (At $e $p)
  Put $copy 'damaged'; $q=Join-Path $fx.src 'c2.txt'; Move-Item $p $q
  $s=Entries (Scan $fx)
  Check ((At $s $q) -and !(At $s $q).verified) 'a renamed file does not take over a damaged copy'
  Check ((At $s $p).removed -and (Msg (Run (Req $fx 'cleancheck')) 'cleancheck').ready -eq 0) 'the old entry stays listed and cleanup is not offered for the renamed file'

  # The path still exists, but the file does not: a folder took its name.
  $fx=New-Fx 'thing'; $p=Join-Path $fx.src 'thing'; $e=Prepare $fx; $t=(At $e $p).target
  Remove-Item $p; Put (Join-Path $p 'inner.txt') 'inner'; $s=Entries (Scan $fx)
  $x=@($s|Where-Object{$_.target -eq $t})
  Check ($t -and $x.Count -eq 1 -and $x[0].removed) 'a file replaced by a folder of the same name is listed as Backup only'
  }

  if(Mine 1){
  '# standalone marker on restore'
  $fx=New-Fx 'app\a.exe','app\x.exe'; $dir=Join-Path $fx.src 'app'; $marker=Join-Path $dir '.burrowstandalone'
  Put $marker ''; $e=Entries (Scan $fx); $null=Copy-Files $fx $e
  Remove-Item $marker,(Join-Path $dir 'x.exe'); $s=Entries (Scan $fx)
  $r=Restore $fx @(At $s (Join-Path $dir 'x.exe'))
  Check ((Msg $r 'restored').restored -eq 1 -and (Test-Path (Join-Path $dir 'x.exe')) -and !(Test-Path $marker)) 'restore into a folder that still exists does not write its marker back'
  }

  if(Mine 2){
  '# standalone write failure then retry'
  $probe=New-Fx 'app\a.exe','app\sub\b.dll'; Put (Join-Path $probe.src 'app\.burrowstandalone') ''
  $null=Copy-Files $probe (Entries (Scan $probe))
  $rel=(@(Backups $probe|Where-Object{$_.Name -eq 'b.dll'})[0].DirectoryName).Substring($probe.root.Length).TrimStart('\')
  $fx=New-Fx 'app\a.exe','app\sub\b.dll'; Put (Join-Path $fx.src 'app\.burrowstandalone') ''
  # Same layout as the probe, apart from the source folder's own name in the path.
  $rel=$rel.Replace((Split-Path $probe.src -Leaf),(Split-Path $fx.src -Leaf))
  $e=Entries (Scan $fx); $blocked=Join-Path $fx.root $rel; New-Item -ItemType Directory $blocked -Force|Out-Null
  $rule=Deny $blocked 'CreateFiles,CreateDirectories' 'ContainerInherit,ObjectInherit'
  try{ $r=Copy-Files $fx $e }finally{ Allow $blocked $rule }
  Check ((Msg $r 'copied').failedCount -ge 1) "a standalone member that cannot be written is reported (rel=$rel)"
  $r=Copy-Files $fx (Entries $r); $m=Msg $r 'copied'
  Check ($m.failedCount -eq 0 -and @(Entries $r|Where-Object{$_.verified}).Count -eq 2 -and @(Backups $fx).Count -eq 2) 'a retry completes the standalone folder with one copy per file'
  }

  if(Mine 10){
  '# names changed only in upper/lower case'
  # Directory.Move refuses a case-only rename, so go through another name.
  $upperA=[string][char]0x00C4; $lowerA=[string][char]0x00E4
  foreach($case in @(
      @{name='file';file='n.txt';from='n.txt';to='N.txt';new='N.txt'},
      @{name='folder';file='dir\b.txt';from='dir';to='Dir';new='Dir\b.txt'},
      @{name='non-ASCII file';file="$upperA.txt";from="$upperA.txt";to="$lowerA.txt";new="$lowerA.txt"},
      @{name='standalone folder';file='pack\c.txt';from='pack';to='Pack';new='Pack\c.txt';standalone=$true})){
    $w=$case.name; $fx=New-Fx $case.file
    if($case.standalone){Put (Join-Path $fx.src 'pack\.burrowstandalone') ''}
    $old=Join-Path $fx.src $case.file; $new=Join-Path $fx.src $case.new
    $o=At (Prepare $fx) $old; $copies=@(Backups $fx).Count
    Recase (Join-Path $fx.src $case.from) (Join-Path $fx.src $case.to)
    $s=Entries (Scan $fx)
    Check (@($s).Count -eq 1 -and (Spelled $s $new $o) -and $o.verified) "${w} recased: one Verified entry, new spelling, same target"
    $s=Entries (Scan $fx)
    Check (@($s).Count -eq 1 -and (Spelled $s $new $o)) "${w} recased: unchanged on a second scan"
    $null=BackUp $fx $s
    Check (@(Backups $fx).Count -eq $copies) "${w} recased: a new backup makes no second copy"
    Remove-Item -LiteralPath $new; $s=Entries (Scan $fx); $x=@($s)[0]
    Check (@($s).Count -eq 1 -and $x.removed -and $x.target -eq $o.target) "${w} recased then deleted: Backup only with its target"
  }

  $fx=New-Fx 'dir\b.txt'; $p=Join-Path $fx.src 'dir\b.txt'; $o=At (Prepare $fx) $p; $text=Text $p
  Remove-Item $p; $null=Scan $fx; Recase (Join-Path $fx.src 'dir') (Join-Path $fx.src 'Dir')
  $m=Msg (Restore $fx (Load $fx)) 'restored'; $s=Entries (Scan $fx)
  Check ($m.restored -eq 1 -and (Text $p) -ceq $text -and @($s).Count -eq 1 -and (Spelled $s (Join-Path $fx.src 'Dir\b.txt') $o)) 'put back into a recased folder is Verified after a rescan'

  # Left in Review by the old bug: items in the old spelling, the entry an unverified "Exact duplicate".
  $fx=New-Fx 'n.txt'; $old=Join-Path $fx.src 'n.txt'; $new=Join-Path $fx.src 'N.txt'; $o=At (Prepare $fx) $old
  Recase $old $new; $null=Scan $fx
  $asm=[Reflection.Assembly]::LoadFrom($exe); $flags=[Reflection.BindingFlags]'Instance,Static,Public,NonPublic'
  $db=[Activator]::CreateInstance($asm.GetType('Catalog'),$flags,$null,[object[]]@([string]($fx.root+'\')),$null)
  try{
    $query=$db.GetType().GetMethod('Query',$flags)
    function Sql($sql,[string[]]$values=@()){ ,$query.Invoke($db,[object[]]@([string]$sql,$values)) }
    foreach($row in (Sql 'SELECT source FROM items')){ Sql 'UPDATE items SET source=? WHERE source=?' @($row[0].Replace('N.txt','n.txt'),$row[0]) |Out-Null }
    foreach($row in (Sql 'SELECT path,payload FROM desktop_files')){
      $j=$row[1]|ConvertFrom-Json; $j.category='Review'; $j.reason='Exact duplicate'; $j.manual=$false; $j.verified=$false; $j.target=''
      Sql 'UPDATE desktop_files SET payload=? WHERE path=?' @((ConvertTo-Json -InputObject $j -Depth 5 -Compress),$row[0]) |Out-Null
    }
    $stale=@((Sql 'SELECT source FROM items')|Where-Object{$_[0].EndsWith('n.txt',[StringComparison]::Ordinal)}).Count
  }finally{ $db.Dispose() }
  $x=At (Load $fx) $new
  Check ($stale -ge 1 -and $x.category -eq 'Review' -and !$x.verified) 'fixture: entry stuck in Review with its history in the old spelling'
  $s=Entries (Scan $fx)
  Check (@($s).Count -eq 1 -and (Spelled $s $new $o) -and @($s)[0].category -eq $o.category) 'an entry stuck in Review heals on the next scan'
  }

  if(Mine 4){
  '# put back while the newer file of that name is gone but not scanned yet'
  foreach($backed in $true,$false){
    $fx=New-Fx 'x.txt'; $p=Join-Path $fx.src 'x.txt'; $textA=Text $p; $a=At (Prepare $fx) $p
    Remove-Item $p; $null=Scan $fx; $textB="newer bytes, backed up: $backed"; Put $p $textB; $s=Entries (Scan $fx)
    if($backed){ $null=BackUp $fx $s; $b=At (Load $fx) $p }
    Remove-Item $p
    $r=Restore $fx @((Load $fx)|Where-Object{$_.removed}); $now=Entries $r
    $live=@($now|Where-Object{!$_.removed}); $gone=@($now|Where-Object{$_.removed})
    Check ((Msg $r 'restored').restored -eq 1 -and (Text $p) -ceq $textA -and $live.Count -eq 1 -and $live[0].path -eq $p -and (Held $live[0] $a)) "put back gives a live entry on the older copy (newer backed up: $backed)"
    if(!$backed){
      $s=Entries (Scan $fx)
      Check (@($now).Count -eq 1 -and @($s).Count -eq 1 -and (Held (At $s $p) $a)) 'a never backed up newer file leaves no entry pointing at the older copy'
      continue
    }
    Check ($b.target -ne $a.target -and $gone.Count -eq 1 -and $gone[0].target -eq $b.target -and $gone[0].hash -eq $b.hash) 'the newer version keeps a removed entry on its own copy'
    $r=Restore $fx $gone; $s=Entries (Scan $fx)
    $xb=@($s|Where-Object{$_.target -eq $b.target})
    Check ((Msg $r 'restored').restored -eq 1 -and $xb.Count -eq 1 -and !$xb[0].removed -and (Text $xb[0].path) -ceq $textB) 'the newer version can be put back too, with its bytes'
    Check (@($s).Count -eq 2 -and (Held (At $s $p) $a) -and (Held $xb[0] $b)) 'both versions are kept after a rescan'
  }
  }

  if(Mine 2){
  '# put back an Explicit file whose copy is outside the Explicit folder'
  $fx=New-Fx 'h.txt'; $p=Join-Path $fx.src 'h.txt'; $text=Text $p; $t=(At (Prepare $fx) $p).target
  Remove-Item $p; $x=At (Entries (Scan $fx)) $p; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
  $m=Msg (Restore $fx (Load $fx) '' $true) 'restored'
  Check ($m.restored -eq 1 -and (Text $p) -ceq $text) 'the Explicit file comes back with its bytes'
  Check ($t -notlike '.bitburrow\Backup\Explicit\*' -and (Msg (Run (Req $fx 'cleancheck')) 'cleancheck').ready -eq 0) 'cleanup does not count it as ready'
  $s=Entries (Scan $fx)
  Check (@($s|Where-Object{$_.removed -and $_.target -eq $t}).Count -eq 1) 'after a scan a removed entry still holds the link to the copy'
  }

  if(Mine 2){
  '# newest backed-up copy damaged'
  $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $text=Text $p; $v1=At (Prepare $fx) $p
  Put $p 'second version'; $null=BackUp $fx (Entries (Scan $fx)); $v2=At (Load $fx) $p
  Put $p 'third version, never backed up'; $null=Scan $fx
  Put (CopyOf $fx $v2) 'damaged'; Remove-Item $p; $s=Entries (Scan $fx); $x=At $s $p
  Check ($v2.target -and $v2.target -ne $v1.target -and @($s).Count -eq 1 -and $x.removed -and $x.verified -and $x.target -eq $v1.target -and $x.hash -eq $v1.hash) 'the intact older version is listed when the newest copy is damaged'
  $m=Msg (Restore $fx @($x)) 'restored'
  Check ($m.restored -eq 1 -and $m.failedCount -eq 0 -and (Text $p) -ceq $text) 'and it restores correctly'

  # Run SQL on a temp catalog. The script block gets a Sql function.
  }

  if(Mine 7){
  '# put back names that differ only in non-ASCII case'
  foreach($case in @(
      @{name='file';a="$ae.txt";b="$AE2.txt"},
      @{name='folder';a="$phi\x.txt";b="$Phi2\x.txt";folder=$true})){
    $w=$case.name; $fx=New-Fx $case.a; $pa=Join-Path $fx.src $case.a; $pb=Join-Path $fx.src $case.b
    $textA=Text $pa; $a=At (Prepare $fx) $pa; Remove-Item -LiteralPath $pa; $null=Scan $fx
    if($case.folder){ [IO.Directory]::Move((Split-Path $pa),"$(Split-Path $pa).tmp"); [IO.Directory]::Move("$(Split-Path $pa).tmp",(Split-Path $pb)) }
    $textB="newer $w"; Put $pb $textB; $null=BackUp $fx (Entries (Scan $fx))
    $b=@(Load $fx|Where-Object{!$_.removed})[0]; Remove-Item -LiteralPath $pb
    $r=Restore $fx @((Load $fx)|Where-Object{$_.removed}); $now=Entries $r
    $xa=@($now|Where-Object{$_.target -eq $a.target}); $xb=@($now|Where-Object{$_.target -eq $b.target})
    Check ($b.target -ne $a.target -and @($now).Count -eq 2 -and (Unique $now) -and $xa.Count -eq 1 -and !$xa[0].removed -and $xb.Count -eq 1 -and $xb[0].removed) "${w} case variant: put back leaves a live and a removed entry under different names"
    $r1=Scan $fx; $r2=Scan $fx; $s=Entries $r2
    $xa=@($s|Where-Object{$_.target -eq $a.target}); $xb=@($s|Where-Object{$_.target -eq $b.target})
    Check ((Err $r1) -eq '' -and (Err $r2) -eq '' -and @($s).Count -eq 2 -and (Unique $s) -and $xa.Count -eq 1 -and $xa[0].hash -eq $a.hash -and $xb.Count -eq 1 -and $xb[0].hash -eq $b.hash) "${w} case variant: later scans succeed and list both contents"
    $r=Restore $fx $xb; $s=Entries (Scan $fx); $x=@($s|Where-Object{$_.target -eq $b.target})
    Check ((Msg $r 'restored').restored -eq 1 -and $x.Count -eq 1 -and !$x[0].removed -and (Text $x[0].path) -ceq $textB -and (Text $pa) -ceq $textA) "${w} case variant: the second one can be put back too"
    $new=Join-Path $fx.src 'later.txt'; Put $new 'later'; $r=Scan $fx
    Check ((Err $r) -eq '' -and $null -ne (At (Entries $r) $new)) "${w} case variant: a new file is still found"
  }
  }

  if(Mine 9){
  '# a catalog already holding names that differ only in non-ASCII case'
  foreach($state in 'removed','live'){
    foreach($upper in $true,$false){
      $disk=if($upper){"$AE2.txt"}else{"$ae.txt"}; $listed=if($upper){"$ae.txt"}else{"$AE2.txt"}
      $fx=New-Fx $listed; $pa=Join-Path $fx.src $listed; $pb=Join-Path $fx.src $disk
      $a=At (Prepare $fx) $pa; Remove-Item -LiteralPath $pa; $null=Scan $fx
      Put $pb "the file on disk $state $upper"; $null=BackUp $fx (Entries (Scan $fx))
      $b=@(Load $fx|Where-Object{!$_.removed})[0]
      # The other entry gave up its name; put it back the way the old bug stored it.
      In-Catalog $fx {
        foreach($row in (Sql 'SELECT path,payload FROM desktop_files')){
          $j=$row[1]|ConvertFrom-Json
          if(!$j.removed){continue}
          $j.path=$pa; if($state -eq 'live'){$j.removed=$false}
          Sql 'UPDATE desktop_files SET path=?,payload=? WHERE path=?' @($pa,(ConvertTo-Json -InputObject $j -Depth 5 -Compress),$row[0]) |Out-Null
        }
      }
      $w="$state rows, file on disk $(if($upper){'upper'}else{'lower'}) case"
      $broken=Load $fx
      $r1=Scan $fx; $r2=Scan $fx; $s=Entries $r2
      Check (@($broken).Count -eq 2 -and !(Unique $broken) -and (Err $r1) -eq '' -and (Err $r2) -eq '') "${w}: scans run without error"
      Check ((Unique $s) -and @($s|Where-Object{$_.target -eq $a.target}).Count -eq 1 -and @($s|Where-Object{$_.target -eq $b.target}).Count -eq 1) "${w}: no duplicate path and a link to every copy"
    }
  }
  }

  if(Mine 10){
  '# backup copy that cannot be read'
  foreach($how in 'access denied','locked'){
    foreach($secret in $false,$true){
      $leaf=if($secret){'secretname.txt'}else{'a.txt'}
      $w="$how copy$(if($secret){', Explicit'})"
      $fx=New-Fx $leaf; $p=Join-Path $fx.src $leaf; $text=Text $p
      if($secret){
        $x=At (Entries (Scan $fx)) $p; $x.category='Explicit';$x.reason='Manual'; $null=Edit $fx $x
        $null=Copy-Files $fx (Load $fx) $true; $o=At (Load $fx) $p
      }else{ $o=At (Prepare $fx) $p }
      Put $p 'edited, never backed up'; $null=Scan $fx; Remove-Item $p
      $new=Join-Path $fx.src 'new.txt'; Put $new 'new'; $copy=CopyOf $fx $o
      $rule=$null; $h=$null
      try{
        if($how -eq 'locked'){$h=Lock $copy}else{$rule=Deny $copy 'ReadData' 'None'}
        $unreadable=$false; try{[IO.File]::OpenRead($copy).Dispose()}catch{$unreadable=$true}
        $r=Scan $fx; $back=Restore $fx @(At (Entries $r) $p) '' $secret
      }finally{ if($h){$h.Dispose()}; if($rule){Allow $copy $rule} }
      $x=At (Entries $r) $p
      Check ($o.target -and $unreadable -and (Err $r) -eq '' -and (Msg $r 'done') -and (At (Entries $r) $new) -and $x.removed -and $x.target -eq $o.target) "${w}: the scan finishes, finds new files and keeps the Backup only entry"
      $m=Msg $back 'restored'
      Check ($m.restored -eq 0 -and $m.failedCount -eq 1 -and !(Test-Path $p)) "${w}: put back reports the failure"
      if($secret){
        $said=@(@($r)+@($back)|Where-Object{$_.kind -eq 'error' -or $_.kind -eq 'restored'}|ForEach-Object{ConvertTo-Json -InputObject $_ -Depth 6}) -join ' '
        Check ($said -notmatch 'secretname') "${w}: no error or failed entry shows the name"
      }
      $m=Msg (Restore $fx @(At (Load $fx) $p) '' $secret) 'restored'
      Check ($m.restored -eq 1 -and (Text $p) -ceq $text) "${w}: it can be put back once the copy is readable"
    }
  }
  $fx=New-Fx 'd.txt'; $p=Join-Path $fx.src 'd.txt'
  $x=At (Entries (Scan $fx)) $p; $x.tags='beach'; $null=Edit $fx $x; $null=BackUp $fx (Load $fx); $o=At (Load $fx) $p
  $h=Lock (CopyOf $fx $o); try{ $r=Scan $fx }finally{$h.Dispose()}
  Check ((Err $r) -eq '' -and (At (Entries $r) $p).tags -eq 'beach') 'a locked copy of a file with saved decisions does not stop the scan'
  $null=Scan $fx; $q=Join-Path $fx.src 'e.txt'; Move-Item $p $q
  $h=Lock (CopyOf $fx $o); try{ $r=Scan $fx }finally{$h.Dispose()}
  Check ((Err $r) -eq '' -and (Msg $r 'done') -and @(Entries $r|Where-Object{$_.target -eq $o.target}).Count -eq 1) 'a locked copy of a renamed file does not stop the scan or lose its link'
  $s=Entries (Scan $fx)
  Check ((At $s $q).target -eq $o.target -and @($s).Count -eq 1) 'the renamed file takes the copy over once it is readable'
  }

  if(Mine 16){
  '# newest of two backed-up versions unreadable'
  foreach($case in @(
      @{how='locked'},@{how='open for writing'},@{how='access denied'},@{how='locked';secret=$true},@{how='missing'})){
    $how=$case.how; $secret=[bool]$case.secret; $w="newest copy $how$(if($secret){', Explicit'})"
    $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $text1=Text $p
    if($secret){ $v1=Version $fx $p $text1 $true }
    else{ $v1=At (Prepare $fx) $p }
    $v2=Version $fx $p 'second version' $secret
    Put $p 'third version, never backed up'; $null=Scan $fx; Remove-Item $p
    $copy=CopyOf $fx $v2
    Check ($v1.target -and $v2.target -and $v1.target -ne $v2.target) "${w}: two versions are backed up"
    if($how -eq 'missing'){
      Remove-Item $copy; $x=At (Entries (Scan $fx)) $p
      Check ($x.removed -and $x.target -eq $v1.target -and $x.hash -eq $v1.hash) "${w}: the older version is listed"
      continue
    }
    $held=$null
    try{
      $held=Hold $copy $how
      $unreadable=$false; try{[IO.File]::OpenRead($copy).Dispose()}catch{$unreadable=$true}
      $r=Scan $fx
    }finally{ Release $copy $held }
    $x=At (Entries $r) $p
    Check ($unreadable -and (Err $r) -eq '' -and $x.removed -and $x.target -eq $v2.target -and $x.hash -eq $v2.hash) "${w}: the entry keeps the newest version"
    $x=At (Entries (Scan $fx)) $p
    Check ($x.target -eq $v2.target -and $x.hash -eq $v2.hash) "${w}: still the newest version after the next scan"
    $m=Msg (Restore $fx @($x) '' $secret) 'restored'
    Check ($m.restored -eq 1 -and (Text $p) -ceq 'second version') "${w}: put back gives the newest version"
  }
  # Same for the newer entry that a put back finds at its path, its file gone since the last scan.
  $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $text=Text $p; $v0=At (Prepare $fx) $p
  Remove-Item $p; $null=Scan $fx
  $null=Version $fx $p 'first newer version'; $v2=Version $fx $p 'second newer version'
  Put $p 'third, never backed up'; $null=Scan $fx; Remove-Item $p
  $old=@((Load $fx)|Where-Object{$_.removed}); $copy=CopyOf $fx $v2; $held=$null
  try{ $held=Lock $copy; $r=Restore $fx $old }finally{ Release $copy $held }
  $x=@((Entries $r)|Where-Object{$_.removed})
  Check ($old.Count -eq 1 -and $v2.target -and (Msg $r 'restored').restored -eq 1 -and (Text $p) -ceq $text -and $x.Count -eq 1 -and $x[0].target -eq $v2.target -and $x[0].hash -eq $v2.hash) 'put back with the newest copy locked: the other entry keeps the newest version'
  $x=@((Entries (Scan $fx))|Where-Object{$_.removed})
  Check ($x.Count -eq 1 -and $x[0].target -eq $v2.target) 'put back with the newest copy locked: still the newest version after the next scan'
  $m=Msg (Restore $fx $x) 'restored'
  # Its path is taken by the older file put back above, so it may come back under a free name.
  $y=@((Load $fx)|Where-Object{$_.target -eq $v2.target})
  Check ($m.restored -eq 1 -and $y.Count -eq 1 -and !$y[0].removed -and (Text $y[0].path) -ceq 'second newer version' -and (Text $p) -ceq $text) 'put back with the newest copy locked: that version can be put back'
  }

  if(Mine 28){
  '# copies out of reach while their originals are found gone'
  # Windows then says they don't exist: access is denied from the category folder down, or it is renamed away.
  foreach($how in 'denied','renamed away'){
    foreach($kind in 'plain file','held file with two versions','Explicit file','two category folders','unchanged file, older version elsewhere','renamed file'){
      $w="$kind, folder $how"; $secret=$kind -eq 'Explicit file'
      $leaf=if($secret){'secretname.txt'}else{'a.txt'}
      $fx=New-Fx $leaf; $p=Join-Path $fx.src $leaf; $text=Text $p; $category='Documents'
      if($secret){ $o=Version $fx $p $text $true; $category='Explicit' }else{ $o=At (Prepare $fx) $p }
      $want=$o
      if($kind -eq 'held file with two versions'){
        $want=Version $fx $p 'second version'; $text='second version'
        $x=At (Load $fx) $p; $x.category='Review';$x.reason='Manual'; $null=Edit $fx $x; $null=Scan $fx
      }
      if($kind -eq 'two category folders'){
        Put $p 'second version'; $x=At (Entries (Scan $fx)) $p; $x.category='Software';$x.reason='Manual'; $null=Edit $fx $x
        $null=Copy-Files $fx (Load $fx); $v2=At (Load $fx) $p; $category='Software'
        # A missing newest copy gives way to an intact older one; a denied one does not.
        if($how -eq 'denied'){$want=$v2; $text='second version'}
        Put $p 'third version, never backed up'; $null=Scan $fx
        Check ($v2.target -like '.bitburrow\Backup\Software\*' -and $o.target -like '.bitburrow\Backup\Documents\*') "${w}: the two versions are in two folders"
      }
      if($kind -eq 'unchanged file, older version elsewhere'){
        # Backed up as it is now, so it keeps that copy however out of reach, not the older one.
        Put $p 'second version'; $x=At (Entries (Scan $fx)) $p; $x.category='Software';$x.reason='Manual'; $null=Edit $fx $x
        $null=Copy-Files $fx (Load $fx); $want=At (Load $fx) $p; $category='Software'; $text='second version'
        Check ($want.verified -and $want.target -like '.bitburrow\Backup\Software\*' -and $o.target -like '.bitburrow\Backup\Documents\*') "${w}: the two versions are in two folders"
      }
      $copy=CopyOf $fx $want
      $reachable=$kind -eq 'two category folders' -and $how -ne 'denied' # the older copy it falls back to
      if($kind -eq 'renamed file'){
        $q=Join-Path $fx.src 'moved.txt'; Move-Item $p $q
        $null=Away $fx $category $how { Scan $fx }
        $s=Entries (Scan $fx); $x=At $s $q
        Check (@($s).Count -eq 1 -and $x -and !$x.removed -and $x.verified -and $x.target -eq $want.target) "${w}: one Verified entry with its copy, no phantom"
        continue
      }
      Remove-Item $p
      $during=Away $fx $category $how {
        @{hidden=![IO.File]::Exists($copy); scan=Scan $fx; back=$(if(!$reachable){Restore $fx (Load $fx) '' $secret})}
      }
      $x=At (Entries $during.scan) $p; $m=Msg $during.back 'restored'
      Check ($during.hidden -ne $reachable -and (Err $during.scan) -eq '' -and $x.removed -and $x.target -eq $want.target) "${w}: the entry keeps its copy during the scan"
      if(!$reachable){ Check ($m.restored -eq 0 -and $m.failedCount -eq 1 -and !(Test-Path $p)) "${w}: put back reports a failure and writes nothing" }
      if($secret){
        $said=@(@($during.scan)+@($during.back)|Where-Object{$_.kind -eq 'error' -or $_.kind -eq 'restored'}|ForEach-Object{ConvertTo-Json -InputObject $_ -Depth 6}) -join ' '
        Check ($said -notmatch 'secretname') "${w}: no error or failed entry shows the name"
      }
      $x=At (Entries (Scan $fx)) $p
      Check ($x.removed -and $x.target -eq $want.target) "${w}: still the same copy afterwards"
      $m=Msg (Restore $fx @($x) '' $secret) 'restored'
      Check ($m.restored -eq 1 -and (Text $p) -ceq $text) "${w}: put back gives the right bytes"
    }
  }
  }

  if(Mine 18){
  '# a copy stored under the name of a missing one'
  # one\a.txt is backed up, then loses its original and its copy. Its entry stays listed with that name.
  foreach($kind in 'held','edited'){
    foreach($older in $false,$true){
      $w="$kind$(if($older){', older version under a numbered name'})"
      $fx=New-Fx 'one\a.txt'; $p1=Join-Path $fx.src 'one\a.txt'; $p2=Join-Path $fx.src 'two\a.txt'; $null=Prepare $fx
      if($older){ $y1=Version $fx $p2 'two, first version' }
      $o=Lose-One $fx
      $text="two, newest version ($w)"; $y=Version $fx $p2 $text
      Check ($y.target -eq $o.target -and $y.verified -and (!$older -or $y1.target -ne $o.target)) "${w}: the newest copy takes the freed name"
      Change $fx $p2 $kind; Remove-Item $p2; $s=Entries (Scan $fx); $x=At $s $p2
      Check ($x.removed -and $x.verified -and $x.target -eq $y.target -and $x.hash -eq $y.hash -and @($s).Count -eq 2) "${w}, deleted: listed as Backup only with its newest copy"
      $m=Msg (Restore $fx @($x)) 'restored'
      Check ($m.restored -eq 1 -and (Text $p2) -ceq $text) "${w}, deleted: restores its own bytes"
      One-Stays $fx $p1 $o (Entries (Scan $fx)) $w
    }
  }
  # Put back an older file over a held one that uses the freed name and was deleted without a scan.
  $fx=New-Fx 'one\a.txt'; $p1=Join-Path $fx.src 'one\a.txt'; $p=Join-Path $fx.src 'w\a.txt'; $null=Prepare $fx
  $v1=Version $fx $p 'w, first version'; Remove-Item $p; $null=Scan $fx
  $o=Lose-One $fx
  $v2=Version $fx $p 'w, second version'; Change $fx $p 'held'; Remove-Item $p
  $old=@((Load $fx)|Where-Object{$_.removed -and $_.hash -eq $v1.hash})
  $r=Restore $fx $old; $now=Entries $r
  $x=@($now|Where-Object{$_.removed -and $_.hash -eq $v2.hash})
  Check ($v2.target -eq $o.target -and (Msg $r 'restored').restored -eq 1 -and (Text $p) -ceq 'w, first version' -and $x.Count -eq 1 -and $x[0].target -eq $v2.target) 'put back over a deleted held file: the held file keeps an entry with its own copy'
  $r=Restore $fx $x; $s=Entries (Scan $fx); $b=@($s|Where-Object{$_.target -eq $v2.target -and $_.hash -eq $v2.hash})
  Check ((Msg $r 'restored').restored -eq 1 -and $b.Count -eq 1 -and !$b[0].removed -and (Text $b[0].path) -ceq 'w, second version') 'that held file can be put back with its own bytes'
  One-Stays $fx $p1 $o $s 'put back'
  }

  if(Mine 26){
  '# identical files sharing one physical copy'
  # two\a.txt has the bytes of the backed up one\a.txt; approving it makes both entries use one copy.
  foreach($kind in 'held','edited'){
    foreach($first in 'live','Backup only','edited afterwards'){
      $w="shared copy, second $kind, first $first"
      $fx=New-Fx 'one\a.txt'; $p1=Join-Path $fx.src 'one\a.txt'; $p2=Join-Path $fx.src 'two\a.txt'; $text=Text $p1
      $o=At (Prepare $fx) $p1; Put $p2 $text; $d=Approve-Two $fx $p2
      Check ($d.held -eq 'Review/Exact duplicate' -and $d.entry.verified -and $d.entry.target -eq $o.target -and @(Backups $fx).Count -eq 1) "${w}: both entries share one physical copy"
      if($first -eq 'Backup only'){ Remove-Item $p1; $null=Scan $fx }
      Change $fx $p2 $kind; Remove-Item $p2; $s=Entries (Scan $fx)
      Check ((Holds (At $s $p2) $o) -and @($s).Count -eq 2) "${w}: the second is listed as Backup only with the shared copy"
      $copies=1
      if($first -eq 'edited afterwards'){
        Put $p1 'the first file, edited'; $null=BackUp $fx (Entries (Scan $fx)); $s=Entries (Scan $fx); $a=At $s $p1; $copies=2
        Check ((Holds (At $s $p2) $o) -and $a.verified -and $a.target -ne $o.target) "${w}: the second still holds the link to the shared copy"
      }
      $m=Msg (Restore $fx @(At $s $p2)) 'restored'
      Check ($m.restored -eq 1 -and (Text $p2) -ceq $text -and @(Backups $fx).Count -eq $copies) "${w}: put back gives the right bytes and makes no second copy"
    }
    $w="shared copy, second $kind, with an older version of its own"
    $fx=New-Fx 'one\a.txt'; $p1=Join-Path $fx.src 'one\a.txt'; $p2=Join-Path $fx.src 'two\a.txt'; $text=Text $p1
    $o=At (Prepare $fx) $p1; $old=Version $fx $p2 'two, its own older version'; Put $p2 $text; $d=Approve-Two $fx $p2
    Check ($old.verified -and $old.target -ne $o.target -and $d.entry.verified -and $d.entry.target -eq $o.target) "${w}: its newest version shares the first file's copy"
    Change $fx $p2 $kind; Remove-Item $p2; $s=Entries (Scan $fx)
    Check (Holds (At $s $p2) $o) "${w}: the newest one is listed"
    $m=Msg (Restore $fx @(At $s $p2)) 'restored'
    Check ($m.restored -eq 1 -and (Text $p2) -ceq $text) "${w}: the newest one is put back"
  }
  }

  if(Mine 3){
  '# the old name of a handed over copy is forgotten'
  $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $q=Join-Path $fx.src 'b.txt'; $text=Text $p; $o=At (Prepare $fx) $p
  Move-Item $p $q; $null=Scan $fx; Put $p $text; $r=Scan $fx; $s=Entries $r; $x=At $s $p
  Check ($x -and $x.category -eq 'Review' -and $x.reason -eq 'Exact duplicate' -and !$x.verified -and @($s).Count -eq 2) 'a new file with the same bytes at the old name of a renamed file is listed as Exact duplicate'
  Check ((Msg $r 'done').skips -eq 0) "it is not counted as skipped (skips=$((Msg $r 'done').skips))"
  Remove-Item $q; $s=Entries (Scan $fx); $x=At $s $q
  Check ($x.removed -and $x.verified -and $x.target -eq $o.target -and $x.hash -eq $o.hash -and (Test-Path (CopyOf $fx $x))) 'the renamed file, deleted, stays Backup only with its copy'

  $fx=New-Fx 'i.txt'; $p=Join-Path $fx.src 'i.txt'; $p1=Join-Path $fx.src 'i (1).txt'; $text=Text $p; $o=At (Prepare $fx) $p
  Remove-Item $p; $null=Scan $fx; Put $p 'newer, never backed up'; $s=Entries (Scan $fx)
  $m=Msg (Restore $fx @($s|Where-Object{$_.removed})) 'restored'
  Check ($m.restored -eq 1 -and (Text $p1) -ceq $text) 'put back beside a never backed up newer file takes a numbered name'
  Remove-Item $p; $s=Entries (Scan $fx); $x=At $s $p1
  Check (@($s).Count -eq 1 -and $x.verified -and !$x.removed -and $x.target -eq $o.target) "deleting the newer file leaves no phantom entry on the old copy (entries: $((@($s)|ForEach-Object{(Split-Path $_.path -Leaf)+' removed='+$_.removed}) -join '; '))"
  }

  if(Mine 2){
  '# held file with history in an old spelling, moved then deleted'
  $fx=New-Fx 'N.txt'; $p=Join-Path $fx.src 'N.txt'; $o=At (Prepare $fx) $p
  $x=At (Load $fx) $p; $x.category='Review';$x.reason='Manual'; $null=Edit $fx $x; $null=Scan $fx
  $stale=In-Catalog $fx {
    foreach($row in (Sql 'SELECT source FROM items')){ Sql 'UPDATE items SET source=? WHERE source=?' @($row[0].Replace('N.txt','n.txt'),$row[0]) |Out-Null }
    @((Sql 'SELECT source FROM items')|Where-Object{$_[0].EndsWith('n.txt',[StringComparison]::Ordinal)}).Count
  }
  $held=At (Load $fx) $p; $q=Join-Path $fx.src 'm.txt'; Move-Item $p $q; $null=Scan $fx; Remove-Item $q
  $s=Entries (Scan $fx); $x=@($s)[0]
  Check ($stale -ge 1 -and !$held.verified -and @($s).Count -eq 1 -and $x.removed -and $x.target -eq $o.target) 'it is still Backup only with its target'
  }

  if(Mine 22){
  '# a rename scan that stops halfway'
  # A folder is renamed and the scan taking over its copies fails, is killed or is cancelled; the rename is undone.
  $fx=Trip-Fx 8; $trip=Join-Path $fx.src 'Trip'; $trip2=Join-Path $fx.src 'Trip2'
  Check ($fx.targets.Count -eq 8 -and $fx.held.category -eq 'Review' -and @(Backups $fx).Count -eq 8) 'fixture: a backed up folder with one file held'
  # A scan that fails while saving the list, after every take-over is decided.
  $null=In-Catalog $fx { Sql "CREATE TRIGGER stop_save BEFORE INSERT ON desktop_files BEGIN SELECT RAISE(ABORT,'stopped'); END" }
  Rename-Item $trip 'Trip2'; $r=Scan $fx
  $null=In-Catalog $fx { Sql 'DROP TRIGGER stop_save' }
  Check ((Err $r) -ne '') 'fixture: the scan of the renamed folder fails while saving the list'
  Rename-Item $trip2 'Trip'; $s=Entries (Scan $fx)
  Check (All-Back $fx $s) 'failed scan, rename undone: every file is Verified on its copy'
  Remove-Item $trip -Recurse; $s=Entries (Scan $fx)
  Check (All-Listed $fx $s) 'failed scan, rename undone, deleted: every file is Backup only, the held one too'

  foreach($how in 'killed','cancelled'){
    $fx=Trip-Fx 20; $trip=Join-Path $fx.src 'Trip'; $trip2=Join-Path $fx.src 'Trip2'
    # How long a rename scan takes, to stop the next ones at points along it.
    Rename-Item $trip 'Trip2'; $null=Stop-Scan $fx 'left to finish' 0; $whole=$script:span
    Rename-Item $trip2 'Trip'; $null=Scan $fx
    $stopped=0; $bad=@()
    foreach($at in 0,0,0.25,0.5,0.75){
      Rename-Item $trip 'Trip2'
      if(Stop-Scan $fx $how ([int]($whole*$at))){$stopped++}
      Rename-Item $trip2 'Trip'; $s=Entries (Scan $fx)
      if(!(All-Back $fx $s)){ $bad+="at $at" }
    }
    Check ($stopped -ge 2) "fixture: the rename scan was $how before it finished ($stopped of 5)"
    Check ($bad.Count -eq 0) "scan $how at several moments, rename undone: every file is Verified each time (lost at: $($bad -join ', '))"
    Remove-Item $trip -Recurse; $s=Entries (Scan $fx)
    Check (All-Listed $fx $s) "scan $how at several moments, then deleted: every file is Backup only, the held one too"
  }
  }

  if(Mine 6){
  '# rows shared with a renamed file, and its older versions'
  # R-49: the returning original must not take the row that the new file at its old name relies on.
  $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $c=Join-Path $fx.src 'c.txt'; $text1=Text $p; $o=At (Prepare $fx) $p
  Move-Item $p "$($fx.base)\aside"; $null=Scan $fx
  $v2=Version $fx $p 'the second a'; Put $p $text1; $null=Scan $fx
  Move-Item "$($fx.base)\aside" $c; $null=Scan $fx; $s=Entries (Scan $fx); $x=At $s $p
  Check ($v2.verified -and (Held $x $o) -and (Held (At $s $c) $o)) "the file back at the old name and the returned original are both Verified on the shared copy ($($x.category)/$($x.reason))"
  Put $c 'c, edited'; $null=BackUp $fx (Entries (Scan $fx)); $s=Entries (Scan $fx)
  Check (Held (At $s $p) $o) 'after the other one is edited and backed up it still holds that copy'
  Remove-Item $p; $s=Entries (Scan $fx); $x=At $s $p
  Check ($x.removed -and $x.target -eq $o.target -and $x.hash -eq $o.hash) 'deleted, it is listed with its newest version'
  $m=Msg (Restore $fx @($x)) 'restored'
  Check ($m.restored -eq 1 -and (Text $p) -ceq $text1) 'and restores those bytes'

  # R-50: older versions follow a renamed file.
  $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $c=Join-Path $fx.src 'c.txt'; $text1=Text $p; $o=At (Prepare $fx) $p
  $v2=Version $fx $p 'the second version'; Move-Item $p $c; $null=Scan $fx
  Put $c 'edited, never backed up'; $null=Scan $fx; Remove-Item (CopyOf $fx $v2),$c; $s=Entries (Scan $fx); $x=At $s $c
  Check ($v2.target -ne $o.target -and @($s).Count -eq 1 -and $x.removed -and $x.target -eq $o.target -and $x.hash -eq $o.hash) 'renamed, newest copy missing, deleted: the intact older version is listed'
  $m=Msg (Restore $fx @($x)) 'restored'
  Check ($m.restored -eq 1 -and (Text $c) -ceq $text1) 'the older version restores its own bytes'
  }

  if(Mine 4){
  '# names passed on or swapped between two scans'
  foreach($case in 'passed on','swapped'){
    $fx=New-Fx 'a.txt','b.txt'; $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'b.txt'; $c=Join-Path $fx.src 'c.txt'
    $textA=Text $a; $textB=Text $b; $e=Prepare $fx; $oa=At $e $a; $ob=At $e $b
    if($case -eq 'passed on'){ Move-Item $b $c; Move-Item $a $b; $newA=$b; $newB=$c }
    else{ $t=Join-Path $fx.src 't.tmp'; Move-Item $a $t; Move-Item $b $a; Move-Item $t $b; $newA=$b; $newB=$a }
    $null=Scan $fx; $s=Entries (Scan $fx)
    Check (@($s).Count -eq 2 -and (Held (At $s $newA) $oa) -and (Held (At $s $newB) $ob) -and @(Backups $fx).Count -eq 2) "names ${case}: each content keeps its own copy, with no second physical copy"
    Remove-Item $newA,$newB; $s=Entries (Scan $fx)
    $xa=At $s $newA; $xb=At $s $newB
    Check (@($s).Count -eq 2 -and $xa.removed -and $xa.target -eq $oa.target -and $xb.removed -and $xb.target -eq $ob.target) "names ${case}, deleted: both are Backup only on their own copies"
    $m=Msg (Restore $fx $s) 'restored'
    Check ($m.restored -eq 2 -and (Text $newA) -ceq $textA -and (Text $newB) -ceq $textB) "names ${case}: both restore their own bytes"
  }
  }

  if(Mine 4){
  '# a held or changed file moves while a new file takes its name'
  foreach($kind in 'held','edited'){
    $fx=New-Fx 'a.txt'; $p=Join-Path $fx.src 'a.txt'; $q=Join-Path $fx.src 'm.txt'; $text=Text $p; $o=At (Prepare $fx) $p
    Change $fx $p $kind; Move-Item $p $q; Put $p 'a new file, never backed up'; $null=Scan $fx
    Remove-Item $p,$q; $s=Entries (Scan $fx); $x=At $s $q
    Check ($x.removed -and $x.target -eq $o.target -and $x.hash -eq $o.hash) "$kind file moved, both deleted: the moved one is Backup only with its copy"
    Check (@($s).Count -eq 1) "$kind file moved, both deleted: the new file leaves no entry"
    $m=Msg (Restore $fx @($x)) 'restored'
    Check ($m.restored -eq 1 -and (Text $q) -ceq $text) "$kind file moved: it restores its own bytes"
  }
  }

  if(Mine 19){
  '# an old name taken in another case in the same scan'
  # R-51: the folder of a backed-up file is renamed, and a new one takes its name in another case before the scan.
  foreach($names in @('docs','Docs'),@($ae,$AE2)){
    foreach($kind in 'held','edited','verified'){
      $w="$($names[0]) to $($names[1]), $kind"
      $fx=New-Fx "$($names[0])\h.txt"; $p=Join-Path $fx.src "$($names[0])\h.txt"; $q=Join-Path $fx.src 'docs-old\h.txt'; $new=Join-Path $fx.src "$($names[1])\h.txt"
      $text=Text $p; $o=At (Prepare $fx) $p
      if($kind -ne 'verified'){ Change $fx $p $kind }
      Move-Item (Split-Path $p) (Split-Path $q); Put $new 'a new file under the old name'; $null=Scan $fx
      if($kind -eq 'verified'){
        $null=BackUp $fx (Entries (Scan $fx)); $s=Entries (Scan $fx); $y=At $s $new
        Check ((Held (At $s $q) $o) -and $y.verified -and $y.target -ne $o.target -and @(Backups $fx).Count -eq 2) "${w}: both backed up, two copies"
        Remove-Item $q,$new; $s=Entries (Scan $fx)
        Check (@($s).Count -eq 2 -and (Holds (At $s $q) $o) -and (Holds (At $s $new) $y)) "${w}: both deleted, each is Backup only on its own copy"
        $m=Msg (Restore $fx $s) 'restored'
        Check ($m.restored -eq 2 -and (Text $q) -ceq $text -and (Text $new) -ceq 'a new file under the old name') "${w}: both restore their own bytes"
      }else{
        Remove-Item $q; $s=Entries (Scan $fx); $x=At $s $q
        Check (Holds $x $o) "${w}: the moved file, deleted, is Backup only with its own copy"
        Remove-Item $new; $s=Entries (Scan $fx)
        Check (@($s).Count -eq 1 -and (Holds (At $s $q) $o)) "${w}: the new file, deleted, leaves no entry on the other file's copy"
        $m=Msg (Restore $fx @(At $s $q)) 'restored'
        Check ($m.restored -eq 1 -and (Text $q) -ceq $text) "${w}: the moved file restores its own bytes"
      }
    }
  }
  # An edited file takes, in another case, the name another file was renamed away from.
  foreach($names in @('a.txt','A.txt'),@("$ae.txt","$AE2.txt")){
    $w="$($names[0]) to b.txt, c.txt to $($names[1])"
    # c.txt is backed up first: the older rows are what a wrong take would pick up.
    $fx=New-Fx 'c.txt'; $null=Prepare $fx; Put (Join-Path $fx.src $names[0]) 'the a file'; $a=Join-Path $fx.src $names[0]; $b=Join-Path $fx.src 'b.txt'; $c=Join-Path $fx.src 'c.txt'; $taken=Join-Path $fx.src $names[1]
    $textA=Text $a; $textC=Text $c; $null=BackUp $fx (Entries (Scan $fx)); $e=Load $fx; $oa=At $e $a; $oc=At $e $c
    Change $fx $c 'edited'; Move-Item $a $b; Move-Item $c $taken; $null=Scan $fx
    Remove-Item $taken; $s=Entries (Scan $fx)
    Check ((Holds (At $s $taken) $oc) -and (Held (At $s $b) $oa)) "${w}, deleted: listed with c's own copy, b.txt keeps a's"
    $m=Msg (Restore $fx @(At $s $taken)) 'restored'
    Check ($m.restored -eq 1 -and (Text $taken) -ceq $textC -and (Text $b) -ceq $textA) "${w}: restores c's bytes"
  }
  }

  if(Mine 1){
  '# error messages do not quote paths'
  $fx=New-Fx 'sub\a.txt'; $dir=Join-Path $fx.src 'sub'; New-Item -ItemType Directory (Join-Path $dir '.burrowstandalone')|Out-Null
  $r=Run (Req $fx 'standalone' @{path=$dir;enable=$true})
  Check ((Err $r) -ceq "A file or folder couldn't be read or changed. Check that it isn't in use and that you have access, then try again.") "an error from an open catalog that quotes a path is replaced (got: $(Err $r))"
  }

  if(Mine 15){
  '# source drive removed during a scan'
  $used=@([IO.DriveInfo]::GetDrives()|ForEach-Object{$_.Name.Substring(0,1)})
  $base=Join-Path $tmp 'lost'; $names=1..250|ForEach-Object{"f$_.txt"}
  foreach($n in $names){Put "$base\drive\src\$n" $n}
  New-Item -ItemType Directory "$base\root"|Out-Null
  # Another run may take a letter between the check and subst, so try them until one is ours.
  $letter=$null
  foreach($l in 'Z','Y','X','W','V','U','T','S','R','Q'){
    if($used -contains $l -or (Test-Path "${l}:\")){continue}
    subst "${l}:" "$base\drive" |Out-Null
    if(!$LASTEXITCODE){$letter=$l;break}
  }
  if(!$letter){throw 'no free drive letter for subst'}
  $mapped=$true
  try{
    $fx=@{base=$base;src="${letter}:\src";root="$base\root";sources=@("${letter}:\src")}
    $e=Prepare $fx
    Check (@($e|Where-Object{$_.verified}).Count -eq 250) 'fixture: 250 files on the substituted drive are backed up'
    $w=Start-Engine (Req $fx 'scan'); $lines=@()
    try{
      while($null -ne ($line=$w.p.StandardOutput.ReadLine())){
        $lines+=$line
        if($mapped -and $line -match '"kind":"progress","index":([0-9]+)' -and [int]$Matches[1] -ge 20){
          $w.in.WriteLine('pause'); Start-Sleep -Milliseconds 700
          subst "${letter}:" /D |Out-Null; $mapped=$false
          $w.in.WriteLine('resume')
        }
      }
    }finally{ if(!$w.p.HasExited){$w.p.Kill()}; $w.in.Close() }
    $r=@($lines|ForEach-Object{$_|ConvertFrom-Json}); $s=Entries $r; $done=Msg $r 'done'
    Check (!$mapped -and $done -and $done.errors -gt 0) "fixture: the drive went away while files were still unread (errors=$($done.errors))"
    Check (@($done.missing|ForEach-Object{$_.TrimEnd('\')}) -contains "${letter}:\src") 'the source lost during the scan is reported missing'
    Check (@($s).Count -eq 250 -and @($s|Where-Object{$_.removed}).Count -eq 0 -and @($s|Where-Object{$_.verified -and $_.target}).Count -eq 250) "every entry of the lost source stays as it was (listed=$(@($s).Count) removed=$(@($s|Where-Object{$_.removed}).Count))"
  }finally{ if($mapped){subst "${letter}:" /D |Out-Null} }
  }
  if(Mine 8){
  '# R-53: a file renamed to a name just freed keeps the decisions made on it'
  # Windows gives such a file that name's old creation time, which is part of its identity. True when it did.
  function Take-Name($from,$to,$created){
    if(!(Test-Path -LiteralPath $to)){ Put $to 'a passing file' }
    (Get-Item -LiteralPath $to).CreationTimeUtc=$created
    Remove-Item -LiteralPath $to; Move-Item -LiteralPath $from -Destination $to
    (Get-Item -LiteralPath $to).CreationTimeUtc -eq $created
  }
  $then=[datetime]::SpecifyKind([datetime]'2001-02-03T04:05:06',[DateTimeKind]::Utc)
  function Held-By-Hand($x){ $x -and $x.category -eq 'Review' -and $x.reason -eq 'Manual' -and $x.manual -and !$x.verified }

  $fx=New-Fx 'a.txt','b.txt'; $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'b.txt'; $content=Sha $a
  $x=At (Entries (Scan $fx)) $a; $x.category='Review';$x.reason='Manual'; $null=Edit $fx $x
  Check (Take-Name $a $b $then) 'setup: the renamed file took the creation time of the name it got'
  $s=Entries (Scan $fx); $y=At $s $b
  Check ($y.identity -ne $x.identity -and $y.hash -eq $content) 'setup: the held file has another identity under its new name'
  Check (Held-By-Hand $y) "held, never backed up, renamed to a freed name: stays on hold [$($y.category)/$($y.reason)]"

  $null=Copy-Files $fx @($s|Where-Object{$_.category -ne 'Review'})
  Check (@(Backups $fx|Where-Object{(Sha $_.FullName) -eq $content}).Count -eq 0) 'held, renamed to a freed name: a backup does not copy it'
  $y=At (Entries (Scan $fx)) $b
  Check (Held-By-Hand $y) "held, renamed to a freed name: still on hold after another scan [$($y.category)/$($y.reason)]"
  # The user approves it under the new name; then it goes back to the first name, with the identity it was held under.
  $y.category='Documents';$y.reason='Manual'; $null=Edit $fx $y; $null=Scan $fx
  Check (Take-Name $b $a $then.AddYears(2)) 'setup: renamed again to a freed name'
  $z=At (Entries (Scan $fx)) $a
  Check ($z.category -eq 'Documents' -and $z.reason -eq 'Manual') "held, approved under another name, renamed again: the approval stays [$($z.category)/$($z.reason)]"

  # The same, back to exactly the identity the old decision was saved under: the newest decision wins, either way.
  foreach($first in 'Review','Documents'){
    $last=if($first -eq 'Review'){'Documents'}else{'Review'}
    $fx=New-Fx 'a.txt','b.txt'; $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'b.txt'
    (Get-Item -LiteralPath $a).CreationTimeUtc=$then
    $x=At (Entries (Scan $fx)) $a; $x.category=$first;$x.reason='Manual'; $null=Edit $fx $x
    $null=Take-Name $a $b $then.AddYears(1)
    $y=At (Entries (Scan $fx)) $b; $y.category=$last;$y.reason='Manual'; $null=Edit $fx $y
    $null=Take-Name $b $a $then
    $z=At (Entries (Scan $fx)) $a
    Check ($z.identity -eq $x.identity -and $y.identity -ne $x.identity) "setup: $first then $last, the file is back at its first identity"
    Check ($z.category -eq $last) "$first, then $last under another name, then the first name again: $last stays [$($z.category)/$($z.reason)]"
  }

  # Display name, tags, collections and category, never backed up.
  $fx=New-Fx 'a.txt','b.txt'; $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'b.txt'
  $o=At (Entries (Scan $fx)) $a; $o.alias='nice.txt';$o.tags='beach';$o.collections=@('Trip');$o.category='Images';$o.reason='Manual'; $null=Edit $fx $o
  $null=Take-Name $a $b $then
  $y=At (Entries (Scan $fx)) $b
  Check (Same-Decisions $y $o) "renamed to a freed name: display name, tags, collections and category stay [$($y.alias)|$($y.tags)|$(@($y.collections) -join ',')|$($y.category)]"

  # Other bytes under the old number are another matter: an edited file does not take the hold.
  $fx=New-Fx 'a.txt'; $a=Join-Path $fx.src 'a.txt'
  $x=At (Entries (Scan $fx)) $a; $x.category='Review';$x.reason='Manual'; $null=Edit $fx $x
  Rename-Item -LiteralPath $a 'n.txt'; $edited=Join-Path $fx.src 'n.txt'; Put $edited 'other contents now'
  Check ((At (Entries (Scan $fx)) $edited).category -eq 'Documents') 'renamed and edited: the hold was for the old bytes only'

  $fx=New-Fx 'a.txt','b.txt'; $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'b.txt'
  $x=At (Entries (Scan $fx @{check='quick'})) $a; $x.category='Review';$x.reason='Manual'; $null=Edit $fx $x
  $null=Take-Name $a $b $then
  $y=At (Entries (Scan $fx @{check='quick'})) $b
  Check (Held-By-Hand $y) "scans with the quick video check: held, renamed to a freed name, stays on hold [$($y.category)/$($y.reason)]"

  # R-59: a deleted original has the same file number and hash as the renamed file. Its tag or category must not
  # count as newer than a hold put on the file that is there.
  foreach($decision in 'tag','category'){ foreach($name in 'a just-freed name','a plain name'){
    $w="deleted original with a $decision, renamed to $name"
    $fx=New-Fx 'b.txt'; $b=Join-Path $fx.src 'b.txt'; $c=Join-Path $fx.src 'c.txt'; $d=Join-Path $fx.src 'd.txt'
    $x=At (Entries (Scan $fx)) $b
    if($decision -eq 'tag'){$x.tags='beach'}else{$x.category='Images';$x.reason='Manual'}
    $null=Edit $fx $x; $x=At (Prepare $fx) $b; Remove-Item -LiteralPath (CopyOf $fx $x)
    if($name -eq 'a plain name'){ Move-Item -LiteralPath $b $c }else{ $null=Take-Name $b $c $then }
    $s=Entries (Scan $fx); $y=At $s $c
    Check ($y -and @($s|Where-Object{$_.removed -and $_.hash -eq $x.hash}).Count -eq 1) "setup: ${w}: the old name is listed as a deleted original"
    $y.category='Review';$y.reason='Manual'; $null=Edit $fx $y; $null=Scan $fx
    Move-Item -LiteralPath $c $d
    $s=Entries (Scan $fx); $z=At $s $d
    Check (Held-By-Hand $z) "${w}, held, renamed again: stays on hold [$($z.category)/$($z.reason)]"
    $null=Copy-Files $fx @($s|Where-Object{!$_.removed -and $_.category -ne 'Review'})
    Check (@(Backups $fx).Count -eq 0) "${w}, held, renamed again: a backup copies nothing [$(@(Backups $fx).Count)]"
  } }
  }

  if(Mine 14){
  '# R-52: b.txt to c.txt, a.txt to b.txt, while one of them cannot be read'
  function Detour-Fx($decide){
    $fx=New-Fx 'a.txt','b.txt'; $fx.a=Join-Path $fx.src 'a.txt'; $fx.b=Join-Path $fx.src 'b.txt'; $fx.c=Join-Path $fx.src 'c.txt'
    $fx.old=Join-Path $fx.src 'b (deleted original).txt'
    $null=Prepare $fx
    if($decide){ & $decide $fx }
    $fx.oa=At (Load $fx) $fx.a; $fx.ob=At (Load $fx) $fx.b
    Move-Item -LiteralPath $fx.b $fx.c; Move-Item -LiteralPath $fx.a $fx.b
    $fx
  }
  function Scan-Holding($fx,$path){ $h=Lock $path; try{ Entries (Scan $fx) }finally{ $h.Dispose() } }
  function Leftovers($s){ @($s|Where-Object{$_.path -like '*(deleted original*'}).Count }
  function Copy-Is($fx,$e){ $e.target -and (Test-Path -LiteralPath (CopyOf $fx $e)) -and (Sha (CopyOf $fx $e)) -eq $e.hash }
  function Settled($fx,$s,$w){
    $c=At $s $fx.c; $b=At $s $fx.b
    Check ($c -and !$c.removed -and $c.verified -and $c.target -eq $fx.ob.target -and (Copy-Is $fx $c)) "${w}: c.txt is listed verified with the original copy [$($c.category)/$($c.reason) verified=$($c.verified) $($c.target)]"
    Check ($b -and $b.hash -eq $fx.oa.hash -and $b.verified -and (Copy-Is $fx $b)) "${w}: b.txt is what a.txt was, with its copy"
    Check ((Leftovers $s) -eq 0 -and @($s).Count -eq 2) "${w}: no deleted original is left over [$(@($s|ForEach-Object{Split-Path $_.path -Leaf}) -join ', ')]"
  }

  $fx=Detour-Fx $null
  $s=Scan-Holding $fx $fx.c; $r=At $s $fx.old
  Check ($r -and $r.removed -and $r.verified -and $r.hash -eq $fx.ob.hash -and $r.target -eq $fx.ob.target -and (Copy-Is $fx $r)) "c.txt locked: b.txt's entry stays listed as a deleted original with its copy"
  $s=Entries (Scan $fx)
  Settled $fx $s 'c.txt locked, then unlocked'
  Check ((At $s $fx.c).category -eq 'Documents' -and (At $s $fx.c).reason -notmatch 'duplicate') 'c.txt locked, then unlocked: c.txt is not held as a duplicate'
  Settled $fx (Entries (Scan $fx)) 'one scan later'
  Remove-Item -LiteralPath $fx.c; $x=At (Entries (Scan $fx)) $fx.c
  Check ($x.removed -and $x.verified -and $x.target -eq $fx.ob.target -and (Copy-Is $fx $x)) 'c.txt deleted afterwards: still listed through its copy'

  $fx=Detour-Fx $null
  $null=Scan-Holding $fx $fx.c; $s=Scan-Holding $fx $fx.c; $r=At $s $fx.old
  Check ($r -and $r.removed -and $r.verified -and $r.target -eq $fx.ob.target -and (Leftovers $s) -eq 1) 'c.txt locked for two scans: one deleted original, with its copy'
  Remove-Item -LiteralPath $fx.c; $s=Entries (Scan $fx); $r=At $s $fx.old
  Check ($r -and $r.removed -and $r.target -eq $fx.ob.target -and (Copy-Is $fx $r)) 'c.txt deleted before any scan could read it: the copy stays listed'

  $fx=Detour-Fx $null
  $copy=CopyOf $fx $fx.ob
  $s=Scan-Holding $fx $copy
  Check (@($s|Where-Object{$_.hash -eq $fx.ob.hash}).Count -ge 1 -and (Sha $copy) -eq $fx.ob.hash) "b.txt's copy locked: b.txt's bytes stay listed, the copy is untouched"
  Settled $fx (Entries (Scan $fx)) "b.txt's copy locked, then free"
  Remove-Item -LiteralPath $fx.c; $x=At (Entries (Scan $fx)) $fx.c
  Check ($x.removed -and $x.target -eq $fx.ob.target -and (Copy-Is $fx $x)) "b.txt's copy locked, later c.txt deleted: still listed through its copy"

  '# R-52: decisions and holds come through'
  $fx=Detour-Fx { param($fx) $null=Decide $fx $fx.b }
  $null=Scan-Holding $fx $fx.c; $c=At (Entries (Scan $fx)) $fx.c
  Check ((Same-Decisions $c $fx.ob) -and $c.verified -and $c.target -eq $fx.ob.target) "c.txt locked, then unlocked: display name, tags, collections and category stay [$($c.alias)|$($c.tags)|$(@($c.collections) -join ',')|$($c.category)]"
  $fx=Detour-Fx { param($fx) Change $fx $fx.b 'held' }
  $null=Scan-Holding $fx $fx.c; $s=Entries (Scan $fx); $c=At $s $fx.c
  Check ($c.category -eq 'Review' -and $c.reason -eq 'Manual' -and $c.manual) "held after its backup, c.txt locked, then unlocked: stays on hold [$($c.category)/$($c.reason)]"

  '# R-52: an ordinary replacement makes no extra entry'
  foreach($locked in $false,$true){
    $fx=New-Fx 'a.txt','b.txt','other.txt'; $b=Join-Path $fx.src 'b.txt'; $null=Prepare $fx
    Remove-Item -LiteralPath $b; Put $b 'a different file under the old name'
    $h=if($locked){Lock (Join-Path $fx.src 'other.txt')}
    try{ $s=Entries (Scan $fx) }finally{ if($h){$h.Dispose()} }
    $w=if($locked){'with an unrelated file locked'}else{'nothing locked'}
    Check ((Leftovers $s) -eq 0 -and @($s).Count -eq 3) "b.txt replaced by another file, ${w}: no extra entry [$(@($s|ForEach-Object{Split-Path $_.path -Leaf}) -join ', ')]"
  }
  }

  if(Mine 2){
  '# file numbers of locked files, and the video check setting'
  $asm=[Reflection.Assembly]::LoadFrom($exe); $flags=[Reflection.BindingFlags]'Static,Public,NonPublic'
  $identity=$asm.GetType('Library').GetMethod('Identity',$flags,$null,[type[]]@([string]),$null)
  $fx=New-Fx 'a.txt'; $a=Join-Path $fx.src 'a.txt'
  $listed=(At (Entries (Scan $fx)) $a).identity
  $free=$identity.Invoke($null,[object[]]@([string]$a))
  $h=Lock $a; try{ $held=$identity.Invoke($null,[object[]]@([string]$a)) }finally{ $h.Dispose() }
  Check ($free -and $free -eq $listed) 'identity by path is the identity a scan records'
  Check ($held -eq $free) 'identity by path is read while the file is locked'
  Check ($identity.Invoke($null,[object[]]@([string](Join-Path $fx.src 'none.txt'))) -eq '') 'identity of a missing file is empty'
  $engine=$asm.GetType('Engine'); $request=$engine.GetNestedType('Request',[Reflection.BindingFlags]'Public,NonPublic')
  $level=$engine.GetMethod('Level',$flags)
  $wrong=@(foreach($case in @(@('',2),@($null,2),@('quick',1),@('balanced',2),@('thorough',3),@('QUICK',2),@('nonsense',2))){
    $r=[Activator]::CreateInstance($request,$true); $request.GetField('check').SetValue($r,$case[0])
    $got=$level.Invoke($null,[object[]]@($r)); if($got -ne $case[1]){"$($case[0])->$got"} })
  Check ($wrong.Count -eq 0) "video check: quick 1, thorough 3, anything else balanced [$($wrong -join ' ')]"
  $r=[Activator]::CreateInstance($request,$true)
  Check ($r.check -eq '' -and !$r.quick -and !$r.retry) 'a request without these fields asks for a full, balanced scan'
  }
  # --- the minute check (probe) and the quick scan it starts
  # Files changed or made in the last 30 s count as still being written, so they are dated instead of waited for.
  function Age($path,$minutes=60){ $then=(Get-Date).ToUniversalTime().AddMinutes(-$minutes); [IO.File]::SetCreationTimeUtc($path,$then); [IO.File]::SetLastWriteTimeUtc($path,$then) }
  function Aged-Fx([string[]]$files){ $fx=New-Fx $files; foreach($f in $files){ Age (Join-Path $fx.src $f) 120 }; $fx }
  function Look($fx,$extra=@{}){ $r=Run (Req $fx 'probe' $extra); if(Err $r){throw "probe: $(Err $r)"}; Msg $r 'probe' }
  function Is($p,$fresh,$changed,$gone){
    $p.fresh -eq $fresh -and $p.changed -eq $changed -and $p.gone -eq $gone -and $p.found -eq ($fresh+$changed+$gone) -and
      $(if($p.found){$p.print -match '^[0-9A-F]{64}$'}else{$p.print -eq ''})
  }
  function Show($p){ "found=$($p.found) fresh=$($p.fresh) changed=$($p.changed) gone=$($p.gone)" }
  function Quick($fx){ $r=Scan $fx @{quick=$true}; if(Err $r){throw "quick scan: $(Err $r)"}; Entries $r }
  # Other bytes of the same length under the same modified time, in the same file.
  function Sneak($path){ $then=[IO.File]::GetLastWriteTimeUtc($path); $text=[IO.File]::ReadAllText($path); [IO.File]::WriteAllText($path,('#'*$text.Length)); [IO.File]::SetLastWriteTimeUtc($path,$then) }

  if(Mine 8){
  '# probe: new, edited and missing files'
  $script:n=1000  # an earlier block may have left a string in $n, which is this counter
  $fx=Aged-Fx 'a.txt','b.txt'; $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'b.txt'; $new=Join-Path $fx.src 'n.txt'
  $null=Scan $fx
  $p=Look $fx; Check (Is $p 0 0 0) "nothing changed: nothing found [$(Show $p)]"
  Put $new 'new'
  $p=Look $fx; Check (Is $p 0 0 0) "a file just written waits [$(Show $p)]"
  [IO.File]::SetLastWriteTimeUtc($new,(Get-Date).ToUniversalTime().AddHours(-1))
  $p=Look $fx; Check (Is $p 0 0 0) "a file just made with an old date, as a copy is, waits [$(Show $p)]"
  Age $new
  $p=Look $fx; $first=$p.print; Check (Is $p 1 0 0) "a new file at rest is found [$(Show $p)]"
  Check ((Look $fx).print -eq $first) 'the same changes give the same print'
  Put $a 'edited and longer'
  $p=Look $fx; Check ((Is $p 1 0 0) -and $p.print -eq $first) "a listed file just edited waits [$(Show $p)]"
  Age $a 40
  $p=Look $fx; Check ((Is $p 1 1 0) -and $p.print -ne $first) "a rested edit is found and changes the print [$(Show $p)]"
  $second=$p.print; Age $a 20
  Check ((Look $fx).print -ne $second) 'the same file edited again gives another print'
  Remove-Item -LiteralPath $b
  $p=Look $fx; Check (Is $p 1 1 1) "a deleted original is found as gone [$(Show $p)]"
  $null=Quick $fx
  $p=Look $fx; Check (Is $p 0 0 0) "after a quick scan nothing is left to find [$(Show $p)]"
  Move-Item -LiteralPath $a (Join-Path $fx.src 'moved.txt')
  $p=Look $fx; Check (Is $p 1 0 1) "a rename is one new and one gone [$(Show $p)]"

  $fx=Aged-Fx 'a.txt','keep.txt'; $a=Join-Path $fx.src 'a.txt'
  $null=Prepare $fx; Remove-Item -LiteralPath $a; $null=Scan $fx
  Check ((At (Load $fx) $a).removed) 'setup: the deleted original is listed as removed'
  $p=Look $fx; Check (Is $p 0 0 0) "a file already listed as removed is not gone again [$(Show $p)]"
  Put $a 'a.txt'; Age $a
  $p=Look $fx; Check (Is $p 1 0 0) "an original that came back counts as new [$(Show $p)]"

  '# probe: files the scan could not take'
  $fx=Aged-Fx 'ok.txt','locked.txt'; $locked=Join-Path $fx.src 'locked.txt'
  $h=Lock $locked
  try{
    $null=Scan $fx
    $p=Look $fx; Check (Is $p 0 0 0) "a rejected file is not found again [$(Show $p)]"
    $p=Look $fx @{retry=$true}; Check (Is $p 0 0 0) "retry leaves a file that still cannot be opened [$(Show $p)]"
  }finally{ $h.Dispose() }
  $p=Look $fx; Check (Is $p 0 0 0) "without retry a rejected file stays out after it is closed [$(Show $p)]"
  $p=Look $fx @{retry=$true}; Check (Is $p 1 0 0) "retry finds a rejected file that opens now [$(Show $p)]"
  }

  if(Mine 10){
  '# quick scan: unchanged files are not read'
  $script:n=2000  # an earlier block may have left a string in $n, which is this counter
  $fx=Aged-Fx 'a.txt','b.txt','c.txt'; $a=Join-Path $fx.src 'a.txt'; $b=Join-Path $fx.src 'b.txt'; $c=Join-Path $fx.src 'c.txt'
  $null=Prepare $fx; $was=Load $fx
  $h=Lock $a; try{ $r=Scan $fx @{quick=$true} }finally{ $h.Dispose() }
  $x=At (Entries $r) $a
  Check ((Err $r) -eq '' -and (Msg $r 'done').errors -eq 0 -and $x.hash -eq (At $was $a).hash -and $x.verified) "a locked unchanged file keeps its entry without being read [errors=$((Msg $r 'done').errors)]"
  Sneak $a
  $x=At (Quick $fx) $a
  Check ($x.hash -eq (At $was $a).hash) 'an edit that keeps size and time goes unnoticed by a quick scan'
  Check ((At (Entries (Scan $fx)) $a).hash -ne (At $was $a).hash) 'and a full scan notices it'
  Put $b 'much longer contents than before'; Age $b
  Put $c 'c.TXT'; Age $c 30
  $e=Quick $fx
  Check ((At $e $b).hash -ne (At $was $b).hash) 'a rested edit of another size is read'
  Check ((At $e $c).hash -ne (At $was $c).hash) 'a rested edit of the same size at another time is read'
  $old=(At $e $b).hash
  Put $b 'written just now'; $new=Join-Path $fx.src 'n.txt'; Put $new 'new just now'
  $e=Quick $fx
  Check ((At $e $b).hash -eq $old -and !(At $e $b).removed) 'a file just edited is left as it was'
  Check (!(At $e $new)) 'a new file just written is not listed yet'
  Age $b; Age $new
  $e=Quick $fx
  Check ((At $e $b).hash -ne $old -and (At $e $new)) 'both are taken once they rest'
  Remove-Item -LiteralPath $c
  Check ((At (Quick $fx) $c).removed) 'a quick scan notices a deleted original'

  $fx=Aged-Fx 'a.txt'; $a=Join-Path $fx.src 'a.txt'
  $x=At (Entries (Scan $fx)) $a; $x.alias='nice.txt'; $x.tags='beach'; $x.category='Review'; $x.reason='Manual'; $null=Edit $fx $x
  $x=At (Quick $fx) $a
  Check ($x.alias -eq 'nice.txt' -and $x.tags -eq 'beach' -and $x.category -eq 'Review' -and $x.manual) 'a quick scan keeps decisions made by hand'

  '# quick scan: exact duplicates'
  $fx=Aged-Fx 'b.txt'; $b=Join-Path $fx.src 'b.txt'; $null=Scan $fx
  $a=Join-Path $fx.src 'a.txt'; Copy-Item -LiteralPath $b $a; Age $a
  $e=Quick $fx
  Check ((At $e $a).reason -eq 'Exact duplicate' -and (At $e $b).category -ne 'Review') "a new file that repeats an old one is the duplicate, whatever its name [$((At $e $a).reason) | $((At $e $b).reason)]"
  $e=Quick $fx
  Check ((At $e $a).reason -eq 'Exact duplicate' -and (At $e $b).category -ne 'Review') 'and stays so at the next quick scan'
  Remove-Item -LiteralPath $b
  $x=At (Quick $fx) $a
  Check ($x.category -eq 'Documents') "once the file it repeats is gone it is no duplicate [$($x.category)/$($x.reason)]"
  $fx=Aged-Fx 'b.txt'; $b=Join-Path $fx.src 'b.txt'; $a=Join-Path $fx.src 'z.txt'; $null=Scan $fx
  Copy-Item -LiteralPath $b $a; Age $a; $null=Quick $fx
  Put $b 'the first one now says something else'; Age $b
  $x=At (Quick $fx) $a
  Check ($x.category -eq 'Documents') "once the file it repeats is edited it is no duplicate [$($x.category)/$($x.reason)]"

  '# quick scan: standalone folders'
  $fx=Aged-Fx 'pack\a.txt'; $a=Join-Path $fx.src 'pack\a.txt'; $null=Scan $fx
  Put (Join-Path $fx.src 'pack\.burrowstandalone') ''
  Check ([bool](At (Quick $fx) $a).group) 'a folder marked standalone since the last scan is picked up'
  }

  if(Mine 20){
  '# changed contents of a file kept private or on hold'
  $script:n=3000
  foreach($mode in 'quick','full'){
    $how=if($mode -eq 'quick'){@{quick=$true}}else{@{}}
    $fx=Aged-Fx 'ex-edit.txt','ex-swap.txt','held-edit.txt','held-swap.txt','wh-edit.txt','wh-swap.txt','approved.txt','dup1.txt','dup2.txt','pack\s.txt'
    function Of($name){ Join-Path $fx.src $name }
    Put (Of 'dup2.txt') (Text (Of 'dup1.txt')); Age (Of 'dup2.txt')
    $e=Entries (Scan $fx)
    $dup=@($e|Where-Object{$_.reason -eq 'Exact duplicate'}); Check ($dup.Count -eq 1 -and $dup[0].category -eq 'Review' -and !$dup[0].manual) "$mode setup: the scan holds one duplicate"
    $dup=$dup[0].path
    foreach($set in @(@('ex-edit.txt','Explicit'),@('ex-swap.txt','Explicit'),@('held-edit.txt','Review'),@('held-swap.txt','Review'),@('approved.txt','Generic'),@('pack\s.txt','Review'))){
      $x=At (Load $fx) (Of $set[0]); $x.category=$set[1]; $x.reason='Manual'; $r=Edit $fx $x; if(Err $r){throw "edit: $(Err $r)"}
    }
    foreach($name in 'wh-edit.txt','wh-swap.txt'){ $x=At (Load $fx) (Of $name); $x.withheld=$true; $r=Edit $fx $x; if(Err $r){throw "edit: $(Err $r)"} }
    $new=@{}
    foreach($name in 'ex-edit.txt','held-edit.txt','wh-edit.txt','approved.txt'){ $new[$name]="changed words of $name ($mode)"; Put (Of $name) $new[$name]; Age (Of $name) }
    foreach($name in 'ex-swap.txt','held-swap.txt','wh-swap.txt'){
      # Made while the old file still exists, so it cannot get the same file number.
      $new[$name]="another file called $name ($mode)"; $other=Join-Path (Split-Path $fx.src) "other-$name"; Put $other $new[$name]; Age $other
      Remove-Item -LiteralPath (Of $name); Move-Item -LiteralPath $other (Of $name)
    }
    Put $dup 'the duplicate now says something of its own'; Age $dup
    Put (Of 'pack\.burrowstandalone') ''; Put (Of 'pack\s.txt') 'changed inside a standalone folder'; Age (Of 'pack\s.txt')
    $r=Scan $fx $how; if(Err $r){throw "scan: $(Err $r)"}
    foreach($round in "$mode scan",'next full scan','second full scan'){
      $e=Entries $r
      $x=At $e (Of 'ex-edit.txt')
      Check ($x.category -eq 'Explicit') "$mode, $round`: an Explicit file edited in place stays Explicit [$($x.category)/$($x.reason)]"
      foreach($name in 'ex-swap.txt','held-edit.txt','held-swap.txt','wh-edit.txt','wh-swap.txt'){
        $x=At $e (Of $name)
        Check ($x.category -eq 'Review' -and $x.manual -and !$x.verified -and !$x.target) "$mode, $round`: $name waits in Review [$($x.category) manual=$($x.manual) verified=$($x.verified)]"
      }
      $x=At $e (Of 'approved.txt')
      Check ($x.category -eq 'Documents') "$mode, $round`: an approved file that changed is judged afresh [$($x.category)/$($x.reason)]"
      $x=At $e $dup
      Check ($x.category -eq 'Documents') "$mode, $round`: a file only the scanner held is judged afresh [$($x.category)/$($x.reason)]"
      $x=At $e (Of 'pack\s.txt')
      Check ($x.group -and $x.category -ne 'Review') "$mode, $round`: a standalone folder's file is left alone [$($x.category) group=$($x.group)]"
      if($round -ne 'second full scan'){ $r=Scan $fx }
    }
    # An ordinary (unrestricted) copy: one asked for a private file is refused, then every other ready file.
    $r=Copy-Files $fx @(At $e (Of 'ex-edit.txt'))
    Check ((Err $r) -ne '') "$mode`: an unrestricted copy of the edited Explicit file is refused [$(Err $r)]"
    $r=Copy-Files $fx @($e|Where-Object{$_.category -ne 'Review' -and $_.category -ne 'Explicit' -and !$_.group})
    $plain=@(Backups $fx|Where-Object{$_.FullName -notmatch '\\Explicit\\'}|ForEach-Object{Text $_.FullName})
    $leaked=@($new.Keys|Where-Object{$_ -ne 'approved.txt' -and $plain -contains $new[$_]})
    Check ($leaked.Count -eq 0) "$mode`: no ordinary copy of the new contents [$($leaked -join ',')]"
    Check ($plain -contains $new['approved.txt']) "$mode`: the approved file's new contents are copied [$(Err $r)]"
    $x=At (Load $fx) (Of 'ex-edit.txt'); $x.category='Review'; $x.reason='Manual review'; $r=Edit $fx $x
    Check ((Err $r) -eq '') "$mode`: the edited Explicit file can be unmarked [$(Err $r)]"
    $waiting='ex-edit.txt','ex-swap.txt','held-edit.txt','held-swap.txt','wh-edit.txt','wh-swap.txt'
    foreach($name in $waiting){
      $x=At (Load $fx) (Of $name); $x.category='Documents'; $x.reason='Documents'; $x.withheld=$false; $r=Edit $fx $x
      if(Err $r){throw "approve $name`: $(Err $r)"}
    }
    foreach($round in 'quick','full','full again'){
      $r=Scan $fx $(if($round -eq 'quick'){@{quick=$true}}else{@{}}); $e=Entries $r
      $bad=@($waiting|Where-Object{$x=At $e (Of $_); $x.category -ne 'Documents' -or $x.withheld})
      Check ($bad.Count -eq 0) "$mode`: the approval sticks over a $round scan [$($bad -join ',')]"
    }
    $r=Copy-Files $fx @($waiting|ForEach-Object{At $e (Of $_)})
    $plain=@(Backups $fx|Where-Object{$_.FullName -notmatch '\\Explicit\\'}|ForEach-Object{Text $_.FullName})
    $missed=@($waiting|Where-Object{$plain -notcontains $new[$_]})
    Check ($missed.Count -eq 0) "$mode`: approved files are copied [$($missed -join ',') $(Err $r)]"
  }
  }

  if(Mine 8){
  '# probe: files the user skipped or excluded are not tried again'
  $script:n=4000
  $fx=Aged-Fx 'ok.txt','listed.txt'; $null=Scan $fx
  $listed=Join-Path $fx.src 'listed.txt'; $new=Join-Path $fx.src 'new.txt'; $locked=Join-Path $fx.src 'locked.txt'
  Put $listed 'listed.txt changed and then excluded'; Age $listed
  Put $new 'never to be backed up'; Age $new
  Put $locked 'open in another program'; Age $locked
  # An exclusion is a catalog record of these bytes without a copy.
  In-Catalog $fx { foreach($p in $listed,$new){ Sql 'INSERT OR REPLACE INTO items(source,hash,target,tags,category) VALUES(?,?,?,?,?)' @($p,(Sha $p),'','','Files')|Out-Null } }
  $h=Lock $locked
  try{ $r=Scan $fx }finally{ $h.Dispose() }
  Check ((Msg $r 'done').skips -eq 2 -and (Msg $r 'done').errors -eq 1) "setup: two excluded, one unreadable [skips=$((Msg $r 'done').skips) errors=$((Msg $r 'done').errors)]"
  $p=Look $fx; Check (Is $p 0 0 0) "none is found without retry [$(Show $p)]"
  $p=Look $fx @{retry=$true}; Check (Is $p 1 0 0) "retry finds the file that failed, not the excluded ones [$(Show $p)]"

  $fx=Aged-Fx 'ok.txt'; $big=Join-Path $fx.src 'big.bin'; $f=[IO.File]::Create($big); $f.SetLength(300MB); $f.Close(); Age $big
  $w=Start-Engine (Req $fx 'scan'); $lines=@()
  try{
    while($null -ne ($line=$w.p.StandardOutput.ReadLine())){
      $lines+=$line; $j=$line|ConvertFrom-Json
      if($j.kind -eq 'progress' -and $j.skip -and $j.file -like 'Checking file*'){ $w.in.WriteLine("skip $($j.seq)") }
    }
  }finally{ if(!$w.p.HasExited){$w.p.Kill()}; $w.in.Close() }
  $r=@($lines|ForEach-Object{$_|ConvertFrom-Json})
  Check ((Msg $r 'done').skips -eq 1 -and !(At (Entries $r) $big)) "setup: the new big file was skipped [skips=$((Msg $r 'done').skips)]"
  $p=Look $fx @{retry=$true}; Check (Is $p 0 0 0) "retry does not bring back a file skipped by hand [$(Show $p)]"
  $e=Entries (Scan $fx)
  Check ([bool](At $e $big)) 'the next full scan takes it'
  }

}catch{
  "FAIL script stopped: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"; $script:fail++
}finally{
  if(Test-Path $tmp){Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue}
}
"checks: $script:count, failed: $script:fail$(if($Of -gt 1){" (part $Part of $Of)"})"
if($script:fail){exit 1}
