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

using System;
using System.Collections.Generic;
using Schema.Socket.Robot;
using UnityEngine;

#endregion

/// <summary>
/// Jogging and stepping for the FR3 pendant.
/// Velocity jogging: while a button is held, robot:jog is sent with one fixed id every <see cref="RefreshInterval"/>
/// with a deadman time of <see cref="TtlMs"/>. Releasing only stops the refreshes; the driver brings the arm to rest
/// when the time runs out. robot:stop is not sent, since it ends every command of the session.
/// Step mode: each press sends one robot:move (linear for Cartesian steps, joints for joint steps).
/// </summary>
public class PendantJogger : MonoBehaviour
{
    public enum Frame
    {
        Base,
        Tool
    }

    /// <summary>Step lengths for Cartesian translations [m]: 1 mm, 5 mm, 1 cm.</summary>
    public static readonly double[] LinearSteps = { 0.001, 0.005, 0.010 };

    /// <summary>Step angles for joints and Cartesian rotations [°].</summary>
    public static readonly double[] AngleSteps = { 1, 5 };

    public const float RefreshInterval = 0.05f; // s
    public const int TtlMs = 200;

    [Tooltip("Cartesian jog speed at the slider's maximum [m/s]. The driver caps it again (0.05 m/s on the real FR3).")]
    public double maxLinearSpeed = 0.10;

    [Tooltip("Cartesian rotation speed at the slider's maximum [rad/s].")]
    public double maxAngularSpeed = 0.5;

    [Tooltip("Joint jog speed at the slider's maximum, as a fraction of each joint's dqMax.")]
    [Range(0.05f, 1f)] public float maxJointFraction = 0.25f;

    /// <summary>Speed slider, 0..1 of the maximum above (and of the session's dynamics for steps).</summary>
    [Range(0.05f, 1f)] public float speed = 0.25f;

    public Frame frame = Frame.Base;
    public bool stepMode;
    public int linearStep;
    public int angleStep;

    public double LinearStepMetres => LinearSteps[Mathf.Clamp(linearStep, 0, LinearSteps.Length - 1)];
    public double AngleStepDegrees => AngleSteps[Mathf.Clamp(angleStep, 0, AngleSteps.Length - 1)];

    /// <summary>The latest problem or confirmation for people (a refusal, a stop), with the time it arrived.</summary>
    public string Message { get; private set; } = "";
    public float MessageTime { get; private set; }
    public event Action<string> OnMessage;

    /// <summary>
    /// Set by the pendant's STOP: every motion from this pendant (jog, step, go, sequence) is refused until the
    /// student presses Unlock. This is the pendant's own latch; the robot itself is not locked.
    /// </summary>
    public bool StopLatched { get; set; }

    public const string LatchedReason = "Stopped. Press Unlock to move the robot again.";

    /// <summary>Whether a hold is in progress (velocity jogging).</summary>
    public bool Holding => _hold != null;

    private SessionClient _session;
    private PendantSequenceRunner _runner;
    private PendantSafety _safety;
    private Hold _hold;
    private float _nextRefresh;
    private int _jogCounter;
    private string _lastJogId;
    private string _activeStepId;
    private object _confirmToken;
    private float _confirmUntil;
    private const float ConfirmWindow = 5f;

    private sealed class Hold
    {
        public RobotJogModeEnum Mode;
        public int Axis; // joint index, or 0..5 for x, y, z, rx, ry, rz
        public int Direction; // +1 or -1
        public string Id;
        public object Owner;
        public bool SawJogging; // robot:state has shown mode "jogging" during this hold
    }

    private void Start()
    {
        _session = SessionClient.Instance;
        if (_session == null)
        {
            Debug.LogWarning("PendantJogger: needs a SessionClient; disabled.");
            enabled = false;
            return;
        }

        _session.OnRobotResult += HandleResult;
    }

    private void OnDestroy()
    {
        if (_session != null) _session.OnRobotResult -= HandleResult;
    }

    private void OnDisable() => _hold = null;

