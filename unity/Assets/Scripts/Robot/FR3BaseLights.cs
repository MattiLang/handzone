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

using System.Collections.Generic;
using UnityEngine;

#endregion

/// <summary>
/// The FR3's status lights on both sides of the base, after the Hardware Manual FR3 Arm v2.1 (R02210/1.3/EN),
/// chapter 9 "Robot LED Indicator System": six colours, static or flashing (slow ~0.6 Hz, fast ~2 Hz), the most
/// critical state shown. The lights are the base mesh's own LED panels (the part with material
/// <see cref="ledMaterialName"/>, a tilted strip on each side of the base towards the first joint); they are
/// recoloured, and a thin glowing fill can be laid on each panel.
/// The twin can only show what the driver reports (robot:state mode), so Desk-only states (booting, brakes,
/// updates, Desk's execution countdown) are not shown, except "booting" before the first state.
/// <list type="table">
/// <item>no robot state yet: white, slow flashing (manual: booting)</item>
/// <item>disconnected: red, static (manual: loss of communication is a solid red)</item>
/// <item>error: red, slow flashing (manual: safety violation or application error)</item>
/// <item>user_stopped or the virtual e-stop pressed: blue, slow flashing (manual: execution interrupted, awaiting
/// feedback). NOT in the manual's table for a pressed stop device: check on the real robot.</item>
/// <item>idle, moving, jogging, guiding: green, static (manual: task executing autonomously). The real FR3 turns
/// green as soon as FCI is activated and stays green during motion; the driver reports these modes only then.
/// Guiding is assumed the same (not yet seen on the robot).</item>
/// </list>
/// </summary>
public class FR3BaseLights : MonoBehaviour
{
    public enum Pattern
    {
        Static,
        SlowFlashing,
        FastFlashing
    }

    [Header("The base mesh's LED panels")]
    [Tooltip("Name (start) of the base mesh material that marks the LED panels.")]
    public string ledMaterialName = "_01_Base_URDF_color_0_174_255";

    [Tooltip("Also lay a thin glowing strip on each panel (robot base frame, measured from the base mesh).")]
    public bool fillPanels = true;

    [Tooltip("Bottom and top centre of a panel (robot x, z), on both sides.")]
    public Vector2 panelBottom = new(0.0168f, 0.0150f);

    public Vector2 panelTop = new(0.0068f, 0.0790f);

    [Tooltip("Distance of the panel surface from the centre line (robot |y|).")]
    public float panelY = 0.0748f;

    [Tooltip("Width of the glowing strip.")]
    public float panelWidth = 0.008f;

    [Header("Colours (from the manual)")]
    public Color white = new(0.95f, 0.95f, 0.95f);
    public Color blue = new(0.05f, 0.60f, 0.85f);
    public Color green = new(0.0f, 0.70f, 0.30f);
    public Color yellow = new(1f, 0.95f, 0.0f);
    public Color red = new(1f, 0.05f, 0.05f);
    public Color magenta = new(0.90f, 0.55f, 0.85f);

    [Tooltip("Brightness of a flashing light in its off phase.")]
    [Range(0f, 1f)] public float offLevel = 0.12f;

    /// <summary>What the lights show now, e.g. "blue Static: execution phase ready".</summary>
    [field: SerializeField] public string Showing { get; private set; } = "";

    /// <summary>The colour shown now, flashing included (the pendant repeats it).</summary>
    public Color Colour { get; private set; } = Color.white;

    private const float SlowHz = 0.6f, FastHz = 2f; // manual 9.3
    private Material _material;
    private SessionClient _session;
    private PendantSafety _safety;
    private PendantJogger _jogger;

    private void Start()
    {
        var twin = GetComponentInChildren<RobotTwin>(true);
        var robotBase = twin != null ? twin.baseLink : null;
        if (robotBase == null)
        {
            Debug.LogError("FR3BaseLights: no robot twin base link in the lab; no lights.", this);
            enabled = false;
            return;
        }

        var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
        _material = new Material(shader) { name = "FR3 status light", color = white };

        var recoloured = RecolourPanels(robotBase);
        if (fillPanels)
            foreach (var side in new[] { -1, 1 })
                Panel(robotBase, side);
        if (recoloured == 0 && !fillPanels)
            Debug.LogWarning($"FR3BaseLights: no base material named {ledMaterialName}*; no lights.", this);
        _session = SessionClient.Instance;
    }

