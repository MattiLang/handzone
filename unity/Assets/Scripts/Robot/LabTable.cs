/*
 *The MIT License (MIT)
 * Copyright (c) 2025 NewMedia Centre - Delft University of Technology
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of this software
 * and associated documentation files (the "Software"), to deal in the Software without restriction,
 * including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense,
 * and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so,
 * subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all copies or substantial
 * portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED
 * TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
 * TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
 */

#region

using UnityEngine;

#endregion

/// <summary>
/// The robot's table, built from measurements in the robot base frame (x forward, y left, z up, m),
/// so it stays aligned with the twin wherever the robot is placed. Put it on a child of the robot's
/// base link. Visual only: no colliders, so nothing can push the kinematic twin.
/// Defaults: FR3 lab table, measured by Matti (top 75.5 cm above the floor on 3 Dec 2026; top thickness,
/// legs and base plate on 8 Dec 2026). The extents come from the lab layout.
/// </summary>
[ExecuteAlways]
public class LabTable : MonoBehaviour
{
    [Header("Tabletop (robot base frame, m)")]
    public float xMin = -0.12f;
    public float xMax = 0.78f;
    public float yMin = -0.375f;
    public float yMax = 0.375f;
    [Tooltip("Height of the top surface relative to the robot base (the robot stands on the base plate).")]
    public float topZ = -0.01f;
    public float topThickness = 0.025f;

    [Header("Frame")]
    [Tooltip("Top surface above the floor.")]
    public float heightAboveFloor = 0.755f;
    [Tooltip("Square leg section.")]
    public float legSize = 0.04f;
    [Tooltip("Leg distance from the table edges (0: legs at the very corners).")]
    public float legInset = 0f;

    [Header("Robot base plate (centred under the robot)")]
    [Tooltip("Along robot x (forward).")]
    public float basePlateLength = 0.30f;
    [Tooltip("Along robot y (left).")]
    public float basePlateWidth = 0.20f;
    public float basePlateThickness = 0.01f;

    [Header("Look")]
    public Material topMaterial;
    public Material frameMaterial;

    private const string GeneratedName = "Generated";

    private void OnEnable() => Build();

#if UNITY_EDITOR
    private void OnValidate()
    {
        // Creating objects inside OnValidate is not allowed; rebuild right after it.
        UnityEditor.EditorApplication.delayCall += () =>
        {
            if (this != null) Build();
        };
    }
#endif

    [ContextMenu("Rebuild")]
    public void Build()
    {
        // A prefab asset on disk (e.g. a lab prefab being imported) is in no scene: the generated
        // objects could not be parented to it and would land in the open scene instead.
        if (!gameObject.scene.IsValid()) return;

        var old = transform.Find(GeneratedName);
        if (old != null)
        {
            if (Application.isPlaying) Destroy(old.gameObject);
            else DestroyImmediate(old.gameObject);
        }

        var root = new GameObject(GeneratedName) { hideFlags = HideFlags.DontSave };
        root.transform.SetParent(transform, false);

        var top = topMaterial != null ? topMaterial : DefaultMaterial(ref _defaultTop, new Color(0.25f, 0.25f, 0.27f));
        var frame = frameMaterial != null ? frameMaterial : DefaultMaterial(ref _defaultFrame, new Color(0.7f, 0.7f, 0.72f));

        // Tabletop
        var topCentreZ = topZ - topThickness / 2;
        Box(root.transform, "Top", (xMin + xMax) / 2, (yMin + yMax) / 2, topCentreZ,
            xMax - xMin, yMax - yMin, topThickness, top);

        // Legs, from the floor to the underside of the top
        var floorZ = topZ - heightAboveFloor;
        var legTopZ = topZ - topThickness;
        var legLength = legTopZ - floorZ;
        if (legLength > 0)
        {
            var lx = new[] { xMin + legInset + legSize / 2, xMax - legInset - legSize / 2 };
            var ly = new[] { yMin + legInset + legSize / 2, yMax - legInset - legSize / 2 };
            foreach (var x in lx)
            foreach (var y in ly)
                Box(root.transform, "Leg", x, y, floorZ + legLength / 2, legSize, legSize, legLength, frame);
        }

        // Base plate under the robot, from the table top up to the robot base
        Box(root.transform, "BasePlate", 0, 0, topZ + basePlateThickness / 2,
            basePlateLength, basePlateWidth, basePlateThickness, frame);
    }

    /// <summary>An axis-aligned box given in the robot base frame (centre and size in m).</summary>
    private static void Box(Transform parent, string name, float cx, float cy, float cz,
        float sx, float sy, float sz, Material material)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.hideFlags = HideFlags.DontSave;
        var collider = go.GetComponent<Collider>();
        if (Application.isPlaying) Destroy(collider);
        else DestroyImmediate(collider);

        go.transform.SetParent(parent, false);
        go.transform.localPosition = RobotFrame.ToUnity(cx, cy, cz);
        // Robot x, y, z extents become Unity z, x, y (sizes have no sign).
        go.transform.localScale = new Vector3(sy, sz, sx);
        go.GetComponent<MeshRenderer>().sharedMaterial = material;
    }

    private static Material _defaultTop;
    private static Material _defaultFrame;

    // Shared fallback materials, made once (not saved) when no material is assigned.
    private static Material DefaultMaterial(ref Material cache, Color colour)
    {
        if (cache != null) return cache;
        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        cache = new Material(shader) { color = colour, hideFlags = HideFlags.DontSave };
        return cache;
    }
}
