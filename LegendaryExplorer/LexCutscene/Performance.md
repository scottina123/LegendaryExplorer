# Directing and rehearsing a performance

These additions use the same spec, plan, packages and LE3 data directory as the [main workflow](README.md). Existing specs can leave them out. Use the Release build of `lexcut`. In MCP, replace command hyphens with underscores. Use seconds from the start of a node unless a field specifies VO time, centimetres for distances and degrees for angles.

## Review a compiled scene

```powershell
lexcut assets --pcc BioH_Marine_00_NC --query James --bones
lexcut assets --pcc $loc --query FaceFX
lexcut sample --plan plan.json --pcc $loc --main $main --node R69 --time 5 --cast cast.json
lexcut rig-preview --plan plan.json --pcc $loc --main $main --node R69 --cast cast.json --geometry --fps 24 --out review.html
lexcut audit --plan plan.json --pcc $loc --main $main --cast cast.json --out review.json
```

Use the main and LOC paths from the same compile. With `--pcc` the sampler reads the saved gesture keys, pose offsets and derived animations. Camera paths, actor marks and focus come from the plan. Without `--pcc` the viewer estimates the performance from source clips, before the compiler bakes bridges and corrections. If an installed camera differs from its plan, check the audit before relying on the viewer.

Open the local HTML file in a WebGL 2 browser. Play with Space, step with the arrow keys, drag to orbit, Shift-drag to pan and scroll to zoom. Use **Shot camera** to return to the planned edit. The viewer draws local meshes with plain materials. It can also show a skeleton without meshes. **Level** uses the geometry in the spec when exported with `--geometry`. The focus preview approximates defocus. Runtime LookAt, speech animation, lighting, cloth and custom material effects still need an in-game check.

The optional cast file maps actor names to mesh selections. Use `assets` to get the actual export numbers in your loaded packages. Select a rigged version with a Root bone. Add separate head, body and hair meshes as needed. The same fields work inside the spec's `cast` object, which is where to put any measurements the compiler should use.

```json
{
  "Owner": { "meshes": [{ "package": "BioH_Marine_00_NC", "export": 2294, "lod": 0 }] },
  "Player": { "meshes": [{ "package": "BIOG_HMF_HED_PROMorph_R", "export": 8630 }] }
}
```

A mesh's optional `morph` is a local JSON file containing one absolute XYZ triple per vertex in the selected LOD, in GPU vertex order. The sampler estimates displaced facial landmarks from neighbouring vertices. A cast member's `landmarks` dictionary can override a point with an XYZ offset in Head bone space. No save or mesh is modified. The HTML contains local geometry, so keep the file with your working assets.

The audit combines the normal geometry, visibility, style and package checker with motion measurements. `ok` covers hard and package checks. `review` gives node times or branch edges for editorial judgement, including hidden nods, fast reversals, agreement during a question, focus misses, jump cuts, pose changes, eye rotation, proximity and possible foot slide. The contact and eye values are bone estimates. A small lip distance alone cannot confirm the rendered expression. Inspect `warnings` for any compiled tracks that were unavailable. Use `--node` to restrict motion sampling, or omit it to compare poses across all branches.

## Choose acting and learn from dialogue

```powershell
lexcut anim-catalog build --limit 350
lexcut anim-catalog query --description "gentle stationary listener, minimal head movement, no nod" --limit 8
lexcut profile --actor hench_marine --corpus $corpus --out james.json
lexcut profile --actor Owner --pcc $loc --main $main --conv $conv --out local.json
```

The motion index measures signed pitch, yaw and roll, peak speed and changes of direction alongside arm and root motion. Descriptive search ranks keywords and measured movement. Use `--all-motion` for travel. In a gesture field, `"search:gentle speaker no nod"` chooses among compatible indexed dialogue clips. An explicit `Set.Sequence` still selects one clip.

Copy a profile JSON object into `cast.Owner.profile` or another cast member's `profile`. Speaker and listener rates, gesture frequency, weights, clip counts and standing pose preferences influence automatic choices. Mood and expression counts are for reference. Supply the full corpus with nodes, conversations and stage contexts to resolve Owner aliases and filter ambient and mod-only conversations. A nodes-only corpus uses literal actor tags. Use a particular package to learn from one conversation, including its FaceFX expressions.

Set `continuity` to true at the top of a spec for automatic restraint of repetitive or inappropriate procedural gestures. It preserves directed keys and paired moments. Inspect the node notes for changes. The judgement uses line text and mood heuristics, so review the conversation in context.

## Time dialogue, gaze and expressions

```powershell
lexcut voice --pcc $loc --main $main --conv $conv --node R44 --gender female --out voice.json
```

The reader decodes the local Wwise stream. Use `--stream` with the export number if ambiguous, or `--wave` for PCM or float WAV. It measures energy, pitch, peaks and pauses in roughly 10 ms intervals. Peaks are possible stresses, and low-energy unvoiced runs are possible breaths. Estimated word boundaries use speech energy and transcript length. For an exact cue, supply a separate `--words` file with ordered recording-relative times, such as `[{"word":"alone","start":1.17,"end":1.51}]`. The report marks these as `provided` and adds the VO offset.

