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
