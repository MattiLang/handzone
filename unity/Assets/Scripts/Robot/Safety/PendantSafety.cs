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
/// The state of the virtual emergency stop and enabling device for one FR3 pendant, and the conditions they put on
/// the pendant's motion commands. TRAINING PROPS ONLY: these are never safety functions. On the real FR3 a person in
/// the lab holds the real devices; in VR they gate this student's own pendant commands and teach the habit.
/// The state is local to this client (no networking).
/// <list type="bullet">
/// <item>Enabling device, only when <see cref="EnablingRequired"/> (off by default): motion may only start in
/// position 1 (<see cref="EnableState.Enabled"/>). Leaving position 1 while something moves stops that motion
/// (no latch, like the real device). When not required the device only shows its position.</item>
/// <item>Emergency stop: pressing it is the pendant's STOP and also locks the joints; they cannot be unlocked until the
/// mushroom is released.</item>
/// <item>The robot's own "user_stopped" mode (the real robot's devices, later also the simulator's) blocks as well
/// and is shown as stopped by operator.</item>
/// </list>
/// </summary>
[RequireComponent(typeof(PendantJogger))]
public class PendantSafety : MonoBehaviour
{
    public enum EnableState
    {
        /// <summary>Position 0: not pressed, or not held at all.</summary>
        Released,
        /// <summary>Position 1: pressed halfway.</summary>
        Enabled,
        /// <summary>Position 2: squeezed hard; stays until the device is released fully.</summary>
        Panic
    }

    /// <remarks>
    /// Off by default: the FR3 needs its external enabling device (X4) only in Desk's Programming mode ("Test &amp;
    /// Jog", some recoveries); HANDZONe/FCI runs in Execution mode, where it is not required. A later Desk-like
    /// "Test &amp; Jog" mode can switch this on. Off, the device is still there and shows its position, but blocks nothing.
    /// </remarks>
    [Tooltip("Motion needs the enabling device in its middle position. Also switched on by the lab " +
             "(LabDefinition.requireEnablingDevice, on for the FR3 lab, as jogging in Franka Desk needs it).")]
    public bool requireEnabling;

    /// <summary>The enabling device's position (Released when there is no device or nobody holds it).</summary>
    public EnableState Enable { get; private set; } = EnableState.Released;

    /// <summary>Whether the virtual emergency stop's mushroom is down.</summary>
    public bool EStopPressed { get; private set; }

    /// <summary>
    /// The robot reports that one of its stop devices is pressed (mode "user_stopped"). libfranka reports the
    /// emergency stop and the enabling device the same way, so they are not told apart. Once the driver's simulator
    /// reports this mode too, a pressed virtual e-stop can also show here.
    /// </summary>
    public bool StoppedByOperator => _session != null && _session.RobotState?.Mode == "user_stopped";

    /// <summary>Whether the enabling device is required now (switched on here or by the lab).</summary>
    public bool EnablingRequired
    {
        get
        {
            var lab = LabLoader.Instance != null ? LabLoader.Instance.CurrentLab : null;
            return requireEnabling || (lab != null && lab.requireEnablingDevice);
        }
    }

    private SessionClient _session;
    private PendantTablet _tablet;

    private void Start()
    {
        _session = SessionClient.Instance;
        _tablet = GetComponent<PendantTablet>();
    }

    /// <summary>How the red button comes up again.</summary>
    public static string ReleaseHint => DesktopControls.Active
        ? "Click the red button again to release it."
        : "Grab the red button and twist it to release it.";

    /// <summary>Why a motion command may not start now because of the devices, or null.</summary>
    public string MotionBlocker()
    {
        if (EStopPressed) return $"Emergency stop pressed. {ReleaseHint}";
        if (!EnablingRequired) return null;
        return Enable switch
        {
            EnableState.Released => "Hold the enabling device at its middle position to move.",
            EnableState.Panic => "Enabling device squeezed hard: release it fully, then press halfway.",
            _ => null
        };
    }

    /// <summary>A short status for the pendant, e.g. "Enable: ENABLED".</summary>
    public string StatusText(out Color colour)
    {
        if (EStopPressed)
        {
            colour = PendantUi.Danger;
            return "E-STOP PRESSED";
        }

        if (!EnablingRequired)
        {
            // Not required: still show what the device does, so students can try it.
            colour = PendantUi.Muted;
            return Enable switch
            {
                EnableState.Enabled => "Enable: not required (1)",
                EnableState.Panic => "Enable: not required (2)",
                _ => "Enable: not required"
            };
        }

        switch (Enable)
        {
            case EnableState.Enabled:
                colour = PendantUi.Good;
                return "Enable: ENABLED";
            case EnableState.Panic:
                colour = PendantUi.Danger;
                return "Enable: panic - release fully";
            default:
                colour = PendantUi.Muted;
                return "Enable: released";
        }
    }

    /// <summary>The enabling device changed position. Leaving position 1 stops what is moving.</summary>
    public void SetEnable(EnableState state, string why)
    {
        if (state == Enable) return;
        var wasEnabled = Enable == EnableState.Enabled;
        Enable = state;
        if (wasEnabled && EnablingRequired && _tablet != null) _tablet.StopMotion(why);
    }

    /// <summary>The emergency stop was pressed (stops the robot and locks the joints) or released (they can be unlocked again).</summary>
    public void SetEStop(bool pressed)
    {
        if (pressed == EStopPressed) return;
        EStopPressed = pressed;
        if (_tablet == null) return;
        if (pressed) _tablet.EmergencyStopPressed();
        else _tablet.EmergencyStopReleased();
    }
}
