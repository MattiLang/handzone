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
using System.Threading.Tasks;
using Schema.Socket.Robot;
using UnityEngine;

#endregion

/// <summary>
/// Runs a pendant program one step at a time: it sends a step, waits for that command's final robot:result, and only
/// then sends the next. Stop ends the run and sends robot:stop. Single-step mode runs one step per press.
/// </summary>
public class PendantSequenceRunner : MonoBehaviour
{
    public enum RunState
    {
        Idle,
        Running,
        Stepping
    }

    [Tooltip("Longest time to wait for one step's final result [s].")]
    public float stepTimeout = 60f;

    private const double GraspForce = 30; // the lowest in the range of the Franka Hand (R50010/1.2/EN, p. 11) [N]

    public RunState State { get; private set; } = RunState.Idle;
    /// <summary>Index of the step running now or next.</summary>
    public int Current { get; private set; }
    public string Message { get; private set; } = "";
    /// <summary>Index of the step the last run failed on, or -1.</summary>
    public int Failed { get; private set; } = -1;
    /// <summary>How many times a task ran to its end (not block by block) since the tablet started.</summary>
    public int Finished { get; private set; }
    public event Action OnChanged;

    private SessionClient _session;
    private PendantProgramStore _store;
    private Func<float> _speed;
    private int _runToken;

    // final results by command id, also those that arrive before the acknowledgement
    private readonly Dictionary<string, RobotResultOut> _finals = new();
    private readonly Queue<string> _finalOrder = new();

    public void Init(SessionClient session, PendantProgramStore store, Func<float> speed)
    {
        _session = session;
        _store = store;
        _speed = speed;
        _session.OnRobotResult -= HandleResult;
        _session.OnRobotResult += HandleResult;
    }

    private void OnDestroy()
    {
        if (_session != null) _session.OnRobotResult -= HandleResult;
    }

    private void OnDisable()
    {
        if (State != RunState.Idle) Stop("The pendant was closed.");
    }

    private void HandleResult(RobotResultOut result)
    {
        if (string.IsNullOrEmpty(result.Id) || result.Status == RobotResultStatusEnum.Accepted) return;
        _finals[result.Id] = result;
        _finalOrder.Enqueue(result.Id);
        while (_finalOrder.Count > 64) _finals.Remove(_finalOrder.Dequeue());
    }

    /// <summary>Runs from the current step to the end.</summary>
    public void Run()
    {
        if (State != RunState.Idle) return;
        if (Current >= _store.Steps.Count) Current = 0;
        _ = Execute(++_runToken, all: true);
    }

    /// <summary>Runs only the current step, then waits.</summary>
    public void StepOnce()
    {
        if (State != RunState.Idle) return;
        if (Current >= _store.Steps.Count) Current = 0;
        _ = Execute(++_runToken, all: false);
    }

    /// <summary>Starts at the first step next time, e.g. after the task was changed.</summary>
    public void Rewind() => StartAt(0);

    /// <summary>The next run starts at this step.</summary>
    public void StartAt(int step)
    {
        if (State != RunState.Idle) return;
        Current = Mathf.Max(0, step);
        Failed = -1;
        Set($"Ready to start at block {Current + 1}.");
    }

    /// <summary>Ends the run; sends robot:stop unless the caller sends it itself.</summary>
    public void Stop(string why = "Stopped.", bool sendStop = true)
    {
        var wasRunning = State != RunState.Idle;
        _runToken++;
        State = RunState.Idle;
        PendantLog.Log($"sequence stop ({(wasRunning ? "was running" : "not running")}): {why}");
        if (sendStop) _session?.StopRobot($"sequence Stop: {why}");
        Set(wasRunning ? why : "Stopped.");
    }

    private async Task Execute(int token, bool all)
    {
        var steps = _store.Steps;
        Failed = -1;
        if (steps.Count == 0)
        {
            Set("The task is empty: add an app first.");
            return;
        }

        State = all ? RunState.Running : RunState.Stepping;
        while (token == _runToken && Current < steps.Count)
        {
            var step = steps[Current];
            Set($"Block {Current + 1}: {step.Describe()}...");
            var error = await RunStep(step, token);
            if (token != _runToken) return; // stopped meanwhile
            if (error != null)
            {
                State = RunState.Idle;
                Failed = Current;
                Set($"Block {Current + 1} failed: {error}");
                return;
            }

            Current++;
            if (!all) break;
        }

        State = RunState.Idle;
        if (all && Current >= steps.Count) Finished++;
        Set(Current >= steps.Count ? "Task finished." : $"Next: block {Current + 1}.");
        if (Current >= steps.Count) Current = 0;
    }