This example belongs under a node in `directions`. Adjust the names and durations for the line.

```json
{
  "voice": {
    "gender": "female",
    "words": "line-words.json",
    "reactionWord": "alone",
    "offset": 0.12,
    "gestureWords": { "Player": "tonight" }
  },
  "gesture": { "Player": "HMM_DL_HeadGesture.DL_Head_05" },
  "splitEdit": "L",
  "reactionSetup": "inside",
  "gaze": [
    { "actor": "Player", "target": "Owner", "t": 0.4, "eyePitch": -0.12, "ease": 0.18 },
    { "actor": "Player", "target": "none", "t": 1.1, "eyePitch": 0 },
    { "actor": "Player", "target": "Owner", "t": 1.8 }
  ],
  "blinkOnGlance": true,
  "faceCurves": {
    "Eyebrow_Raise": [{"t":0,"value":0},{"t":0.6,"value":0.25},{"t":1.2,"value":0}]
  }
}
```

Gesture cues use word starts. Reaction cues use word ends. Use `word#2` for the second occurrence. Offset applies to both in seconds. Keep the gesture within its available acting window. An L edit holds the speaking voice over the listener's reaction. A J edit starts with the listener and reveals the speaker after their voice begins. Both are picture edits within one dialogue node and preserve the audio files. Use `reactionAt` or `reactionLead` for manual cuts.

Gaze changes can target another actor or `none`. Zero ease requests an instant LookAt, positive ease uses the engine transition. On the speaker, `eyePitch` also draws a timed FaceFX pitch curve over the requested ease interval. Use a small downward pitch for a glance at the lips, then a zero cue to return. `blinkOnGlance` adds spaced blinks when no blink track is present. Existing explicit blink controls take priority.

Face curves use time relative to VO start. Each named curve replaces that channel only. Use existing E_ expression channels, Blink, Eyebrow_Raise, Eye_Pitch, Eye_Yaw, Gaze_Eye_Pitch or Gaze_Eye_Yaw. Supply at least two ordered keys with weights between −1 and 1. Mouth phonemes are protected. Check both gender variants when available.

## Camera pacing

`plan` checks each variant and returns a `pacingIssues` count. The saved plan's `pacing` section and the beat sheet show the findings. `compile`, `check` and `audit` recalculate them from the current plan. The findings are advisory. They leave the camera keys, dialogue timing and animations intact.

For a quick review, use the `pacing` MCP tool or either command below. The second form works offline with JSON from `read-dialogue` for the same conversation.

```powershell
lexcut pacing --plan plan.json
lexcut pacing --plan plan.json --dialogue dialogue.json
```

Read the route in each short-shot warning. For example, `R51[1] → E90 (skipped) → R55[0]` means the second shot of R51 can cut directly to the first shot of R55. Indices start at zero. A reaction that lasts 1.38 seconds still counts as 1.38 seconds if the engine bypasses a one-second silent node. When multiple routes meet, the shortest continuous hold determines the warning. Matching end and start positions, angles and lenses carry a hold across lines, even if the speaker changes.

The estimate assumes zero time for silent links and blank lines without speech evidence, paired action or a fade. Waiting for the player at a wheel adds no guaranteed viewing time. The report lists these assumptions under `skippedNodes`. For a silent performance verified in game, use `"skipForPacing": false` in that node's direction. Set it to `true` for a node known to be bypassed. Kept spoken lines have unknown cameras and end the measured hold.

The following optional top-level spec values are the defaults. The larger of the shot and reaction minimums applies to a listener. Zero disables an individual limit. Measurements use visible portions of the planned camera keys, excluding motion before a cut. Peaks are measured per key interval. Total travel and rotation accumulate across a shot, including reversals.

```json
{
  "pacing": {
    "minShotSeconds": 2.0,
    "minReactionSeconds": 2.2,
    "maxCmPerSecond": 9,
    "maxDegreesPerSecond": 2.25,
    "maxFovPerSecond": 1.5,
    "maxTravelCm": 35,
    "maxRotationDegrees": 10
  }
}
```

Use the reported time and peak value to find the fastest part of the move. For a short reaction, consider carrying the same angle into the next line. For a quick pan or zoom, reduce the distance or spread the motion across more time. Preview intentional exceptions in game before changing them.

## Camera movement and focus

```json
{
  "cameraPath": [
    {"shot":0,"t":0,"pos":[40,3520,1070],"target":"Player","fov":35,"ease":1},
    {"shot":0,"t":1.5,"pos":[35,3516,1071],"target":"Player","fov":33,"ease":0.2},
    {"shot":0,"t":3,"pos":[32,3512,1071],"target":"Owner","fov":31,"ease":1}
  ],
  "focusKeys": [
    {"t":0,"target":"both","radius":18},
    {"t":1.8,"target":"Owner","duration":0.45,"radius":16,"blur":2.5}
  ]
}
```