    /// <summary>Gives the base mesh's LED parts the light material; returns how many slots were changed.</summary>
    private int RecolourPanels(Transform robotBase)
    {
        var count = 0;
        foreach (var renderer in robotBase.GetComponentsInChildren<MeshRenderer>(true))
        {
            var materials = renderer.sharedMaterials;
            var changed = false;
            for (var i = 0; i < materials.Length; i++)
            {
                if (materials[i] == null || !materials[i].name.StartsWith(ledMaterialName)) continue;
                materials[i] = _material;
                changed = true;
                count++;
            }

            if (changed) renderer.sharedMaterials = materials;
        }

        return count;
    }

    /// <summary>A thin glowing strip on one side's panel, along its tilt (side +1: left, -1: right).</summary>
    private void Panel(Transform robotBase, int side)
    {
        var strip = GameObject.CreatePrimitive(PrimitiveType.Cube);
        strip.name = side > 0 ? "Status light (left)" : "Status light (right)";
        Destroy(strip.GetComponent<Collider>());
        strip.transform.SetParent(robotBase, false);
        var bottom = RobotFrame.ToUnity(panelBottom.x, side * panelY, panelBottom.y);
        var top = RobotFrame.ToUnity(panelTop.x, side * panelY, panelTop.y);
        strip.transform.localPosition = (bottom + top) / 2;
        // Local y along the panel, local x across the side (robot y), local z along the panel's width.
        strip.transform.localRotation = Quaternion.LookRotation(Vector3.Cross(Vector3.right, top - bottom), top - bottom);
        strip.transform.localScale = new Vector3(0.0015f, Vector3.Distance(bottom, top), panelWidth);
        var renderer = strip.GetComponent<Renderer>();
        renderer.sharedMaterial = _material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    private void Update()
    {
        if (_material == null) return;
        var (colour, pattern, meaning) = State();
        var on = pattern switch
        {
            Pattern.SlowFlashing => Mathf.Repeat(Time.unscaledTime * SlowHz, 1f) < 0.5f,
            Pattern.FastFlashing => Mathf.Repeat(Time.unscaledTime * FastHz, 1f) < 0.5f,
            _ => true
        };
        _material.color = Colour = on ? colour : colour * offLevel;
        Showing = $"{Name(colour)} {pattern}: {meaning}";
    }

    /// <summary>The most critical state first (manual 9.4).</summary>
    private (Color, Pattern, string) State()
    {
        _session ??= SessionClient.Instance;
        var state = _session != null ? _session.RobotState : null;
        if (state == null || string.IsNullOrEmpty(state.Mode)) return (white, Pattern.SlowFlashing, "booting / no robot state yet");

        if (_safety == null) _safety = GetComponentInChildren<PendantSafety>(true);
        var stopPressed = state.Mode == "user_stopped" || (_safety != null && _safety.EStopPressed);
        if (_jogger == null) _jogger = GetComponentInChildren<PendantJogger>(true);
        var locked = _jogger != null && _jogger.JointsLocked;
        return state.Mode switch
        {
            "disconnected" => (red, Pattern.Static, "loss of communication"),
            "error" => (red, Pattern.SlowFlashing, "safety violation or application error"),
            _ when stopPressed => (blue, Pattern.SlowFlashing, "stop device pressed: execution interrupted"),
            "idle" when locked => (yellow, Pattern.Static, "joints locked on the pendant"),
            // With FCI active the real FR3 shows a steady green the whole time, moving or not (seen on fr3-lab;
            // manual: green static, task executing autonomously). The driver only reports these while it controls
            // the robot over FCI.
            "idle" or "moving" or "jogging" or "guiding" => (green, Pattern.Static, "FCI active: task executing"),
            _ => (yellow, Pattern.SlowFlashing, $"unknown mode {state.Mode}: check the UI")
        };
    }

    private string Name(Color c) =>
        c == white ? "white" : c == blue ? "blue" : c == green ? "green" : c == yellow ? "yellow" : c == red ? "red" :
        c == magenta ? "magenta" : "colour";

    private void OnDestroy()
    {
        if (_material != null) Destroy(_material);
    }
}
