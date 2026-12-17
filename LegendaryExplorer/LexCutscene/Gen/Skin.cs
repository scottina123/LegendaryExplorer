using System.Numerics;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>Read-only CPU skinning data for the local viewer. A morph is one absolute XYZ per LOD vertex.</summary>
sealed class Skin
{
    public string Actor;
    public float[] Positions;
    public int[] Indices;
    public int[] Bones;
    public int[] Weights;
    readonly MeshBone[] skeleton;
    readonly Matrix4x4[] inverse;

    public Skin(Rig rig, string actor, MeshRef reference)
    {
        Actor = actor;
        using var pkg = Env.Open(Env.ResolvePackage(reference.Package));
        if (!pkg.IsUExport(reference.Export) || pkg.GetUExport(reference.Export).ClassName != "SkeletalMesh")
            throw new UsageException($"{reference.Package} #{reference.Export} is not a skeletal mesh");
        var mesh = ObjectBinary.From<SkeletalMesh>(pkg.GetUExport(reference.Export));
        skeleton = mesh.RefSkeleton;
        if (skeleton.Length == 0 || !skeleton.Any(b => b.Name.Instanced.Equals("Root", StringComparison.OrdinalIgnoreCase)))
            throw new UsageException($"{reference.Package} #{reference.Export} has no animated Root bone. Select a rigged mesh with assets --bones.");
        var bind = new Joint[skeleton.Length];
        inverse = new Matrix4x4[bind.Length];
        for (int i = 0; i < bind.Length; i++)
        {
            var bone = skeleton[i];
            if (i > 0) rig.Parents[bone.Name.Instanced] = skeleton[bone.ParentIndex].Name.Instanced;
            bind[i] = (i == 0 ? Joint.Identity : bind[bone.ParentIndex]).Then(Rest(i));
            if (!Matrix4x4.Invert(bind[i].Matrix, out inverse[i])) throw new InvalidDataException("Singular bind pose");
        }
        var lod = mesh.LODModels[reference.Lod];
        var verts = lod.VertexBufferGPUSkin.VertexData;
        var morph = reference.Morph == null ? null : Json.ReadFile<float[][]>(reference.Morph);
        if (morph != null && (morph.Length != verts.Length || morph.Any(x => x.Length != 3 || x.Any(v => !float.IsFinite(v)))))
            throw new UsageException($"Expected {verts.Length} finite XYZ positions for {actor} LOD {reference.Lod}");
        // Transfer custom face displacement at each landmark. Averages of nearby
        // vertices avoid snapping an anchor onto a single lip or eyelid vertex.
        if (morph != null && Array.FindIndex(skeleton, b => b.Name.Instanced == "Head") is int head && head >= 0)
        {
            var offsets = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in new[] { "upperLip_Left", "upperLip_Right", "lowerLip_Left", "lowerLip_Right", "Eye_Left", "Eye_Right", "cheek_Left", "cheek_Right", "Sneer" })
            {
                int index = Array.FindIndex(skeleton, b => name.Equals(b.Name.Instanced, StringComparison.OrdinalIgnoreCase));
                if (index < 0) continue;
                var close = Enumerable.Range(0, verts.Length).Where(i => Vector3.DistanceSquared(bind[index].P, verts[i].Position) < 16)
                    .OrderBy(i => Vector3.DistanceSquared(bind[index].P, verts[i].Position)).Take(8).ToArray();
                if (close.Length == 0) continue;
                var shift = close.Aggregate(Vector3.Zero, (v, i) => v + Rig.V(morph[i]) - verts[i].Position) / close.Length;
                offsets[name] = Vector3.Transform(shift, Quaternion.Inverse(bind[head].Q));
            }
            if (offsets.Count > 0)
            {
                Vector3 Avg(params string[] labels) => labels.Aggregate(Vector3.Zero, (v, k) => v + offsets.GetValueOrDefault(k)) / labels.Length;
                offsets["Lips"] = Avg("upperLip_Left", "upperLip_Right", "lowerLip_Left", "lowerLip_Right");
                offsets["Eyes"] = Avg("Eye_Left", "Eye_Right");
                offsets["Nose"] = Avg("Sneer");
                rig.MorphOffsets[actor] = offsets;
            }
        }
        Positions = new float[verts.Length * 3];
        Bones = new int[verts.Length * 4];
        Weights = new int[Bones.Length];
        Indices = lod.GetIndices();
        foreach (var chunk in lod.Chunks)
            for (int i = (int)chunk.BaseVertexIndex; i < chunk.BaseVertexIndex + chunk.NumRigidVertices + chunk.NumSoftVertices; i++)
            {
                var v = verts[i];
                var pos = morph == null ? v.Position : Rig.V(morph[i]);
                pos.CopyTo(Positions, 3 * i);
                for (int j = 0; j < 4; j++)
                {
                    Weights[4 * i + j] = v.InfluenceWeights[j];
                    if (Weights[4 * i + j] > 0) Bones[4 * i + j] = chunk.BoneMap[v.InfluenceBones[j]];
                }
            }
    }

    Joint Rest(int i) => new(skeleton[i].Position, skeleton[i].Orientation);

    public float[] Palette(BodyPose pose)
    {
        var joints = new Joint[skeleton.Length];
        var result = new float[joints.Length * 12];
        for (int i = 0; i < joints.Length; i++)
        {
            var bone = skeleton[i];
            var local = pose.Local.GetValueOrDefault(bone.Name.Instanced, Rest(i));
            joints[i] = (i == 0 ? pose.Origin : joints[bone.ParentIndex]).Then(local);
            var m = inverse[i] * joints[i].Matrix;
            float[] values = [m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43];
            Array.Copy(values, 0, result, 12 * i, 12);
        }
        return result;
    }
}
