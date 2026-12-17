namespace LexCutscene.Gen;

/// <summary>
/// What the agent writes: intent only. No coordinates are required (marks can name probe spots), no keys, no clips.
/// </summary>
sealed class Spec
{
    public string Conversation;
    public string Pcc, Main;                       // LOC package with the conversation; main package with its StartConversation/BioStage
    public List<string> Level = new();             // packages whose geometry the scene happens in
    public List<string> Exclude = new();           // geometry exclusion rules ("Mesh", "Mesh@z>895")
    public Dictionary<string, CastMember> Cast = new(); // by actor tag ("Player", "hench_marine", ...)
    public Dictionary<string, MarkSpec> Marks = new();
    public string Area;                             // probe spot id or "x,y,z" where auto blocking should centre
    public List<BeatSpec> Beats = new();
    public List<string> Keep = new();               // node ids to leave exactly as they are
    public List<MomentSpec> Moments = new();        // paired performances (a kiss) with BioWare's staging
    public Dictionary<string, NodeDirection> Directions = new(StringComparer.OrdinalIgnoreCase); // optional per-node intent overrides
    public string Director;                         // optional Cine-AI director profile: bioware_romance | bioware_dramatic | bioware_casual | bioware_default
    public bool Lighting = true;                    // propagate cinematic BioEvtSysTrackLighting from template nodes
    public float GestureEyeScale = 1f;              // eye rotation on human nods and downward glances
    public int CameraSide;                          // -1 or +1 to choose a background, 0 to auto-select
    public bool Continuity { get; set; } // restrain automatic reactions across the actual dialogue graph
    public PacingLimits Pacing;                    // optional advisory camera thresholds
    public ulong Seed = 1;
    public int Variants = 1;
}

/// <summary>Optional per-node directions, including explicit performance and camera keys.</summary>
sealed class NodeDirection
{
    public bool? SkipForPacing;                    // override the silent-node playback estimate
    public string Mood;                             // override beat mood for this line
    public string Focus;                            // speaker | listener | two | ots
    public string Setup;                            // inside | clean | side | ots | two | wide
    public VoiceCue Voice { get; set; }
    public string SplitEdit { get; set; } // J: show listener first, L: let the line play over the reaction
    public List<CameraPoint> CameraPath { get; set; }
    public List<FocusPoint> FocusKeys { get; set; }
    public bool DualFocus { get; set; }
    public string MatchFrom { get; set; }
    public List<GazeCue> Gaze { get; set; }
    public Dictionary<string, List<FaceKey>> FaceCurves { get; set; }
    public bool BlinkOnGlance { get; set; }
    public List<ContactCue> Contacts { get; set; }
    public List<ActionCue> Actions { get; set; }
    public float? ReactionLead;                     // seconds before speech ends to cut to the listener
    public float? ReactionAt;                       // exact cut time in seconds from the start of the node
    public string ReactionSetup;                    // optional setup for the listener
    public float? FocusPullLead;                    // seconds before speech ends to pull focus across a two-shot
    public bool Ease;                               // feather the start and stop of a camera move
    public string Size;                             // ECU | CU | MCU | MS | MWS | FS | WS
    public string Move;                             // static | push | arc | drift | crane
    public bool? Hold;                              // true = prefer holding previous shot, false = fresh cut
    public Dictionary<string, string> Gesture;      // actor tag -> semantic cue (nod, headshake, shrug, vulnerable, warm, playful, emphatic, still, look_down, weight_shift)
    public Dictionary<string, float> GestureAt;    // actor tag -> onset in seconds for the directed gesture
    public Dictionary<string, float> GestureWeight; // actor tag -> dialogue gesture weight, 0 omits the gesture
    public Dictionary<string, float> GestureRate;   // actor tag -> dialogue gesture playback rate
    public Dictionary<string, float> Expression;   // speaker's FaceFX E_ channels and peak weights
    public float ExpressionAt;                     // seconds from the start of the speaker's VO
    public float? BlinkAt;                         // seconds from the start of VO
    public float? BlinkUntil;                      // optional time to start opening the eyes
    public Dictionary<string, string> LookAt;       // actor tag -> target tag or "none"
}

