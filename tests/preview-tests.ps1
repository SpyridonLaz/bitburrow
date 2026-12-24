# Previews (the thumb command) and the "Detection is off" hold. Harmless drawn pictures in temp folders only.
# The engine is copied into temp folders, so each case chooses its own Models folder.
# Run after: .\build.ps1 -EngineOnly      Usage: powershell -NoProfile -File tests\preview-tests.ps1
# Cases that need the real models (Models\ in the repository root) are skipped, and say so, without them.
# -Part n -Of 2 runs one half; the halves can run side by side (1: previews, 2: withheld previews).
param([string]$Exe='',[int]$Part=1,[int]$Of=1)
$ErrorActionPreference='Stop'
if($Of -lt 1 -or $Of -gt 2 -or $Part -lt 1 -or $Part -gt $Of){throw 'Of is 1 or 2, Part between 1 and Of.'}
if(!$Exe){$Exe=Join-Path $PSScriptRoot '..\target\BitBurrow.Engine.exe'}
$Exe=(Resolve-Path $Exe).Path
$models=Join-Path $PSScriptRoot '..\Models'
$real=(Test-Path (Join-Path $models 'explicit.onnx')) -and (Test-Path (Join-Path $models 'motorcycles.onnx'))
$tmp=Join-Path ([IO.Path]::GetTempPath()) ("bb-preview-"+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp|Out-Null
Add-Type -AssemblyName System.Drawing
$utf8=New-Object Text.UTF8Encoding $false
$script:fail=0; $script:count=0; $script:n=0
function Check($ok,$name){ $script:count++; if($ok){"OK $name"}else{"FAIL $name";$script:fail++} }

# --- engine
function Run($engine,$req){
  $psi=New-Object Diagnostics.ProcessStartInfo $engine
  $psi.UseShellExecute=$false; $psi.CreateNoWindow=$true; $psi.RedirectStandardInput=$true; $psi.RedirectStandardOutput=$true
  $psi.StandardOutputEncoding=$utf8
  try{[Console]::InputEncoding=$utf8}catch{}
  $p=[Diagnostics.Process]::Start($psi)
  $in=New-Object IO.StreamWriter($p.StandardInput.BaseStream,$utf8); $in.AutoFlush=$true
  $in.WriteLine((ConvertTo-Json -InputObject $req -Depth 8 -Compress))
  $read=$p.StandardOutput.ReadToEndAsync()
  if(-not $read.Wait(120000)){ $p.Kill(); throw "engine timeout ($($req.cmd))" }
  $in.Close(); $p.WaitForExit()
  @($read.Result -split "`r?`n"|Where-Object{$_.Trim()}|ForEach-Object{$_|ConvertFrom-Json})
}
function New-Fx{
  $script:n++; $base=Join-Path $tmp "t$($script:n)"
  $fx=@{src=(Join-Path $base 'source');root=(Join-Path $base 'root');engine=''}
  New-Item -ItemType Directory $fx.src,$fx.root -Force|Out-Null
  $fx
}
function Req($fx,$cmd,$extra=@{}){ $r=@{cmd=$cmd;root=$fx.root;sources=@($fx.src);exclude=@();drop=@()}; foreach($k in $extra.Keys){$r[$k]=$extra[$k]}; Run $fx.engine $r }
function Err($r){ $m=@($r|Where-Object{$_.kind -eq 'error'})|Select-Object -Last 1; if($m){$m.message}else{''} }
function Entries($r){ @($r|Where-Object{$_.kind -eq 'entry'}|ForEach-Object{$_.data}) }
function At($entries,$name){ @($entries|Where-Object{(Split-Path $_.path -Leaf) -eq $name})|Select-Object -First 1 }
function Scan($fx){ $r=Req $fx 'scan'; if(Err $r){throw "scan: $(Err $r)"}; Entries $r }
function Edit($fx,$entry,$category){
  $entry.category=$category; $entry.reason='Manual'; $entry.manual=$true
  $r=Req $fx 'edit' @{files=@($entry);folders=@()}; if(Err $r){throw "edit: $(Err $r)"}; Entries $r
}
function Backup-Files($fx,$entries,$restricted){
  $r=Req $fx 'copy' @{files=@($entries|ForEach-Object{@{path=$_.path;hash=$_.hash;placement=$_.category}});destination='';restricted=$restricted}
  if(Err $r){throw "copy: $(Err $r)"}
}
# restricted defaults to what the desktop sends for this entry.
function Thumb($fx,$e,$restricted=$null,$hash=$null){
  if($null -eq $restricted){$restricted=$e.category -eq 'Explicit'}
  if($null -eq $hash){$hash=$e.hash}
  $r=Req $fx 'thumb' @{path=$e.path;hash=$hash;restricted=[bool]$restricted}
  $t=@($r|Where-Object{$_.kind -eq 'thumbnail'})|Select-Object -First 1
  $o=@{shown=[bool]$t;error=(Err $r);done=[bool]@($r|Where-Object{$_.kind -eq 'done'}).Count;w=0;h=0;red='';blue='';ground=$false}
  if($t){
    $img=New-Object Drawing.Bitmap (New-Object IO.MemoryStream (,[Convert]::FromBase64String($t.png)))
    $o.w=$img.Width; $o.h=$img.Height
    $px=$img.GetPixel([int]($o.w/2),[int]($o.h*0.9)); $o.ground=$px.G -gt 100 -and $px.R -lt 90 -and $px.B -lt 90
    foreach($c in @(@('TL',15,15),@('TR',($o.w-16),15),@('BL',15,($o.h-16)),@('BR',($o.w-16),($o.h-16)))){
      $px=$img.GetPixel($c[1],$c[2])
      if($px.R -gt 180 -and $px.G -lt 80 -and $px.B -lt 80){$o.red+=$c[0]}
      if($px.B -gt 180 -and $px.R -lt 80 -and $px.G -lt 80){$o.blue+=$c[0]}
    }
    $img.Dispose()
  }
  $o
}
function Silent($x){ !$x.shown -and $x.error -eq '' -and $x.done }
function Refused($x,$text){ !$x.shown -and $x.error -eq $text }
function Unreadable($x){ !$x.shown -and $x.error -ne '' -and $x.error.IndexOf('\') -lt 0 }

# --- pictures: a house with a red square top left and a blue one top right. $variant keeps the bytes unique.
function Picture($path,$variant,$orientation=0){
  $b=New-Object Drawing.Bitmap 640,480; $g=[Drawing.Graphics]::FromImage($b)
  $g.Clear([Drawing.Color]::SkyBlue); $g.FillRectangle([Drawing.Brushes]::ForestGreen,0,300,640,180); $g.FillRectangle([Drawing.Brushes]::SaddleBrown,250,180,140,150)
  $g.FillPolygon([Drawing.Brushes]::Firebrick,[Drawing.Point[]]@((New-Object Drawing.Point 230,180),(New-Object Drawing.Point 320,100),(New-Object Drawing.Point 410,180)))
  $g.FillRectangle([Drawing.Brushes]::Red,0,0,60,60); $g.FillRectangle([Drawing.Brushes]::Blue,580,0,60,60)
  $g.FillRectangle([Drawing.Brushes]::Gray,270,260,(4+$variant*4),20); $g.Dispose()
  if($orientation){
    $p=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Drawing.Imaging.PropertyItem])
    $p.Id=274; $p.Type=3; $p.Len=2; $p.Value=[byte[]]($orientation,0); $b.SetPropertyItem($p)
  }
  $format=if($path -like '*.png'){'Png'}else{'Jpeg'}
  $b.Save($path,$format); $b.Dispose()
}
$fw="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
function Video($picture,$path){
  $maker=Join-Path $tmp 'mkvideo.exe'
  if(!(Test-Path $maker)){
    $refs=@('System','System.Runtime','System.Runtime.WindowsRuntime')|ForEach-Object{"/r:$fw\$_.dll"}
    $winmd='Foundation','Storage','Media','Graphics'|ForEach-Object{"$env:windir\System32\WinMetadata\Windows.$_.winmd"}
    if($winmd|Where-Object{!(Test-Path $_)}){$winmd=(Get-ChildItem "$([Environment]::GetFolderPath('ProgramFilesX86'))\Windows Kits\10\UnionMetadata\10.*\Windows.winmd"|Sort-Object FullName|Select-Object -Last 1).FullName}
    $refs+=$winmd|ForEach-Object{"/r:$_"}
    & "$fw\csc.exe" /nologo /platform:x64 "/out:$maker" @refs (Join-Path $PSScriptRoot 'mkvideo.cs')|Out-Null
    if($LASTEXITCODE){throw 'mkvideo build failed'}
  }
  & $maker $picture $path|Out-Null
  if($LASTEXITCODE -or (Get-Item $path).Length -eq 0){throw "could not render $path"}
}
# An engine in its own folder. 'real' copies the models, 'none' leaves the folder out.
function Engine($name,$with){
  $dir=Join-Path $tmp $name; New-Item -ItemType Directory $dir -Force|Out-Null
  Copy-Item -LiteralPath $Exe -Destination (Join-Path $dir 'BitBurrow.Engine.exe')
  if($with -eq 'real'){ Add-Models $dir }
  Join-Path $dir 'BitBurrow.Engine.exe'
}
function Add-Models($dir){ New-Item -ItemType Directory "$dir\Models" -Force|Out-Null; Copy-Item "$models\explicit.onnx","$models\motorcycles.onnx" "$dir\Models" -Force }
function Flip($path){ $b=[IO.File]::ReadAllBytes($path); $i=[int]($b.Length/2); $b[$i]=$b[$i] -bxor 0xFF; [IO.File]::WriteAllBytes($path,$b) }

try{
$pictures=Join-Path $tmp 'pictures'; New-Item -ItemType Directory $pictures|Out-Null
Picture "$pictures\house.jpg" 0
Video "$pictures\house.jpg" "$pictures\clip.mp4"

if($Of -eq 1 -or $Part -eq 1){
'# Without usable models photos and videos are held, never filed as Explicit'
$missing='Detection is off: model files missing'
$unloadable="Detection is off: the models can't be loaded \(0x[0-9A-F]{8}\)"
foreach($case in 'none','one','damaged','locked'){
  # The folder name says explicit: a message quoting the model path must not file anything as Explicit.
  $fx=New-Fx; $fx.engine=Engine "explicit-$case" 'none'; $dir=Split-Path $fx.engine
  if($case -ne 'none'){
    New-Item -ItemType Directory "$dir\Models"|Out-Null
    [IO.File]::WriteAllText("$dir\Models\explicit.onnx",'not a model')
    if($case -ne 'one'){[IO.File]::WriteAllText("$dir\Models\motorcycles.onnx",'not a model')}
  }
  Copy-Item "$pictures\house.jpg","$pictures\clip.mp4" $fx.src
  [IO.File]::WriteAllText("$($fx.src)\notes.txt",'shopping list')
  $lock=if($case -eq 'locked'){[IO.File]::Open("$dir\Models\explicit.onnx",'Open','ReadWrite','None')}
  try{ $e=Scan $fx }finally{ if($lock){$lock.Dispose()} }
  $pattern=if($case -eq 'none' -or $case -eq 'one'){[regex]::Escape($missing)}else{$unloadable}
  foreach($name in 'house.jpg','clip.mp4'){
    $x=At $e $name
    Check ($x.category -eq 'Review' -and $x.reason -match $pattern) "models $case`: $name is held with the detection-off text [$($x.category) | $($x.reason)]"
    Check ($x.reason -and $x.reason -notmatch 'explicit') "models $case`: $name's reason never says explicit"
  }
  Check ((At $e 'notes.txt').category -eq 'Documents') "models $case`: a text file is not held"
  Check (Silent (Thumb $fx (At $e 'house.jpg'))) "models $case`: a held photo gets no preview and no message"
  if($real){
    Add-Models $dir
    $e=Scan $fx
    $p=At $e 'house.jpg'; $v=At $e 'clip.mp4'
    Check ($p.category -eq 'Images' -and $p.reason -notmatch 'Detection is off') "models $case then added: a rescan clears the photo [$($p.category) | $($p.reason)]"
    Check ($v.category -eq 'Videos' -and $v.reason -notmatch 'Detection is off') "models $case then added: a rescan clears the video [$($v.category) | $($v.reason)]"
  }
}

if(!$real){ 'SKIP: no Models\ in the repository root, so no preview cases and no rescan-with-models cases ran' }
else{
'# Previews of originals'
$fx=New-Fx; $fx.engine=Engine 'full' 'real'; $src=$fx.src
Copy-Item "$pictures\house.jpg","$pictures\clip.mp4" $src
Picture "$src\house.png" 1
# Where the red and blue squares of the stored picture belong on screen, per EXIF orientation 1..8.
$turns=@{1='TL TR';2='TR TL';3='BR BL';4='BL BR';5='TL BL';6='TR BR';7='BR TR';8='BL TL'}
foreach($o in 1..8){ Picture "$src\turn$o.jpg" (1+$o) $o }
Picture "$src\passport.jpg" 10   # readable, but held by its name
Picture "$src\harmless.jpg" 11   # marked Explicit by hand below
[IO.File]::WriteAllText("$src\damaged.jpg",'this is not a picture')
New-Item -ItemType Directory "$src\project"|Out-Null
[IO.File]::WriteAllText("$src\project\.burrowstandalone",'')
Picture "$src\project\inside.jpg" 12
$e=Scan $fx
$names=@('house.jpg','house.png','clip.mp4','harmless.jpg')+(1..8|ForEach-Object{"turn$_.jpg"})
$wrong=@($names|Where-Object{$x=At $e $_; $x.category -ne $(if($_ -like '*.mp4'){'Videos'}else{'Images'})})
Check ($wrong.Count -eq 0) "setup: the drawn media are ready, not held [$($wrong -join ' ')]"

foreach($name in 'house.jpg','house.png'){
  $t=Thumb $fx (At $e $name)
  Check ($t.shown -and $t.w -eq 480 -and $t.h -eq 360 -and $t.red -eq 'TL' -and $t.blue -eq 'TR') "original $name previews upright [$($t.w)x$($t.h) $($t.red) $($t.blue) $($t.error)]"
}
function Turned($o,$t){ $want=$turns[$o] -split ' '; $size=if($o -ge 5){'360x480'}else{'480x360'}
  $t.shown -and "$($t.w)x$($t.h)" -eq $size -and $t.red -eq $want[0] -and $t.blue -eq $want[1] }
foreach($o in 1..8){
  $t=Thumb $fx (At $e "turn$o.jpg")
  Check (Turned $o $t) "original with EXIF orientation $o is turned upright [$($t.w)x$($t.h) red $($t.red) blue $($t.blue)]"
}
function Frame($t){ $t.shown -and $t.w -eq 480 -and $t.h -ge 200 -and $t.ground }
$t=Thumb $fx (At $e 'clip.mp4')
Check (Frame $t) "original video previews a still frame [$($t.w)x$($t.h) $($t.error)]"
foreach($name in 'house.jpg','clip.mp4'){
  $x=At $e $name
  Check (Silent (Thumb $fx $x $true)) "$name`: a restricted request for a file that is not Explicit is ignored"
  Check (Silent (Thumb $fx $x $false ('0'*64))) "$name`: a request with another hash is ignored"
}
$held=At $e 'passport.jpg'
Check ($held.category -eq 'Review' -and (Silent (Thumb $fx $held))) "a held file that could be shown gets no preview and no message"
$member=At $e 'inside.jpg'
if(!$member){ $member=@($e|Where-Object{$_.group})|Select-Object -First 1 }
Check ($member.group -and (Silent (Thumb $fx $member))) "a standalone group member gets no preview and no message"
$e=Edit $fx (At $e 'damaged.jpg') 'Images'
Check (Refused (Thumb $fx (At $e 'damaged.jpg')) "Windows can't show this file. It may be damaged or need a codec.") "a damaged image explains itself"

$e=Edit $fx (At $e 'harmless.jpg') 'Explicit'
$x=At $e 'harmless.jpg'
Check ((Thumb $fx $x $true).shown) "Explicit original previews when the request is restricted"
Check (Silent (Thumb $fx $x $false)) "Explicit original is not previewed by an unrestricted request"

'# A changed original is not shown until a new scan'
$photo=At $e 'house.png'; $clip=At $e 'clip.mp4'
$bytes=[IO.File]::ReadAllBytes("$src\house.png"); Flip "$src\house.png"
Check (Unreadable (Thumb $fx $photo)) "a photo changed since the scan is refused"
[IO.File]::WriteAllBytes("$src\house.png",$bytes)
$stamp=(Get-Item "$src\clip.mp4").LastWriteTimeUtc
(Get-Item "$src\clip.mp4").LastWriteTimeUtc=$stamp.AddMinutes(5)
Check (Refused (Thumb $fx $clip) 'The file changed. Scan again.') "a video with another date since the scan is refused"
$e=Scan $fx
Check ((Thumb $fx (At $e 'clip.mp4')).shown) "a rescan makes the re-dated video previewable again"
$bytes=[IO.File]::ReadAllBytes("$src\clip.mp4")
$stream=[IO.File]::Open("$src\clip.mp4",'Append'); $stream.WriteByte(0); $stream.Dispose()
Check (Refused (Thumb $fx (At $e 'clip.mp4')) 'The file changed. Scan again.') "a video with another size since the scan is refused"
[IO.File]::WriteAllBytes("$src\clip.mp4",$bytes)
$e=Scan $fx

'# Backup only: the preview comes from the copy'
$gone=@('house.jpg','house.png','clip.mp4')+(1..8|ForEach-Object{"turn$_.jpg"})
Backup-Files $fx @($gone|ForEach-Object{At $e $_}) $false
Backup-Files $fx @(At $e 'harmless.jpg') $true
foreach($name in $gone+'harmless.jpg'){ Remove-Item -LiteralPath "$src\$name" }
$e=Scan $fx
$lost=@(($gone+'harmless.jpg')|Where-Object{$x=At $e $_; !($x.removed -and $x.target -and (Test-Path -LiteralPath (Join-Path $fx.root $x.target)))})
Check ($lost.Count -eq 0) "setup: every deleted original is listed as Backup only, with its copy [$($lost -join ' ')]"
foreach($name in 'house.jpg','house.png'){
  $t=Thumb $fx (At $e $name)
  Check ($t.shown -and $t.w -eq 480 -and $t.h -eq 360 -and $t.red -eq 'TL') "Backup only $name previews from its copy [$($t.error)]"
}
foreach($o in 1..8){
  $t=Thumb $fx (At $e "turn$o.jpg")
  Check (Turned $o $t) "Backup only with EXIF orientation $o is turned upright [$($t.w)x$($t.h) red $($t.red) blue $($t.blue) $($t.error)]"
}
$t=Thumb $fx (At $e 'clip.mp4')
Check (Frame $t) "Backup only video previews a still frame [$($t.w)x$($t.h) $($t.error)]"
foreach($name in 'house.jpg','clip.mp4'){
  Check (Silent (Thumb $fx (At $e $name) $true)) "Backup only $name`: a restricted request for a file that is not Explicit is ignored"
  Check (Silent (Thumb $fx (At $e $name) $false ('0'*64))) "Backup only $name`: a request with another hash is ignored"
}
$x=At $e 'harmless.jpg'
Check ($x.category -eq 'Explicit' -and (Thumb $fx $x $true).shown) "Explicit Backup only file previews when the request is restricted"
Check (Silent (Thumb $fx $x $false)) "Explicit Backup only file is not previewed by an unrestricted request"

'# A changed or missing copy'
function Copy-Path($name){ Join-Path $fx.root (At $e $name).target }
Flip (Copy-Path 'house.jpg')
Check (Refused (Thumb $fx (At $e 'house.jpg')) 'The file changed. Scan again.') "a photo copy with other contents of the same size is refused"
$stream=[IO.File]::Open((Copy-Path 'clip.mp4'),'Append'); $stream.WriteByte(0); $stream.Dispose()
Check (Refused (Thumb $fx (At $e 'clip.mp4')) 'The file changed. Scan again.') "a video copy with another size is refused"
foreach($name in 'house.png','clip.mp4'){
  Remove-Item -LiteralPath (Copy-Path $name) -Force
  $t=Thumb $fx (At $e $name)
  Check (Unreadable $t) "a missing $name copy is explained without a path [$($t.error)]"
}
}
}

if($real -and ($Of -eq 1 -or $Part -eq 2)){
# `withheld`: unmarked as Explicit, or on hold when its original went. No preview until a category is approved.
$full=Engine 'withheld' 'real'
function New-Full{ $fx=New-Fx; $fx.engine=$full; $fx }
function Send($fx,$entry){ $r=Req $fx 'edit' @{files=@($entry);folders=@()}; if(Err $r){throw "edit: $(Err $r)"}; Entries $r }
# What the desktop sends: Unmark as Explicit, and Approve category.
function Unmark($fx,$entry){ $entry.category='Review'; $entry.reason='Manual review'; Send $fx $entry }
function Approve($fx,$entry,$category){ $entry.category=$category; $entry.reason=$category; $entry.withheld=$false; Send $fx $entry }
# No picture for either kind of request, and no message.
function Hidden($fx,$entries,$names,$step){
  foreach($name in $names){
    $x=At $entries $name
    $ok=$x -and $x.withheld -and $x.category -ne 'Review' -and $x.category -ne 'Explicit' -and (Silent (Thumb $fx $x $false)) -and (Silent (Thumb $fx $x $true))
    Check $ok "$step`: $name is withheld and gets no preview [$($x.category) withheld=$($x.withheld) removed=$($x.removed)]"
  }
}
function Put-Back($fx,$entries,$name){ Copy-Item -LiteralPath (Join-Path $fx.root (At $entries $name).target) -Destination (Join-Path $fx.src $name) }
function Delete($fx,$names){ foreach($name in $names){ Remove-Item -LiteralPath (Join-Path $fx.src $name) } }

'# V-1 a: a Backup only file unmarked as Explicit'
$fx=New-Full; $src=$fx.src; $both='one.jpg','one.mp4'
Picture "$src\one.jpg" 20; Copy-Item "$pictures\clip.mp4" "$src\one.mp4"
$e=Scan $fx
foreach($name in $both){ $e=Edit $fx (At $e $name) 'Explicit' }
Backup-Files $fx @($both|ForEach-Object{At $e $_}) $true
Delete $fx $both
$e=Scan $fx
Check (@($both|Where-Object{$x=At $e $_; $x.removed -and $x.category -eq 'Explicit' -and (Silent (Thumb $fx $x $false))}).Count -eq 2) "V-1 a setup: both are Explicit Backup only, hidden from unrestricted requests"
foreach($name in $both){ $e=Unmark $fx (At $e $name) }
Check ((At $e 'one.jpg').category -eq 'Images' -and (At $e 'one.mp4').category -eq 'Videos') "V-1 a: an unmarked Backup only file takes its usual category"
Hidden $fx $e $both 'unmarked Backup only'
$x=At $e 'one.jpg'; $x.tags='keep'; $e=Send $fx $x
$x=At $e 'one.jpg'; $x.alias='renamed.jpg'; $e=Send $fx $x
$x=At $e 'one.mp4'; $x.category='Review'; $x.reason='ID or contract'; $e=Send $fx $x
Hidden $fx $e $both 'after a tag, a rename and a Review reason'
$e=Scan $fx
Hidden $fx $e $both 'after a rescan'
foreach($name in $both){ Put-Back $fx $e $name }
$e=Scan $fx
Check (@($both|Where-Object{(At $e $_).removed}).Count -eq 0) "setup: the originals that were put back are listed as originals"
# Known and intended: their only copy is under Backup\Explicit, so they are Explicit again once put back.
function Explicit-Again($step){
  foreach($name in $both){
    $x=At $e $name
    Check ($x.category -eq 'Explicit' -and (Silent (Thumb $fx $x $false))) "$step`: $name is Explicit and gives nothing unrestricted [$($x.category)]"
  }
}
$e=Scan $fx
Explicit-Again 'put back and rescanned'
Delete $fx $both
$e=Scan $fx
Check (@($both|Where-Object{(At $e $_).removed}).Count -eq 2) "setup: deleted a second time, they are Backup only again"
Explicit-Again 'deleted a second time'
foreach($name in $both){ $e=Unmark $fx (At $e $name) }
Hidden $fx $e $both 'unmarked after the second deletion'
# The entries as they are before the approval: what undo sends back.
$before=@{}; foreach($name in $both){ $before[$name]=At $e $name|ConvertTo-Json -Depth 8|ConvertFrom-Json }
foreach($name in $both){ $e=Approve $fx (At $e $name) $(if($name -like '*.mp4'){'Videos'}else{'Images'}) }
$t=Thumb $fx (At $e 'one.jpg')
Check ($t.shown -and $t.red -eq 'TL' -and !(At $e 'one.jpg').withheld) "approving the category gives the photo its preview [$($t.error)]"
$t=Thumb $fx (At $e 'one.mp4')
Check ($t.shown -and $t.ground) "approving the category gives the video its preview [$($t.error)]"
foreach($name in $both){ $e=Send $fx $before[$name] }
Hidden $fx $e $both 'approval undone'
$e=Scan $fx
Hidden $fx $e $both 'approval undone, rescanned'
foreach($name in $both){ $e=Approve $fx (At $e $name) $(if($name -like '*.mp4'){'Videos'}else{'Images'}) }
Check ((Thumb $fx (At $e 'one.jpg')).shown -and (Thumb $fx (At $e 'one.mp4')).shown) "approving again after undo gives the previews back"
$e=Scan $fx
Check ((Thumb $fx (At $e 'one.jpg')).shown -and (Thumb $fx (At $e 'one.mp4')).shown) "an approved preview survives a rescan"
foreach($name in $both){ $e=Edit $fx (At $e $name) 'Explicit' }
foreach($name in $both){
  $x=At $e $name
  Check (!$x.withheld -and (Thumb $fx $x $true).shown -and (Silent (Thumb $fx $x $false))) "marked as Explicit again, $name previews only when restricted"
}
foreach($name in $both){ $e=Unmark $fx (At $e $name) }
Hidden $fx $e $both 'unmarked a second time'

'# V-1 b: unmarked while the original was there, which then goes'
$fx=New-Full; $src=$fx.src; $both='two.jpg','two.mp4'
Picture "$src\two.jpg" 21; Copy-Item "$pictures\clip.mp4" "$src\two.mp4"
$e=Scan $fx
Backup-Files $fx @($both|ForEach-Object{At $e $_}) $false
foreach($name in $both){ $e=Edit $fx (At $e $name) 'Explicit' }
foreach($name in $both){ $e=Unmark $fx (At $e $name) }
Check (@($both|Where-Object{$x=At $e $_; $x.category -eq 'Review' -and (Silent (Thumb $fx $x))}).Count -eq 2) "V-1 b setup: unmarked originals are on hold without a preview"
Delete $fx $both
$e=Scan $fx
Check (@($both|Where-Object{(At $e $_).removed}).Count -eq 2) "setup: the held originals are Backup only"
Hidden $fx $e $both 'held, then deleted'
foreach($name in $both){ Put-Back $fx $e $name }
$e=Scan $fx
Hidden $fx $e $both 'held, deleted, put back'
$e=Scan $fx
Hidden $fx $e $both 'held, deleted, put back, rescanned'
# Renamed on disk: the put-back file has no saved decision, so only its old entry can pass the hold on.
Rename-Item "$src\two.jpg" 'two-moved.jpg'; Rename-Item "$src\two.mp4" 'two-moved.mp4'
$moved='two-moved.jpg','two-moved.mp4'
$e=Scan $fx
Check (!(At $e 'two.jpg') -and !(At $e 'two.mp4')) "setup: the renamed files replace their old entries"
Hidden $fx $e $moved 'renamed on disk'
Delete $fx $moved
$e=Scan $fx
Hidden $fx $e $moved 'renamed, then deleted'

'# Never approved: the source is removed and added again'
$fx=New-Full; $src=$fx.src
$other=Join-Path (Split-Path $src) 'other'; New-Item -ItemType Directory $other|Out-Null
[IO.File]::WriteAllText("$other\n.txt",'x')
Picture "$src\back.jpg" 23
$e=Scan $fx
Backup-Files $fx @(At $e 'back.jpg') $false
$e=Edit $fx (At $e 'back.jpg') 'Explicit'; $e=Unmark $fx (At $e 'back.jpg')
Delete $fx 'back.jpg'; $e=Scan $fx
Put-Back $fx $e 'back.jpg'; $e=Scan $fx
Hidden $fx $e @('back.jpg') 'setup: held, deleted, put back'
$r=Req $fx 'scan' @{sources=@($other);drop=@($src)}; if(Err $r){throw "scan: $(Err $r)"}
Check (!(At (Entries $r) 'back.jpg')) "setup: the removed source's file leaves the list"
$r=Req $fx 'scan' @{sources=@($other,$src)}; if(Err $r){throw "scan: $(Err $r)"}; $e=Entries $r
Hidden $fx $e @('back.jpg') 'source removed and added again'

'# Never approved: the original changes, then goes, and the entry returns to the unapproved version'
$fx=New-Full; $src=$fx.src
Picture "$src\edited.jpg" 24
$e=Scan $fx
Backup-Files $fx @(At $e 'edited.jpg') $false
$e=Edit $fx (At $e 'edited.jpg') 'Explicit'; $e=Unmark $fx (At $e 'edited.jpg')
$old=(At $e 'edited.jpg').hash
Picture "$src\edited.jpg" 25; $e=Scan $fx
Delete $fx 'edited.jpg'; $e=Scan $fx
$x=At $e 'edited.jpg'
Check ($x.removed -and $x.hash -eq $old) "setup: the Backup only entry is the version that was marked"
Check (Silent (Thumb $fx $x $false)) "the unapproved older version gets no preview [$($x.category) withheld=$($x.withheld)]"

'# An approval that keeps the same category is remembered'
# A photo that was marked, unmarked and deleted: Backup only, on hold, already listed as Images.
function Held-Images($variant){
  $script:fx=New-Full; $src=$fx.src
  $script:other=Join-Path (Split-Path $src) 'other'; New-Item -ItemType Directory $other|Out-Null
  [IO.File]::WriteAllText("$other\n.txt",'x')
  Picture "$src\same.jpg" $variant
  $script:e=Scan $fx
  Backup-Files $fx @(At $e 'same.jpg') $false
  $script:e=Edit $fx (At $e 'same.jpg') 'Explicit'; $script:e=Unmark $fx (At $e 'same.jpg')
  Delete $fx 'same.jpg'; $script:e=Scan $fx
  Hidden $fx $e @('same.jpg') 'setup: held, then deleted'
  Check ((At $e 'same.jpg').category -eq 'Images') "setup: the held Backup only photo is already listed as Images"
}
function Shown($name,$step){
  $x=At $e $name; $t=if($x){Thumb $fx $x}
  Check ($x -and !$x.withheld -and $t.shown -and $t.red -eq 'TL') "$step`: $name keeps its preview [$($x.category) withheld=$($x.withheld) removed=$($x.removed) $($t.error)]"
}
function Remove-And-Add{
  # An original leaves the list with its source. A Backup only entry stays listed.
  $removed=(At $e 'same.jpg').removed
  $r=Req $fx 'scan' @{sources=@($other);drop=@($fx.src)}; if(Err $r){throw "scan: $(Err $r)"}
  Check ([bool](At (Entries $r) 'same.jpg') -eq $removed) "setup: dropping the source keeps the photo listed only when Backup only"
  $r=Req $fx 'scan' @{sources=@($other,$fx.src)}; if(Err $r){throw "scan: $(Err $r)"}; $script:e=Entries $r
}
Held-Images 26
$e=Approve $fx (At $e 'same.jpg') 'Images'
Shown 'same.jpg' 'approved as Images'
$e=Scan $fx
Shown 'same.jpg' 'approved as Images, rescanned'
Put-Back $fx $e 'same.jpg'; $e=Scan $fx
Check (!(At $e 'same.jpg').removed) "setup: the approved photo is listed as an original again"
Shown 'same.jpg' 'approved as Images, put back'
Remove-And-Add
Shown 'same.jpg' 'approved, put back, source removed and added again'
Held-Images 31
$e=Approve $fx (At $e 'same.jpg') 'Images'
Remove-And-Add
Shown 'same.jpg' 'approved as Backup only, source removed and added again'
Held-Images 32
Put-Back $fx $e 'same.jpg'; $e=Scan $fx
Hidden $fx $e @('same.jpg') 'setup: put back, still held'
$e=Approve $fx (At $e 'same.jpg') 'Images'
$e=Scan $fx
Shown 'same.jpg' 'put back, then approved as Images, rescanned'
Remove-And-Add
Shown 'same.jpg' 'put back, then approved, source removed and added again'

'# Never on hold: changed without a new backup, then deleted, the older version still previews'
$fx=New-Full; $src=$fx.src; $both='plain.jpg','tagged.jpg'
Picture "$src\plain.jpg" 27; Picture "$src\tagged.jpg" 28
$e=Scan $fx
Backup-Files $fx @($both|ForEach-Object{At $e $_}) $false
# A tag is a saved decision for these bytes, so the lookup finds one that is no hold.
$x=At $e 'tagged.jpg'; $x.tags='keep'; $e=Send $fx $x
$old=@{}; foreach($name in $both){ $old[$name]=(At $e $name).hash }
Picture "$src\plain.jpg" 29; Picture "$src\tagged.jpg" 30; $e=Scan $fx
Delete $fx $both; $e=Scan $fx
foreach($name in $both){
  $x=At $e $name
  Check ($x.removed -and $x.hash -eq $old[$name]) "setup: $name is Backup only at its backed-up version"
  Shown $name 'changed, then deleted'
}

'# A catalog written by 0.6.0: no `withheld` field, no marker of the carry-over step'
if(!('BbSql' -as [type])){
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class BbSql {
  const string L="winsqlite3.dll";
  [DllImport(L,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_open16(string f,out IntPtr db);
  [DllImport(L)] static extern int sqlite3_close(IntPtr db);
  [DllImport(L,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_prepare16_v2(IntPtr db,string sql,int n,out IntPtr st,IntPtr tail);
  [DllImport(L)] static extern int sqlite3_step(IntPtr st);
  [DllImport(L)] static extern IntPtr sqlite3_column_text16(IntPtr st,int i);
  [DllImport(L)] static extern int sqlite3_finalize(IntPtr st);
  public static string[] Query(string file,string sql){
    IntPtr db; if(sqlite3_open16(file,out db)!=0) throw new Exception("open");
    try{
      IntPtr st; if(sqlite3_prepare16_v2(db,sql,-1,out st,IntPtr.Zero)!=0) throw new Exception("prepare "+sql);
      var rows=new List<string>(); int rc;
      try{ while((rc=sqlite3_step(st))==100) rows.Add(Marshal.PtrToStringUni(sqlite3_column_text16(st,0))); }
      finally{ sqlite3_finalize(st); }
      if(rc!=101) throw new Exception("step "+rc+": "+sql);
      return rows.ToArray();
    } finally { sqlite3_close(db); }
  }
}
'@
}
function Sql($fx,$sql){ [BbSql]::Query((Join-Path $fx.root '.bitburrow\catalog.sqlite'),$sql) }
function Strip-Field($fx){
  foreach($table in 'desktop_files','desktop_decisions'){
    $null=Sql $fx "UPDATE $table SET payload=replace(replace(payload,',`"withheld`":true',''),',`"withheld`":false','')"
  }
}
# The saved payloads (list and decisions) of a file.
function Payloads($fx,$name){ foreach($table in 'desktop_files','desktop_decisions'){ @(Sql $fx "SELECT payload FROM $table"|Where-Object{(Split-Path ($_|ConvertFrom-Json).path -Leaf) -eq $name}) } }
function Clean($fx){
  $r=Req $fx 'cleancheck'; $k=@($r|Where-Object{$_.kind -eq 'cleancheck'})|Select-Object -Last 1; if(!$k){throw "cleancheck: $(Err $r)"}
  $r=Req $fx 'clean' @{files=@($k.files)}; if(Err $r){throw "clean: $(Err $r)"}
}
$fx=New-Full; $src=$fx.src
Picture "$src\held.jpg" 35; Picture "$src\plain.jpg" 36; Picture "$src\marked.jpg" 37
$e=Scan $fx
$e=Edit $fx (At $e 'held.jpg') 'Explicit'; $e=Edit $fx (At $e 'marked.jpg') 'Explicit'
Backup-Files $fx @((At $e 'held.jpg'),(At $e 'marked.jpg')) $true
Backup-Files $fx @(At $e 'plain.jpg') $false
Clean $fx; $e=Scan $fx
# Tags that spell out the fields the step looks for.
$x=At $e 'plain.jpg'; $x.tags='"reason":"Manual" "removed":true'; $e=Send $fx $x
$e=Unmark $fx (At $e 'held.jpg')
$x=At $e 'held.jpg'; $x.tags='"withheld":false "category":"Explicit"'; $e=Send $fx $x
# An original, moved to another category by hand.
Picture "$src\listed.jpg" 38; $e=Scan $fx
$e=Edit $fx (At $e 'listed.jpg') 'Documents'
$x=At $e 'listed.jpg'; $x.tags='"removed":true'; $e=Send $fx $x
$x=At $e 'held.jpg'
Check ($x.removed -and $x.reason -eq 'Manual' -and $x.category -eq 'Images' -and (At $e 'plain.jpg').reason -ne 'Manual' -and (At $e 'plain.jpg').removed -and (At $e 'marked.jpg').removed -and (At $e 'marked.jpg').category -eq 'Explicit' -and (At $e 'listed.jpg').reason -eq 'Manual') "setup: the entries are as 0.6.0 left them [$($x.category)/$($x.reason)]"
Strip-Field $fx; $null=Sql $fx 'DROP TABLE IF EXISTS desktop_holds'
Check (!@('held.jpg','plain.jpg','marked.jpg','listed.jpg'|ForEach-Object{Payloads $fx $_}|Where-Object{$_.Contains(',"withheld":')}).Count) "setup: no payload has the field"
$held=At $e 'held.jpg'
Check (Silent (Thumb $fx $held $false)) "0.6.0 catalog, a preview as the first command: the unmarked file gets none"
$saved=@(Payloads $fx 'held.jpg')
Check ($saved.Count -ge 2 -and !@($saved|Where-Object{!$_.Contains('"withheld":true')}).Count) "0.6.0 catalog: the hold is saved on the list entry and its decision"
Check (!@('plain.jpg','marked.jpg','listed.jpg'|ForEach-Object{Payloads $fx $_}|Where-Object{$_.Contains(',"withheld":')}).Count) "0.6.0 catalog: other payloads are not rewritten"
$r=Req $fx 'load'; $e=Entries $r
Hidden $fx $e @('held.jpg') '0.6.0 catalog, loaded'
function Untouched($step){
  Check ((Thumb $fx (At $e 'plain.jpg')).shown -and !(At $e 'plain.jpg').withheld) "$step`: an ordinary Backup only file keeps its preview"
  Check ((Thumb $fx (At $e 'listed.jpg')).shown -and !(At $e 'listed.jpg').withheld) "$step`: an original with such text in its tags keeps its preview"
  $x=At $e 'marked.jpg'
  Check ($x.category -eq 'Explicit' -and !$x.withheld -and (Thumb $fx $x $true).shown -and (Silent (Thumb $fx $x $false))) "$step`: a file marked Explicit is as before [$($x.category) withheld=$($x.withheld)]"
}
Untouched '0.6.0 catalog, loaded'
$e=Scan $fx
Hidden $fx $e @('held.jpg') '0.6.0 catalog, scanned'
Untouched '0.6.0 catalog, scanned'
# Once per catalog: with the marker there, a payload without the field is not written again.
Strip-Field $fx; $null=Req $fx 'load'
Check (!@(Payloads $fx 'held.jpg'|Where-Object{$_.Contains(',"withheld":')}).Count) "the carry-over step does not run a second time on the same catalog"
$null=Sql $fx 'DROP TABLE IF EXISTS desktop_holds'; $e=Entries (Req $fx 'load')
Hidden $fx $e @('held.jpg') 'setup: carried over again'
$e=Approve $fx (At $e 'held.jpg') 'Images'
Check ((Thumb $fx (At $e 'held.jpg')).shown) "0.6.0 catalog: approving gives the preview"
$e=Scan $fx
Check ((Thumb $fx (At $e 'held.jpg')).shown) "0.6.0 catalog: the approval survives a scan"
# Even a step that ran again would leave an approved file alone.
$null=Sql $fx 'DROP TABLE IF EXISTS desktop_holds'; $e=Entries (Req $fx 'load')
Check ((Thumb $fx (At $e 'held.jpg')).shown) "an approved file is not held again by the carry-over step"

'# The same bytes rewritten at the same place keep the hold'
# Delete and write again: a new file identity.
function Rewrite($name){ $path=Join-Path $fx.src $name; $bytes=[IO.File]::ReadAllBytes($path); Remove-Item -LiteralPath $path; [IO.File]::WriteAllBytes($path,$bytes) }
function On-Review($name,$step){
  $x=At $e $name
  Check ($x.category -eq 'Review' -and (Silent (Thumb $fx $x $false)) -and (Silent (Thumb $fx $x $true))) "$step`: $name stays on Review without a preview [$($x.category) withheld=$($x.withheld)]"
}
$fx=New-Full; $src=$fx.src
Picture "$src\review.jpg" 39; $e=Scan $fx
$e=Edit $fx (At $e 'review.jpg') 'Explicit'; $e=Unmark $fx (At $e 'review.jpg')
$id=(At $e 'review.jpg').identity
Rewrite 'review.jpg'; $e=Scan $fx
Check ((At $e 'review.jpg').identity -ne $id) "setup: the rewritten file has a new identity"
On-Review 'review.jpg' 'held on Review, rewritten'
$e=Scan $fx
On-Review 'review.jpg' 'held on Review, rewritten, rescanned'
Rewrite 'review.jpg'; $e=Scan $fx
On-Review 'review.jpg' 'held on Review, rewritten twice'
$e=Approve $fx (At $e 'review.jpg') 'Images'
Rewrite 'review.jpg'; $e=Scan $fx
Check ((At $e 'review.jpg').category -eq 'Images' -and (Thumb $fx (At $e 'review.jpg')).shown) "approved, then rewritten: keeps its preview"

$fx=New-Full; $src=$fx.src
Picture "$src\back.jpg" 40; $e=Scan $fx
Backup-Files $fx @(At $e 'back.jpg') $false
$e=Edit $fx (At $e 'back.jpg') 'Explicit'; $e=Unmark $fx (At $e 'back.jpg')
Delete $fx 'back.jpg'; $e=Scan $fx
Put-Back $fx $e 'back.jpg'; $e=Scan $fx
Hidden $fx $e @('back.jpg') 'setup: withheld and put back'
$id=(At $e 'back.jpg').identity
Rewrite 'back.jpg'; $e=Scan $fx
Check ((At $e 'back.jpg').identity -ne $id) "setup: the rewritten file has a new identity"
Hidden $fx $e @('back.jpg') 'put back, then rewritten'
$e=Scan $fx
Hidden $fx $e @('back.jpg') 'put back, rewritten, rescanned'
$e=Approve $fx (At $e 'back.jpg') 'Images'
Rewrite 'back.jpg'; $e=Scan $fx
Check ((Thumb $fx (At $e 'back.jpg')).shown) "approved after put back, then rewritten: keeps its preview"

foreach($case in @(@('damaged',41),@('missing',42))){
  $how=$case[0]
  $fx=New-Full; $src=$fx.src
  Picture "$src\lost.jpg" $case[1]; $bytes=[IO.File]::ReadAllBytes("$src\lost.jpg"); $e=Scan $fx
  Backup-Files $fx @(At $e 'lost.jpg') $false
  $e=Edit $fx (At $e 'lost.jpg') 'Explicit'; $e=Unmark $fx (At $e 'lost.jpg')
  Delete $fx 'lost.jpg'; $e=Scan $fx
  Hidden $fx $e @('lost.jpg') "setup: withheld Backup only, copy to be $how"
  $copy=Join-Path $fx.root (At $e 'lost.jpg').target
  if($how -eq 'damaged'){ Flip $copy } else { Remove-Item -LiteralPath $copy -Force }
  [IO.File]::WriteAllBytes("$src\lost.jpg",$bytes); $e=Scan $fx
  Check (@($e|Where-Object{$_.removed}).Count -eq 1) "setup: the old entry stays listed beside the file put back, copy $how"
  foreach($x in $e){
    Check ($x.withheld -and (Silent (Thumb $fx $x $false))) "copy $how, original put back: $(Split-Path $x.path -Leaf) is withheld [withheld=$($x.withheld) removed=$($x.removed)]"
  }
}

'# A Backup only twin of a file marked Explicit'
$fx=New-Full; $src=$fx.src; $both='old.jpg','old.mp4'
Picture "$src\old.jpg" 22; Copy-Item "$pictures\clip.mp4" "$src\old.mp4"
$e=Scan $fx
Backup-Files $fx @($both|ForEach-Object{At $e $_}) $false
Delete $fx $both
$e=Scan $fx
Check ((Thumb $fx (At $e 'old.jpg')).shown) "setup: the Backup only file previews before its twin is marked"
foreach($name in $both){ Copy-Item -LiteralPath (Join-Path $fx.root (At $e $name).target) -Destination (Join-Path $src ($name -replace 'old','new')) }
$e=Scan $fx
foreach($name in 'new.jpg','new.mp4'){ $e=Edit $fx (At $e $name) 'Explicit' }
function Isolated($step){
  foreach($name in 'old.jpg','old.mp4','new.jpg','new.mp4'){
    $x=At $e $name
    Check ($x.category -eq 'Explicit' -and (Silent (Thumb $fx $x $false))) "$step`: $name is Explicit and gives nothing unrestricted [$($x.category)]"
  }
}
Isolated 'twin marked'
$e=Scan $fx
Isolated 'twin marked, rescanned'

'# Files already Explicit stay Explicit without the models'
$fx.engine=Engine 'bare' 'none'
Rename-Item "$src\new.jpg" 'renamed.jpg'
Copy-Item "$src\new.mp4" "$src\again.mp4"
$e=Scan $fx
foreach($name in 'renamed.jpg','new.mp4','again.mp4','old.jpg','old.mp4'){
  $x=At $e $name
  Check ($x.category -eq 'Explicit' -and (Silent (Thumb $fx $x $false))) "without models: $name stays Explicit [$($x.category) | $($x.reason)]"
}

'# Cancel during a video preview'
$fx=New-Full; Copy-Item "$pictures\clip.mp4" $fx.src
$e=Scan $fx; $x=At $e 'clip.mp4'
$psi=New-Object Diagnostics.ProcessStartInfo $fx.engine
$psi.UseShellExecute=$false; $psi.CreateNoWindow=$true; $psi.RedirectStandardInput=$true; $psi.RedirectStandardOutput=$true
$p=[Diagnostics.Process]::Start($psi)
$req=ConvertTo-Json -Compress -Depth 8 @{cmd='thumb';root=$fx.root;sources=@($fx.src);exclude=@();drop=@();path=$x.path;hash=$x.hash;restricted=$false}
# One write, so the cancel is already waiting when the preview starts.
$bytes=$utf8.GetBytes("$req`ncancel`n"); $p.StandardInput.BaseStream.Write($bytes,0,$bytes.Length); $p.StandardInput.BaseStream.Flush()
$read=$p.StandardOutput.ReadToEndAsync()
$ended=$p.WaitForExit(15000); if(!$ended){ $p.Kill(); $p.WaitForExit() }
$out=@($read.Result -split "`r?`n"|Where-Object{$_.Trim()}|ForEach-Object{$_|ConvertFrom-Json})
Check ($ended -and $p.ExitCode -eq 2 -and (Err $out) -eq 'Cancelled. Completed copies retained.') "cancel during a video preview ends the engine [ended $ended, exit $($p.ExitCode), $(Err $out)]"
Check (!@($out|Where-Object{$_.kind -eq 'thumbnail'})) "a cancelled video preview sends no picture"
# How thoroughly videos are checked, and what a video filed as Explicit keeps when a later scan checks less.
function Scan-Checking($fx,$check){ $r=Req $fx 'scan' @{check=$check}; if(Err $r){throw "scan: $(Err $r)"}; Entries $r }
'# Video check: any value is taken'
$fx=New-Full; Copy-Item "$pictures\clip.mp4" $fx.src
foreach($check in '','quick','balanced','thorough','QUICK','nonsense',$null){
  $x=At (Scan-Checking $fx $check) 'clip.mp4'
  Check ($x.category -eq 'Videos') "check '$check': the video is scanned [$($x.category) | $($x.reason)]"
}

'# A video a scan filed as Explicit stays Explicit, however quick the next check is'
# Harmless material is never filed as Explicit, so it is written into the catalog the way a scan records it.
function File-Explicit($fx,$name){
  foreach($old in @(Sql $fx 'SELECT payload FROM desktop_files')){
    $x=$old|ConvertFrom-Json; if((Split-Path $x.path -Leaf) -ne $name){continue}
    $x.category='Explicit'; $x.reason='Explicit'; $x.manual=$false; $x.verified=$false; $x.target=''
    $new=ConvertTo-Json -InputObject $x -Depth 8 -Compress
    $null=Sql $fx "UPDATE desktop_files SET payload='$($new.Replace("'","''"))' WHERE payload='$($old.Replace("'","''"))'"
    $null=Sql $fx "INSERT OR IGNORE INTO desktop_private VALUES('$($x.hash)')"
  }
}
function Still-Explicit($e,$names,$step){
  foreach($name in $names){
    $x=At $e $name
    Check ($x -and !$x.removed -and $x.category -eq 'Explicit') "$step`: $name stays Explicit [$($x.category) | $($x.reason)]"
  }
}
function Outside-Explicit($fx){ @(Get-ChildItem (Join-Path $fx.root '.bitburrow\Backup') -Recurse -File -Force -ErrorAction SilentlyContinue|Where-Object{$_.FullName -notmatch '\\Explicit\\'}) }
function Copy-Ordinary($fx,$x){ Req $fx 'copy' @{files=@(@{path=$x.path;hash=$x.hash;placement='Videos'});destination='';restricted=$false} }

$fx=New-Full; Copy-Item "$pictures\clip.mp4" $fx.src
$null=Scan $fx; File-Explicit $fx 'clip.mp4'
Still-Explicit (Scan-Checking $fx 'quick') 'clip.mp4' 'quick check'
$e=Scan-Checking $fx 'quick'
Still-Explicit $e 'clip.mp4' 'quick check again'
$r=Copy-Ordinary $fx (At $e 'clip.mp4')
Check ((Err $r) -eq 'Selection changed or is on hold.') "an ordinary backup refuses it [$(Err $r)]"
Check ((Outside-Explicit $fx).Count -eq 0) 'nothing of it lands outside the Explicit folder'
$fx.engine=Engine 'explicit-bare' 'none'
Still-Explicit (Scan $fx) 'clip.mp4' 'without models'
$fx.engine=$full
Still-Explicit (Scan-Checking $fx 'quick') 'clip.mp4' 'without models, then quick check'
Rename-Item (Join-Path $fx.src 'clip.mp4') 'renamed.mp4'
Still-Explicit (Scan-Checking $fx 'quick') 'renamed.mp4' 'renamed'
Copy-Item (Join-Path $fx.src 'renamed.mp4') (Join-Path $fx.src 'twice.mp4')
$e=Scan-Checking $fx 'quick'
Still-Explicit $e 'renamed.mp4','twice.mp4' 'duplicated'
foreach($name in 'renamed.mp4','twice.mp4'){
  $r=Copy-Ordinary $fx (At $e $name)
  Check ((Err $r) -eq 'Selection changed or is on hold.') "duplicated: an ordinary backup refuses $name [$(Err $r)]"
}
Check ((Outside-Explicit $fx).Count -eq 0) 'duplicated: nothing lands outside the Explicit folder'
Backup-Files $fx @(At $e 'renamed.mp4') $true
$x=At (Scan-Checking $fx 'quick') 'renamed.mp4'
Check ($x.verified -and $x.category -eq 'Explicit' -and $x.target -match '\\Explicit\\' -and (Outside-Explicit $fx).Count -eq 0) "its restricted backup is under Explicit, and a quick check scan keeps it there [$($x.target)]"

'# Unmarked and approved by the user: a quicker check keeps that'
$fx=New-Full; Copy-Item "$pictures\clip.mp4" $fx.src
$null=Scan $fx; File-Explicit $fx 'clip.mp4'
$x=At (Scan-Checking $fx 'quick') 'clip.mp4'; $e=Unmark $fx $x
Check ((At (Scan-Checking $fx 'quick') 'clip.mp4').category -eq 'Review') 'unmarked: on Review after a quick check scan'
$null=Approve $fx (At (Scan $fx) 'clip.mp4') 'Videos'
$x=At (Scan-Checking $fx 'quick') 'clip.mp4'
Check ($x.category -eq 'Videos' -and $x.manual -and !$x.withheld) "approved as Videos: stays Videos after a quick check scan [$($x.category) | manual=$($x.manual)]"
$r=Copy-Ordinary $fx $x
Check ((Err $r) -eq '') "approved: an ordinary backup takes it [$(Err $r)]"

'# Stored video scores are used again'
# The engine here has no models: a video is only judged when a stored score is used, else detection is off.
function Stored($fx){ @(Sql $fx "SELECT hash||'|'||rules||'|'||level FROM desktop_checked") }
function New-Bare($name){
  $script:fx=New-Fx; $fx.engine=Engine $name 'none'; Copy-Item "$pictures\clip.mp4" $fx.src
  $x=At (Scan $fx) 'clip.mp4'; $script:hash=$x.hash
  Check ($x.reason -match 'Detection is off' -and (Stored $fx).Count -eq 0) "$name`: a check that could not run stores nothing [$($x.reason)]"
}
function Store($adult,$motorcycle,$rules,$level){ $null=Sql $fx "INSERT OR REPLACE INTO desktop_checked VALUES('$hash',$rules,$level,'$adult','$motorcycle',0)" }
New-Bare 'stored-explicit'; Store '0.95' '0' 1 2
$x=At (Scan $fx) 'clip.mp4'
Check ($x.category -eq 'Explicit') "a stored explicit score files the video as Explicit [$($x.category) | $($x.reason)]"
New-Bare 'stored-doubtful'; Store '0.5' '0' 1 2
$x=At (Scan $fx) 'clip.mp4'
Check ($x.category -eq 'Explicit') "a stored doubtful score keeps the video private, as a fresh one would [$($x.category) | $($x.reason)]"
New-Bare 'stored-clean'; Store '0.01' '0' 1 2
$x=At (Scan $fx) 'clip.mp4'
Check ($x.category -eq 'Videos') "a stored clean score needs no models [$($x.category) | $($x.reason)]"
Rename-Item (Join-Path $fx.src 'clip.mp4') 'passport.mp4'
$x=At (Scan $fx) 'passport.mp4'
Check ($x.category -eq 'Review' -and $x.reason -match 'Possible ID or contract') "the file name check still applies to a stored score [$($x.category) | $($x.reason)]"
New-Bare 'stored-motorcycle'; Store '0' '0.9' 1 3
$x=At (Scan $fx) 'clip.mp4'
Check ($x.category -eq 'Motorcycles') "a thorough result serves a balanced scan [$($x.category) | $($x.reason)]"
New-Bare 'stored-quicker'; Store '0.01' '0' 1 1
foreach($check in 'balanced','thorough'){
  $x=At (Scan-Checking $fx $check) 'clip.mp4'
  Check ($x.reason -match 'Detection is off') "a quick result does not serve a $check scan [$($x.reason)]"
}
$x=At (Scan-Checking $fx 'quick') 'clip.mp4'
Check ($x.category -eq 'Videos') "a quick result serves a quick scan [$($x.category) | $($x.reason)]"
New-Bare 'stored-old-rules'; Store '0.01' '0' 0 3
$x=At (Scan $fx) 'clip.mp4'
Check ($x.reason -match 'Detection is off') "a result made by other rules is not used [$($x.reason)]"

'# What a check stores'
$fx=New-Full; Copy-Item "$pictures\clip.mp4" $fx.src
$x=At (Scan-Checking $fx 'quick') 'clip.mp4'
Check ((Stored $fx) -join ',' -eq "$($x.hash)|1|1") "a quick check is stored by the video's bytes [$(Stored $fx)]"
foreach($step in @(@('balanced',2),@('thorough',3),@('quick',3),@('balanced',3))){
  $null=Scan-Checking $fx $step[0]
  Check ((Stored $fx) -join ',' -eq "$($x.hash)|1|$($step[1])") "after a $($step[0]) scan the stored level is $($step[1]) [$(Stored $fx)]"
}
$fx=New-Full; Copy-Item "$pictures\house.jpg" $fx.src
$null=Scan $fx
Check ((Stored $fx).Count -eq 0) 'nothing is stored for a photo'

'# A deleted original that comes back just now is taken by the next scan at once'
foreach($mode in 'quick','full'){
  $fx=New-Full; $src=$fx.src; $path=Join-Path $src 'back.jpg'
  Picture $path $(if($mode -eq 'quick'){61}else{62}); [IO.File]::WriteAllText("$src\n.txt",'x')
  $bytes=[IO.File]::ReadAllBytes($path)
  $e=Scan $fx
  Backup-Files $fx @(At $e 'back.jpg') $false
  $x=At (Scan $fx) 'back.jpg'; $x.alias='Trip.jpg'; $x.tags='beach'; $x.withheld=$true; $e=Send $fx $x
  $copy=(At $e 'back.jpg').target
  Delete $fx 'back.jpg'; $e=Scan $fx
  Check ((At $e 'back.jpg').removed -and $copy) "$mode setup: Backup only, held, with an alias and tags"
  [IO.File]::WriteAllBytes($path,$bytes) # written now, so it has not been at rest for 30 seconds
  $again=$false
  foreach($round in "$mode scan",'next full scan','second full scan','third full scan'){
    $r=Req $fx 'scan' $(if($round -eq 'quick scan'){@{quick=$true}}else{@{}}); if(Err $r){throw "scan: $(Err $r)"}; $e=Entries $r
    $here=@($e|Where-Object{(Split-Path $_.path -Leaf) -like 'back*'})
    $x=$here|Select-Object -First 1
    Check ($here.Count -eq 1 -and $x.path -eq $path -and !$x.removed) "$mode, $round`: one entry, the original, no ghost [$(@($here|ForEach-Object{Split-Path $_.path -Leaf}) -join ',')]"
    Check ($x.withheld -and $x.alias -eq 'Trip.jpg' -and $x.tags -eq 'beach' -and $x.verified -and $x.target -eq $copy) "$mode, $round`: it has its hold, alias, tags and copy [withheld=$($x.withheld) alias=$($x.alias) tags=$($x.tags) verified=$($x.verified)]"
    Check (Silent (Thumb $fx $x $false)) "$mode, $round`: no thumbnail"
  }
}

'# Changed contents of a picture kept private'
foreach($mode in 'quick','full'){
  $fx=New-Full; $src=$fx.src
  Picture "$src\edit.jpg" $(if($mode -eq 'quick'){63}else{66}); Picture "$src\swap.jpg" $(if($mode -eq 'quick'){64}else{67})
  $e=Scan $fx
  foreach($name in 'edit.jpg','swap.jpg'){ $e=Edit $fx (At $e $name) 'Explicit' }
  Picture "$src\edit.jpg" $(if($mode -eq 'quick'){65}else{68})
  $other=Join-Path (Split-Path $src) 'other.jpg'; Picture $other $(if($mode -eq 'quick'){69}else{70})
  Remove-Item -LiteralPath "$src\swap.jpg"; Move-Item -LiteralPath $other "$src\swap.jpg"
  foreach($name in 'edit.jpg','swap.jpg'){ [IO.File]::SetLastWriteTimeUtc("$src\$name",(Get-Date).ToUniversalTime().AddHours(-1)) }
  $r=Req $fx 'scan' $(if($mode -eq 'quick'){@{quick=$true}}else{@{}}); if(Err $r){throw "scan: $(Err $r)"}; $e=Entries $r
  $x=At $e 'edit.jpg'
  Check ($x.category -eq 'Explicit' -and (Silent (Thumb $fx $x $false))) "$mode`: edited in place it stays Explicit, no ordinary thumbnail [$($x.category)]"
  $x=At $e 'swap.jpg'
  Check ($x.category -eq 'Review' -and (Silent (Thumb $fx $x $false)) -and (Silent (Thumb $fx $x $true))) "$mode`: another picture at that path waits in Review without a thumbnail [$($x.category)]"
}
}
}
finally{ Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
"checks: $($script:count), failed: $($script:fail)$(if($Of -gt 1){" (part $Part of $Of)"})"
if($script:fail){exit 1}
