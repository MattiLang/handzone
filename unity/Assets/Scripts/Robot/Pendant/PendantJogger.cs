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

    [Tooltip("Deadman time of a velocity jog [ms]: the driver ends the jog this long after the last refresh, so it " +
             "also sets how far the arm coasts after release. The server accepts 20-2000, the driver caps at 500.")]
    [Range(60, 500)] public int jogTtlMs = 120;

    /// <summary>The deadman time sent with each jog [ms].</summary>
    public int TtlMs => jogTtlMs;

    /// <summary>Refresh period [s]: 40 ms, and at most a third of the TTL, so one late frame does not end a jog.</summary>
    public float RefreshInterval => Mathf.Min(0.04f, jogTtlMs / 3000f);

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
    /// student presses Reset. This is the pendant's own latch; the robot itself is not locked.
    /// </summary>
    public bool StopLatched { get; set; }

    /// <summary>
    /// The Joints switch of the pendant (a training step from Desk, simulated robots only): locked, this pendant sends
    /// no motion. It is this pendant's own switch and not a brake; a physical robot's brakes are worked in Desk.
    /// </summary>
    public bool JointsLocked { get; set; }

    public const string LatchedReason = "Stopped. Press Reset to move the robot again.";

    /// <summary>Whether a hold is in progress (velocity jogging).</summary>
    public bool Holding => _hold != null;

    /// <summary>What a jog button commands: a joint (from 0), or an axis (0..5: x, y, z, rx, ry, rz) of a frame.</summary>
    public readonly struct Command
    {
        public readonly RobotJogModeEnum Mode;
        public readonly int Axis;
        public readonly Frame Frame;

        public Command(RobotJogModeEnum mode, int axis, Frame frame)
        {
            Mode = mode;
            Axis = axis;
            Frame = frame;
        }
    }

    /// <summary>The jog held or the step running now, e.g. for a lesson to follow; null when there is none.</summary>
    public Command? Commanded =>
        _hold != null ? new Command(_hold.Mode, _hold.Axis, _hold.Frame) : StepActive ? _step : null;

    private SessionClient _session;
    private PendantSequenceRunner _runner;
    private PendantSafety _safety;
    private Hold _hold;
    private float _nextRefresh;
    private int _jogCounter;
    private string _lastJogId;
    private string _activeStepId;
    private Command _step; // the running step, while _activeStepId is set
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
        public Frame Frame; // for the log: the frame when the hold began
        public float Started; // Time.unscaledTime
        public float LastSent; // Time.unscaledTime of the last refresh sent
        public float MaxGap; // longest time between two refreshes [s]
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

    private void OnDisable() => EndHold("pendant disabled");

    private void OnApplicationFocus(bool focus)
    {
        if (!focus) EndHold("application lost focus");
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused) EndHold("application paused");
    }

    /// <summary>Stops refreshing the hold (the driver ends the jog when its TTL runs out), logging why once.</summary>
    private void EndHold(string why)
    {
        if (_hold == null) return;
        PendantLog.Log($"jog refresh end {_hold.Id} ({Name(_hold)}): {why}; held {Time.unscaledTime - _hold.Started:0.00} s; " +
                       PendantLog.Pose(_session));
        _hold = null;
        HoldingCount--;
    }

    /// <summary>How many pendants hold a jog now (e.g. to hide the debug panels' Stop buttons while jogging).</summary>
    public static int HoldingCount { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetCount() => HoldingCount = 0; // also without a domain reload on entering Play mode

    private string Name(Hold hold)
    {
        if (hold.Mode == RobotJogModeEnum.Joint) return $"joint J{hold.Axis + 1} {(hold.Direction > 0 ? "+" : "-")}";
        var axes = new[] { "x", "y", "z", "rx", "ry", "rz" };
        var axis = hold.Axis >= 0 && hold.Axis < axes.Length ? axes[hold.Axis] : hold.Axis.ToString();
        return $"cartesian {hold.Frame.ToString().ToLower()} {axis} {(hold.Direction > 0 ? "+" : "-")}";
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
        _safety ??= GetComponent<PendantSafety>();
        if (_safety != null && _safety.EStopPressed) return _safety.MotionBlocker(); // before the latch it also sets
        if (StopLatched) return LatchedReason;
        if (motion)
        {
            if (JointsLocked) return "The joints are locked: switch Joints to Unlocked first.";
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
        if (_runner != null && _runner.State != PendantSequenceRunner.RunState.Idle) return "Stop the task first.";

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
            PendantLog.Log($"jog refused by the pendant ({mode} axis {axis} {(direction > 0 ? "+" : "-")}): {blocker}");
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
        EndHold("a new jog button was pressed");
        _hold = new Hold
        {
            Mode = mode, Axis = axis, Direction = direction, Owner = owner, Frame = frame, Started = Time.unscaledTime,
            Id = $"pendant-{++_jogCounter}-{Guid.NewGuid().ToString("N").Substring(0, 8)}"
        };
        HoldingCount++;
        _lastJogId = _hold.Id;
        _nextRefresh = 0;
        var velocity = Velocity(_hold);
        PendantLog.Log($"jog start {_hold.Id} ({Name(_hold)}): speed {speed:0.00}, ttl {TtlMs} ms, " +
                       $"velocity [{PendantLog.Join(velocity)}]; {PendantLog.Pose(_session)}");
        SendRefresh();
    }

    /// <summary>A jog button went up, lost the pointer, or was disabled: stop refreshing.</summary>
    public void Release(object owner, string why = "jog button released")
    {
        if (_hold != null && _hold.Owner == owner) EndHold(why);
    }

    /// <summary>Ends any hold, e.g. when the tablet is let go of or a tab changes.</summary>
    public void ReleaseAll(string why = "released by the pendant") => EndHold(why);

    private void Update()
    {
        if (_hold == null) return;
        // Never keep a jog alive on stale data, an error, a stop device, hand guiding or a running sequence.
        var blocker = Blocker();
        if (blocker != null)
        {
            EndHold($"blocked: {blocker}");
            Say(blocker);
            return;
        }

        // A stop from anyone (a teacher, another participant, the dashboard) ends the jog before its result
        // reaches us: once the mode has been "jogging", any other mode ends the hold, so no refresh restarts it.
        var mode = _session.RobotState.Mode;
        if (mode == "jogging") _hold.SawJogging = true;
        else if (_hold.SawJogging)
        {
            EndHold($"robot mode changed to {mode} during the jog");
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
            EndHold("no velocity (axis not available or tool orientation unknown)");
            return;
        }

        var now = Time.unscaledTime;
        if (_hold.LastSent > 0) _hold.MaxGap = Mathf.Max(_hold.MaxGap, now - _hold.LastSent);
        _hold.LastSent = now;
        _nextRefresh = now + RefreshInterval;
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
        _step = new Command(mode, axis, frame);
        var stepName = mode == RobotJogModeEnum.Joint
            ? $"joint J{axis + 1} {(direction > 0 ? "+" : "-")}{AngleStepDegrees} deg"
            : $"cartesian {frame.ToString().ToLower()} axis {axis} {(direction > 0 ? "+" : "-")}" +
              (axis < 3 ? $"{LinearStepMetres * 1000} mm" : $"{AngleStepDegrees} deg");
        PendantLog.Log($"step sent ({stepName}), speed {speed:0.00}; {PendantLog.Pose(_session)}");
        var ack = await _session.MoveRobot(target, speed);
        if (this == null) return;
        if (!ack.Ok)
        {
            PendantLog.Log($"step not accepted: {ack.Error}");
            _activeStepId = null;
            Say(ack.Error);
            return;
        }

        if (ack.Result?.Status == RobotResultStatusEnum.Rejected)
        {
            PendantLog.Log($"step result {PendantLog.Result(ack.Result)}; {PendantLog.Pose(_session)}");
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
            // Refusals without an id come for every refresh: log only the first, as the hold ends here.
            if (result.Id != "" || _hold != null)
                PendantLog.Log($"jog result {PendantLog.Result(result)}; {PendantLog.Pose(_session)}");
            // Expired although the pendant still refreshes: the refreshes came too late for the TTL.
            if (_hold != null && result.Id == _hold.Id && result.Code == "expired")
            {
                var sinceLast = (Time.unscaledTime - _hold.LastSent) * 1000f;
                PendantLog.Log($"jog {_hold.Id} expired while held (refresh gap {_hold.MaxGap * 1000f:0} ms max, " +
                               $"{sinceLast:0} ms since the last refresh; ttl {TtlMs} ms)");
            }
            if (_hold != null && (result.Id == "" || result.Id == _hold.Id)) EndHold($"driver result {result.Status} {result.Code}");
            if (result.Status != RobotResultStatusEnum.Succeeded) Say(Describe(result));
            return;
        }

        if (result.Command == RobotCommandEnum.Move && _activeStepId != null && result.Id == _activeStepId &&
            result.Status != RobotResultStatusEnum.Accepted)
        {
            PendantLog.Log($"step result {PendantLog.Result(result)}; {PendantLog.Pose(_session)}");
            _activeStepId = null;
            if (result.Status != RobotResultStatusEnum.Succeeded) Say(Describe(result));
        }
    }

    public static string Describe(RobotResultOut result)
    {
        // A known workspace limit gets a plain line with a suggestion; the status bar is one line, so the
        // driver's own text (with "violated by N mm") goes to the pendant log only.
        var plain = WorkspaceLimitText.Explain(result.Message, result.Command == RobotCommandEnum.Jog);
        if (plain != null)
        {
            PendantLog.Log($"workspace limit shown as \"{plain}\" for {PendantLog.Result(result)}");
            return plain;
        }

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
