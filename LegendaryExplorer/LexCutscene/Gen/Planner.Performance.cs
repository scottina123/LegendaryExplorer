using System.Numerics;
using System.Text.RegularExpressions;
using LexCutscene.Dialogue;
using LexCutscene.Style;
using LexCutscene.Util;

namespace LexCutscene.Gen;

sealed partial class Planner
{
    sealed record CuratedClip(string Set, string Anim, float Weight, float BlendIn, float BlendOut, bool TightSafe, float MaxDrift = 12f);

    /// <summary>Standing idle stances curated from BioWare's Normandy & dialogue corpus.</summary>
    static readonly Dictionary<string, (string Set, string Anim)[]> StancePoses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["neutral"] = [("HMM_DL_StandingDefault", "DL_Idle"), ("HMM_DP_StandingDefault", "DL_NeutralPose03")],
        ["relaxed"] = [("HMM_DP_StandingDefault", "DL_NeutralPose03"), ("HMM_DP_StandingDefault", "DL_NeutralPose04"), ("HMM_DL_StandingDefault", "DL_Idle")],
        ["open"] = [("HMM_DP_StandingDefault", "DL_NeutralPose01"), ("HMM_DP_StandingDefault", "DL_NeutralPose03"), ("HMM_DL_StandingDefault", "DL_Idle")],
        ["attentive"] = [("HMM_DP_StandingDefault", "DL_NeutralPose04"), ("HMM_DP_StandingDefault", "DL_NeutralPose01"), ("HMM_DL_StandingDefault", "DL_Idle")],
        ["step_forward"] = [("HMM_DP_StepForward", "DP_StepForwardIdle"), ("HMM_DL_StandingDefault", "DL_Idle")],
        ["arms_crossed"] = [("HMM_DP_ArmsCross", "DP_ArmsCrossedIdle"), ("HMM_DL_StandingDefault", "DL_Idle")],
        ["hands_behind"] = [("HMM_DP_HandsBehindBack", "DL_HandsBehindBackIdle"), ("HMM_DL_StandingDefault", "DL_Idle")],
    };

    /// <summary>
    /// Semantically tagged standing dialogue clips verified from BioWare's LE3 corpus: natural weights (never bobblehead
    /// 1.0 nods), smooth BioWare blends, and TightSafe marking whether the clip works cleanly in tight CU/ECU framing.
    /// </summary>
    static readonly Dictionary<string, CuratedClip[]> SemanticClips = new(StringComparer.OrdinalIgnoreCase)
    {
        ["affirm"] =
        [
            new("HMM_DL_StandingDefault", "DL_HeadNod", 0.42f, 0.14f, 0.28f, true),
            new("HMM_DL_HeadGesture", "DL_TalkNod_Up", 0.56f, 0.14f, 0.28f, true),
            new("HMM_DL_StandingDefault", "DL_HandOther", 0.62f, 0.16f, 0.32f, false),
            new("HMM_AM_Talk", "AM_TalkGlad_Alt01", 0.55f, 0.18f, 0.34f, false),
        ],
        ["negate"] =
        [
            new("HMM_DL_StandingDefault", "DL_HeadShake", 0.42f, 0.14f, 0.28f, true),
            new("HMM_DL_StandingDefault", "DL_HandStop", 0.58f, 0.16f, 0.32f, false),
            new("HMM_DL_Decline", "DL_RefuseOneHand", 0.58f, 0.16f, 0.32f, false),
            new("HMM_DL_HeadGesture", "DL_TalkNod_Left", 0.55f, 0.14f, 0.28f, true),
        ],
        ["shrug"] =
        [
            new("HMM_DL_Shrug", "DL_Shrug01", 0.65f, 0.15f, 0.30f, false),
            new("HMM_DL_Shrug", "DL_Shrug02", 0.55f, 0.15f, 0.30f, false),
            new("HMM_DL_StandingDefault", "DL_HandsUp1", 0.55f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_2Arm_06", 0.62f, 0.16f, 0.32f, false),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Left", 0.68f, 0.14f, 0.28f, true),
        ],
        ["vulnerable"] =
        [
            new("HMM_DL_StandingDefault", "DL_Handwringing", 0.58f, 0.20f, 0.36f, false),
            new("HMM_AM_Talk", "AM_TalkSad_Alt01", 0.60f, 0.18f, 0.34f, false),
            new("HMM_AM_Talk", "AM_TalkSad_Alt02", 0.58f, 0.18f, 0.34f, false),
            new("HMM_DL_StandingDefault", "DL_LookDown", 0.58f, 0.18f, 0.35f, false),
            new("HMM_DL_StandingDefault", "DL_LookDownMore", 0.56f, 0.18f, 0.35f, false),
            new("HMM_DL_StandingDefault", "DL_HandForehead", 0.58f, 0.20f, 0.36f, false),
            new("HMM_DL_StandingDefault", "DL_ChinTouchEnter", 0.58f, 0.18f, 0.35f, false),
            new("HMM_AM_Talk", "AM_TalkPlead", 0.54f, 0.20f, 0.36f, false),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt01", 0.62f, 0.20f, 0.36f, false),
            new("HMM_DL_HeadGesture", "DL_Eyes_Down", 0.58f, 0.18f, 0.35f, true),
            new("HMM_DL_StandingDefault", "DL_LookDown_HeadOnly", 0.48f, 0.18f, 0.35f, true),
        ],
        ["exhausted"] =
        [
            new("HMM_DL_StandingDefault", "DL_HandForehead", 0.62f, 0.20f, 0.36f, false),
            new("HMM_DL_StandingDefault", "DL_LookDown", 0.58f, 0.18f, 0.35f, false),
            new("HMM_AM_Talk", "AM_TalkNervous", 0.52f, 0.20f, 0.36f, false),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt02", 0.58f, 0.20f, 0.36f, false),
            new("HMM_DL_HeadGesture", "DL_Eyes_Down", 0.60f, 0.18f, 0.35f, true),
        ],
        ["thoughtful"] =
        [
            new("HMM_DL_StandingDefault", "DL_ChinTouchEnter", 0.64f, 0.18f, 0.35f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_3", 0.60f, 0.16f, 0.32f, false),
            new("HMM_DL_StandingDefault", "DL_LookDown", 0.54f, 0.18f, 0.35f, false),
            new("HMM_AM_Towny", "AM_Looking_Alt02", 0.60f, 0.18f, 0.34f, false),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Right", 0.62f, 0.15f, 0.30f, true),
        ],
        ["look_down"] =
        [
            new("HMM_DL_StandingDefault", "DL_LookDown", 0.58f, 0.18f, 0.35f, false),
            new("HMM_DL_StandingDefault", "DL_LookDownMore", 0.56f, 0.18f, 0.35f, false),
            new("HMM_DL_StandingDefault", "DL_LookDown_HeadOnly", 0.52f, 0.18f, 0.35f, true),
            new("HMM_DL_HeadGesture", "DL_Eyes_Down", 0.62f, 0.18f, 0.35f, true),
        ],
        ["warm"] =
        [
            new("HMM_DL_StandingDefault", "DL_Attraction", 0.62f, 0.20f, 0.36f, false),
            new("HMM_AM_Talk", "AM_TalkGlad_Alt01", 0.62f, 0.18f, 0.34f, false),
            new("HMM_AM_Talk", "AM_TalkGlad_Alt02", 0.60f, 0.18f, 0.34f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_3", 0.60f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_04", 0.62f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_06", 0.62f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_R_Arm_02", 0.60f, 0.16f, 0.32f, false),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt01", 0.64f, 0.20f, 0.36f, false),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Left", 0.64f, 0.15f, 0.30f, true),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Right", 0.64f, 0.15f, 0.30f, true),
        ],
        ["playful"] =
        [
            new("HMM_DL_StandingDefault", "DL_Chuckle", 0.66f, 0.15f, 0.30f, false),
            new("HMM_AM_Talk", "AM_TalkFlirting", 0.58f, 0.18f, 0.34f, false),
            new("HMM_AM_Talk", "AM_TalkGlad_Alt01", 0.62f, 0.16f, 0.32f, false),
            new("HMM_AM_Towny", "AM_Laughing2", 0.54f, 0.16f, 0.32f, false),
            new("HMM_DL_Shrug", "DL_Shrug01", 0.62f, 0.15f, 0.30f, false),
            new("HMM_DL_Shrug", "DL_Shrug02", 0.56f, 0.15f, 0.30f, false),
            new("HMM_DL_StandingDefault", "DL_RaisedFingerRight", 0.60f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_2Arm_06", 0.58f, 0.16f, 0.32f, false),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Left", 0.68f, 0.14f, 0.28f, true),
        ],
        ["talk_subtle"] =
        [
            new("HMM_DL_Gestures", "DL_L_Arm_3", 0.60f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_04", 0.60f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_06", 0.62f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_R_Arm_02", 0.60f, 0.16f, 0.32f, false),
            new("HMM_AM_Talk", "AM_TalkSpeaking_Alt01", 0.62f, 0.16f, 0.32f, false),
            new("HMM_AM_Talk", "AM_TalkSpeaking_Alt02", 0.62f, 0.16f, 0.32f, false),
            new("HMM_AM_Talk", "AM_TalkSpeaking_Alt03", 0.60f, 0.16f, 0.32f, false),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt01", 0.65f, 0.20f, 0.36f, false),
            new("HMM_DL_HeadGesture", "DL_TalkingHeadAction", 0.58f, 0.15f, 0.30f, true),
            new("HMM_DL_HeadGesture", "DL_Head_08", 0.56f, 0.15f, 0.30f, true),
            new("HMM_DL_HeadGesture", "DL_Head_09", 0.56f, 0.15f, 0.30f, true),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Left", 0.62f, 0.14f, 0.28f, true),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Right", 0.62f, 0.14f, 0.28f, true),
        ],
        ["talk_hand"] =
        [
            new("HMM_DL_Gestures", "DL_L_Arm_3", 0.66f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_03", 0.66f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_04", 0.68f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_L_Arm_06", 0.68f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_R_Arm_02", 0.66f, 0.16f, 0.32f, false),
            new("HMM_DL_Gestures", "DL_2Arm_06", 0.64f, 0.16f, 0.32f, false),
            new("HMM_DL_Shrug", "DL_Shrug01", 0.62f, 0.16f, 0.32f, false),
            new("HMM_DL_StandingDefault", "DL_ChinTouchEnter", 0.62f, 0.16f, 0.32f, false),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt02", 0.62f, 0.18f, 0.34f, false),
            new("HMM_AM_Talk", "AM_TalkSpeaking_Alt01", 0.64f, 0.16f, 0.32f, false),
            new("HMM_AM_Talk", "AM_TalkSpeaking_Alt02", 0.66f, 0.16f, 0.32f, false),
            new("HMM_AM_Talk", "AM_TalkSpeaking_Alt03", 0.64f, 0.16f, 0.32f, false),
            new("HMM_AM_Talk", "AM_TalkConfident_Alt01", 0.66f, 0.16f, 0.32f, false),
            new("HMM_AM_Talk", "AM_TalkGlad_Alt01", 0.62f, 0.16f, 0.32f, false),
        ],
        ["sad"] =
        [
            new("HMM_DL_StandingDefault", "DL_LookDown", 0.60f, 0.18f, 0.35f, false),
            new("HMM_AM_Talk", "AM_TalkSad", 0.55f, 0.18f, 0.35f, false),
            new("HMM_AM_Talk", "AM_TalkSad_Alt01", 0.60f, 0.18f, 0.35f, false),
            new("HMM_AM_Talk", "AM_TalkSad_Alt02", 0.58f, 0.18f, 0.35f, false),
            new("HMM_DL_StandingDefault", "DL_Handwringing", 0.55f, 0.20f, 0.36f, false),
            new("HMM_DL_StandingDefault", "DL_LookDown_HeadOnly", 0.55f, 0.18f, 0.35f, true),
            new("HMM_DL_HeadGesture", "DL_Eyes_Down", 0.62f, 0.18f, 0.35f, true),
        ],
        ["emphatic"] =
        [
            new("HMM_DL_HandChop", "DL_HandsFlat", 0.72f, 0.14f, 0.30f, false),
            new("HMM_DL_HandChop", "DL_HandChopSlow", 0.72f, 0.14f, 0.30f, false),
            new("HMM_DL_HandDismiss", "DL_HandDismiss02", 0.72f, 0.14f, 0.30f, false),
            new("HMM_DL_Decline", "DL_RefuseOneHand", 0.72f, 0.14f, 0.30f, false),
            new("HMM_AM_Talk", "AM_TalkConfident", 0.72f, 0.16f, 0.32f, false),
        ],
        ["angry"] =
        [
            new("HMM_DL_HandChop", "DL_HandsFlat", 0.78f, 0.12f, 0.28f, false),
            new("HMM_DL_HandDismiss", "DL_HandDismiss02", 0.78f, 0.12f, 0.28f, false),
            new("HMM_DL_Decline", "DL_RefuseOneHand", 0.75f, 0.12f, 0.28f, false),
            new("HMM_AM_Talk", "AM_TalkAngry", 0.68f, 0.14f, 0.30f, false),
            new("HMM_DL_HeadGesture", "DL_TalkNod_Down", 0.80f, 0.10f, 0.25f, true),
        ],
        ["weight_shift"] =
        [
            new("HMM_AM_PistolWeightShift", "AM_WeightShift01", 0.85f, 0.20f, 0.35f, true),
            new("HMM_AM_PistolWeightShift", "AM_WeightShift02", 0.85f, 0.20f, 0.35f, true),
            new("HMM_AM_PistolWeightShift", "AM_WeightShift03", 0.85f, 0.20f, 0.35f, true),
            new("HMM_AM_PistolWeightShift", "AM_WeightShift04", 0.85f, 0.20f, 0.35f, true),
            new("HMM_AM_PistolWeightShift", "AM_WeightShift05", 0.85f, 0.20f, 0.35f, true),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt01_NoArms", 0.75f, 0.22f, 0.38f, true),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt02_NoArms", 0.60f, 0.22f, 0.38f, true),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt04_NoArms", 0.75f, 0.22f, 0.38f, true),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt01", 0.75f, 0.22f, 0.38f, false),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt02", 0.55f, 0.22f, 0.38f, false),
        ],
        ["listener"] =
        [
            new("HMM_AM_PistolWeightShift", "AM_WeightShift01", 0.78f, 0.22f, 0.35f, true),
            new("HMM_AM_PistolWeightShift", "AM_WeightShift02", 0.78f, 0.22f, 0.35f, true),
            new("HMM_AM_PistolWeightShift", "AM_WeightShift03", 0.78f, 0.22f, 0.35f, true),
            new("HMM_AM_PistolWeightShift", "AM_WeightShift04", 0.75f, 0.22f, 0.35f, true),
            new("HMM_AM_Towny", "AM_Adjust01", 0.65f, 0.22f, 0.36f, false),
            new("HMM_AM_Towny", "AM_Listening1", 0.68f, 0.22f, 0.36f, false),
            new("HMM_AM_Towny", "AM_Listening2", 0.72f, 0.22f, 0.36f, false),
            new("HMM_AM_Towny", "AM_Looking_Alt01", 0.62f, 0.20f, 0.35f, false),
            new("HMM_AM_Towny", "AM_Looking_Alt02", 0.60f, 0.20f, 0.35f, false),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt01_NoArms", 0.68f, 0.22f, 0.38f, true),
            new("HMM_DL_PoseBreaker", "PoseBreaker_Alt02_NoArms", 0.62f, 0.22f, 0.38f, true),
            new("HMM_DL_StandingDefault", "DL_ChinTouchEnter", 0.56f, 0.20f, 0.36f, false),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Right", 0.58f, 0.16f, 0.30f, true),
            new("HMM_DL_HeadGesture", "DL_HeadTilt_Left", 0.58f, 0.16f, 0.30f, true),
            new("HMM_DL_HeadGesture", "DL_Head_08", 0.52f, 0.16f, 0.30f, true),
            new("HMM_DL_HeadGesture", "DL_Head_09", 0.50f, 0.16f, 0.30f, true),
        ],
    };

    [GeneratedRegex(@"\b(yeah|yes|good|always|right|sure|exactly|true|glad|worth|agree|deal|fair)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AffirmCue();

    [GeneratedRegex(@"\b(no|not|never|don't|can't|won't|wouldn't|nothing|neither|nobody|none)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NegateCue();

    [GeneratedRegex(@"\b(guess|maybe|blame|who knows|don't care|suppose|probably|what if|wonder)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ShrugCue();

    [GeneratedRegex(@"\b(joke|jokes|soft|reputation|paying|credit|hazard|funny|kidding|tease|trouble)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PlayfulCue();

    [GeneratedRegex(@"\b(alone|hide|cracks|hurts|weight|miss|leave|wait|coming back|need|together|tonight|love|close|scared|afraid|lose)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VulnerableCue();

    readonly Dictionary<string, int> stillNodes = new(StringComparer.OrdinalIgnoreCase);

    void PlanPerformance(NodeInfo n, NodePlan np, FlowState st, BeatSpec beat, bool newBeat, Dictionary<string, WalkPlan> walks)
    {
        if (spec.GestureEyeScale is < 0 or > 1)
            throw new UsageException("gestureEyeScale must be between 0 and 1");
        float L = np.Length;
        string listener = n.Listener != n.Speaker ? n.Listener : null;
        string family = Mood.Family(np.Mood);
        spec.Directions.TryGetValue(n.Id, out var dir);
        // Only restrict to head-only TightSafe clips on true extreme close-ups (ECU), never across whole close/intimate
        // beats, so characters perform natural upper-body, hand, and posture acting on CU/MCU/two-shots.
        foreach (var a in cast)
        {
            var gp = np.Gestures.TryGetValue(a, out var g) ? g : np.Gestures[a] = new GesturePlan();

            // Standing idle pose: set on EVERY node (matching 100% of BioWare tracks) with continuous per-actor phase
            // offset so actors never snap back to frame 0 or sway in robotic lockstep.
            if (newBeat || !st.Pose.ContainsKey(a))
            {
                string wantStance = ResolveStance(beat, a, np.Mood, np.Intimacy);
                var chosen = ProfilePose(a, wantStance) ?? PickStancePose(wantStance);
                if (chosen != null) st.Pose[a] = $"{chosen.Value.Set}.{chosen.Value.Anim}";
                if (!st.PosePhase.ContainsKey(a))
                    st.PosePhase[a] = MathF.Round(0.4f + rng.Float() * 3.8f, 2);
            }
            // Always set StartingPose (even when a walk begins at t=0, matching 100% of BioWare walk tracks) so LE3
            // never drops un-blended channels or post-clip frames into the skeleton's reference A-pose.
            bool inHeldPair = st.HeldPairPose.TryGetValue(a, out var heldPair) && SplitClip(heldPair) != null;
            if (walks.ContainsKey(a) && Clips.Exists("HMM_DL_StandingDefault", "DL_Idle"))
            {
                gp.StartPoseSet = "HMM_DL_StandingDefault";
                gp.StartPoseAnim = "DL_Idle";
                gp.StartPoseOffset = MathF.Round(st.PosePhase.GetValueOrDefault(a), 2);
            }
            else if (inHeldPair && SplitClip(heldPair) is { } hpc)
            {
                gp.StartPoseSet = hpc.Set;
                gp.StartPoseAnim = hpc.Anim;
                float cycle = Clips.Length(hpc.Set, hpc.Anim);
                gp.StartPoseOffset = MathF.Round(st.PosePhase.GetValueOrDefault(a) % (cycle > 0 ? cycle : 5f), 2);
                np.LookAt[a] = "none";
            }
            else if (st.Pose.TryGetValue(a, out var pose) && SplitClip(pose) is { } pc)
            {
                gp.StartPoseSet = pc.Set;
                gp.StartPoseAnim = pc.Anim;
                gp.StartPoseOffset = MathF.Round(st.PosePhase.GetValueOrDefault(a), 2);
                // Slow standing idle fidgets/weight-sways so actors look calm and grounded instead of restless.
                if (pc.Anim.Contains("NeutralPose", StringComparison.OrdinalIgnoreCase) || pc.Anim.Equals("DL_Idle", StringComparison.OrdinalIgnoreCase))
                    gp.StartPoseRate = (np.Intimacy is "intimate" or "close" || beat.Pacing is "slow" or "measured" || np.Mood is "tender" or "warm" or "sad") ? 0.68f : 0.78f;
            }
            st.PosePhase[a] = inHeldPair ? gp.StartPoseOffset + L : (st.PosePhase.GetValueOrDefault(a) + L) % 4.8f;

            string role = a == n.Speaker ? "speaker" : a == listener ? "listener" : null;
            if (role == null) continue;

            // Explicit director gesture override for this actor on this node.
            string explicitCue = null;
            if (dir?.Gesture != null)
            {
                foreach (var (k, v) in dir.Gesture)
                    if (ResolveTag(k).Equals(a, StringComparison.OrdinalIgnoreCase)) { explicitCue = v; break; }
            }
            if (string.Equals(explicitCue, "still", StringComparison.OrdinalIgnoreCase))
            {
                stillNodes[a] = 0;
                continue;
            }

            if (string.IsNullOrWhiteSpace(n.Text)) continue;

            float free = walks.TryGetValue(a, out var w) ? MathF.Max(w.Arrive, w.TurnEnd) + 0.35f : 0.15f;
            float latest = MathF.Max(free, L - 0.85f);
            if (latest <= free + 0.05f) continue;

            // Compute on-screen intervals for this actor so primary acting lands on camera.
            // While holding hands (inHeldPair), restrict acting to subtle head/eye clips (ecuOnly = true) so
            // arm/torso gestures never pull the actors' clasped hands apart.
            var visible = VisibleWindows(np, a);
            bool ecuOnly = inHeldPair || (visible.Count > 0 && visible.All(v => v.Size == "ECU"));

            var onsets = new List<(float T, string Cue, string Why)>();
            float? Setting(Dictionary<string, float> values) =>
                values?.Where(kv => ResolveTag(kv.Key) == a).Select(kv => (float?)kv.Value).FirstOrDefault();
            float? at = Setting(dir?.GestureAt);
            float? directedWeight = Setting(dir?.GestureWeight);
            float? directedRate = Setting(dir?.GestureRate);
            if (directedWeight is < 0 or > 1)
                throw new UsageException($"{n.Id}: gestureWeight for {a} must be between 0 and 1");
            if (directedRate is <= 0)
                throw new UsageException($"{n.Id}: gestureRate for {a} must be positive");
            if (at is float onset)
            {
                if (explicitCue == null || onset < free || onset > latest)
                    throw new UsageException($"{n.Id}: gestureAt for {a} needs a gesture and an onset between {free:0.00} and {latest:0.00}s");
                onsets.Add((onset, explicitCue, $"directed ({explicitCue})"));
            }
            else if (role == "speaker")
            {
                float speechStart = MathF.Max(free, np.SpeechStart);
                float speechEnd = MathF.Min(latest, MathF.Max(speechStart + 0.4f, np.SpeechEnd));
                float speechDur = MathF.Max(0.4f, speechEnd - speechStart);

                // Target 1 gesture for normal lines (2-4.5s), 2 for longer lines (4.5-7.5s), up to 3 for monologues.
                bool quietShort = speechDur < 1.5f && np.Intimacy is "intimate" or "close" && np.Mood is "tender" or "warm" or "neutral" && stillNodes.GetValueOrDefault(a) == 0;
                int want = explicitCue != null ? 1
                    : quietShort ? (rng.Chance(0.75f) ? 1 : 0)
                    : speechDur < 1.0f ? (rng.Chance(0.65f) ? 1 : 0)
                    : speechDur < 3.6f ? 1
                    : speechDur < 6.4f ? 2
                    : 3;

                string primaryCue = explicitCue ?? DetectCue(n.Text, np.Mood, ecuOnly);

                // Pick candidate onset times anchored to FaceFX stresses / phrases and biased toward on-screen windows.
                var times = PickSpeakerOnsets(n, np, speechStart, speechEnd, want, visible);
                for (int i = 0; i < times.Count; i++)
                {
                    float t = times[i];
                    string cue = i == 0 ? primaryCue : SecondaryCue(n.Text, np.Mood, ecuOnly, i);
                    string why = explicitCue != null ? $"directed ({explicitCue})"
                        : n.Stresses?.Any(s => MathF.Abs(s - t) < 0.55f) == true ? $"stressed word ({cue})" : $"speech beat ({cue})";
                    onsets.Add((t, cue, why));
                }

                // If speaker had no gesture and was still recently, give a subtle natural shift so they feel alive.
                if (onsets.Count == 0 && stillNodes.GetValueOrDefault(a) >= 1 && L >= 1.8f)
                    onsets.Add((MathF.Min(latest, speechStart + 0.25f), "talk_subtle", "natural life"));
            }
            else
            {
                // Listener: stay calmly attentive on short lines; react visibly on longer on-screen beats or after 2 quiet nodes.
                bool listenerOnScreen = visible.Any(v => v.End - v.Start >= 1.0f);
                int quiet = stillNodes.GetValueOrDefault(a);
                bool react = explicitCue != null
                    || (listenerOnScreen && (L >= 3.2f || (L >= 2.4f && quiet >= 1) || (L >= 2.8f && rng.Chance(0.45f))))
                    || (quiet >= 2 && L >= 2.4f);

                if (react)
                {
                    // Place listener reaction inside their on-screen window (0.3-0.7s after cut) when visible.
                    float t;
                    var win = visible.OrderByDescending(v => v.End - v.Start).FirstOrDefault();
                    if (win.End > win.Start + 0.6f)
                        t = Math.Clamp(win.Start + 0.35f + rng.Float() * 0.4f, free, latest);
                    else
                        t = Math.Clamp(np.SpeechStart + 0.5f + rng.Float() * 0.6f, free, latest);

                    string cue = explicitCue ?? (!inHeldPair && quiet >= 2 && rng.Chance(0.55f) ? "weight_shift" : "listener");
                    onsets.Add((t, cue, explicitCue != null ? $"directed ({explicitCue})" : "listener reaction"));
                }
            }

            float nextAllowed = free;
            foreach (var (t, cue, why) in onsets.OrderBy(o => o.T))
            {
                if (t < nextAllowed || t > latest) continue;
                bool ecuAtT = ShotAt(np, t)?.Size == "ECU";
                bool isDirect = explicitCue != null && SplitClip(explicitCue) != null;
                bool allowNod = isDirect || (string.Equals(cue, "affirm", StringComparison.OrdinalIgnoreCase) && !n.Text.Contains('?'));
                bool allowShake = isDirect || string.Equals(cue, "negate", StringComparison.OrdinalIgnoreCase);

                var (clip, meta) = PickCuratedClip(a, cue, np.Mood, np.Intimacy, role, (inHeldPair || ecuAtT) && explicitCue == null, allowNod, allowShake, strictHeadOnly: inHeldPair && explicitCue == null);
                if (clip == null) continue;
                float clipLen = Clips.Length(clip.Set, clip.Anim);
                if (float.IsNaN(clipLen) || clipLen <= 0) clipLen = 2.5f;

                // Ground weights and blend curves in BioWare's measured corpus usage when available.
                float weight = clip.Weight;
                float blendIn = clip.BlendIn;
                float blendOut = clip.BlendOut;
                if (meta is { CorpusCount: >= 5 })
                {
                    weight = MathF.Min(weight, MathX.Lerp(weight, meta.CorpusWeight, 0.5f));
                    blendIn = MathX.Lerp(blendIn, meta.CorpusBlendIn, 0.4f);
                    blendOut = MathX.Lerp(blendOut, meta.CorpusBlendOut, 0.4f);
                }
                // Restrain amplitude and slow playback on fidget/idle/listener clips and intimate beats so acting reads
                // as calm, unhurried, and grounded rather than fidgety.
                bool isFidget = role == "listener" || cue is "weight_shift" or "listener"
                    || clip.Anim.Contains("WeightShift", StringComparison.OrdinalIgnoreCase)
                    || clip.Anim.Contains("Listening", StringComparison.OrdinalIgnoreCase)
                    || clip.Anim.Contains("Adjust", StringComparison.OrdinalIgnoreCase)
                    || clip.Anim.Contains("Looking_", StringComparison.OrdinalIgnoreCase)
                    || clip.Anim.Contains("PoseBreaker", StringComparison.OrdinalIgnoreCase);
                if (np.Intimacy is "intimate" or "close" && family == "soft") weight = MathF.Min(weight, 0.68f);
                if (role == "listener" && !isDirect) weight = MathF.Min(weight, np.Intimacy is "intimate" or "close" ? 0.52f : 0.60f);
                if (meta != null && meta.ArmEnergy >= 55f && np.Intimacy is "intimate" or "close" && !isDirect)
                    weight = MathF.Min(weight, 0.56f);
                if (isFidget && !isDirect)
                {
                    blendIn = MathF.Min(0.40f, blendIn + 0.08f);
                    blendOut = MathF.Min(0.50f, blendOut + 0.10f);
                }
                float playRate = isFidget && !isDirect
                    ? 0.66f + rng.Float() * 0.10f
                    : (np.Intimacy is "intimate" or "close" || np.Mood is "tender" or "warm" or "sad") && !isDirect
                        ? 0.78f + rng.Float() * 0.10f
                        : 0.88f + rng.Float() * 0.10f;

                // Apply adjustments after selection and the seeded rate draw so muting
                // a reaction here doesn't reroll unrelated shots on the next line.
                if (directedWeight == 0) continue;
                if (explicitCue==null && profiles.TryGetValue(a, out var profile))
                {
                    if (profile.Frequency < 1 && !rng.Chance(profile.Frequency)) continue;
                    playRate *= role == "listener" ? profile.ListenerRate : profile.SpeakerRate;
                    weight = Math.Clamp(weight * profile.Weight, 0.01f, 1);
                }
                gp.Keys.Add(new GestureKey
                {
                    T = MathF.Round(t, 3),
                    Set = clip.Set,
                    Anim = clip.Anim,
                    EyeScale = clip.Anim is "DL_Eyes_Down" or "DL_LookDown" or "DL_LookDown_HeadOnly"
                        or "DL_HeadNod" or "DL_StrongNod" or "DL_TalkNod_Down" ? spec.GestureEyeScale : 1f,
                    Rate = directedRate ?? MathF.Round(playRate, 3),
                    BlendIn = MathF.Round(blendIn, 3),
                    BlendOut = MathF.Round(blendOut, 3),
                    Weight = directedWeight ?? MathF.Round(weight, 3),
                    OneShot = false,
                    PlayUntilNext = false,
                    Why = why,
                });
                nextAllowed = t + Math.Clamp(clipLen * 0.55f, 1.4f, 2.8f);
            }

            if (gp.Keys.Any(k => k.Why is not ("walk" or "turn"))) stillNodes[a] = 0;
            else stillNodes[a] = stillNodes.GetValueOrDefault(a) + 1;

            gp.Keys.Sort((x, y) => x.T.CompareTo(y.T));
        }

        foreach (var k in np.Gestures.Where(k => k.Value.Keys.Count == 0 && k.Value.StartPoseSet == null).Select(k => k.Key).ToList())
            np.Gestures.Remove(k);
    }

    string ResolveStance(BeatSpec beat, string actor, string mood, string intimacy)
    {
        if (beat.Poses != null)
        {
            foreach (var (k, v) in beat.Poses)
                if (ResolveTag(k).Equals(actor, StringComparison.OrdinalIgnoreCase)) return v;
        }
        return (intimacy, mood) switch
        {
            ("intimate", _) => "relaxed",
            ("close", "tender" or "warm") => "relaxed",
            (_, "tense" or "angry") => "step_forward",
            (_, "warm" or "playful") => "open",
            _ => "relaxed",
        };
    }

    (string Set, string Anim)? PickStancePose(string stance)
    {
        if (!StancePoses.TryGetValue(stance ?? "relaxed", out var cands)) cands = StancePoses["relaxed"];
        foreach (var c in cands)
        {
            if (!Clips.Exists(c.Set, c.Anim)) continue;
            var root = Clips.Root(c.Set, c.Anim);
            if (root != null && root.Drift > 10) continue;
            return c;
        }
        return Clips.Exists("HMM_DL_StandingDefault", "DL_Idle") ? ("HMM_DL_StandingDefault", "DL_Idle") : null;
    }

    string DetectCue(string text, string mood, bool tight)
    {
        if (string.IsNullOrWhiteSpace(text)) return "talk_subtle";
        string t = text.Trim();
        if (mood == "angry") return tight ? "negate" : "angry";
        if (mood == "sad") return "sad";
        if (mood == "tense") return NegateCue().IsMatch(t) ? "negate" : (tight ? "talk_subtle" : "emphatic");

        // Linguistic cues first: reserve nods strictly for short non-question affirmative replies.
        if (t.Length <= 26 && !t.Contains('?') && AffirmCue().IsMatch(t) && !NegateCue().IsMatch(t) && !VulnerableCue().IsMatch(t) && !PlayfulCue().IsMatch(t))
            return "affirm";
        if (NegateCue().IsMatch(t) && (t.StartsWith("No", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Not", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Don't", StringComparison.OrdinalIgnoreCase) || t.Contains("never", StringComparison.OrdinalIgnoreCase)))
            return "negate";
        if (ShrugCue().IsMatch(t) || (t.EndsWith('?') && t.Length < 42 && !VulnerableCue().IsMatch(t)))
            return tight ? "talk_subtle" : "shrug";
        if (VulnerableCue().IsMatch(t) || t.Contains("..."))
            return mood is "tender" or "sad" ? "vulnerable" : "talk_hand";
        if (PlayfulCue().IsMatch(t) || mood == "playful")
            return "playful";
        if (mood is "tender")
            return t.Length > 42 ? "talk_hand" : "vulnerable";
        if (mood is "warm")
            return t.Length > 38 ? "talk_hand" : "warm";
        return tight ? "talk_subtle" : (t.Length > 36 ? "talk_hand" : "talk_subtle");
    }

    string SecondaryCue(string text, string mood, bool tight, int index)
    {
        if (tight) return mood is "tender" or "sad" ? "vulnerable" : "talk_subtle";
        if (index == 1 && mood is "warm" or "neutral" or "playful") return "talk_hand";
        if (mood is "tender" or "sad") return index % 2 == 1 ? "vulnerable" : "weight_shift";
        if (mood is "angry" or "tense") return "emphatic";
        return "talk_subtle";
    }

    List<float> PickSpeakerOnsets(NodeInfo n, NodePlan np, float start, float end, int want, List<(float Start, float End, string Size)> visible)
    {
        var result = new List<float>();
        if (want <= 0 || end <= start) return result;

        // Gather candidate anchor times: FaceFX stresses, phrase starts, and evenly spaced fallbacks.
        var candidates = new List<(float T, float Score)>();
        foreach (var s in n.Stresses ?? [])
            if (s >= start && s <= end) candidates.Add((MathF.Max(start, s - 0.25f), 2.2f));
        foreach (var p in n.Phrases ?? [])
            if (p.Start >= start && p.Start <= end) candidates.Add((p.Start + 0.1f, 1.5f));
        for (int i = 0; i < want; i++)
        {
            float frac = (i + 0.25f) / want;
            candidates.Add((start + (end - start) * frac, 1.0f));
        }

        // Strongly boost times where the speaker is actually visible on camera (and at least 0.25s after a cut).
        float ScoreAt(float t, float baseScore)
        {
            float sc = baseScore;
            var w = visible.FirstOrDefault(v => t >= v.Start && t <= v.End - 0.4f);
            if (w.End > w.Start)
            {
                sc *= 2.5f;
                if (t - w.Start >= 0.25f) sc *= 1.2f;
            }
            return sc;
        }

        var scored = candidates.Select(c => (c.T, Score: ScoreAt(c.T, c.Score))).OrderByDescending(c => c.Score).ToList();
        foreach (var c in scored)
        {
            if (result.Count >= want) break;
            if (result.Any(r => MathF.Abs(r - c.T) < 1.5f)) continue;
            result.Add(c.T);
        }
        result.Sort();
        return result;
    }

    static List<(float Start, float End, string Size)> VisibleWindows(NodePlan np, string actor)
    {
        var list = new List<(float, float, string)>();
        foreach (var s in np.Shots)
            if (s.Subject.Equals(actor, StringComparison.OrdinalIgnoreCase) || s.Type == "two")
                list.Add((s.Start, s.End, s.Size));
        return list;
    }

    static ShotPlan ShotAt(NodePlan np, float t) =>
        np.Shots.LastOrDefault(s => s.Start <= t + 0.02f) ?? np.Shots.FirstOrDefault();

    (CuratedClip Clip, AnimMeta Meta) PickCuratedClip(string actor, string cue, string mood, string intimacy, string role, bool tightOnly, bool allowNod, bool allowShake, bool strictHeadOnly = false)
    {
        // Support direct "AnimSet.Sequence" overrides from per-node spec directions so any AssetDatabase clip can be cast.
        if (cue != null && SplitClip(cue) is { } direct && Clips.Exists(direct.Set, direct.Anim))
        {
            var meta = AnimCatalog.Get(direct.Set, direct.Anim, style);
            return (new CuratedClip(direct.Set, direct.Anim, meta is { CorpusCount: >= 5 } ? meta.CorpusWeight : 0.62f, 0.18f, 0.32f, true), meta);
        }

        if (!SemanticClips.TryGetValue(cue ?? "talk_subtle", out var pool))
            pool = SemanticClips["talk_subtle"];

        float maxArm = strictHeadOnly ? 12f
            : tightOnly ? 22f
            : role == "listener" ? (intimacy is "intimate" or "close" ? 38f : 48f)
            : intimacy == "intimate" ? (mood is "angry" or "tense" ? 72f : 62f)
            : intimacy == "close" ? (mood is "tender" or "warm" or "sad" ? 70f : 76f)
            : mood is "angry" or "tense" ? 100f : 86f;

        var recent = recentClips.TryGetValue(actor, out var r) ? r : recentClips[actor] = new();

        (CuratedClip Clip, AnimMeta Meta)? Choose(IEnumerable<CuratedClip> src, float armCap)
        {
            var valid = new List<(CuratedClip Clip, AnimMeta Meta, float Score)>();
            foreach (var c in src)
            {
                if (tightOnly && !c.TightSafe) continue;
                if (strictHeadOnly && !c.Set.Equals("HMM_DL_HeadGesture", StringComparison.OrdinalIgnoreCase) && !c.Anim.Contains("HeadOnly", StringComparison.OrdinalIgnoreCase)) continue;
                string id = c.Set + "." + c.Anim;
                if (badClips.Contains(id) || recent.Contains(id)) continue;
                if (!Clips.Exists(c.Set, c.Anim)) { badClips.Add(id); continue; }
                var root = Clips.Root(c.Set, c.Anim);
                if (root != null && root.Drift > c.MaxDrift) { badClips.Add(id); continue; }

                var meta = AnimCatalog.Get(c.Set, c.Anim, style);
                if (meta != null)
                {
                    if (!meta.IsInPlace && c.MaxDrift <= 18f) continue;
                    if (!allowNod && meta.Tags.Contains("head_nod")) continue;
                    if (!allowShake && meta.Tags.Contains("head_shake")) continue;
                    if (meta.ArmEnergy > armCap) continue;
                    if (tightOnly && meta.ArmEnergy > 24f) continue;
                }

                float sc = 1.0f;
                if (meta != null)
                {
                    if (meta.CorpusCount >= 5) sc *= 1f + MathF.Min(0.85f, MathF.Log10(meta.CorpusCount) * 0.35f);
                    if (meta.TopMoods.Contains(mood, StringComparer.OrdinalIgnoreCase)) sc *= 1.45f;
                    if (role == "listener" && meta.CorpusListener > 0) sc *= 1.35f;
                    if (role == "speaker" && meta.CorpusSpeaker > meta.CorpusListener) sc *= 1.15f;
                    // Encourage genuine upper-body acting on speakers in MCU/two-shots instead of repeating head-only clips.
                    if (role == "speaker" && !tightOnly && meta.ArmEnergy is >= 14f and <= 70f) sc *= 1.45f;
                }
                if (profiles.TryGetValue(actor, out var profile))
                {
                    var preferences=role=="listener" ? profile.ListenerClips : profile.SpeakerClips;
                    if (preferences.Count==0) preferences=profile.Clips;
                    sc *= 1 + MathF.Log(1 + preferences.GetValueOrDefault(c.Set + "." + c.Anim));
                }
                valid.Add((c, meta, sc));
            }
            if (valid.Count == 0) return null;

            // Weighted random pick so performances stay varied while favoring cinematically fitting BioWare clips.
            float total = valid.Sum(v => v.Score);
            float pickR = rng.Float() * total;
            var picked = valid[^1];
            float acc = 0;
            foreach (var v in valid)
            {
                acc += v.Score;
                if (acc >= pickR) { picked = v; break; }
            }
            recent.Add(picked.Clip.Set + "." + picked.Clip.Anim);
            if (recent.Count > 10) recent.RemoveAt(0);
            return (picked.Clip, picked.Meta);
        }

        if (cue?.StartsWith("search:",StringComparison.OrdinalIgnoreCase)==true)
        {
            var matches=AnimCatalog.Query(description:cue[7..],maxArmEnergy:maxArm,limit:100)
                .Where(m=>m.Set.StartsWith(actors[actor].Skeleton+"_DL_",StringComparison.OrdinalIgnoreCase))
                .Take(5).Select(m=>new CuratedClip(m.Set,m.Anim,m.CorpusWeight,m.CorpusBlendIn,m.CorpusBlendOut,m.ArmEnergy<=18));
            return Choose(matches,maxArm) ?? throw new UsageException($"No compatible gesture for {actor} '{cue}'. Build the animation catalog or refine the description.");
        }
        // Try curated semantic pool with kinematic cap, then relaxed cap, then catalog-backed mood matches, then safe fallbacks.
        var found = Choose(pool, maxArm)
            ?? Choose(pool, maxArm + 18f);
        if (found != null) return found.Value;

        var catFallback = AnimCatalog.Query(mood: mood, role: role, maxArmEnergy: maxArm, noNod: !allowNod, inPlaceOnly: true, limit: 30)
            .Where(m => (m.Set.StartsWith("HMM_DL_", StringComparison.OrdinalIgnoreCase)
                         || m.Set.Equals("HMM_AM_Talk", StringComparison.OrdinalIgnoreCase)
                         || m.Set.Equals("HMM_AM_Towny", StringComparison.OrdinalIgnoreCase)
                         || m.Set.Equals("HMM_AM_PistolWeightShift", StringComparison.OrdinalIgnoreCase))
                        && !m.Anim.Contains("Idle", StringComparison.OrdinalIgnoreCase)
                        && !m.Anim.Contains("Sit", StringComparison.OrdinalIgnoreCase)
                        && !m.Anim.Contains("Eyenoise", StringComparison.OrdinalIgnoreCase))
            .Select(m => new CuratedClip(m.Set, m.Anim, m.CorpusWeight, m.CorpusBlendIn, m.CorpusBlendOut, m.ArmEnergy <= 18f));
        found = Choose(catFallback, maxArm)
            ?? Choose(SemanticClips["talk_subtle"], maxArm + 15f)
            ?? Choose(SemanticClips["weight_shift"], 100f);
        return found ?? (null, null);
    }

    static (string Set, string Anim)? SplitClip(string id)
    {
        int dot = id.IndexOf('.');
        return dot <= 0 || dot >= id.Length - 1 ? null : (id[..dot], id[(dot + 1)..]);
    }

    /// <summary>Value at quantile q (0..1) of a 5-point percentile summary.</summary>
    static float Quantile(Pct p, float q, float fallback)
    {
        if (p == null || p.N == 0) return fallback;
        float[] qs = [0.05f, 0.25f, 0.5f, 0.75f, 0.95f], vs = [p.P5, p.P25, p.P50, p.P75, p.P95];
        if (q <= qs[0]) return vs[0];
        for (int i = 1; i < 5; i++) if (q <= qs[i]) return MathX.Lerp(vs[i - 1], vs[i], (q - qs[i - 1]) / (qs[i] - qs[i - 1]));
        return vs[4];
    }

    float Sample(List<float> values, float fallback) => values is { Count: > 0 } ? values[rng.Int(values.Count)] : fallback;

    // ------------------------------------------------------------------ novelty

    /// <summary>
    /// Distance from this node's shot pattern to the closest BioWare node of similar length and shot count.
    /// Single-shot nodes are generic by nature (one framing on the speaker); only multi-shot patterns are compared.
    /// </summary>
    NoveltyInfo Novelty(NodePlan np, Dictionary<string, float> yaw)
    {
        if (np.Shots.Count < 2) return null;
        var mine = np.Shots.Select(s =>
        {
            var k = s.Keys[0];
            var origin = marks[FindMark(np, s.Subject)].Pos;
            float az = MathX.Wrap(yaw.GetValueOrDefault(s.Subject) - MathX.YawOf(V(k.Pos) - origin));
            return new[] { Array.IndexOf(Shots.Sizes, s.Size), Array.IndexOf(Shots.Roles, s.Role), Array.IndexOf(Shots.Types, s.Type), s.Start / np.Length, az };
        }).ToList();
        float best = float.MaxValue; string nearest = null;
        foreach (var sig in style.Signatures)
        {
            if (sig.Shots.Length != mine.Count * 5 || MathF.Abs(sig.L - np.Length) > 0.3f * np.Length) continue;
            float d = 0;
            for (int i = 0; i < mine.Count; i++)
            {
                var m = mine[i];
                d += MathF.Abs(m[0] - sig.Shots[i * 5]) / 2 + (m[1] != sig.Shots[i * 5 + 1] ? 1 : 0) + (m[2] != sig.Shots[i * 5 + 2] ? 0.5f : 0)
                     + 3 * MathF.Abs(m[3] - sig.Shots[i * 5 + 3]) + MathF.Abs(MathX.Wrap(m[4] - sig.Shots[i * 5 + 4])) / 45;
            }
            d /= mine.Count;
            if (d < best) { best = d; nearest = $"conv {sig.Conv} {sig.Node}"; }
        }
        return nearest == null ? null : new NoveltyInfo { Distance = MathF.Round(best, 3), Nearest = nearest };
    }

    static string FindMark(NodePlan np, string actor) => np.Facing.TryGetValue(actor, out var f) && f.Count > 0 ? f[0].Mark : null;
}
