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
using System.Linq;

#endregion

/// <summary>What a lesson looks for in a student's task. Without Unity, so it can be tested on its own.</summary>
public sealed class TaskCheck
{
    public const int ChallengePoses = 3;
    private const double SamePlace = 0.03; // poses closer together than this count as one [m]

    private readonly IReadOnlyList<PendantStep> _blocks;
    private readonly Func<string, PendantPose> _find;

    public TaskCheck(IReadOnlyList<PendantStep> blocks, Func<string, PendantPose> find)
    {
        _blocks = blocks;
        _find = find;
    }

    public bool Empty => _blocks.Count == 0;

    private List<PendantStep> Of(PendantStepKind kind) => _blocks.Where(b => b.kind == kind).ToList();

    public int JointMotions => Of(PendantStepKind.MoveJoints).Count;
    public bool HasLine => Of(PendantStepKind.MoveLinear).Count > 0;

    private PendantPose PoseOf(PendantStep block) => block == null || block.NeedsPose ? null : _find(block.pose);

    /// <summary>Where the first and the second Joint motion block go; null while there is no block or no pose.</summary>
    public PendantPose First => PoseOf(Of(PendantStepKind.MoveJoints).FirstOrDefault());
    public PendantPose Second => PoseOf(Of(PendantStepKind.MoveJoints).Skip(1).FirstOrDefault());

    /// <summary>A straight line back to the first pose, after both joint motions.</summary>
    public bool LineBack
    {
        get
        {
            if (First == null || Second == null) return false;
            var joints = 0;
            foreach (var block in _blocks)
                if (block.kind == PendantStepKind.MoveJoints) joints++;
                else if (block.kind == PendantStepKind.MoveLinear && joints >= 2 && block.pose == First.name) return true;
            return false;
        }
    }

    /// <summary>Every movement knows where to go, and there is at least one.</summary>
    public bool Taught => _blocks.Any(b => b.IsMotion) && _blocks.Where(b => b.IsMotion).All(b => PoseOf(b) != null);

    /// <summary>The first movement that does not know where to go, from 1; 0 when there is none. Such a task cannot start.</summary>
    public int WithoutPose
    {
        get
        {
            for (var i = 0; i < _blocks.Count; i++)
                if (_blocks[i].IsMotion && PoseOf(_blocks[i]) == null)
                    return i + 1;
            return 0;
        }
    }

    /// <summary>The task of the lesson can be tested: to A, to B, and a straight line back.</summary>
    public bool Complete => Taught && LineBack;

    /// <summary>Only blocks that open or close the gripper, or none at all: the arm does not move.</summary>
    public bool OnlyOpensAndCloses =>
        _blocks.All(b => b.kind is PendantStepKind.GripperOpen or PendantStepKind.GripperClose);

    /// <summary>The gripper closes, and opens again later.</summary>
    public bool ClosesThenOpens =>
        _blocks.SkipWhile(b => b.kind != PendantStepKind.GripperClose).Any(b => b.kind == PendantStepKind.GripperOpen);

    public bool OnlyGrasp => OnlyBlock(PendantStepKind.GripperGrasp);

    /// <summary>The task is this one block.</summary>
    public bool OnlyBlock(PendantStepKind kind) => _blocks.Count == 1 && _blocks[0].kind == kind;

    /// <summary>A Wait block with a movement before and after it.</summary>
    public bool WaitBetween
    {
        get
        {
            for (var i = 0; i < _blocks.Count; i++)
                if (_blocks[i].kind == PendantStepKind.Wait && _blocks.Take(i).Any(b => b.IsMotion) &&
                    _blocks.Skip(i + 1).Any(b => b.IsMotion))
                    return true;
            return false;
        }
    }

    // ---------------------------------------------------------------- pick and place

    private const double PickedFrom = 0.02, AboveIt = 0.03, LowEnough = 0.035, SameHeight = 0.004, MinAbove = 0.06, MaxAbove = 0.25; // [m]

    public bool Has(PendantStepKind kind) => _blocks.Any(b => b.kind == kind);

    private List<PendantPose> PosesUntil(int block) =>
        _blocks.Take(Math.Max(0, block)).Where(b => b.IsMotion).Select(PoseOf).ToList();

    private int GraspAt => IndexOf(PendantStepKind.GripperGrasp, 0);
    private int LetGoAt => GraspAt < 0 ? -1 : IndexOf(PendantStepKind.GripperOpen, GraspAt);

    private int IndexOf(PendantStepKind kind, int from)
    {
        for (var i = from; i < _blocks.Count; i++)
            if (_blocks[i].kind == kind)
                return i;
        return -1;
    }

    /// <summary>Where the gripper grasps, and lets go after that; null while there is no such block or no pose.</summary>
    public PendantPose GraspPose => PosesUntil(GraspAt).LastOrDefault();
    public PendantPose LetGoPose => PosesUntil(LetGoAt).LastOrDefault();

    /// <summary>The gripper grasps at this place, close to the table.</summary>
    public bool GraspsAt(double x, double y) => Low(GraspPose, x, y, PickedFrom);

    /// <summary>It grasps there, and goes to a pose above it first.</summary>
    public bool ComesFromAbove(double x, double y)
    {
        var poses = PosesUntil(GraspAt);
        if (poses.Count < 2 || !GraspsAt(x, y)) return false;
        var before = poses[poses.Count - 2]?.tcpPosition;
        return before != null && Aside(before, x, y) <= AboveIt && before[2] >= MinAbove && before[2] <= MaxAbove;
    }

