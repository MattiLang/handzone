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
using UnityEngine.XR.Interaction.Toolkit.Interactors;

#endregion

/// <summary>
/// Virtual three-position enabling device, modelled on the lab's Schneider/Telemecanique XY2-AU1: a black pistol
/// grip with one grey paddle, a mounting flange at the top and the cable at the bottom. TRAINING PROP, never a safety
/// function. One hand holds it (grip), the other uses the pendant.
/// <list type="bullet">
/// <item>Position 0 (released, or not held): motion not allowed.</item>
/// <item>Position 1 (pressed halfway): motion allowed; a haptic click on entering.</item>
/// <item>Position 2 (squeezed hard, panic): stop; a strong haptic pulse. Latched: going back to 1 does not enable,
/// only a full release to 0 does.</item>
/// </list>
/// The switch value comes from the holding hand's trigger by default. The grip also grabs, so with
/// <see cref="Source.Grip"/> position 0 cannot be reached while holding (the device drops below XRI's select
/// threshold); that mode needs a device that stays attached and is there to try out.
/// </summary>
public class EnablingDevice : TetheredDevice
{
    public enum Source
    {
        Trigger,
        Grip
    }

    [Tooltip("Which input of the holding hand is the three-position switch.")]
    public Source switchInput = Source.Trigger;

    [Tooltip("Below this value: position 0 (released).")]
    [Range(0f, 1f)] public float enableThreshold = 0.20f;

    [Tooltip("Above this value: position 2 (panic), until released below the enable threshold.")]
    [Range(0f, 1f)] public float panicThreshold = 0.85f;

    [Tooltip("Without a headset (the XR Interaction Simulator, whose trigger key is only 0 or 1), a full trigger " +
             "counts as the middle position, so jogging can be tried in the Editor. Panic: the context menu " +
             "\"Squeeze hard (panic)\". With a headset the analog trigger is used as it is.")]
    public bool simulatorTriggerEnables = true;

    [Tooltip("Handle length [m]. The real XY2-AU1's size is not measured yet.")]
    public float handleLength = 0.25f;

    /// <summary>The switch position, 0, 1 or 2.</summary>
    public int Position { get; private set; }

