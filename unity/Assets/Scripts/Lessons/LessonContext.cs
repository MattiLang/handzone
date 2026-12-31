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

    /// <summary>The wooden block on the table; null in a step without one.</summary>
    public WoodenBlock Block;

    /// <summary>The wooden block that another one has to be put on; null in a step without one.</summary>
    public WoodenBlock FirstBlock;

    /// <summary>Where the student's own task put the wooden block: x, y and turn. Kept between the steps; null at first.</summary>
    public double[] Placed;

    public readonly LessonTally Tally = new();

    /// <summary>A short answer to what the student just did, shown on the card; cleared when the step closes.</summary>
    public string Feedback;

    /// <summary>Time since the step opened [s].</summary>
    public float StepTime;

    /// <summary>Notes a step keeps between frames; cleared when the step opens.</summary>
    public bool Flag;

    /// <summary>A number a step keeps between frames; -1 when the step opens.</summary>
    public int Count = -1;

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

    /// <summary>The status light on the robot's base shows this now.</summary>
    public bool LightIs(FR3BaseLights.Light light, FR3BaseLights.Pattern pattern) =>
        Lights != null && Lights.Current == (light, pattern);

    public PendantSafety.EnableState Enable => Safety != null ? Safety.Enable : PendantSafety.EnableState.Released;

    /// <summary>How the student holds the enabling device: with a key, or in the hand.</summary>
    public static string EnableHint =>
        DesktopControls.Active ? "hold Space" : "press the enabling device halfway";

    /// <summary>A task stopped since the last frame because the enabling device was let go of (or squeezed hard).</summary>
    public bool StoppedByDevice { get; private set; }

    /// <summary>A task stopped since the last frame because KEEP PRESSED TO TEST was let go of.</summary>
    public bool StoppedByButton { get; private set; }

    /// <summary>All tasks of the step are done.</summary>
    public bool StepDone;

    /// <summary>The run going on now, or the last one.</summary>
    public readonly TaskRun Run = new();

    /// <summary>The run came to the end of the task, on the Test page or in EXEC, and no new one started.</summary>
    public bool FinishedTest { get; private set; }
    public bool FinishedRun { get; private set; }

    /// <summary>The task on the timeline was tested, or run in EXEC, from the first block to the last as it is now.</summary>
    public bool Tested => _tested != null && _tested == Signature;
    public bool Ran => _ran != null && _ran == Signature;

    /// <summary>The highest speed during that test, 0 to 1.</summary>
    public float TestedSpeed { get; private set; }

    private int? _tested, _ran; // the task's signature at that time
    private int Signature => TaskCheck.Signature(Tablet.Store.Steps);

    /// <summary>Tests and runs from before do not count for the step that opens now.</summary>
    public void ForgetRuns()
    {
        _tested = _ran = null;
        FinishedTest = FinishedRun = false;
    }

    /// <summary>A task started since the last frame.</summary>
    public bool TaskStarted { get; private set; }

    private int _finished = -1; // unknown until the first frame
    private bool _taskRan, _testHeld; // in the last frame
    private PendantJogger.Command? _command;

    /// <summary>
    /// Reads the robot and what the tablet commands into the tally. After a jog button is released the arm still runs
    /// out for a moment (mode "jogging"): that belongs to the button too, and is most of the movement of a short tap.
    /// </summary>
    public void Measure()
    {
        var runs = Tablet.Runner != null ? Tablet.Runner.Finished : 0;
        var finished = _finished >= 0 && runs != _finished;
        _finished = runs;
        var stopped = _taskRan && !Tablet.TaskRunning && !finished && Safety?.EStopPressed != true;
        var enabled = Enable == PendantSafety.EnableState.Enabled;
        StoppedByDevice = stopped && !enabled;
        StoppedByButton = stopped && enabled && _testHeld && !Tablet.TestButtonHeld;
        TaskStarted = !_taskRan && Tablet.TaskRunning;
        if (TaskStarted)
        {
            Run.Start(Tablet.Runner.Current, Signature);
            FinishedTest = FinishedRun = false;
        }

        if (Tablet.TaskRunning) Run.Follow(Tablet.Runner.Current, Jogger.speed);
        if (finished)
        {
            FinishedTest = Tablet.InTest;
            FinishedRun = Tablet.InExecution;
            if (Run.Whole && FinishedTest) (_tested, TestedSpeed) = (Signature, Run.TopSpeed);
            if (Run.Whole && FinishedRun) _ran = Signature;
        }

        _taskRan = Tablet.TaskRunning;
        _testHeld = Tablet.TestButtonHeld;

        var commanded = Jogger.Commanded;
        if (commanded != null) _command = commanded;
        else if (State?.Mode != "jogging") _command = null;
        var command = _command;
        if (command == null || State == null)
        {
            Tally.Pause();
            return;
        }

        if (command.Value.Mode == RobotJogModeEnum.Joint) Tally.JointJog(command.Value.Axis, State.Q, Jogger.speed);
        else Tally.AxisJog(command.Value.Frame == PendantJogger.Frame.Tool, command.Value.Axis, State.TcpPosition);
    }
}