    /// <summary>After Grasp, the gripper lets go at this place, as low as where it grasped.</summary>
    public bool LetsGoAt(double x, double y, double tolerance) => Low(LetGoPose, x, y, tolerance) &&
        GraspPose?.tcpPosition is { } grasp && LetGoPose.tcpPosition[2] <= grasp[2] + SameHeight;

    /// <summary>After it let go, the gripper first goes up, or stays where it is.</summary>
    public bool LeavesUpwards
    {
        get
        {
            var from = LetGoPose?.tcpPosition;
            if (from == null) return false;
            var next = _blocks.Skip(LetGoAt).FirstOrDefault(b => b.IsMotion);
            if (next == null) return true;
            var to = PoseOf(next)?.tcpPosition;
            return to != null && Aside(to, from[0], from[1]) <= PickedFrom && to[2] >= from[2] + 0.04;
        }
    }

    private static bool Low(PendantPose pose, double x, double y, double tolerance) =>
        pose?.tcpPosition != null && Aside(pose.tcpPosition, x, y) <= tolerance && pose.tcpPosition[2] <= LowEnough;

    private static double Aside(IReadOnlyList<double> p, double x, double y) =>
        Math.Sqrt((p[0] - x) * (p[0] - x) + (p[1] - y) * (p[1] - y));

    /// <summary>How to jog from here to about 10 cm above a place, e.g. "X +3, Y -1 cm"; null when it is right.</summary>
    public static string WayAbove(IReadOnlyList<double> tcp, double x, double y) =>
        tcp[2] < MinAbove ? Way('Z', 0.12 - tcp[2]) + " cm" // first up: sideways, the fingers would hit the block
        : WayAside(tcp, x, y) ?? (tcp[2] > 0.2 ? Way('Z', 0.12 - tcp[2]) + " cm" : null);

    /// <summary>How to jog from here down to a place on the table; null when it is right.</summary>
    public static string WayDown(IReadOnlyList<double> tcp, double x, double y) =>
        WayAside(tcp, x, y) ?? (tcp[2] <= 0.02 + SameHeight ? null
            : tcp[2] < 0.03 ? $"Z -{(tcp[2] - 0.02) * 1000:0} mm" : Way('Z', 0.02 - tcp[2]) + " cm");

    private static string WayAside(IReadOnlyList<double> tcp, double x, double y)
    {
        if (Aside(tcp, x, y) <= PickedFrom) return null;
        var ways = new List<string>();
        if (Math.Abs(x - tcp[0]) >= 0.005) ways.Add(Way('X', x - tcp[0]));
        if (Math.Abs(y - tcp[1]) >= 0.005) ways.Add(Way('Y', y - tcp[1]));
        return string.Join(", ", ways) + " cm";
    }

    private static string Way(char axis, double metres) =>
        $"{axis} {(metres < 0 ? "-" : "+")}{Math.Max(1, Math.Round(Math.Abs(metres) * 100)):0}";

    /// <summary>How far the gripper is from pointing straight down [rad].</summary>
    /// <param name="o">The TCP's orientation: a quaternion x, y, z, w.</param>
    public static double Tilt(IReadOnlyList<double> o) =>
        Math.Acos(Math.Clamp(2 * (o[0] * o[0] + o[1] * o[1]) - 1, -1, 1));

    // ---------------------------------------------------------------- the challenge of lesson 2

    /// <summary>How many different places the movements go to.</summary>
    public int Places
    {
        get
        {
            var places = new List<PendantPose>();
            foreach (var pose in _blocks.Where(b => b.IsMotion).Select(PoseOf))
                if (pose?.tcpPosition != null && places.All(p => Distance(p.tcpPosition, pose.tcpPosition) >= SamePlace))
                    places.Add(pose);
            return places.Count;
        }
    }

    /// <summary>What the challenge task still needs, in a few words; null when it is complete.</summary>
    public string ChallengeMissing =>
        _blocks.Any(b => b.IsMotion && PoseOf(b) == null) ? "a pose is missing"
        : Places < ChallengePoses ? $"{Places} of {ChallengePoses} poses"
        : !HasLine ? "add a Cart motion"
        : Of(PendantStepKind.Wait).Count == 0 ? "add a Wait"
        : null;

    /// <summary>Two tasks with the same signature have the same blocks, in the same order and with the same settings.</summary>
    public static int Signature(IReadOnlyList<PendantStep> blocks)
    {
        var hash = new HashCode();
        foreach (var block in blocks)
        {
            hash.Add(block.kind);
            hash.Add(block.pose);
            hash.Add(block.kind == PendantStepKind.Wait ? block.seconds : 0);
        }

        return hash.ToHashCode();
    }

    /// <summary>Between two TCP positions [m]; infinite when one is unknown.</summary>
    public static double Distance(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        if (a == null || b == null || a.Count < 3 || b.Count < 3) return double.PositiveInfinity;
        return Math.Sqrt(Enumerable.Range(0, 3).Sum(i => (a[i] - b[i]) * (a[i] - b[i])));
    }

    // Turning joint 1 turns the whole arm around the z axis of the base frame.

    public static List<double> TurnPosition(IReadOnlyList<double> p, double angle)
    {
        double sin = Math.Sin(angle), cos = Math.Cos(angle);
        return new List<double> { cos * p[0] - sin * p[1], sin * p[0] + cos * p[1], p[2] };
    }

    /// <param name="o">A quaternion x, y, z, w.</param>
    public static List<double> TurnOrientation(IReadOnlyList<double> o, double angle)
    {
        double sin = Math.Sin(angle / 2), cos = Math.Cos(angle / 2);
        return new List<double>
        {
            cos * o[0] - sin * o[1], cos * o[1] + sin * o[0], cos * o[2] + sin * o[3], cos * o[3] - sin * o[2]
        };
    }
}
