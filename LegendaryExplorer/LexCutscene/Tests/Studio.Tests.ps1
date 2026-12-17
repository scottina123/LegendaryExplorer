# Run with PowerShell 7 and a local generated spec. Writes only to a new test folder and the normal clip caches.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Spec,
    [Parameter(Mandatory)][string]$Node,
    [Parameter(Mandatory)][string]$VoiceNode,
    [string]$Gender = "female",
    [string]$Cast,
    [string]$ExpectedPlan,
    [string]$Lexcut = (Join-Path $PSScriptRoot "..\bin\Release\net10.0\lexcut.exe"),
    [string]$OutputDir = (Join-Path ([System.IO.Path]::GetTempPath()) ("lexcut-" + [guid]::NewGuid().ToString("N")))
)
$ErrorActionPreference = "Stop"
if (Test-Path -LiteralPath $OutputDir) { throw "Use a fresh test directory" }
New-Item -ItemType Directory -Path $OutputDir | Out-Null

function Invoke-LexcutTest {
    $output = & $Lexcut @args
    if ($LASTEXITCODE -ne 0) { throw "lexcut $args failed ($LASTEXITCODE)" }
    return (($output -join [Environment]::NewLine) | ConvertFrom-Json -AsHashtable)
}

$inputSpec = Get-Content -Raw -LiteralPath $Spec | ConvertFrom-Json -AsHashtable
$initialHashes = (Get-FileHash -LiteralPath $inputSpec.pcc,$inputSpec.main).Hash
$planFile = Join-Path $OutputDir 'plan.json'
$summary = Invoke-LexcutTest plan --spec $Spec --out $planFile
$plan = Get-Content -Raw -LiteralPath $planFile | ConvertFrom-Json -AsHashtable
if (!$plan.pacing -or @($summary)[0].pacingIssues -ne $plan.pacing.issues.Count -or
    !(Select-String -Path (Join-Path $OutputDir 'plan.txt') -SimpleMatch 'Camera pacing' -Quiet)) {
    throw 'Missing pacing report for generated variant'
}
if ($ExpectedPlan) {
    $expected = Get-Content -Raw -LiteralPath $ExpectedPlan | ConvertFrom-Json -AsHashtable
    if ($expected.nodes.Count -ne $plan.nodes.Count) { throw 'Node count changed' }
    foreach ($field in 'shots','gestures','dof','actorKeys') {
        for ($i=0; $i -lt $expected.nodes.Count; $i++) {
            $before = ConvertTo-Json -InputObject $expected.nodes[$i][$field] -Depth 60 -Compress
            $after = ConvertTo-Json -InputObject $plan.nodes[$i][$field] -Depth 60 -Compress
            if ($before -cne $after) { throw "Regression in $($plan.nodes[$i].id) $field" }
        }
    }
}

$compiled = Invoke-LexcutTest compile --plan $planFile --out-dir (Join-Path $OutputDir 'packages')
if ($compiled.warnings.Count -gt 0) { throw "Compiler warnings $($compiled.warnings)" }
$rigArgs = @('--plan',$planFile,'--pcc',$compiled.loc,'--main',$compiled.main)
if ($Cast) { $rigArgs += @('--cast',$Cast) }
$report = Invoke-LexcutTest audit @rigArgs --fps 12
foreach ($pacing in @($compiled.pacing,$report.check.pacing)) {
    if (!$pacing -or $pacing.issues.Count -ne $plan.pacing.issues.Count) { throw 'Inconsistent pacing reports' }
}
$report | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $OutputDir 'audit.json')
if (!$report.ok -or $report.frames -lt 2 -or $report.warnings.Count) { throw 'Check the audit report' }
$preview = Invoke-LexcutTest rig-preview @rigArgs --node $Node --fps 12 --out (Join-Path $OutputDir 'preview.html')
if ($preview.frames -lt 2 -or ($Cast -and $preview.meshes -lt 1)) { throw 'Empty rig preview' }
$sample = Invoke-LexcutTest sample @rigArgs --node $Node --time 0.2
foreach ($body in $sample) {
    if ($body.bones.Head.Count -ne 3 -or $body.bones.Lips.Count -ne 3) { throw 'Missing human joint' }
}
$dialogue = @('--pcc',$compiled.loc,'--main',$compiled.main,'--conv',$plan.conversation)
$profile = Invoke-LexcutTest profile @dialogue --actor Owner
if (!$profile.lines -or !$profile.poses.Count) { throw 'Missing profile data' }
$voice = Invoke-LexcutTest voice @dialogue --node $VoiceNode --gender $Gender
if ($voice.end -le $voice.start -or $voice.energyDb.Count -ne $voice.pitchHz.Count -or $voice.alignment -ne 'estimated') { throw 'Voice analysis failed' }
$words = Join-Path $OutputDir 'words.json'
'[{"word":"test","start":0,"end":0.02}]' | Set-Content $words
$aligned = Invoke-LexcutTest voice @dialogue --node $VoiceNode --gender $Gender --words $words
if ($aligned.alignment -ne 'provided' -or $aligned.words[0].word -ne 'test') { throw 'Word override ignored' }
'[{"word":"test","start":0.2,"end":0.1}]' | Set-Content $words
& $Lexcut voice @dialogue --node $VoiceNode --gender $Gender --words $words 2> (Join-Path $OutputDir 'invalid-words.log') | Out-Null
if ($LASTEXITCODE -ne 2) { throw 'Expected invalid word times to be rejected' }
$finalHashes = (Get-FileHash -LiteralPath $inputSpec.pcc,$inputSpec.main).Hash
if (Compare-Object $initialHashes $finalHashes) { throw 'Input packages changed' }
[pscustomobject]@{ Directory=$OutputDir; Frames=$report.frames; Review=$report.review.Count; Nodes=$compiled.nodes; Shots=$compiled.shots }