    private void OnApplicationFocus(bool focus)
    {
        if (!focus) _hold = null;
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused) _hold = null;
    }

    /// <summary>Whether a step (one robot:move from step mode) is on its way or running.</summary>
    public bool StepActive => _activeStepId != null;

    /// <summary>
    /// Why jogging or stepping is not possible now, or null. With <paramref name="motion"/> false (e.g. a preview,
    /// which moves nothing) the emergency stop and enabling device are not asked.
    /// </summary>
    public string Blocker(bool motion = true)
    {
        if (_session == null) return "Not in a session.";
        if (StopLatched) return LatchedReason;
        if (motion)
        {
            _safety ??= GetComponent<PendantSafety>();
            var device = _safety != null ? _safety.MotionBlocker() : null;
            if (device != null) return device;
        }

        var blocker = GhostParts.ExecuteBlocker(_session);
        if (blocker != null) return blocker;

        // Only these modes allow jogging; every other (error, user_stopped, disconnected, guiding) blocks.
        var mode = _session.RobotState.Mode;
        if (mode is not ("idle" or "jogging" or "moving"))
            return mode switch
            {
                "user_stopped" => "Stopped by operator: a stop device is pressed. Release it first.",
                "guiding" => "Robot is being hand-guided.",
                "disconnected" => "The robot is disconnected.",
                _ => $"The robot cannot be jogged now (mode {mode})."
            };

        // A jog or step would preempt the sequence's current move, which then stops on "preempted".
        _runner ??= GetComponent<PendantSequenceRunner>();
        if (_runner != null && _runner.State != PendantSequenceRunner.RunState.Idle) return "Stop the sequence first.";

        var caps = _session.RobotDescription?.Capabilities ?? new List<string>();
        if (!caps.Contains("jog.joint") && !caps.Contains("jog.cartesian") && !caps.Contains("move.linear"))
            return "This robot cannot be jogged.";
        return null;
    }

    // ---------------------------------------------------------------- velocity jogging

    /// <summary>A jog button went down. In step mode this sends one step instead.</summary>
    public void Press(RobotJogModeEnum mode, int axis, int direction, object owner)
    {
        if (stepMode)
        {
            Step(mode, axis, direction, owner);
            return;
        }

        var blocker = Blocker();
        if (blocker != null)
        {
            Say(blocker);
            return;
        }

        var capability = mode == RobotJogModeEnum.Joint ? "jog.joint" : "jog.cartesian";
        if (!(_session.RobotDescription.Capabilities ?? new List<string>()).Contains(capability))
        {
            Say($"This robot does not offer {capability}.");
            return;
        }

        // A fresh id per hold: a hold that ended (expired) cannot be refreshed again.
        _hold = new Hold
        {
            Mode = mode, Axis = axis, Direction = direction, Owner = owner,
            Id = $"pendant-{++_jogCounter}-{Guid.NewGuid().ToString("N").Substring(0, 8)}"
        };
        _lastJogId = _hold.Id;
        _nextRefresh = 0;
        SendRefresh();
    }

    /// <summary>A jog button went up, lost the pointer, or was disabled: stop refreshing.</summary>
    public void Release(object owner)
    {
        if (_hold != null && _hold.Owner == owner) _hold = null;
    }

    /// <summary>Ends any hold, e.g. when the tablet is let go of or a tab changes.</summary>
    public void ReleaseAll() => _hold = null;

    private void Update()
    {
        if (_hold == null) return;
        // Never keep a jog alive on stale data, an error, a stop device, hand guiding or a running sequence.
        var blocker = Blocker();
        if (blocker != null)
        {
            _hold = null;
            Say(blocker);
            return;
        }

        // A stop from anyone (a teacher, another participant, the dashboard) ends the jog before its result
        // reaches us: once the mode has been "jogging", any other mode ends the hold, so no refresh restarts it.
        var mode = _session.RobotState.Mode;
        if (mode == "jogging") _hold.SawJogging = true;
        else if (_hold.SawJogging)
        {
            _hold = null;
            Say($"The jog was ended (robot {mode}). Press again to jog.");
            return;
        }

        if (Time.unscaledTime >= _nextRefresh) SendRefresh();
    }

    private void SendRefresh()
    {
        var velocity = Velocity(_hold);
        if (velocity == null)
        {
            _hold = null;
            return;
        }

        _nextRefresh = Time.unscaledTime + RefreshInterval;
        _session.JogRobot(new RobotJogIn { Id = _hold.Id, Mode = _hold.Mode, Velocity = velocity, TtlMs = TtlMs });
    }

    private List<double> Velocity(Hold hold)
    {
        var description = _session.RobotDescription;
        var state = _session.RobotState;
        if (hold.Mode == RobotJogModeEnum.Joint)
        {
            var dof = (int)description.Dof;
            if (hold.Axis >= dof) return null;
            var v = new List<double>(new double[dof]);
            var dqMax = description.DqMax != null && hold.Axis < description.DqMax.Count ? description.DqMax[hold.Axis] : 1.0;
            v[hold.Axis] = hold.Direction * speed * maxJointFraction * dqMax;
            return v;
        }

        var twist = new List<double>(new double[6]);
        twist[hold.Axis] = hold.Direction * speed * (hold.Axis < 3 ? maxLinearSpeed : maxAngularSpeed);
        if (frame == Frame.Base) return twist;
        if (state?.TcpOrientation == null || state.TcpOrientation.Count != 4)
        {
            Say("No TCP orientation from the robot yet, so the tool frame is not known.");
            return null;
        }

        return PendantMath.ToolTwistToBase(twist, state.TcpOrientation);
    }

    // ---------------------------------------------------------------- step mode

    private async void Step(RobotJogModeEnum mode, int axis, int direction, object owner)
    {
        var blocker = Blocker();
        if (blocker != null)
        {
            Say(blocker);
            return;
        }

        var state = _session.RobotState;
        var description = _session.RobotDescription;
        if (_activeStepId != null || state.Mode is "moving" or "jogging")
        {
            Say("The robot is still moving; wait for it to stop.");
            return;
        }

        RobotTargetIn target;
        if (mode == RobotJogModeEnum.Joint)
        {
            target = PendantMath.JointStep(state.Q, axis, direction * PendantMath.Rad(AngleStepDegrees), description, out var refusal);
            if (target == null)
            {
                Say(refusal);
                return;
            }
        }
        else
        {
            if (!(description.Capabilities ?? new List<string>()).Contains("move.linear"))
            {
                Say("This robot does not offer straight-line moves, so Cartesian steps are not possible.");
                return;
            }

            if (state.TcpPosition == null || state.TcpOrientation == null)
            {
                Say("No TCP pose from the robot yet.");
                return;
            }

            var tool = frame == Frame.Tool;
            if (axis < 3)
            {
                var d = new double[3];
                d[axis] = direction * LinearStepMetres;
                target = PendantMath.LinearStep(state.TcpPosition, state.TcpOrientation, tool, d[0], d[1], d[2], 0, 0, 0, 0);
            }
            else
            {
                var a = new double[3];
                a[axis - 3] = 1;
                target = PendantMath.LinearStep(state.TcpPosition, state.TcpOrientation, tool, 0, 0, 0,
                    a[0], a[1], a[2], direction * PendantMath.Rad(AngleStepDegrees));
            }
        }

        // On a physical robot (or its rehearsal) every step needs a second press of the same button.
        if (GhostParts.IsPhysical(description) && !Confirmed(owner, "Press again within 5 s to step the PHYSICAL robot."))
            return;

        _activeStepId = "sending";
        var ack = await _session.MoveRobot(target, speed);
        if (this == null) return;
        if (!ack.Ok)
        {
            _activeStepId = null;
            Say(ack.Error);
            return;
        }

        if (ack.Result?.Status == RobotResultStatusEnum.Rejected)
        {
            _activeStepId = null;
            Say(Describe(ack.Result));
            return;
        }

        _activeStepId = ack.Result?.Id;
        // A step is short; give up waiting after a while so the buttons cannot stay blocked.
        var id = _activeStepId;
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(15));
        if (this != null && _activeStepId == id) _activeStepId = null;
    }

    /// <summary>Two-press confirmation; true on the second press of the same button within the window.</summary>
    public bool Confirmed(object token, string question)
    {
        if (_confirmToken == token && Time.unscaledTime < _confirmUntil)
        {
            _confirmToken = null;
            return true;
        }

        _confirmToken = token;
        _confirmUntil = Time.unscaledTime + ConfirmWindow;
        Say(question);
        return false;
    }

    // ---------------------------------------------------------------- results

    private void HandleResult(RobotResultOut result)
    {
        if (result.Command == RobotCommandEnum.Jog)
        {
            // A jog gets exactly one result, at its end: succeeded "expired" after release, aborted (e.g. "workspace")
            // or rejected. An id of "" is a refusal without control, answered to every refresh.
            // Any of these ends the hold here, even while the button is still down: the student presses again.
            if (result.Id != "" && result.Id != _lastJogId) return;
            if (_hold != null && (result.Id == "" || result.Id == _hold.Id)) _hold = null;
            if (result.Status != RobotResultStatusEnum.Succeeded) Say(Describe(result));
            return;
        }

        if (result.Command == RobotCommandEnum.Move && _activeStepId != null && result.Id == _activeStepId &&
            result.Status != RobotResultStatusEnum.Accepted)
        {
            _activeStepId = null;
            if (result.Status != RobotResultStatusEnum.Succeeded) Say(Describe(result));
        }
    }

    public static string Describe(RobotResultOut result)
    {
        var text = string.IsNullOrEmpty(result.Message) ? result.Code : result.Message;
        return $"{result.Command} {result.Status.ToString().ToLower()}" + (string.IsNullOrEmpty(text) ? "." : $": {text}");
    }

    public void Say(string message)
    {
        Message = message ?? "";
        MessageTime = Time.unscaledTime;
        OnMessage?.Invoke(Message);
    }
}
