using LexCutscene.Util;

namespace LexCutscene.Style;

/// <summary>
/// BioWare's cutscene style in numbers, learned from the corpus by <see cref="StyleBuilder"/>. Nothing here is a
/// BioWare timeline: it holds distributions (framings in a speaker/listener frame, shot counts, cut placement against
/// speech, shot-to-shot transitions, normalised motion profiles, gesture timing and clip usage, actor spacing).
/// </summary>
sealed class StyleModel
{
    public int Version = 1;
    public string BuiltUtc;
    public Dictionary<string, int> Counts = new();
    public List<FramingSample> Framing = new();
    public EditingModel Editing = new();
    public MotionModel Motion = new();
    public PerformanceModel Performance = new();
    public BlockingModel Blocking = new();
    public Dictionary<string, DofSetting> Dof = new();
    public Dictionary<string, Pct> Metrics = new();
    public List<NodeSignature> Signatures = new();

    static StyleModel loaded;
    public static StyleModel Load()
    {
        if (loaded != null) return loaded;
        if (!File.Exists(Env.StylePath)) throw new UsageException($"no style model at {Env.StylePath}: run 'lexcut style build' first");
        return loaded = Json.ReadFile<StyleModel>(Env.StylePath);
    }
}

/// <summary>
/// One measured BioWare camera setup, expressed in the frame of the line between subject and partner: origin at the
/// subject's eyes, Fwd towards the partner, Side to the right of that, Up vertical. That frame transfers to any two
/// actors in any level; raw world positions do not.
/// </summary>
sealed class FramingSample
{
    public string Size, Type, Role, Mood;  // Type: single | ots | two. Role: speaker | listener
    public float Fwd, Side, Up;            // camera offset from the subject's eyes (cm)
    public float D;                        // subject to partner distance (cm, flat)
    public float RelYaw, Pitch, Fov;       // camera yaw relative to subject->partner yaw; pitch; horizontal FOV
    public float Sx, Sy;                   // subject's eyes on screen (-1..1, y up)
    public float Px = float.NaN, Py = float.NaN; // partner's eyes on screen when in front of the camera
    public float Dist;                     // camera to subject eyes
    public float Dur;                      // shot duration
    public string Move;                    // "static" or move labels joined with '+'
    public float[] Delta;                  // distance, azimuth, height, yaw, pitch, fov change over the shot
    public int Conv;                       // conversation number (for diversity)
}

sealed class EditingModel
{
    public float[] LengthBins = [2, 3, 4, 5, 6.5f, 8, 11, 1000];
    /// <summary>"E|bin" / "R|bin" -> counts of 1..6 shots.</summary>
    public Dictionary<string, int[]> ShotCounts = new();
    /// <summary>Shot count -> samples of normalised internal cut positions.</summary>
    public Dictionary<string, List<float[]>> CutPositions = new();
    public float GapCutRate, AfterSpeechCutRate;
    /// <summary>Seconds from the nearest phrase end to a cut placed near one (negative = before the phrase ends).</summary>
    public List<float> CutOffsetFromPhraseEnd = new();
    public Dictionary<string, Dictionary<string, int>> Intra = new(), Inter = new(), First = new();
    public Dictionary<string, int> States = new();
    public float HoldAcrossNodes, SetupReuse, LineCross;
    public Dictionary<string, Pct> ShotLength = new();
}

sealed class MotionModel
{
    /// <summary>"size|durationBin" -> share of shots that move.</summary>
    public Dictionary<string, float> MoveRate = new();
    public float[] DurationBins = [1.5f, 3, 5, 8, 1000];
    public List<float[]> Profiles = new();
    public List<float> ProfileWeights = new();
    public List<float> ProfileDurations = new();
}

sealed class PerformanceModel
{
    public Dictionary<string, Pct> Density = new();          // role -> gestures per second
    public Dictionary<string, List<float>> Intervals = new(); // role -> seconds between gesture onsets
    public Dictionary<string, List<float>> FirstOnset = new(); // role -> first onset (speaker: from speech start; listener: from node start)
    public List<float> StressOffsets = new();               // onset minus nearest stress (speaker gestures)
    public float StressAligned;                             // share of speaker gestures within 0.5 s of a stress
    public Dictionary<string, float> ListenerGestureRate = new(); // mood -> share of nodes where the listener gestures
    public Dictionary<string, ClipUsage> Clips = new();     // "Set.Anim"
    public Dictionary<string, Dictionary<string, int>> StartPoses = new(); // "HMM|standing" -> "Set.Anim" counts
    public float PoseChangeRate;                            // pose keys per node
}

sealed class ClipUsage
{
    public int Count, Speaker, Listener, Pose;
    public Dictionary<string, int> Moods = new();
    public float BlendIn, BlendOut, Weight = 1, Rate = 1, Length;
    public float OneShot, PlayUntilNext;
}

sealed class BlockingModel
{
    public List<BlockSample> Samples = new();
}

sealed class BlockSample
{
    public float D;            // distance between the two actors (cm)
    public float FaceA, FaceB; // each actor's facing relative to the bearing to the other (0 = facing them)
    public int Intimacy;       // cameraIntimacy of the node (0 when from a stage slot)
    public bool Romance;
}

sealed class DofSetting
{
    public float InnerRatio, BlurKernel, Falloff, MaxNear, MaxFar, Enabled;
}

/// <summary>5th / 25th / 50th / 75th / 95th percentiles.</summary>
sealed class Pct
{
    public float P5, P25, P50, P75, P95; public int N;
    public static Pct Of(IEnumerable<float> values)
    {
        var s = values.Where(v => !float.IsNaN(v) && !float.IsInfinity(v)).OrderBy(v => v).ToList();
        return new Pct
        {
            N = s.Count,
            P5 = MathX.Percentile(s, 0.05f), P25 = MathX.Percentile(s, 0.25f), P50 = MathX.Percentile(s, 0.5f),
            P75 = MathX.Percentile(s, 0.75f), P95 = MathX.Percentile(s, 0.95f),
        };
    }
    public bool Inside(float v, float slack = 0) => N == 0 || (v >= P5 - slack && v <= P95 + slack);
}

/// <summary>Compact shot pattern of one BioWare node, for the novelty check.</summary>
sealed class NodeSignature
{
    public int Conv; public string Node; public float L;
    public float[] Shots; // per shot: sizeIndex, roleIndex, typeIndex, start/L, azimuth
}

static class Shots
{
    public static readonly string[] Sizes = ["ECU", "CU", "MCU", "MS", "MWS", "FS", "WS"];
    public static readonly string[] Types = ["single", "ots", "two"];
    public static readonly string[] Roles = ["speaker", "listener", "other"];
    public static string State(string role, string type, string size) => $"{role}:{type}:{size}";
    public static int Bin(float[] bins, float v) { for (int i = 0; i < bins.Length; i++) if (v < bins[i]) return i; return bins.Length - 1; }
}