    /// <summary>Runs one step to its end; null when it succeeded, otherwise why not.</summary>
    private async Task<string> RunStep(PendantStep step, int token)
    {
        var blocker = GhostParts.ExecuteBlocker(_session);
        if (blocker != null) return blocker;

        // Every step starts only with the enabling device in its middle position (and no e-stop pressed).
        var safety = GetComponent<PendantSafety>();
        blocker = safety != null ? safety.MotionBlocker() : null;
        if (blocker != null) return blocker;

        if (step.kind == PendantStepKind.Wait)
        {
            var until = Time.unscaledTime + (float)Math.Max(0, step.seconds);
            while (Time.unscaledTime < until)
            {
                await Task.Yield();
                if (token != _runToken) return null;
            }

            return null;
        }

        PendantLog.Log($"sequence step {Current + 1} sent: {step.kind} {step.pose}, speed {_speed():0.00}; " +
                       PendantLog.Pose(_session));
        SessionClient.RobotAck ack;
        switch (step.kind)
        {
            case PendantStepKind.MoveJoints:
            case PendantStepKind.MoveLinear:
                if (step.NeedsPose) return "it has no pose yet. Click the block and teach one.";
                var pose = _store.Find(step.pose);
                if (pose == null) return $"there is no pose called {step.pose}.";
                var target = TargetFor(pose, step.kind == PendantStepKind.MoveLinear, out var why);
                if (target == null) return why;
                ack = await _session.MoveRobot(target, _speed());
                break;
            case PendantStepKind.GripperOpen:
                ack = await _session.GripperRobot(new RobotGripperIn { Action = RobotGripperActionEnum.Open });
                break;
            case PendantStepKind.GripperClose:
                ack = await _session.GripperRobot(new RobotGripperIn { Action = RobotGripperActionEnum.Move, Width = 0 });
                break;
            case PendantStepKind.GripperGrasp:
                ack = await _session.GripperRobot(new RobotGripperIn { Action = RobotGripperActionEnum.Grasp, Force = GraspForce });
                break;
            default:
                return $"unknown step {step.kind}.";
        }

        if (!ack.Ok)
        {
            PendantLog.Log($"sequence step {Current + 1} not accepted: {ack.Error}");
            return ack.Error;
        }

        if (ack.Result == null) return "no result from the robot.";
        if (ack.Result.Status != RobotResultStatusEnum.Accepted)
        {
            PendantLog.Log($"sequence step {Current + 1} result {PendantLog.Result(ack.Result)}; {PendantLog.Pose(_session)}");
            return Final(ack.Result);
        }

        var id = ack.Result.Id;
        var deadline = Time.unscaledTime + stepTimeout;
        while (true)
        {
            if (token != _runToken)
            {
                PendantLog.Log($"sequence step {Current + 1} ({id}) abandoned: the run was stopped");
                return null;
            }

            if (_finals.TryGetValue(id, out var result))
            {
                PendantLog.Log($"sequence step {Current + 1} result {PendantLog.Result(result)}; {PendantLog.Pose(_session)}");
                return Final(result);
            }

            if (Time.unscaledTime > deadline)
            {
                PendantLog.Log($"sequence step {Current + 1} ({id}): no final result within {stepTimeout:F0} s");
                return $"no final result within {stepTimeout:F0} s.";
            }

            await Task.Yield();
        }
    }

    private static string Final(RobotResultOut result) =>
        result.Status == RobotResultStatusEnum.Succeeded ? null : PendantJogger.Describe(result);

    /// <summary>The target for going to a saved pose: by its joints, or along a straight line to its TCP pose.</summary>
    public static RobotTargetIn TargetFor(PendantPose pose, bool linear, out string why)
    {
        why = null;
        if (!linear) return new RobotTargetIn { Kind = RobotTargetKindEnum.Joints, Q = new List<double>(pose.q) };
        if (pose.tcpPosition == null || pose.tcpOrientation == null)
        {
            why = $"{pose.name} has no TCP pose saved, so it can only be reached by joints.";
            return null;
        }

        return new RobotTargetIn
        {
            Kind = RobotTargetKindEnum.Linear,
            Position = new List<double>(pose.tcpPosition),
            Orientation = new List<double>(pose.tcpOrientation)
        };
    }

    private void Set(string message)
    {
        Message = message;
        OnChanged?.Invoke();
    }
}
