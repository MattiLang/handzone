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

using Schema.Socket.Robot;
using UnityEngine;

#endregion

/// <summary>What a lesson's steps can read and do: the robot's state, the tablet, the safety devices, and the visuals.</summary>
public sealed class LessonContext
{
    public SessionClient Session;
    public PendantTablet Tablet;
    public PendantJogger Jogger;
    public RobotTwin Twin;
    public FR3SafetyDevices Devices;
    public FR3BaseLights Lights;
    public LessonVisuals Visuals;
    public readonly LessonTally Tally = new();

    /// <summary>A short answer to what the student just did, shown on the card; cleared when the step closes.</summary>
    public string Feedback;

    /// <summary>Time since the step opened [s].</summary>
    public float StepTime;

    /// <summary>Notes a step keeps between frames; cleared when the step opens.</summary>
    public bool Flag;

    /// <summary>The safety devices' state; null in a lab without them. They are added when the lab starts.</summary>
    public PendantSafety Safety => _safety != null ? _safety : _safety = Tablet.GetComponent<PendantSafety>();
    private PendantSafety _safety;

    public RobotStateOut State => Session.RobotState;

    /// <summary>What keeps the robot from moving until the student changes it; null when nothing does.</summary>
    public string WhyLocked =>
        Safety != null && Safety.EStopPressed ? "The emergency stop is pressed. Release it first."
        : Jogger.StopLatched ? "The robot is stopped. Press Reset on the tablet."
        : Jogger.JointsLocked ? "The joints are locked. On the tablet, switch Joints to Unlocked."
        : null;

    /// <summary>The robot is on a move (not a jog), as robot:state reports it.</summary>
    public bool MoveRunning => State?.Mode == "moving";

    /// <summary>The robot follows a jog button now.</summary>
    public bool Jogging => Jogger.Commanded != null && State?.Mode == "jogging";

    /// <summary>The status light on the robot's base shows this now.</summary>
    public bool LightIs(FR3BaseLights.Light light, FR3BaseLights.Pattern pattern) =>
        Lights != null && Lights.Current == (light, pattern);

    public PendantSafety.EnableState Enable => Safety != null ? Safety.Enable : PendantSafety.EnableState.Released;

    /// <summary>How the student holds the enabling device: with a key, or in the hand.</summary>
    public static string EnableHint =>
        DesktopControls.Active ? "hold Space" : "press the enabling device halfway";

    private PendantJogger.Command? _command;

    /// <summary>
    /// Reads the robot and what the tablet commands into the tally. After a jog button is released the arm still runs
    /// out for a moment (mode "jogging"): that belongs to the button too, and is most of the movement of a short tap.
    /// </summary>
    public void Measure()
    {
        var commanded = Jogger.Commanded;
        if (commanded != null) _command = commanded;
        else if (State?.Mode != "jogging") _command = null;
        var command = _command;
        if (command == null || State == null)
        {
            Tally.Pause();
            return;
        }

        if (command.Value.Mode == RobotJogModeEnum.Joint) Tally.JointJog(command.Value.Axis, State.Q);
        else Tally.AxisJog(command.Value.Frame == PendantJogger.Frame.Tool, command.Value.Axis, State.TcpPosition);
    }

    /// <summary>
    /// A slow turn of joint 1, for the student to stop. It goes through the same checks as every movement of the
    /// tablet, so the joints must be unlocked and the enabling device held; letting go stops it as well.
    /// </summary>
    public async void StartTestMove(double angle, double speed)
    {
        var blocker = Jogger.Blocker();
        if (blocker != null)
        {
            Feedback = blocker;
            return;
        }

        if (GhostParts.IsPhysical(Session.RobotDescription) || MoveRunning || Jogger.StepActive) return;

        // Away from the tablet, which stands on the robot's left, unless the arm is already on the right.
        var direction = State.Q[0] > -0.2 ? -1 : 1;
        var target = PendantMath.JointStep(State.Q, 0, direction * angle, Session.RobotDescription, out var refusal);
        if (target == null)
        {
            Feedback = refusal;
            return;
        }

        Feedback = "The robot is moving. Now stop it.";
        var ack = await Session.MoveRobot(target, speed);
        if (Tablet == null) return; // the session ended meanwhile
        if (!ack.Ok) Feedback = ack.Error;
        else if (ack.Result?.Status == RobotResultStatusEnum.Rejected) Feedback = PendantJogger.Describe(ack.Result);
    }
}