sealed class CastMember
{
    public PerformanceProfile Profile { get; set; }
    public List<MeshRef> Meshes { get; set; }
    public Dictionary<string, float[]> Landmarks { get; set; }
    public float? Eye;          // eye height above pawn origin (cm)
    public string Skeleton;     // HMM / HMF / ...
    public float? KeyLight, FillLight;  // minimum scale for each light, retaining the rig's colour
}

sealed class MarkSpec
{
    public float[] Pos;         // pawn origin, or floor point (z is snapped to floor + 88)
    public string Spot;         // probe spot id (S#) instead of Pos
    public float? Yaw;          // facing; default: towards the other actor of the beat
    public string Facing;       // mark name to face
    public string Bone;         // pin to this stage bone where it stands (never moved): for bones kept nodes use
}

/// <summary>
/// A paired performance in one node, staged the way BioWare stages it: the two actors face each other at the clip's
/// spacing, each plays the enter clip into the held pose, the cameras cover the couple with slow moves, and the node
/// can fade to black and stay black for whatever the level plays next.
/// </summary>
sealed class MomentSpec
{
    public string Node;
    public string Kind = "kiss";   // kiss | hold_hands | cheek_touch (or custom ASet/AAnim + BSet/BAnim)
    public string A = "Owner";     // the actor in the A role (BioWare gives kiss/hold_hands A to the male partner; cheek_touch A to the toucher)
    public string B = "Player";    // the actor in the B role
    public float At = 1.0f;        // seconds into the node when the enter clip starts
    public bool FadeOut;           // fade to black over the end of the node and hold black after it
    public bool Linger;            // stay in the moving couple shot through the fade
    public string ASet, AAnim, AIdle;  // optional custom AssetDB/game clip overrides for actor A
    public string BSet, BAnim, BIdle;  // optional custom AssetDB/game clip overrides for actor B
    public float Spacing;              // optional paired spacing override in cm (default by kind: kiss/hold_hands=100, cheek_touch=65)
    public float? StartOffset;         // optional actor A enter clip start offset override in seconds
    public float? BStartOffset;        // optional actor B enter clip start offset override in seconds
    public float? Rate;                // optional playback rate override
    public float? BridgeDuration;      // seconds on screen to blend out of the preceding handhold
    public float KissReachCm;          // extra distance closed by the pair during lip contact
    public float CheekOutCm, CheekDropCm; // move the touching hand outward and down during contact
    public string HoldUntil;           // keep the paired idle pose active across following nodes until this node ID (e.g. hold_hands until R69 kiss)
    public bool? HoldPose;             // true: pose transition into Idle (kiss/hold_hands); false: one-shot gesture (cheek_touch)
    public float? RootForwardCm;       // optional smooth forward Root.X reach envelope in cm (e.g. cheek_touch without pawn encroachment)
    public float? ShoulderScale;       // optional shoulder elevation attenuation (0..1, e.g. 0.93 lowers Garrus-height reach to human cheek)
}

sealed class BeatSpec
{
    public List<string> Nodes = new();             // ids; "E44..E60" expands along the dialogue flow from E44 until E60
    public string Mood;                            // neutral warm tender playful sad tense angry fear
    public string Intimacy;                        // social | personal | close | intimate
    public string Pacing;                          // slow | measured | normal | brisk
    public string CameraMotion;                    // static | calm | gentle | normal | dynamic
    public Dictionary<string, string> Poses;       // actor tag -> stance (neutral | relaxed | attentive | step_forward | arms_crossed | hands_behind)
    public Dictionary<string, string> Blocking;    // actor tag -> mark name; omitted = keep previous / auto
    public List<WalkSpec> Walks = new();
    public List<string> Allow = new(), Avoid = new(); // shot sizes
    public string Notes;
}

/// <summary>Who walks to which mark, in which node (default: the beat's first node). At (seconds, default 0) delays the walk start inside the node (e.g. a partner following ~1s after the lead walker). NoTurn overrides the automatic post-walk turn heuristic (null = auto: skip unnecessary turns when a walker already arrives within ~65 deg facing their partner).</summary>
sealed class WalkSpec
{
    public string Who, To, Node;
    public float At;
    public string TogetherWith { get; set; }
    public float Stagger { get; set; }
    public float? ArriveAt { get; set; }
    public bool? NoTurn;
    public bool PlantFeet { get; set; }
    public float Ease { get; set; }
    public float Anticipate { get; set; }
}

