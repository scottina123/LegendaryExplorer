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
    public ulong Seed = 1;
    public int Variants = 1;
}

/// <summary>Optional per-node directing intent: still pure intent, never raw keys.</summary>
sealed class NodeDirection
{
    public string Mood;                             // override beat mood for this line
    public string Focus;                            // speaker | listener | two | ots
    public string Size;                             // ECU | CU | MCU | MS | MWS | FS | WS
    public string Move;                             // static | push | arc | drift | crane
    public bool? Hold;                              // true = prefer holding previous shot, false = fresh cut
    public Dictionary<string, string> Gesture;      // actor tag -> semantic cue (nod, headshake, shrug, vulnerable, warm, playful, emphatic, still, look_down, weight_shift)
    public Dictionary<string, string> LookAt;       // actor tag -> target tag or "none"
}

sealed class CastMember
{
    public float? Eye;          // eye height above pawn origin (cm)
    public string Skeleton;     // HMM / HMF / ...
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
    public string Kind = "kiss";   // kiss: HMM_2P_KissMale A (leads) + HMF_2P_Main B
    public string A = "Owner";     // the actor in the A role (BioWare gives it to the male partner)
    public string B = "Player";    // the actor in the B role
    public float At = 1.0f;        // seconds into the node when the enter clip starts
    public bool FadeOut;           // fade to black over the end of the node and hold black after it
    public string ASet, AAnim, AIdle;  // optional custom AssetDB/game clip overrides for actor A
    public string BSet, BAnim, BIdle;  // optional custom AssetDB/game clip overrides for actor B
    public float Spacing;              // optional paired spacing override in cm (default 100)
    public float? StartOffset;         // optional enter clip start offset override in seconds (default 0)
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

/// <summary>Who walks to which mark, in which node (default: the beat's first node). At (seconds, default 0) delays the walk start inside the node (e.g. a partner following ~1s after the lead walker).</summary>
sealed class WalkSpec { public string Who, To, Node; public float At; }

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
    public string Why;
}

sealed class DofKey { public float T, Focus, Inner, Blur, Falloff, MaxNear, MaxFar; }

sealed class NoveltyInfo { public float Distance; public string Nearest; }