Path keys must span the selected zero-based shot in node time. Use world positions and either a moving actor target or a `rot` triple in roll, pitch, yaw order. Ease 1 settles at a key. Lower values carry motion through it. The compiler receives sampled Hermite paths. Use `matchFrom` with a previous node ID to match the first view to its final camera transform and FOV. Leave the first shot free of custom path points in that case.

Set `dualFocus` to true to cover both faces across each shot. For a rack, use ordered `focusKeys` starting at zero instead. A focus change must finish within its shot. The checker reads back cut times, gaze targets and directed focus keys.

## Walking and contact

Each beat's walk can use `togetherWith` and `stagger` for a delayed start, `arriveAt` to fit a specific arrival time, `ease` from 0 to 1, `anticipate` for signed shoulder rotation in degrees, and `plantFeet` for bounded ankle correction during low, slow foot motion. Arrival must fit the clip and turn between 0.5× and 1.5× speed. The root and other animated bones use the same time warp. Inspect stops and turns in the preview.

Use `actions` for a particular partial step, lean, sit or other indexed animation. Each action takes actor, set, anim, t and optional rate, weight, blend, offset, pose and propMark. Offset selects a starting point in the clip. A prop mark must be within reach. Use an actual animation compatible with the actor and stage.

```json
{
  "contacts": [
    {"actor":"Owner","bone":"Lips","partner":"Player","target":"Lips",
     "start":4.77,"end":5.23,"fade":0.14,"limit":2.2},
    {"actor":"Player","bone":"LeftIndexFinger2","partner":"Owner","target":"Eye_Right",
     "mode":"avoid","gap":4,"start":2.1,"end":3.1,"fade":0.17,"limit":2}
  ]
}
```

Each constraint applies inside a single active action, gesture or pose transition. Tune the window to that clip. The solver samples the existing motion and fades the bounded correction in and out. `touch` aims for the specified gap. `avoid` only pushes away when too close. Use `offset` for a world XYZ adjustment. A partner may also name a mark for a fixed prop or seat target.

Fingertip and wrist cues move the arm through two-bone IK while preserving palm orientation. Toe and ankle cues use leg IK. Other landmarks such as Lips, Nose, Chest1, Pelvis and knees use a bounded root correction. Check foot contact after moving the root. Different constraints on the same driven chain need separate time windows. This is a local correction pass with residuals in the audit, so start from a suitable paired clip. Source assets stay intact.

## In-game rehearsal and comparisons

```powershell
lexcut controls
lexcut session --scene scene.json --node E53 --count 1 --gender female --out takes
lexcut branches --scene scene.json --node E88 --count 4 --limit 8
lexcut branches --scene scene.json --node E88 --count 4 --limit 3 --capture --out routes
lexcut compare --before takeA --after takeB --offset 0.1 --out compare.html
```

The session owns a temporary preview DLC and a single game process. Start with LE3 closed. Commands can come from the terminal or a text file passed to `--commands`, one command per line. MCP requires a file.

| Command | Effect |
| --- | --- |
| `pause`, `resume`, `speed 0.5` | Control playback |
| `step 4`, `wait 1.2` | Advance approximately four frames at the specified fps, or wait real seconds |
| `free`, `fov 40` | Toggle the debug camera or request a field of view |
| `snap` | Save the game window as a PNG |
| `jump R69 5.1` | Reload at a node and pause near the requested time, including an entry lead-in for replies |
| `replay`, `reload` | Unload the scene, reread the source packages and restart in the same process |
| `quit` | Close this preview process and remove its temporary DLC |

Live stepping and jumps use wall time and depend on engine latency. Use the viewer for exact sampled frames. Branch listing follows distinct, cycle-limited dialogue paths. Capture forces those choices in temporary copies, so the result tests staging independently of plot eligibility.

When a silent wheel cannot start a conversation by itself, rehearsal uses a spoken lead-in. For a selected reply behind a silent pass-through, it can link that reply directly to the lead-in in the test copy. The route lists the requested nodes and the capture lists the playback sequence. Inspect the overview sheet to confirm playback. Use the regular capture command with a retained wheel to test the wheel UI itself.

The comparison page reads the two captures' frames.json files and references the original PNGs. Keep both folders available.

## Regression check

Run `Tests/Pacing.Tests.ps1` in PowerShell 7 to check skipped links, branching holds, overrides and motion measurements using synthetic plans. It only needs the local Release build.

Run `Tests/Studio.Tests.ps1` in PowerShell 7 with `-Spec`, a generated human performance `-Node`, and a spoken `-VoiceNode`. Optional `-Cast` supplies meshes and `-ExpectedPlan` checks a saved baseline for changes in camera, gesture, focus and placement. It compiles into a fresh directory, checks packages and motion, tests voice timing input and verifies both source hashes.