/// <summary>The generated cutscene: every value the compiler writes, plus the reasoning the checker reports.</summary>
sealed class Plan
{
    public string Conversation, Pcc, Main, OwnerTag, Director;
    public ulong Seed;
    public string StyleBuilt;
    public Dictionary<string, MarkPlan> Marks = new();
    public Dictionary<string, ActorInfo> Actors = new();
    public string StageTag;
    public List<NodePlan> Nodes = new();
    public List<string> Notes = new();
    public Spec Spec;
    public PacingReport Pacing;                    // snapshot for this variant. Recompute after manual edits.
}

sealed class ActorInfo { public float Eye; public string Skeleton; }

sealed class MarkPlan { public float[] Pos; public float Yaw; public string Bone; public bool Pinned; }

sealed class NodePlan
{
    public string Id, Speaker, Listener, Text, Mood, Intimacy;
    public int Beat;
    public float Length, SpeechStart, SpeechEnd;
    public bool Keep, CreateMatinee, AfterWheel, IsWheelHub;
    public Dictionary<string, List<ActorKey>> ActorKeys = new();
    public float[] Fade;            // [start, end]: fade to black over this span, then the screen stays black
    public string Moment;           // kind of paired performance in this node
    public Dictionary<string, List<FacingKey>> Facing = new();
    public List<ShotPlan> Shots = new();
    public Dictionary<string, GesturePlan> Gestures = new();
    public Dictionary<string, string> LookAt = new();   // actor -> who they look at from the node's start
    public List<GazeCue> Gaze;
    public VoiceAnalysis Audio;
    public List<DofKey> Dof = new();
    public List<string> Notes = new();
    public NoveltyInfo Novelty;
}

sealed class ActorKey { public float T; public float[] Pos; public float Yaw; }
sealed class FacingKey { public float T; public string Mark, Bone; public float Yaw; }

sealed class ShotPlan
{
    public float Start, End;
    public string Subject, Role, Type, Size, Move, Setup;
    public int Profile = -1;
    public bool Held, Mirrored, Reused;
    public List<CamKey> Keys = new();
    public float Fov, FovEnd;
    public float[] Screen;          // subject eyes on screen at the start
}

sealed class CamKey { public float T; public float[] Pos; public float[] Rot; public float Fov; }

sealed class GesturePlan
{
    public string StartPoseSet, StartPoseAnim;
    public float StartPoseOffset;
    public float StartPoseRate = 1f; // < 1 slows looping standing idle poses via a derived AnimSequence
    public List<GestureKey> Keys = new();
}

sealed class GestureKey
{
    public float T;
    public string Set, Anim;
    public string TransSet, TransAnim; // played first, then Set/Anim held as the pose (BioWare's enter -> idle keys)
    public bool Pose;
    public float Rate = 1, StartOffset, BlendIn = 0.2f, BlendOut = 0.25f, Weight = 1;
    public bool OneShot, PlayUntilNext, TerminateAll;
    public string BridgeFromSet, BridgeFromAnim; // loop to blend into TransAnim/Anim
    public float? BridgeFromTime;                // playback position of the loop at the cut
    public float BridgeDuration;                 // clip seconds before playback rate is applied
    public StrideEdit Stride;
    public List<BoneAdjustment> Adjustments;
    public float KissReachCm;                    // this actor's share of the additional reach
    public float CheekOutCm, CheekDropCm;
    public float EyeScale = 1f;
    public float TrimStart;                      // bake exact start-time trim into a derived AnimSequence (works on Pose=true TransAnim too)
    public float RootForwardCm;                  // smooth forward Root.X reach envelope (cm) baked into a derived AnimSequence
    public float ShoulderScale;                  // optional shoulder elevation attenuation relative to frame 0 (e.g. 0.93)
    public float HeadLeanDeg;                    // optional smooth head/neck tilt (+deg = right cheek lean) baked into a derived AnimSequence
    public float TargetLengthSec;                // optional timeline length (s) before TrimStart so paired partner clips sync 1:1
    public float TurnAlignDeg;                   // retarget a mocap turn clip's Root yaw curve to start at TurnAlignDeg and end at 0 (DL_Idle)
    public string Why;
}

sealed class DofKey { public float T, Focus, Inner, Blur, Falloff, MaxNear, MaxFar, InterpolateSeconds; }

sealed class NoveltyInfo { public float Distance; public string Nearest; }
