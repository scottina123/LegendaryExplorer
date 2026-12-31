using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.PhysX;

namespace LegendaryExplorer.Tools.LevelEditor;

internal enum StandardVolumeShapeKind
{
    Box,
    Cylinder,
    Wedge,
    Sphere
}

/// <summary>
/// Fits the tightest enclosing standard geometric shape (cubical/rectangular box, vertical or
/// horizontal 12-sided cylinder/elliptical cylinder, sloped wedge/ramp, or 26-vertex sphere/ellipsoid)
/// around an actor's combined mesh geometry, producing a single clean, engine-safe
/// <see cref="KConvexElem"/> for a UE3 <c>BlockingVolume</c>.
/// </summary>
internal static class ActorVolumeGeometry
{
    public sealed record GenerationOptions(
        int CylinderSides = 12,
        float MinThickness = 4.0f,
        bool PreferUpright = false)
    {
        public static readonly GenerationOptions Default = new();
    }

    public readonly record struct GeneratedVolumeShape(
        Vector3 Origin,
        IReadOnlyList<KConvexElem> Hulls,
        StandardVolumeShapeKind ShapeKind = StandardVolumeShapeKind.Box);

    private readonly record struct CandidateShape(
        StandardVolumeShapeKind Kind,
        double Volume,
        Vector3[] SplitSpaceVertices);

