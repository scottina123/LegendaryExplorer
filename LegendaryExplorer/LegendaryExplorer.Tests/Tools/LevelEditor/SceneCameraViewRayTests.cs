using System;
using System.Numerics;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.LevelEditor;

/// <summary>
/// The live material editors' click picking (Meshplorer, Actor Preview, Level Editor) casts its ray with <see cref="SceneCamera.GetViewRay(double, double, double, double)"/>.
/// The camera's depth is reversed with the far plane at infinity, so a ray unprojected from depths 0 and 1 is invalid and picks nothing
/// </summary>
[TestClass]
public class SceneCameraViewRayTests
{
    private static SceneCamera CreateCamera(bool firstPerson) => new(new Vector3(120, -40, 30))
    {
        aspect = 16f / 9f,
        FirstPerson = firstPerson,
        FocusDepth = 250,
        Pitch = -0.3f,
        Yaw = 2.1f,
    };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CenterRayStartsAtTheEyeAndLooksForward(bool firstPerson)
    {
        SceneCamera camera = CreateCamera(firstPerson);

        (Vector3 origin, Vector3 direction) = camera.GetViewRay(400, 225, 800, 450);

        Assert.IsTrue(float.IsFinite(direction.X) && float.IsFinite(origin.X), "The ray must be finite");
        Assert.AreEqual(1f, Vector3.Dot(direction, camera.CameraForward), 1e-4f);
        Assert.AreEqual(0f, Vector3.Cross(origin - camera.EyePosition, camera.CameraForward).Length(), 1e-2f,
            "The ray starts on the view axis");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OffCenterRayProjectsBackToTheClickedPoint(bool firstPerson)
    {
        SceneCamera camera = CreateCamera(firstPerson);
        const double width = 800, height = 450, x = 610, y = 95;

        (Vector3 origin, Vector3 direction) = camera.GetViewRay(x, y, width, height);
        Vector4 clip = Vector4.Transform(new Vector4(origin + direction * 500, 1), camera.ViewProjectionMatrix);

        Assert.IsTrue(clip.W > 0, "Points along the ray are in front of the camera");
        Assert.AreEqual(x, (clip.X / clip.W + 1) * width / 2, 0.01);
        Assert.AreEqual(y, (1 - clip.Y / clip.W) * height / 2, 0.01);
    }

    [TestMethod]
    public void OrthographicRaysLookStraightDown()
    {
        SceneCamera camera = CreateCamera(firstPerson: true);
        camera.IsOrthographic = true;

        (Vector3 originA, Vector3 directionA) = camera.GetViewRay(100, 100, 800, 450);
        (Vector3 originB, Vector3 directionB) = camera.GetViewRay(700, 300, 800, 450);

        // The orthographic view is the top view, looking straight down
        Assert.AreEqual(1f, Vector3.Dot(directionA, -Vector3.UnitZ), 1e-4f);
        Assert.AreEqual(1f, Vector3.Dot(directionB, -Vector3.UnitZ), 1e-4f);
        Assert.AreNotEqual(originA, originB);
    }
}
