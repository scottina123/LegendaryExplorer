using System;
using System.Numerics;

namespace LegendaryExplorer.Tools.AssetDatabase.VFXPreview;

/// <summary>
/// Builds the per-particle transform for ParticleModuleTypeDataMesh emitters, following the
/// EMeshScreenAlignment / EMeshCameraFacingOptions / EParticleAxisLock semantics declared in Engine.
/// </summary>
public static class VfxMeshMath
{
    public static Matrix4x4 CreateParticleTransform(
        in VfxParticle particle,
        VfxEmitterDefinition emitter,
        VfxMeshEmitterDefinition mesh,
        Vector3 cameraPosition,
        Vector3 cameraRight,
        Vector3 cameraUp,
        Vector3 cameraForward,
        Matrix4x4 previewTransform)
    {
        Vector3 localPosition = particle.Position + particle.OrbitOffset;
        Vector3 scale = particle.Size;
        // UE3 Z-up rotation convention: Roll around X, Pitch around Y, Yaw around Z.
        // PreRotation stores (X = Pitch, Y = Yaw, Z = Roll) in degrees; MeshRotation stores (X = Roll, Y = Pitch, Z = Yaw) in radians.
        Matrix4x4 preRotation = Matrix4x4.CreateRotationX(DegreesToRadians(mesh.PreRotation.Z))
            * Matrix4x4.CreateRotationY(DegreesToRadians(mesh.PreRotation.X))
            * Matrix4x4.CreateRotationZ(DegreesToRadians(mesh.PreRotation.Y));
        Matrix4x4 meshRotation = Matrix4x4.CreateRotationX(particle.MeshRotation.X)
            * Matrix4x4.CreateRotationY(particle.MeshRotation.Y)
            * Matrix4x4.CreateRotationZ(particle.MeshRotation.Z);

        Vector3 worldPosition = Vector3.Transform(localPosition, previewTransform);
        bool hasAlignment = TryCreateAlignmentBasis(
            particle,
            emitter,
            mesh,
            worldPosition,
            cameraPosition,
            cameraRight,
            cameraUp,
            cameraForward,
            previewTransform,
            out Matrix4x4 alignment);

        if (!hasAlignment)
        {
            Matrix4x4 local = Matrix4x4.CreateScale(scale)
                * preRotation
                * meshRotation
                * Matrix4x4.CreateTranslation(localPosition);
            return local * previewTransform;
        }

        // Camera-facing and axis-aligned mesh bases are already in world space; apply the emitter's
        // scale and translated world position without rotating the camera alignment a second time.
        Vector3 worldScale = new(
            scale.X * Vector3.TransformNormal(Vector3.UnitX, previewTransform).Length(),
            scale.Y * Vector3.TransformNormal(Vector3.UnitY, previewTransform).Length(),
            scale.Z * Vector3.TransformNormal(Vector3.UnitZ, previewTransform).Length());
        return Matrix4x4.CreateScale(worldScale)
            * preRotation
            * meshRotation
            * alignment
            * Matrix4x4.CreateTranslation(worldPosition);
    }

