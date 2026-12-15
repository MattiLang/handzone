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
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

#endregion

/// <summary>A saved robot pose: joint positions, and the TCP pose they give (robot base frame).</summary>
[Serializable]
public class PendantPose
{
    public string name;
    public List<double> q;
    public List<double> tcpPosition;
    public List<double> tcpOrientation;
}

public enum PendantStepKind
{
    MoveJoints,
    MoveLinear,
    GripperOpen,
    GripperClose,
    GripperGrasp,
    Wait
}

/// <summary>One step of a pendant program.</summary>
[Serializable]
public class PendantStep
{
    public PendantStepKind kind;
    /// <summary>The pose to go to (MoveJoints, MoveLinear).</summary>
    public string pose;
    /// <summary>Seconds to wait (Wait).</summary>
    public double seconds = 1;

    public string Describe() => kind switch
    {
        PendantStepKind.MoveJoints => $"Go to {pose} (joints)",
        PendantStepKind.MoveLinear => $"Go to {pose} (straight line)",
        PendantStepKind.GripperOpen => "Gripper: open",
        PendantStepKind.GripperClose => "Gripper: close",
        PendantStepKind.GripperGrasp => "Gripper: grasp",
        PendantStepKind.Wait => $"Wait {seconds:0.#} s",
        _ => kind.ToString()
    };
}

[Serializable]
public class PendantProgram
{
    public int version = 1;
    public string robotModel;
    public List<PendantPose> poses = new();
    public List<PendantStep> steps = new();
}

/// <summary>
/// Saved poses and the step list, kept locally as JSON per user and robot model
/// (Application.persistentDataPath/pendant/&lt;user&gt;-&lt;model&gt;.json). Server-side storage is an open question
/// (meeting Q20).
/// </summary>
public class PendantProgramStore
{
    public PendantProgram Program { get; private set; } = new();
    public string FilePath { get; }
    public event Action OnChanged;

    public PendantProgramStore(string user, string robotModel)
    {
        var safe = new string($"{user}-{robotModel}".Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        FilePath = Path.Combine(Application.persistentDataPath, "pendant", safe + ".json");
        Program.robotModel = robotModel;
    }

    public void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Program = JsonConvert.DeserializeObject<PendantProgram>(File.ReadAllText(FilePath)) ?? new PendantProgram();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"PendantProgramStore: could not read {FilePath}: {e.Message}");
            Program = new PendantProgram();
        }

        Program.poses ??= new List<PendantPose>();
        Program.steps ??= new List<PendantStep>();
        OnChanged?.Invoke();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(Program, Formatting.Indented));
            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(tmp, FilePath);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"PendantProgramStore: could not write {FilePath}: {e.Message}");
        }

        OnChanged?.Invoke();
    }

    public PendantPose Find(string name) => Program.poses.FirstOrDefault(p => p.name == name);

    public string UniqueName(string stem)
    {
        for (var i = 1; ; i++)
        {
            var name = $"{stem} {i}";
            if (Find(name) == null) return name;
        }
    }

    public PendantPose AddPose(List<double> q, List<double> tcpPosition, List<double> tcpOrientation)
    {
        var pose = new PendantPose
        {
            name = UniqueName("Pose"),
            q = new List<double>(q),
            tcpPosition = tcpPosition == null ? null : new List<double>(tcpPosition),
            tcpOrientation = tcpOrientation == null ? null : new List<double>(tcpOrientation)
        };
        Program.poses.Add(pose);
        Save();
        return pose;
    }

    /// <summary>Renames a pose and the steps that use it; false when the name is empty or taken.</summary>
    public bool Rename(PendantPose pose, string name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || (Find(name) != null && Find(name) != pose)) return false;
        foreach (var step in Program.steps.Where(s => s.pose == pose.name)) step.pose = name;
        pose.name = name;
        Save();
        return true;
    }

    /// <summary>Deletes a pose; steps that used it are removed too.</summary>
    public void Delete(PendantPose pose)
    {
        Program.steps.RemoveAll(s => s.pose == pose.name &&
                                     s.kind is PendantStepKind.MoveJoints or PendantStepKind.MoveLinear);
        Program.poses.Remove(pose);
        Save();
    }
}
