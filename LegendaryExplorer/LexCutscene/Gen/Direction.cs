using LexCutscene.Util;

namespace LexCutscene.Gen;

sealed class CameraPoint
{
    public int Shot { get; set; }
    public float T { get; set; }
    public float Fov { get; set; }
    public float Ease { get; set; } = 1;
    public float[] Pos { get; set; }
    public float[] Rot { get; set; }
    public string Target { get; set; }
}

sealed class FocusPoint
{
    public float T { get; set; }
    public float Duration { get; set; }
    public float Radius { get; set; } = 24;
    public float Blur { get; set; } = 2.9f;
    public string Target { get; set; }
}

sealed class FaceKey
{
    public float T { get; set; }
    public float Value { get; set; }
}

sealed class GazeCue
{
    public string Actor { get; set; }
    public string Target { get; set; }
    public float T { get; set; }
    public float Ease { get; set; } = 0.25f;
    public float? EyePitch { get; set; }
}

sealed class MeshRef
{
    public string Package { get; set; }
    public string Morph { get; set; }
    public int Export { get; set; }
    public int Lod { get; set; }
}

sealed class ActionCue
{
    public string Actor { get; set; }
    public string Set { get; set; }
    public string Anim { get; set; }
    public string PropMark { get; set; }
    public float T { get; set; }
    public float Rate { get; set; } = 1;
    public float Weight { get; set; } = 1;
    public float Blend { get; set; } = 0.25f;
    public float Offset { get; set; }
    public bool Pose { get; set; }
}

sealed class ContactCue
{
    public string Actor { get; set; }
    public string Bone { get; set; }
    public string Partner { get; set; }
    public string Target { get; set; }
    public string Mode { get; set; } = "touch";
    public float Start { get; set; }
    public float End { get; set; }
    public float Fade { get; set; } = 0.25f;
    public float Gap { get; set; }
    public float Limit { get; set; } = 5;
    public float[] Offset { get; set; }
}

sealed class BoneAdjustment
{
    public string Bone { get; set; }
    public float T { get; set; }
    public float[] Delta { get; set; }
}

sealed class StrideEdit
{
    public bool PlantFeet { get; set; }
    public float Ease { get; set; }
    public float Anticipate { get; set; }
    public float End { get; set; }
    public static float Warp(float t, float start, float end, float ease)
    {
        if (ease == 0 || t <= start || t >= end) return t;
        return MathX.Lerp(t, start + (end - start) * MotionEdits.Ease((t - start) / (end - start)), ease);
    }
    public float At(float t, float start) => Warp(t, start, End, Ease);
}

sealed class VoiceCue
{
    public string Wave { get; set; }
    public string Words { get; set; }
    public string Gender { get; set; }
    public string ReactionWord { get; set; }
    public int Stream { get; set; }
    public float Offset { get; set; }
    public Dictionary<string, string> GestureWords { get; set; }
}

sealed class PerformanceProfile
{
    public string Name { get; set; }
    public string Skeleton { get; set; }
    public float SpeakerRate { get; set; } = 1;
    public float ListenerRate { get; set; } = 1;
    public float Weight { get; set; } = 1;
    public float Frequency { get; set; } = 1;
    public Dictionary<string, float> Clips = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> SpeakerClips = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> ListenerClips = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> Poses = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> Moods = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> Expressions = new(StringComparer.OrdinalIgnoreCase);
    public int Lines { get; set; }
}
