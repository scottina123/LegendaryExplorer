# lexcut: new LE3 conversation cutscenes in BioWare's style

`lexcut` directs a whole LE3 conversation: camera shots and cuts, camera moves, depth of field, actor marks,
facing, walks, idle poses and gestures. It never copies a BioWare timeline and never asks an agent to type keys.

You (or an agent) give it three things:

- the conversation,
- the level,
- your intent for each part of the scene: beats, mood, intimacy, marks, walks.

It writes new matinees. The style comes from what it measured across all 1,230 LE3 conversations: how big the
shots are, where they sit around the line of action, when the cuts fall, how often cameras move, and how often
and when people gesture.

The agent's job is directing: read the whole dialogue, look at the level, and decide what each part of the scene
is about. The tool turns that into keys. If a result looks wrong, change the spec or the seed. Do not edit keys.

## Performance tools

Every generated variant gets a [camera pacing review](Performance.md#camera-pacing).
Check the beat sheet for short reactions, skipped silent nodes and fast or heavy camera moves.
Run `lexcut pacing --plan plan.json` to review an edited plan. The checks leave your timing and framing intact.

See the [performance and rehearsal guide](Performance.md) for word cues, gaze and expression curves,
character profiles, camera paths, contact correction, foot planting, the skinned WebGL viewer, branch
capture and in-game testing. These controls are optional. Use `audit` with the compiled package paths
to check the saved result against its plan.

## Build

```
dotnet build LegendaryExplorer/LexCutscene/LexCutscene.csproj -c Release
```

The output is `bin/Release/net10.0/lexcut.exe`. Global options:

- `--game <ME3 folder>` (or the env var `LEXCUT_GAME`). Default: `C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3`.
- `--data <folder>` (or `LEXCUT_DATA`). Default: `%LOCALAPPDATA%\LexCutscene`. This folder holds `corpus/`, `style.json` and the root-motion cache.

### One-off setup

1. In LEX, run *Asset Database > Cutscene Corpus* into `<data>/corpus`.
2. Run `lexcut style build`. This takes a few minutes and writes `<data>/style.json`.
3. Run `lexcut anim-catalog build` to measure bone-level kinematics (arms, head nods/shakes, root yaw) across BioWare's dialogue animation library into `<data>/anim_catalog_v1.json`.
4. Run `lexcut style report` to read what was learned.

## Use it from Claude Code (MCP)

`lexcut mcp` serves every verb as an MCP tool on stdio. To register it for a project, add this to `.mcp.json`:

```json
{
  "mcpServers": {
    "lexcut": {
      "command": "C:/Users/<you>/source/repos/LegendaryExplorer/LegendaryExplorer/LexCutscene/bin/Release/net10.0/lexcut.exe",
      "args": ["mcp"]
    }
  }
}
```

Or register it from the command line:

```powershell
claude mcp add lexcut -- "<path>\lexcut.exe" mcp
```

| Tool | Verb |
|---|---|
| `read_dialogue` | `read-dialogue` (script format by default) |
| `probe_level` | `probe-level` |
| `style_report` | `style report` |
| `plan` | `plan` |
| `preview` | `preview` (contact sheets + interactive `storyboard.html`) |
| `storyboard` | `storyboard` |
| `check` | `check` |
| `compile` | `compile` |
| `capture` | `capture` (supports fast `node`/`count` single-node capture) |
| `anim_catalog_build` / `anim_catalog_query` | `anim-catalog build` / `query` |
| `search_anims` | `search-anims` |

Every verb also works as a plain command line that prints JSON. An agent without MCP can call the exe through a
shell.

## Agent workflow

1. **Read the whole conversation.**
   ```
   read_dialogue pcc=<LOC pcc> conv=<name> main=<main pcc>
   ```
   Read every node and branch, with speakers, lines, wheel slots, lengths and speech timing. Decide the beats:
   where the mood or the closeness changes, and where someone should move.

2. **Look at the level.**
   ```
   probe_level level=<level pcc> pcc=... conv=... [exclude=...]
   ```
   Open the PNG. It shows the walkable floor, candidate spots S1, S2, ... and the stage marks. If a floor or ceiling
   mesh hides the room, exclude it, for example `Nor_Floor_8x4@z>895`.

3. **Write a spec** (format below). It holds intent only.

4. **Plan.**
   ```
   plan spec=<spec.json> [seed=n] [variants=k]
   ```
   This writes `plan.json` and a beat sheet `plan.txt`: shots, gestures, walks and notes. Read the notes: they say
   when a walk or a mark did not work, and why.

5. **Preview.**
   ```
   preview plan=<plan.json> [node=E12]
   ```
   Look at the contact sheets. Blue is Player, orange is the owner, and the small white block is the nose (facing).
   Every frame is the middle of its shot. With `node=`, you get the start, middle and end frames of each shot.

6. **Check.**
   ```
   check plan=<plan.json>
   ```
   `ok` must be true.
   - `hard`: a camera inside geometry, a face not visible, someone blocking the shot, a walk off the floor, and so on.
   - `style`: our medians next to BioWare's P5/P50/P95.
   - `package`: integrity of the compiled files, once they exist.

   Fix problems in the spec (marks, allowed sizes, beats) or try another seed, then plan again.

7. **Compile.**
   ```
   compile plan=<plan.json>
   ```
   This writes copies of both packages to `out/` next to the plan. Then run `check` again, which checks the
   packages too. `in_place=true` overwrites the original packages after making `.lexcut-<time>.bak` backups. Never
   point it at files in the game folder unless you mean to.

8. **Watch it in the game.**
   ```
   capture scene=<scene.json> [seconds=150] [fps=6] [gender=female]
   ```
   This plays the compiled scene in LE3 and records the game window. It needs the LEX interop ASI
   (`Binaries/Win64/ASI/LE3LEXInterop-*.asi`), and LE3 must be closed. It builds a throwaway DLC, `DLC_MOD_LexCutTest`,
   mounted above every mod. That DLC holds a small map that streams the scene's levels, plus copies of the two
   packages. The conversation runs on one path: listed wheels take the given reply, and other wheels take the first
   reply that does not loop back. The DLC is always deleted afterwards (`capture --cleanup` deletes a leftover).
   In a fresh LE3 session, `gender=female` selects the female soldier model before loading the test map and sets the dialogue gender. This uses the stock character appearance. Set `"nativeFrames": true` in the capture scene to inspect focus and movement at game-window resolution.

   ```json
   {
     "levels": ["BioD_Nor", "BioA_Nor_100Cabin", "BioD_Nor_100Cabin", "BioD_Nor_100CabinDLC", "BioH_Marine_00"],
     "main": "out/BioD_Nor_143RomJames.pcc",
     "loc": "out/BioD_Nor_143RomJames_LOC_INT.pcc",
     "conversation": "norhen_james_rom_d_dlg",
     "choices": { "E88": "R45" },
     "start": { "x": -100, "y": 3400, "z": 1000 }
   }
   ```
   (`BioD_Nor` holds the Normandy stage camera actors `Cam1`/`cam2`/`Cam3` and is added automatically whenever a Normandy level is listed.)
   It writes `frames/`, `overview_NN.png` (a frame every 1.5 s) and a sheet per node. Use
   `capture-sheet capture=<dir> from=<s> to=<s>` for a closer look at any stretch. A conversation that needs its
   level's own Kismet first (stunt actors, plot setup) may not start straight away.

   `clip set=<AnimSet> anim=<Sequence>` prints a clip's root path and yaw over time. Use it to see where a clip
   leaves the actor.

## How the cameras are chosen

The cameras follow how BioWare covers a two-person conversation (530 conversations measured):

- **A bank of setups per staging.** Each time the actors take new places, the planner solves a small bank of
  setups for each actor:
  - over-the-shoulder,
  - 3/4 two-shot,
  - inside single,
  - side single,
  - clean single,
  - wide.

  Each setup is placed with BioWare's formula for the spacing d. For example, an over-the-shoulder sits 0.32·d + 39
  cm behind the other actor and about 45 cm off the line. If the formula's position fails the geometry or framing
  checks, the nearest valid variation is used instead.
- **One side of the line** for the whole scene. A reverse shot is the mirror of its partner.
- **Editing.**
  - Roughly a third of lines hold the previous shot; substantive spoken lines always feature the speaker, cutting from a held listener beat to the speaker if needed.
  - Long lines cut at FaceFX phrase pauses to a listener reaction beat.
  - Lines with long pre-speech lead-ins (entrances/pauses) open on an establishing two-shot or walk-tracking shot before cutting onto the speaker.
  - The top setups carry most of the scene with mirrored shot/reverse-shot symmetry.
- **Lenses.** Closer beats use the long portrait lenses of the cabin romance scenes: FOV 30–34 for close and 28–32 for intimate, with guaranteed headroom on CU/MCU/MS/two-shots.
- **Moves.**
  - Roughly 60–70% of dialogue shots are static, matching BioWare's Normandy conversations. The rest are calm, deliberate push-ins, subtle drifts, and gentle arcs (2.5–7.5 cm/s), validated across 5 sample points along `[t0, t1]` with generous anti-clipping body clearance (`>= 68–82 cm`).
  - Moving shots use `CIM_Linear` keys placed directly at `t0` and `t1` so Unreal Engine 3 matches `Scene.CamAt` identically and held shots continue smoothly across node boundaries with zero velocity or position jump.
  - Silent dialogue-wheel hub nodes hold the previous shot rather than flash-cutting, and axial jump-cuts between similar singles on the same subject are avoided.
- **Performance & Lighting.**
  - Standing poses stay active on every node with continuous, staggered per-actor phase offsets so actors never reset to frame 0 or sway in lockstep.
  - Gestures come from a curated, semantically tagged BioWare standing library matched to each line's linguistic cues (nods, headshakes, shrugs, vulnerable looks, warm tilts, expressive hands) and mood, with natural weights, on-screen timing, intimacy/shot-size gating, and subtle weight shifts/pose breakers so neither speaker nor listener ever freezes like a statue.
  - Cinematic `BioEvtSysTrackLighting` rigs present in the conversation are propagated automatically across generated nodes and re-oriented per actor using LE3's exact spherical-harmonics rotation so faces receive balanced 3/4 Rembrandt lighting regardless of re-blocking (`"lighting": true` by default).

## Spec format

```json
{
  "conversation": "norhen_james_rom_d_dlg",
  "pcc": "D:/mod/BioD_Nor_143RomJames_LOC_INT.pcc",
  "main": "D:/mod/BioD_Nor_143RomJames.pcc",
  "level": ["BioA_Nor_100Cabin.pcc"],
  "exclude": ["Nor_Floor_8x4@z>895"],
  "marks": {
    "shep": { "spot": "S2" },
    "james_door": { "spot": "S10" },
    "james": { "pos": [120, -340, 920], "facing": "shep" }
  },
  "beats": [
    { "nodes": ["E0..R0"], "mood": "warm", "intimacy": "social",
      "blocking": { "Owner": "james_door", "Player": "shep" } },
    { "nodes": ["E44..E45"], "mood": "warm", "intimacy": "personal",
      "walks": [ { "who": "Owner", "to": "james", "node": "E44" } ] },
    { "nodes": ["E53..E65"], "mood": "tender", "intimacy": "close", "avoid": ["FS", "WS"] }
  ],
  "keep": ["E70"],
  "seed": 1
}
```

### Top-level fields

- **`director`**: optional cinematography profile (`bioware_romance`, `bioware_dramatic`, `bioware_casual`, `bioware_default`, or shorthand `romance`/`dramatic`/`casual`). Auto-selected from beat moods/moments if omitted. Drives BioWare Markov editing transitions (`StyleModel.Editing.Intra`/`Inter`), beat emotional intensity arcs, and two-shot cadence.
- **`level`**: the packages that hold the room's geometry. `exclude` hides meshes by name (`Mesh` or `Mesh@z>895`).
- **`marks`**: named places for actors.
  - Use a probe `spot`, a `pos` (the pawn origin, or a floor point), or a stage `bone` (for example `Node2`).
  - A `bone` mark is pinned: the bone is never moved, so kept nodes that SetFacing on it still work. Use it for
    the marks of nodes you `keep`.
  - Optional: `yaw`, or `facing` (the name of another mark).
  - Without marks, a beat gets automatic blocking. This picks spacing from BioWare's measured distances for the
    beat's intimacy and the spot that gives the cameras the most room (`area` sets the centre).
- **`keep`**: node ids to leave exactly as they are. Nodes that cannot be reached from the start nodes are
  always left as they are.
- **`moments`**: paired performances, staged and covered the way BioWare does them.
  `{ "node": "R69", "kind": "kiss", "a": "Owner", "b": "Player", "at": 0.9, "fadeOut": true }`
  - `kiss` uses `2P_Kissing_Male_Female`. `a` is the male partner (`HMM_2P_KissMale`). `b` is the other actor
    (`HMF_2P_Main`). BioWare's male-male kiss (Cortez) also gives Shepard B.
  - The moment's beat must place both actors (blocking or a walk). One of the two marks is moved so they stand
    at the paired clip's spacing, face to face. Pinned (`bone`) marks are never moved.
  - A kiss can follow `hold_hands` set to `holdUntil` the kiss node. The two actors blend from the handhold into the kiss on the cut from the cue line.
    Set `bridgeDuration` on the kiss to ease out of the handhold over that many seconds of screen time. This leaves the later part of the clip at the selected `rate`.
    For the default kiss pair, `kissReachCm` closes an additional 0 to 4 cm during contact. Both partners share the adjustment equally. Check the result with the target faces in game.
  - For the default `cheek_touch`, set `cheekOutCm` to move the hand toward the touching actor's left and `cheekDropCm` to lower it during contact. Both accept 0 to 10 cm and default to 0. Use the same values for a continuation across a cut. The shoulder and elbow follow the wrist while the palm keeps its original angle.
  - Optional `aSet`/`aAnim`/`aIdle`, `bSet`/`bAnim`/`bIdle`, `spacing`, and `startOffset` overrides allow using any paired animation discovered via `search-anims`.
  - With `fadeOut`, the screen stays black after the fade. Add `"linger": true` for a sustained three-quarter two-shot through the kiss and a fade near the end of the node.
- **`gestureEyeScale`** controls how far the eyes rotate in human downward glances and nods. Use `1` for the original movement, `0` for neutral eyes or a fraction such as `0.2` for a softer glance. Head motion, blinks and separate look-at tracks are preserved.
- **`cameraSide`** selects the side of the axis between the two actors in tag order. Use `0` for automatic selection or `-1` or `1` to choose a background.
- **`lighting`**: default `true`. Propagates cinematic `BioEvtSysTrackLighting` tracks found in the conversation across generated nodes and re-orients each actor's `SFXLightRig` to match their actual facing yaw, lifting dim rigs and adding subtle rim separation when absent.
  - Each `cast` member can set `keyLight` and `fillLight` as minimum light scales.
- **`directions`** maps each node ID to optional directions for that line.
  - Choose a `setup` from `two`, `wide`, `ots`, `inside`, `clean` or `side`. Check the beat sheet for any fallback. Set `ease` to true to soften the start and end of a camera move.
  - `reactionLead` cuts to the listener this many seconds before speech ends. Use `reactionSetup` for the second angle. Leave at least 0.8 s on each side of the cut.
  - Use `reactionAt` for a precise cut measured in seconds from the start of the node, including a brief reaction after the speaker finishes. The cut must fall inside the node. Choose only one of `reactionAt`, `reactionLead` and `focusPullLead`.
  - Alternatively, `focusPullLead` starts a 0.75 s focus shift to the listener in a two-shot. It needs at least 38 cm of depth between the faces.
  - `gestureAt` gives an actor's directed gesture a start time in seconds from the start of the node, e.g. `"gestureAt": { "Owner": 0.6 }`.
  - `gestureWeight` and `gestureRate` adjust an actor's dialogue gestures on that line. For instance, `"gestureWeight": { "Player": 0, "Owner": 0.3 }, "gestureRate": { "Owner": 0.7 }` omits the player's reaction and gives the owner a light gesture at 70% speed. Weights range from 0 to 1. Rates must be positive. Starting poses, walks and paired movements keep their own settings.
  - `expression` maps the speaker's existing FaceFX `E_` channel names to weights above 0 and up to 1. `expressionAt` and `blinkAt` are in seconds from the VO event. Both voice variants receive the new curves. Existing channels are preserved.
    Use `blinkUntil` with `blinkAt` to hold the speaker's eyes closed until a specific time.
  - `focus`: `speaker`, `listener`, `two`, or `ots`.
  - `gesture`: `{ "Player": "nod" | "headshake" | "shrug" | "vulnerable" | "look_down" | "warm" | "playful" | "emphatic" | "weight_shift" | "still" }`.
  - `lookAt`: `{ "Owner": "Player" | "none" }`.
- **`seed`** / **`variants`**: different but equally valid versions of the same intent.

### Beat fields

- **`nodes`**: node ids or ranges.
  - `E0..E44` (or `E0-E44`) means every node on the dialogue flow from E0 to E44.
  - Nodes outside every beat inherit the beat of the node before them.
- **`mood`**: neutral, warm, tender, playful, sad, tense, angry or fear. It steers shot choice and gestures.
  Neutral lines take the beat's mood.
- **`intimacy`**: social, personal, close or intimate. It sets the distance between actors, facing tightness, and shot sizes.
- **`pacing`**: `slow`, `measured`, `normal`, or `brisk`. Steers hold rate and internal cut rhythm.
- **`cameraMotion`**: `static`, `calm`, `gentle`, `normal`, or `dynamic`. Defaults to `calm` for warm/tender or close/intimate beats.
- **`poses`**: actor -> stance (`neutral`, `relaxed`, `open`, `attentive`, `step_forward`, `arms_crossed`, `hands_behind`).
- **`blocking`**: actor → mark, from the beat's first node. Actors are `Player`, `Owner` or a tag.
- **`walks`**: `{who, to, node}`. The actor walks to the mark with a real clip that stops on its origin, starting
  on the node's first frame. The clips are the DL enter-walks, the tail of `Wander_LongWalkEnter` (a short approach
  that slows to a stop) and the half-turn steps. The planner picks the clip, its start and its direction so that:
  - the actor lands on the mark,
  - the actor ends within 15° of facing their partner, followed by a small turn of about 11° over 0.9 s.

  A clip that starts mid-stride blends in from the idle. The walker looks at their partner from the first step.