    /// <summary>
    /// How many enabling devices are held and pressed now (position 1 or 2), e.g. to hide the screen-space debug
    /// panels, whose Stop buttons a mouse click could hit, as soon as someone gets ready to move the robot.
    /// </summary>
    public static int PressedCount { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetCount() => PressedCount = 0; // also without a domain reload on entering Play mode

    private void OnDisable()
    {
        if (Position != 0) PressedCount--;
        Position = 0;
    }

    /// <summary>The input value read this frame (0 when not held).</summary>
    public float Value { get; private set; }

    private PendantSafety _safety;
    private bool _panicLatched;
    private Transform _paddle;
    private Vector3 _paddleOut;

    public void Connect(PendantSafety safety) => _safety = safety;

    protected override Collider[] BuildShape()
    {
        // Origin at the handle's centre; the handle runs along local y, the paddle is on the +z side.
        var black = new Color(0.06f, 0.06f, 0.07f);
        var grey = new Color(0.55f, 0.56f, 0.58f);
        const float width = 0.045f, depth = 0.05f;
        DeviceParts.Part(PrimitiveType.Cube, transform, "Handle", Vector3.zero, new Vector3(width, handleLength, depth), black);
        DeviceParts.Part(PrimitiveType.Cylinder, transform, "Flange",
            new Vector3(0, handleLength / 2 + 0.006f, 0), new Vector3(0.075f, 0.006f, 0.075f), black);

        _paddleOut = new Vector3(0, handleLength * 0.1f, depth / 2 + 0.01f);
        _paddle = DeviceParts.Part(PrimitiveType.Cube, transform, "Paddle", _paddleOut,
            new Vector3(width * 0.8f, handleLength * 0.55f, 0.012f), grey).transform;

        var exit = new GameObject("Cable exit").transform;
        exit.SetParent(transform, false);
        exit.localPosition = new Vector3(0, -handleLength / 2, 0);
        CableExit = exit;
        DeviceParts.Part(PrimitiveType.Cylinder, transform, "Cable gland", exit.localPosition,
            new Vector3(0.018f, 0.01f, 0.018f), black);

        restHeight = width / 2; // lying on its side
        return new Collider[]
        {
            DeviceParts.Box(gameObject, new Vector3(0, 0, 0.005f), new Vector3(width, handleLength, depth + 0.02f))
        };
    }

    protected override Quaternion RestRotation(Quaternion current) =>
        Quaternion.Euler(0, current.eulerAngles.y, 0) * Quaternion.Euler(0, 0, 90); // on its side

    protected override void Update()
    {
        base.Update();
        Value = ReadValue();
        var position = Position;
        if (Value < enableThreshold)
        {
            position = 0;
            _panicLatched = false;
            _simulatedPanic = false;
        }
        else if (Value > panicThreshold || _panicLatched)
        {
            position = 2;
            _panicLatched = true;
        }
        else
        {
            position = 1;
        }

        if (position != Position) SetPosition(position, Holder != null || DesktopControls.Active ? null : "Enabling device let go.");
        if (_paddle != null) _paddle.localPosition = _paddleOut - new Vector3(0, 0, 0.008f * Value);
    }

    protected override void OnLetGo(bool pulled)
    {
        Value = 0;
        _panicLatched = false;
        _simulatedPanic = false;
        SetPosition(0, pulled ? "The cable pulled the enabling device from your hand." : "Enabling device let go.");
    }

    private float ReadValue()
    {
        // Without a headset nobody holds it: a key, held down, is its middle position (simulated robots only).
        if (Holder == null && DesktopControls.EnablingHeld) return (enableThreshold + panicThreshold) / 2;
        if (Holder is not XRBaseInputInteractor input) return 0;
        var reader = switchInput == Source.Trigger ? input.activateInput : input.selectInput;
        var value = reader != null ? reader.ReadValue() : 0;
        if (_simulatedPanic) return value > 0 ? 1f : 0f; // until the trigger is let go
        // The simulator's trigger is on/off: a full press means the middle position there.
        if (simulatorTriggerEnables && value > panicThreshold && SimulatorDrivesHands())
            return (enableThreshold + panicThreshold) / 2;
        return value;
    }

    private UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation.XRInteractionSimulator _simulator;
    private float _simulatorCheckedAt = float.NegativeInfinity;

    /// <summary>
    /// Only while the XR Interaction Simulator drives the hands: no headset is active (with the Quest over Link a
    /// full squeeze stays panic) and an enabled simulator is in the scene. Never in a build without the simulator.
    /// </summary>
    private bool SimulatorDrivesHands()
    {
        if (UnityEngine.XR.XRSettings.isDeviceActive) return false;
        if (_simulator == null && Time.unscaledTime - _simulatorCheckedAt > 1f)
        {
            _simulatorCheckedAt = Time.unscaledTime;
            _simulator = FindFirstObjectByType<UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation.XRInteractionSimulator>();
        }

        return _simulator != null && _simulator.isActiveAndEnabled;
    }

    private bool _simulatedPanic;

    /// <summary>Simulator stand-in for squeezing hard: panic until the trigger is let go.</summary>
    [ContextMenu("Squeeze hard (panic)")]
    public void SqueezeHard()
    {
        if (Holder == null) return;
        _simulatedPanic = true;
    }

    private void SetPosition(int position, string why)
    {
        if (position == Position) return;
        var before = Position;
        Position = position;
        if (before == 0) PressedCount++;
        else if (position == 0) PressedCount--;
        if (position == 1) Haptic(Holder, 0.35f, 0.03f);
        if (position == 2) Haptic(Holder, 1f, 0.25f);

        why ??= position switch
        {
            0 => "Enabling device released.",
            2 => "Enabling device squeezed hard (panic).",
            _ => "Enabling device enabled."
        };
        PendantLog.Log($"enabling device position {before} -> {position} (value {Value:0.00}): {why}");
        if (_safety == null) return;
        _safety.SetEnable(position switch
        {
            1 => PendantSafety.EnableState.Enabled,
            2 => PendantSafety.EnableState.Panic,
            _ => PendantSafety.EnableState.Released
        }, why);
    }
}
