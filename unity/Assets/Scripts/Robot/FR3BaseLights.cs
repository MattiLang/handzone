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
/// The FR3's status lights on both sides of the base, after Franka's Operating Manual 5.10 (R02216/1.3/EN), chapter 13
/// "Robot LED Indicator System": a colour that is static or flashes slowly (~0.6 Hz) or fast (~2 Hz), the most critical
/// state shown. <see cref="FR3LightRules"/> says which. The lights are the base mesh's own LED panels (the part with
/// material <see cref="ledMaterialName"/>, a tilted strip on each side of the base towards the first joint); they are
/// recoloured, and a thin glowing fill can be laid on each panel.
/// </summary>
public class FR3BaseLights : MonoBehaviour
{
    public enum Pattern
    {
        Static,
        SlowFlashing,
        FastFlashing
    }

    public enum Light
    {
        White,
        Blue,
        Green,
        Yellow,
        Red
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

    [Tooltip("Brightness of a flashing light in its off phase.")]
    [Range(0f, 1f)] public float offLevel = 0.12f;

    /// <summary>What the lights show now, e.g. "blue Static: execution phase ready".</summary>
    [field: SerializeField] public string Showing { get; private set; } = "";

    /// <summary>The colour shown now, flashing included (the pendant repeats it).</summary>
    public Color Colour { get; private set; } = Color.white;

    /// <summary>The state shown now; <see cref="Colour"/> also follows the flashing.</summary>
    public (Light light, Pattern pattern) Current { get; private set; }

    private const float SlowHz = 0.6f, FastHz = 2f; // manual 13.4
    private Material _material;
    private SessionClient _session;
    private PendantSafety _safety;
    private PendantJogger _jogger;
    private PendantTablet _tablet;
    private const float LostSeconds = 1f; // without a robot state: the connection is lost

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
        var (light, pattern, meaning) = State();
        Current = (light, pattern);
        var colour = ColourOf(light);
        var on = pattern switch
        {
            Pattern.SlowFlashing => Mathf.Repeat(Time.unscaledTime * SlowHz, 1f) < 0.5f,
            Pattern.FastFlashing => Mathf.Repeat(Time.unscaledTime * FastHz, 1f) < 0.5f,
            _ => true
        };
        _material.color = Colour = on ? colour : colour * offLevel;
        Showing = $"{light} {pattern}: {meaning}";
    }

    private (Light, Pattern, string) State()
    {
        _session ??= SessionClient.Instance;
        var state = _session != null ? _session.RobotState : null;
        if (_safety == null) _safety = GetComponentInChildren<PendantSafety>(true);
        if (_jogger == null) _jogger = GetComponentInChildren<PendantJogger>(true);
        if (_tablet == null) _tablet = GetComponentInChildren<PendantTablet>(true);
        return FR3LightRules.Choose(new FR3LightRules.Robot
        {
            Mode = state?.Mode,
            Lost = state != null && Time.unscaledTime - _session.RobotStateTime > LostSeconds,
            Physical = _session != null && GhostParts.IsPhysical(_session.RobotDescription),
            EmergencyStop = _safety != null && _safety.EStopPressed,
            Stopped = _jogger != null && _jogger.StopLatched,
            JointsLocked = _jogger != null && _jogger.JointsLocked,
            Enabled = _safety != null && _safety.Enable == PendantSafety.EnableState.Enabled,
            JogStep = _jogger != null && _jogger.StepActive,
            Execution = _tablet != null && _tablet.InExecution,
            TaskRunning = _tablet != null && _tablet.TaskRunning
        });
    }

    private Color ColourOf(Light light) => light switch
    {
        Light.Blue => blue,
        Light.Green => green,
        Light.Yellow => yellow,
        Light.Red => red,
        _ => white
    };

    private void OnDestroy()
    {
        if (_material != null) Destroy(_material);
    }
}

/// <summary>
/// Which light the FR3 shows, by the manual's table (13.6). Left out: what HANDZONe cannot know or do (updating, brakes
/// opening, the countdown before a task, assist mode, conflicting inputs).
/// </summary>
public static class FR3LightRules
{
    public struct Robot
    {
        /// <summary>The mode in robot:state; null before the first one.</summary>
        public string Mode;

        public bool Lost, Physical;

        /// <summary>The virtual emergency stop is pressed.</summary>
        public bool EmergencyStop;

        /// <summary>STOP on the tablet, until Reset.</summary>
        public bool Stopped;

        public bool JointsLocked;

        /// <summary>The enabling device is held halfway.</summary>
        public bool Enabled;

        /// <summary>A jog in steps: a move to the robot, but not a task.</summary>
        public bool JogStep;

        /// <summary>The tablet is in EXEC, not PROG.</summary>
        public bool Execution;

        public bool TaskRunning;
    }

    /// <summary>The most critical state first (13.5).</summary>
    public static (FR3BaseLights.Light, FR3BaseLights.Pattern, string) Choose(Robot robot)
    {
        const FR3BaseLights.Pattern steady = FR3BaseLights.Pattern.Static, slow = FR3BaseLights.Pattern.SlowFlashing;

        if (string.IsNullOrEmpty(robot.Mode)) return (FR3BaseLights.Light.White, slow, "booting, no robot state yet");
        if (robot.Lost || robot.Mode == "disconnected")
            return (FR3BaseLights.Light.Red, steady, "loss of communication");
        if (robot.Mode == "error")
            return (FR3BaseLights.Light.Red, slow, "safety violation or application error");
        // The Product Manual (R02210/1.5.2, 11.1): flashing red, then check whether the emergency stop is pressed.
        if (robot.EmergencyStop) return (FR3BaseLights.Light.Red, slow, "emergency stop pressed");
        if (robot.Stopped || robot.Mode == "user_stopped")
            return (FR3BaseLights.Light.Blue, slow, "interrupted, waiting for the user");

        // Over FCI the real FR3 is green the whole time, moving or not (seen on fr3-lab).
        if (robot.Physical) return (FR3BaseLights.Light.Green, steady, "FCI active");

        if (robot.TaskRunning || (robot.Mode == "moving" && !robot.JogStep))
            return (FR3BaseLights.Light.Green, steady, "task executing");
        if (robot.Execution)
            return (FR3BaseLights.Light.Blue, steady, robot.JointsLocked ? "stopped, joints locked" : "ready to execute");
        if (robot.JointsLocked) return (FR3BaseLights.Light.Yellow, steady, "joints locked");
        // The Product Manual, 13.3.4: idle is white, and pressing the enabling device ("Test & Jog") makes it blue.
        if (robot.Enabled) return (FR3BaseLights.Light.Blue, steady, "enabled, ready to test or jog");
        return (FR3BaseLights.Light.White, steady, "idle or programming");
    }
}