- **`allow`** / **`avoid`**: shot sizes (ECU CU MCU MS MWS FS WS).

## What it writes

- **One InterpData per directed node.** Missing entry matinees are created.
  - Director cuts, camera groups (the BioStage cameras, through `m_nmSFXFindActor`), moves, FOV and DOF.
  - Player/Owner groups with SetFacing on the stage marks, gestures, idle poses and walk clips.
  - Conversation tracks (VO, FaceFX, events) and other groups are kept, minus any tracks that would fight ours.
- **A stage mesh copy** (`ST_LexCut_<conv>_mesh`) with its node bones moved onto the marks.
- **Clips missing from the conversation's dynamic anim sets**, imported and listed.
- **Matinees for hub entries** that had none (1 s, cameras only), so the wheel never shows a stale shot.
- **Player ToggleHidden actions removed** from the conversation's sequence, because they would hide Shepard in
  our shots.
- **Camera limits** come from BioWare's own range: pitch and FOV between the corpus P1 and P99.

## Limits

- **Check results in the game** with `capture`. A plan that passes `check` has only passed geometry and style
  checks.
- **Walks through a doorway** usually fail the clearance test. The beat sheet notes this; pick marks on the same
  side of the door, or move the actor on a cut, as BioWare usually does.
- **Wheel replies without a matinee** are left as they are (pass-through).
- **Previews show geometry and simple figures only**: no lighting, materials or real bodies.