    private static bool TryCreateAlignmentBasis(
        in VfxParticle particle,
        VfxEmitterDefinition emitter,
        VfxMeshEmitterDefinition mesh,
        Vector3 worldPosition,
        Vector3 cameraPosition,
        Vector3 cameraRight,
        Vector3 cameraUp,
        Vector3 cameraForward,
        Matrix4x4 previewTransform,
        out Matrix4x4 basis)
    {
        Vector3 lockedAxis = GetLockedAxis(mesh.AxisLockOption);
        if (lockedAxis != Vector3.Zero && emitter.UseLocalSpace)
        {
            lockedAxis = SafeNormalize(Vector3.TransformNormal(lockedAxis, previewTransform), lockedAxis);
        }
        if (mesh.CameraFacing)
        {
            basis = CreateCameraFacingBasis(particle, mesh, worldPosition, cameraPosition, cameraRight, cameraUp, lockedAxis, previewTransform);
            return true;
        }

        if (emitter.ScreenAlignment != VfxScreenAlignment.TypeSpecific)
        {
            if (lockedAxis == Vector3.Zero)
            {
                basis = Matrix4x4.Identity;
                return false;
            }
            basis = CreateBasis(SafeNormalize(cameraPosition - worldPosition, -cameraForward), lockedAxis);
            return true;
        }

        Vector3 toCamera = SafeNormalize(cameraPosition - worldPosition, -cameraForward);
        basis = mesh.MeshAlignment switch
        {
            VfxMeshAlignment.FaceCameraWithLockedAxis when lockedAxis != Vector3.Zero => CreateBasis(toCamera, lockedAxis),
            VfxMeshAlignment.FaceCameraWithSpin => CreateBasis(toCamera, RotateAround(cameraUp, toCamera, particle.Rotation)),
            _ => CreateBasis(toCamera, RotateAround(cameraUp, toCamera, particle.Rotation))
        };
        return true;
    }

    private static Matrix4x4 CreateCameraFacingBasis(
        in VfxParticle particle,
        VfxMeshEmitterDefinition mesh,
        Vector3 worldPosition,
        Vector3 cameraPosition,
        Vector3 cameraRight,
        Vector3 cameraUp,
        Vector3 lockedAxis,
        Matrix4x4 previewTransform)
    {
        Vector3 toCamera = SafeNormalize(cameraPosition - worldPosition, Vector3.UnitX);
        Vector3 worldVelocity = Vector3.TransformNormal(particle.Velocity, previewTransform);
        Vector3 velocity = SafeNormalize(worldVelocity, toCamera);
        return mesh.CameraFacingOption switch
        {
            VfxMeshCameraFacing.XAxisFacingNoUp => CreateBasis(toCamera, cameraUp),
            VfxMeshCameraFacing.XAxisFacingZUp => CreateBasis(toCamera, Vector3.UnitZ),
            VfxMeshCameraFacing.XAxisFacingNegativeZUp => CreateBasis(toCamera, -Vector3.UnitZ),
            VfxMeshCameraFacing.XAxisFacingYUp => CreateBasis(toCamera, Vector3.UnitY),
            VfxMeshCameraFacing.XAxisFacingNegativeYUp => CreateBasis(toCamera, -Vector3.UnitY),
            VfxMeshCameraFacing.LockedAxisZAxisFacing => CreateLockedAxisFacingBasis(lockedAxis, toCamera, Vector3.UnitZ, faceZAxis: true),
            VfxMeshCameraFacing.LockedAxisNegativeZAxisFacing => CreateLockedAxisFacingBasis(lockedAxis, -toCamera, Vector3.UnitZ, faceZAxis: true),
            VfxMeshCameraFacing.LockedAxisYAxisFacing => CreateLockedAxisFacingBasis(lockedAxis, toCamera, Vector3.UnitY, faceZAxis: false),
            VfxMeshCameraFacing.LockedAxisNegativeYAxisFacing => CreateLockedAxisFacingBasis(lockedAxis, -toCamera, Vector3.UnitY, faceZAxis: false),
            VfxMeshCameraFacing.VelocityAlignedZAxisFacing => CreateBasis(velocity, toCamera),
            VfxMeshCameraFacing.VelocityAlignedNegativeZAxisFacing => CreateBasis(velocity, -toCamera),
            VfxMeshCameraFacing.VelocityAlignedYAxisFacing => CreateVelocityYAlignedBasis(velocity, toCamera),
            VfxMeshCameraFacing.VelocityAlignedNegativeYAxisFacing => CreateVelocityYAlignedBasis(velocity, -toCamera),
            _ => CreateBasis(toCamera, cameraRight)
        };
    }