    /// <summary>
    /// Chooses and builds the best-fitting standard convex volume shape enclosing
    /// <paramref name="worldTriangles"/>. <paramref name="splitRotation"/> aligns the shape with the
    /// target actor's orientation so rotated walls, crates, ramps, pipes, and characters fit tightly.
    /// </summary>
    public static GeneratedVolumeShape GenerateFromTriangles(
        IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> worldTriangles,
        Matrix4x4? splitRotation = null,
        GenerationOptions options = null)
    {
        GenerationOptions opt = options ?? GenerationOptions.Default;
        var worldPoints = new List<Vector3>((worldTriangles?.Count ?? 0) * 3);
        Vector3 worldMin = new(float.PositiveInfinity);
        Vector3 worldMax = new(float.NegativeInfinity);

        if (worldTriangles is not null)
        {
            foreach (var (a, b, c) in worldTriangles)
            {
                if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c)) continue;
                Vector3 cross = Vector3.Cross(b - a, c - a);
                if (!IsFinite(cross) || cross.LengthSquared() < 1e-10f) continue;
                worldPoints.Add(a);
                worldPoints.Add(b);
                worldPoints.Add(c);
                worldMin = Vector3.Min(worldMin, Vector3.Min(a, Vector3.Min(b, c)));
                worldMax = Vector3.Max(worldMax, Vector3.Max(a, Vector3.Max(b, c)));
            }
        }

        if (worldPoints.Count == 0)
            throw new ArgumentException("The selected actor has no valid mesh geometry to build a volume from.");

        Vector3 origin = (worldMin + worldMax) * 0.5f;
        Matrix4x4 basis = ExtractOrthonormalBasis(splitRotation);
        Matrix4x4 invBasis = Matrix4x4.Transpose(basis);

        // Deduplicate vertices in actor-aligned centered space.
        var splitPoints = new List<Vector3>(worldPoints.Count);
        var seen = new HashSet<(long, long, long)>();
        Vector3 sMin = new(float.PositiveInfinity);
        Vector3 sMax = new(float.NegativeInfinity);

        foreach (Vector3 wp in worldPoints)
        {
            Vector3 sp = TransformDirection(wp - origin, invBasis);
            var key = ((long)MathF.Round(sp.X * 20f), (long)MathF.Round(sp.Y * 20f), (long)MathF.Round(sp.Z * 20f));
            if (seen.Add(key))
                splitPoints.Add(sp);
            sMin = Vector3.Min(sMin, sp);
            sMax = Vector3.Max(sMax, sp);
        }

        // Pad ultra-thin axes so flat floors/platforms/walls never degenerate, expanding thin horizontal
        // floors downward in world Z so the top walkable surface stays at the exact mesh top Z.
        (sMin, sMax) = PadBoundsForWalkableThickness(sMin, sMax, basis, opt.MinThickness);

        Vector3 size = sMax - sMin;
        double boxVolume = (double)size.X * size.Y * size.Z;
        var best = new CandidateShape(StandardVolumeShapeKind.Box, boxVolume, BuildBoxVertices(sMin, sMax));

        int sides = Math.Clamp(opt.CylinderSides, 8, 24);

        // Evaluate cylinder candidates (upright Z always; horizontal X/Y only for non-character elongated props).
        // Require >= 7% volume reduction over box so rectangular crates/walls stay crisp 8-vertex boxes.
        CandidateShape? bestCylinder = null;
        int firstAxis = opt.PreferUpright ? 2 : 0;
        for (int axis = firstAxis; axis < 3; axis++)
        {
            if (TryFitCylinder(splitPoints, sMin, sMax, axis, sides) is { } cyl)
            {
                if (bestCylinder is null || cyl.Volume < bestCylinder.Value.Volume)
                    bestCylinder = cyl;
            }
        }
        if (bestCylinder is { } chosenCyl && chosenCyl.Volume < boxVolume * 0.93)
            best = chosenCyl;

        if (!opt.PreferUpright)
        {
            // Evaluate sloped wedges / ramps rising along +X, -X, +Y, -Y (preferring wedge when clearly tighter).
            CandidateShape? bestWedge = null;
            for (int dir = 0; dir < 4; dir++)
            {
                if (TryFitWedge(splitPoints, sMin, sMax, dir) is { } wedge)
                {
                    if (bestWedge is null || wedge.Volume < bestWedge.Value.Volume)
                        bestWedge = wedge;
                }
            }
            if (bestWedge is { } chosenWedge && chosenWedge.Volume < best.Volume * 0.92 && chosenWedge.Volume < boxVolume * 0.85)
                best = chosenWedge;

            // Evaluate sphere / ellipsoid for genuinely rounded 3D objects (boulders, orbs, domes).
            if (TryFitSphere(splitPoints, sMin, sMax) is { } sphere
                && sphere.Volume < best.Volume * 0.90
                && sphere.Volume < boxVolume * 0.82)
            {
                best = sphere;
            }
        }

        // Transform the chosen standard shape back into volume-local world-aligned space.
        Vector3[] localVerts = new Vector3[best.SplitSpaceVertices.Length];
        for (int i = 0; i < best.SplitSpaceVertices.Length; i++)
            localVerts[i] = TransformDirection(best.SplitSpaceVertices[i], basis);

        KConvexElem hull = TryBuildKConvexElem(localVerts);
        if (hull is null)
        {
            Vector3[] fallbackBox = BuildBoxVertices(sMin, sMax);
            for (int i = 0; i < fallbackBox.Length; i++)
                fallbackBox[i] = TransformDirection(fallbackBox[i], basis);
            hull = TryBuildKConvexElem(fallbackBox) ?? ConvexVolumeGeometry.BuildHull(fallbackBox);
            best = new CandidateShape(StandardVolumeShapeKind.Box, boxVolume, fallbackBox);
        }

        return new GeneratedVolumeShape(origin, [hull], best.Kind);
    }

    #region Standard Shape Fitters

    private static Vector3[] BuildBoxVertices(Vector3 min, Vector3 max) =>
    [
        new(min.X, min.Y, min.Z),
        new(max.X, min.Y, min.Z),
        new(max.X, max.Y, min.Z),
        new(min.X, max.Y, min.Z),
        new(min.X, min.Y, max.Z),
        new(max.X, min.Y, max.Z),
        new(max.X, max.Y, max.Z),
        new(min.X, max.Y, max.Z)
    ];

    /// <summary>
    /// Fits the tightest enclosing N-sided regular/elliptical cylinder along <paramref name="axis"/>
    /// (0 = X, 1 = Y, 2 = Z). Uses exact normal-projection bounds so 100% of vertices are enclosed.
    /// </summary>
    private static CandidateShape? TryFitCylinder(List<Vector3> points, Vector3 sMin, Vector3 sMax, int axis, int sides)
    {
        int uAxis = axis == 0 ? 1 : 0;
        int vAxis = axis == 2 ? 1 : 2;

        float minA = GetAxis(sMin, axis), maxA = GetAxis(sMax, axis);
        float minU = GetAxis(sMin, uAxis), maxU = GetAxis(sMax, uAxis);
        float minV = GetAxis(sMin, vAxis), maxV = GetAxis(sMax, vAxis);

        float length = maxA - minA;
        float ru = (maxU - minU) * 0.5f;
        float rv = (maxV - minV) * 0.5f;
        if (length < 1e-3f || ru < 1e-3f || rv < 1e-3f) return null;

        // Skip cylinders on very flat/thin strips (e.g., thin walls or panels should stay crisp boxes).
        float aspect = MathF.Min(ru, rv) / MathF.Max(ru, rv);
        if (aspect < 0.30f) return null;

        // Horizontal cylinders (pipes, fallen logs, lying tanks) must be elongated along their axis;
        // otherwise an upright mesh can turn into a sideways rolling disc/wheel.
        if (axis != 2 && length < MathF.Max(ru, rv) * 2.2f) return null;

        // Snap nearly circular cross-sections to an exact circle.
        if (aspect >= 0.88f)
        {
            float r = MathF.Max(ru, rv);
            ru = r;
            rv = r;
        }

        float cu = (minU + maxU) * 0.5f;
        float cv = (minV + maxV) * 0.5f;

        // Compute the exact minimum scale factor R so all N side planes enclose every mesh vertex.
        float step = 2f * MathF.PI / sides;
        float maxProj = 0f;
        Span<float> cosN = stackalloc float[sides];
        Span<float> sinN = stackalloc float[sides];
        for (int k = 0; k < sides; k++)
        {
            float theta = k * step;
            cosN[k] = MathF.Cos(theta);
            sinN[k] = MathF.Sin(theta);
        }

        float invRu = 1f / ru;
        float invRv = 1f / rv;
        foreach (Vector3 p in points)
        {
            float nu = (GetAxis(p, uAxis) - cu) * invRu;
            float nv = (GetAxis(p, vAxis) - cv) * invRv;
            for (int k = 0; k < sides; k++)
            {
                float proj = cosN[k] * nu + sinN[k] * nv;
                if (proj > maxProj) maxProj = proj;
            }
        }

        if (maxProj <= 1e-4f || !float.IsFinite(maxProj)) return null;

        // Circumscribed N-gon corners sit at angle (k + 0.5) * step with radius R / cos(pi / N).
        float cornerScale = maxProj / MathF.Cos(MathF.PI / sides);
        float effRu = ru * cornerScale;
        float effRv = rv * cornerScale;

        double crossArea = sides * Math.Tan(Math.PI / sides) * (maxProj * ru) * (maxProj * rv);
        double volume = crossArea * length;

        var verts = new Vector3[sides * 2];
        for (int k = 0; k < sides; k++)
        {
            float angle = (k + 0.5f) * step;
            float u = cu + effRu * MathF.Cos(angle);
            float v = cv + effRv * MathF.Sin(angle);
            verts[k] = MakeAxisVector(axis, uAxis, vAxis, minA, u, v);
            verts[sides + k] = MakeAxisVector(axis, uAxis, vAxis, maxA, u, v);
        }

        return new CandidateShape(StandardVolumeShapeKind.Cylinder, volume, verts);
    }

    /// <summary>
    /// Fits the tightest enclosing sloped wedge / ramp (with optional flat top landing for staircases)
    /// rising along one of the four horizontal directions (0: +X, 1: -X, 2: +Y, 3: -Y).
    /// </summary>
    private static CandidateShape? TryFitWedge(List<Vector3> points, Vector3 sMin, Vector3 sMax, int direction)
    {
        bool alongX = direction < 2;
        bool positive = (direction & 1) == 0;
        int slopeAxis = alongX ? 0 : 1;

        float minS = GetAxis(sMin, slopeAxis), maxS = GetAxis(sMax, slopeAxis);
        float spanS = maxS - minS;
        float spanZ = sMax.Z - sMin.Z;
        float spanOther = alongX ? (sMax.Y - sMin.Y) : (sMax.X - sMin.X);
        if (spanS < 1e-3f || spanZ < 1e-3f || spanOther < 1e-3f) return null;

        // Require meaningful height so flat slabs don't turn into degenerate wedges.
        if (spanZ < 6f) return null;

        float invSpanS = 1f / spanS;
        float invSpanZ = 1f / spanZ;

        // Find the front edge uTop of the top surface (for a pure ramp uTop = 1; for stairs uTop is the top step's nose).
        float uTop = 1f;
        foreach (Vector3 p in points)
        {
            float z = (p.Z - sMin.Z) * invSpanZ;
            if (z < 0.98f) continue;
            float rawU = (GetAxis(p, slopeAxis) - minS) * invSpanS;
            float u = positive ? rawU : 1f - rawU;
            if (u < uTop) uTop = u;
        }

        // If the top surface already reaches near the low end, this is a box/table, not a ramp.
        if (uTop < 0.35f) return null;

        // Find minimum front-lip height fraction h0 in [0, 1] such that every point with u < uTop lies on or below
        // the sloped plane z(u) = h0 + (1 - h0) * (u / uTop).
        float h0 = 0f;
        foreach (Vector3 p in points)
        {
            float rawU = (GetAxis(p, slopeAxis) - minS) * invSpanS;
            float u = positive ? rawU : 1f - rawU;
            if (u >= uTop - 0.001f) continue;
            float t = u / uTop;
            float z = (p.Z - sMin.Z) * invSpanZ;
            float required = (z - t) / (1f - t);
            if (required > h0) h0 = required;
        }

        if (h0 > 0.35f || !float.IsFinite(h0)) return null;
        h0 = MathF.Max(0f, h0);

        float lowZ = h0 <= 0.02f ? sMin.Z : sMin.Z + h0 * spanZ;
        bool hasTopLanding = uTop < 0.98f;
        float effUTop = hasTopLanding ? uTop : 1f;

        double areaFraction = 0.5 * ((lowZ - sMin.Z) * invSpanZ + 1.0) * effUTop + (1.0 - effUTop);
        double volume = areaFraction * spanS * spanZ * spanOther;

        float CoordAt(float u) => positive ? minS + u * spanS : maxS - u * spanS;
        float lowCoord = CoordAt(0f);
        float topStartCoord = CoordAt(effUTop);
        float highCoord = CoordAt(1f);
        float minO = alongX ? sMin.Y : sMin.X;
        float maxO = alongX ? sMax.Y : sMax.X;

        Vector3 MakePt(float s, float o, float z) => alongX ? new Vector3(s, o, z) : new Vector3(o, s, z);

        var profile = new List<(float S, float Z)>(5)
        {
            (lowCoord, sMin.Z),
            (highCoord, sMin.Z),
            (highCoord, sMax.Z)
        };
        if (hasTopLanding)
            profile.Add((topStartCoord, sMax.Z));
        if (lowZ > sMin.Z + 1e-3f)
            profile.Add((lowCoord, lowZ));

        var verts = new Vector3[profile.Count * 2];
        for (int i = 0; i < profile.Count; i++)
        {
            verts[i * 2] = MakePt(profile[i].S, minO, profile[i].Z);
            verts[i * 2 + 1] = MakePt(profile[i].S, maxO, profile[i].Z);
        }

        return new CandidateShape(StandardVolumeShapeKind.Wedge, volume, verts);
    }

    /// <summary>
    /// Fits the tightest enclosing 26-vertex symmetric sphere/ellipsoid polyhedron (poles + 3 rings of 8)
    /// when the actor is genuinely rounded in all three dimensions (e.g., orbs, boulders, domes).
    /// </summary>
    private static CandidateShape? TryFitSphere(List<Vector3> points, Vector3 sMin, Vector3 sMax)
    {
        Vector3 half = (sMax - sMin) * 0.5f;
        if (half.X < 1e-3f || half.Y < 1e-3f || half.Z < 1e-3f) return null;

        float minR = MathF.Min(half.X, MathF.Min(half.Y, half.Z));
        float maxR = MathF.Max(half.X, MathF.Max(half.Y, half.Z));
        // Don't fit spheres to thin slabs or very elongated beams.
        if (minR / maxR < 0.35f) return null;

        // Snap nearly spherical bounds to a true sphere.
        if (minR / maxR >= 0.88f)
            half = new Vector3(maxR);

        Vector3 center = (sMin + sMax) * 0.5f;
        var (unitVerts, faceNormals, faceDists, unitVolume) = UnitSpherePolyhedron;

        // Scale the unit polyhedron in normalized ellipsoid space so all face planes enclose every mesh vertex.
        float requiredScale = 0f;
        Vector3 invHalf = new(1f / half.X, 1f / half.Y, 1f / half.Z);
        foreach (Vector3 p in points)
        {
            Vector3 q = (p - center) * invHalf;
            for (int f = 0; f < faceNormals.Length; f++)
            {
                float ratio = Vector3.Dot(faceNormals[f], q) / faceDists[f];
                if (ratio > requiredScale) requiredScale = ratio;
            }
        }

        if (requiredScale <= 1e-4f || !float.IsFinite(requiredScale)) return null;

        Vector3 scale = half * requiredScale;
        double volume = unitVolume * scale.X * scale.Y * scale.Z;

        var verts = new Vector3[unitVerts.Length];
        for (int i = 0; i < unitVerts.Length; i++)
            verts[i] = center + unitVerts[i] * scale;

        return new CandidateShape(StandardVolumeShapeKind.Sphere, volume, verts);
    }

    private static readonly (Vector3[] Verts, Vector3[] FaceNormals, float[] FaceDists, double UnitVolume) UnitSpherePolyhedron =
        BuildUnitSpherePolyhedron();

    private static (Vector3[] Verts, Vector3[] FaceNormals, float[] FaceDists, double UnitVolume) BuildUnitSpherePolyhedron()
    {
        var verts = new List<Vector3>(26)
        {
            new(0, 0, -1),
            new(0, 0, 1)
        };
        ReadOnlySpan<float> latitudes = [-MathF.PI / 4f, 0f, MathF.PI / 4f];
        foreach (float lat in latitudes)
        {
            float cz = MathF.Cos(lat);
            float sz = MathF.Sin(lat);
            for (int i = 0; i < 8; i++)
            {
                float lon = i * (2f * MathF.PI / 8f);
                verts.Add(new Vector3(cz * MathF.Cos(lon), cz * MathF.Sin(lon), sz));
            }
        }

        Vector3[] array = [.. verts];
        Vector3d[] exact = array.Select(v => new Vector3d(v)).ToArray();
        int[] tris = ConvexHull3D.Triangles(exact);
        double unitVolume = MeshGeometry.SignedVolume(exact, tris);

        var normals = new List<Vector3>();
        var dists = new List<float>();
        for (int i = 0; i < tris.Length; i += 3)
        {
            Vector3 a = array[tris[i]], b = array[tris[i + 1]], c = array[tris[i + 2]];
            Vector3 n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len < 1e-6f) continue;
            n /= len;
            float d = Vector3.Dot(n, a);
            if (d < 0) { n = -n; d = -d; }
            if (!normals.Any(existing => Vector3.Dot(existing, n) > 0.9995f))
            {
                normals.Add(n);
                dists.Add(d);
            }
        }

        return (array, [.. normals], [.. dists], unitVolume);
    }

    #endregion

    #region Padding & Hull Construction

    private static (Vector3 Min, Vector3 Max) PadBoundsForWalkableThickness(
        Vector3 sMin, Vector3 sMax, Matrix4x4 basis, float minThickness)
    {
        if (minThickness <= 0f) return (sMin, sMax);
        Vector3 span = sMax - sMin;
        Vector3 worldDownInSplit = TransformDirection(-Vector3.UnitZ, Matrix4x4.Transpose(basis));

        for (int axis = 0; axis < 3; axis++)
        {
            float extent = GetAxis(span, axis);
            if (extent >= minThickness) continue;

            float pad = minThickness - extent;
            Vector3 axisDir = axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ;
            float dotDown = Vector3.Dot(axisDir, worldDownInSplit);

            // For a thin horizontal floor/platform, extend downward so the top walkable surface stays at exact mesh Z!
            if (MathF.Abs(dotDown) > 0.7f)
            {
                if (dotDown > 0f)
                    sMax = SetAxis(sMax, axis, GetAxis(sMax, axis) + pad);
                else
                    sMin = SetAxis(sMin, axis, GetAxis(sMin, axis) - pad);
            }
            else
            {
                sMin = SetAxis(sMin, axis, GetAxis(sMin, axis) - pad * 0.5f);
                sMax = SetAxis(sMax, axis, GetAxis(sMax, axis) + pad * 0.5f);
            }
        }

        return (sMin, sMax);
    }

    internal static KConvexElem TryBuildKConvexElem(Vector3[] vertices)
    {
        if (vertices is not { Length: >= 4 }) return null;
        try
        {
            var elem = KConvexElem.CreateFromHull(vertices);
            if (elem.VertexData.Count >= 4 && elem.FaceTriData.Count >= 12 && elem.FacePlaneData.Count >= 4)
                return elem;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall back to pure-managed convex hull builder when PhysX DLLs are unavailable.
        }

        try
        {
            var fallback = ConvexVolumeGeometry.BuildHull(vertices);
            if (fallback.VertexData.Count >= 4 && fallback.FaceTriData.Count >= 12 && fallback.FacePlaneData.Count >= 4)
                return fallback;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }

        return null;
    }

    #endregion

    #region Helpers

    private static Matrix4x4 ExtractOrthonormalBasis(Matrix4x4? transform)
    {
        if (transform is not { } m) return Matrix4x4.Identity;
        Vector3 x = new(m.M11, m.M12, m.M13);
        Vector3 y = new(m.M21, m.M22, m.M23);
        if (x.LengthSquared() < 1e-8f || y.LengthSquared() < 1e-8f) return Matrix4x4.Identity;
        x = Vector3.Normalize(x);
        Vector3 z = Vector3.Cross(x, y);
        if (z.LengthSquared() < 1e-8f) return Matrix4x4.Identity;
        z = Vector3.Normalize(z);
        y = Vector3.Normalize(Vector3.Cross(z, x));
        if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z)) return Matrix4x4.Identity;
        return new Matrix4x4(
            x.X, x.Y, x.Z, 0,
            y.X, y.Y, y.Z, 0,
            z.X, z.Y, z.Z, 0,
            0, 0, 0, 1);
    }

    private static Vector3 TransformDirection(Vector3 v, Matrix4x4 basis) => new(
        v.X * basis.M11 + v.Y * basis.M21 + v.Z * basis.M31,
        v.X * basis.M12 + v.Y * basis.M22 + v.Z * basis.M32,
        v.X * basis.M13 + v.Y * basis.M23 + v.Z * basis.M33);

    private static float GetAxis(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    private static Vector3 SetAxis(Vector3 v, int axis, float value) => axis switch
    {
        0 => v with { X = value },
        1 => v with { Y = value },
        _ => v with { Z = value }
    };

    private static Vector3 MakeAxisVector(int axis, int uAxis, int vAxis, float a, float u, float v)
    {
        Vector3 result = Vector3.Zero;
        result = SetAxis(result, axis, a);
        result = SetAxis(result, uAxis, u);
        result = SetAxis(result, vAxis, v);
        return result;
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    #endregion
}
