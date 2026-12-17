# Standalone synthetic dialogue. No game, packages, style data or live session required.
[CmdletBinding()]
param(
    [string]$Lexcut = (Join-Path $PSScriptRoot '..\bin\Release\net10.0\lexcut.exe'),
    [string]$OutputDir = (Join-Path ([IO.Path]::GetTempPath()) ("lexcut-pacing-" + [guid]::NewGuid().ToString("N")))
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Path $OutputDir | Out-Null
$graph = Join-Path $OutputDir 'dialogue.json'
$source = Join-Path $OutputDir 'plan.json'
function New-CameraKey([float]$t, [float]$x, [float]$yaw = 0, [float]$fov = 30, [float]$roll = 0) {
    @{ t=$t; pos=@($x,0,0); rot=@($roll,0,$yaw); fov=$fov }
}
function New-CameraLine($id, $length, $x) {
    @{ id=$id; text='Dialogue'; length=$length; speaker='A'; listener='B'
       shots=@(@{ start=0; end=$length; subject='A'; keys=@((New-CameraKey 0 $x)) }) }
}
function Invoke-PacingTest {
    $dialogue | ConvertTo-Json -Depth 15 | Set-Content $graph
    $plan | ConvertTo-Json -Depth 15 | Set-Content $source
    $hash=(Get-FileHash $source).Hash
    $out=& $Lexcut pacing --plan $source --dialogue $graph
    if ($LASTEXITCODE -ne 0) { throw 'Pacing failed' }
    if ($hash -ne (Get-FileHash $source).Hash) { throw 'Pacing modified the input plan' }
    ($out -join [Environment]::NewLine) | ConvertFrom-Json
}

# A nominal one-second reaction can disappear in-game. Only one exit of this
# silent cycle cuts away. The other carries the camera across a spoken line.
$dialogue=@{startNodes=@('R1');nodes=@(
    @{id='R1'; next=@('E1')}, @{id='E1'; next=@('R2')},
    @{id='R2'; next=@('E1','E2','E3')}, @{id='E2'}, @{id='E3'}, @{id='E4'}
)}
$line=New-CameraLine R1 4 0
$line.shots[0].end=2.65
$line.shots+=@{start=2.65;end=4;subject='B';keys=@((New-CameraKey 2.65 100))}
$silent=New-CameraLine E1 1 100
$silent.text=' '
$same=New-CameraLine E2 1.1 100
$cut=New-CameraLine E3 3 40
$cut.shots[0].held=$true
$plan=@{spec=@{directions=@{}};nodes=@(
    $line,$silent,@{id='R2';keep=$true;length=0},$same,$cut,(New-CameraLine E4 0.2 100)
)}
$r=Invoke-PacingTest
if ($r.issues.Count -ne 1 -or $r.issues[0].metric -ne 'short reaction' -or
    [Math]::Abs($r.issues[0].value-1.35) -gt .001 -or $r.issues[0].route -notmatch 'R1.*E1.*R2.*E3') {
    throw 'Failed to isolate the skipped reaction on the cut branch'
}
$plan.spec.directions.E1=@{skipForPacing=$false}
if ((Invoke-PacingTest).issues.Count) { throw 'Explicit silent hold ignored' }
$plan.spec.directions.Clear()
$dialogue.nodes[1].speechEnd=.7
if ((Invoke-PacingTest).issues.Count) { throw 'Voiced line skipped because the text was empty' }

# A short line reached from two different angles is only short on one route.
$dialogue=@{startNodes=@('E0','E1');nodes=@(
    @{id='E0';next=@('R1')}, @{id='E1';next=@('R1')}, @{id='R1'}
)}
$plan.nodes=@((New-CameraLine E0 3 0),(New-CameraLine E1 3 40),(New-CameraLine R1 1 0))
$r=Invoke-PacingTest
if ($r.issues.Count -ne 1 -or $r.issues[0].node -ne 'R1') { throw 'Join masked a short branch' }
$plan.spec.pacing=@{minShotSeconds=.8}
if ((Invoke-PacingTest).issues.Count) { throw 'Threshold override ignored' }

# A brief spike inside a quiet shot must register. Camera pre-roll, out-of-shot
# travel and a wrapped yaw crossing must not create fictitious speed peaks.
$dialogue=@{startNodes=@('E0');nodes=@(@{id='E0'})}
$long=New-CameraLine E0 8 0
$plan.nodes=@($long)
$long.shots[0].keys=@(
    (New-CameraKey -1 -500), (New-CameraKey 0 0 179), (New-CameraKey 2 0 -179),
    (New-CameraKey 2.1 2 -179 31 1), (New-CameraKey 8 2 -179 31 1), (New-CameraKey 9 500)
)
$r=Invoke-PacingTest
if ($r.issues.Count -ne 3 -or ($r.issues | Where-Object time -ne 2) -or
    [Math]::Abs(($r.issues | Where-Object metric -eq 'peak speed').value-20) -gt .01) {
    throw 'Peak translation, rotation or zoom check failed'
}
$long.shots[0].keys=@((New-CameraKey 0 0),(New-CameraKey 4 20),(New-CameraKey 8 0))
$r=Invoke-PacingTest
if ($r.issues.Count -ne 1 -or $r.issues[0].metric -ne 'total travel') { throw 'Round trip travel missed' }
"Camera pacing checks passed in $OutputDir"