    private static Matrix4x4 CreateLockedAxisFacingBasis(Vector3 lockedAxis, Vector3 facingDirection, Vector3 fallbackUp, bool faceZAxis)
    {
        if (lockedAxis == Vector3.Zero)
        {
            return CreateBasis(facingDirection, fallbackUp);
        }

        Vector3 x = SafeNormalize(lockedAxis, Vector3.UnitX);
        Vector3 desiredFacing = SafeNormalize(facingDirection, faceZAxis ? Vector3.UnitZ : Vector3.UnitY);
        if (faceZAxis)
        {
            // Lock local X to lockedAxis and project local Z toward facingDirection.
            return CreateBasis(x, desiredFacing);
        }

        // Lock local X to lockedAxis and project local Y toward facingDirection (Z = X x Y).
        Vector3 z = Vector3.Cross(x, desiredFacing);
        if (!float.IsFinite(z.LengthSquared()) || z.LengthSquared() < 0.000001f)
        {
            return CreateBasis(x, fallbackUp);
        }
        return CreateBasis(x, SafeNormalize(z, fallbackUp));
    }

    private static Matrix4x4 CreateVelocityYAlignedBasis(Vector3 velocity, Vector3 facingDirection)
    {
        Vector3 x = SafeNormalize(velocity, Vector3.UnitX);
        Vector3 z = Vector3.Cross(x, SafeNormalize(facingDirection, Vector3.UnitY));
        if (z.LengthSquared() < 0.000001f)
        {
            return CreateBasis(x, Vector3.UnitZ);
        }
        z = SafeNormalize(z, Vector3.UnitZ);
        return CreateBasis(x, z);
    }

    /// <summary>
    /// Creates an orthonormal basis whose X axis points along <paramref name="forward"/> and whose Z axis is
    /// as close to <paramref name="up"/> as possible, which matches how UE3 orients mesh particles.
    /// </summary>
    private static Matrix4x4 CreateBasis(Vector3 forward, Vector3 up)
    {
        Vector3 x = SafeNormalize(forward, Vector3.UnitX);
        Vector3 desiredUp = SafeNormalize(up, Vector3.UnitZ);
        Vector3 y = Vector3.Cross(desiredUp, x);
        if (y.LengthSquared() < 0.000001f)
        {
            desiredUp = MathF.Abs(x.Z) > 0.99f ? Vector3.UnitY : Vector3.UnitZ;
            y = Vector3.Cross(desiredUp, x);
        }
        y = SafeNormalize(y, Vector3.UnitY);
        Vector3 z = Vector3.Cross(x, y);
        return new Matrix4x4(
            x.X, x.Y, x.Z, 0,
            y.X, y.Y, y.Z, 0,
            z.X, z.Y, z.Z, 0,
            0, 0, 0, 1);
    }

    private static Vector3 RotateAround(Vector3 value, Vector3 axis, float radians)
        => Vector3.Transform(value, Quaternion.CreateFromAxisAngle(SafeNormalize(axis, Vector3.UnitZ), radians));

    private static Vector3 GetLockedAxis(VfxAxisLock axisLock) => axisLock switch
    {
        VfxAxisLock.PositiveX or VfxAxisLock.RotateX => Vector3.UnitX,
        VfxAxisLock.NegativeX => -Vector3.UnitX,
        VfxAxisLock.PositiveY or VfxAxisLock.RotateY => Vector3.UnitY,
        VfxAxisLock.NegativeY => -Vector3.UnitY,
        VfxAxisLock.PositiveZ or VfxAxisLock.RotateZ => Vector3.UnitZ,
        VfxAxisLock.NegativeZ => -Vector3.UnitZ,
        _ => Vector3.Zero
    };

    private static Vector3 SafeNormalize(Vector3 value, Vector3 fallback)
    {
        float lenSq = value.LengthSquared();
        return !float.IsFinite(lenSq) || lenSq < 0.000001f ? fallback : Vector3.Normalize(value);
    }

    private static float DegreesToRadians(float degrees) => degrees * (MathF.PI / 180f);
}
