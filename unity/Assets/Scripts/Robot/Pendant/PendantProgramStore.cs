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
    /// <summary>The pose to go to (MoveJoints, MoveLinear); null until one is taught.</summary>
    public string pose;
    /// <summary>Seconds to wait (Wait).</summary>
    public double seconds = 1;

    [JsonIgnore] public bool IsMotion => kind is PendantStepKind.MoveJoints or PendantStepKind.MoveLinear;

    /// <summary>A motion without a pose cannot run yet.</summary>
    [JsonIgnore] public bool NeedsPose => IsMotion && string.IsNullOrEmpty(pose);

    public string Describe() => kind switch
    {
        PendantStepKind.MoveJoints => $"Joint motion to {pose ?? "(no pose yet)"}",
        PendantStepKind.MoveLinear => $"Cart motion to {pose ?? "(no pose yet)"}",
        PendantStepKind.GripperOpen => "Gripper: open",
        PendantStepKind.GripperClose => "Gripper: close",
        PendantStepKind.GripperGrasp => "Gripper: grasp",
        PendantStepKind.Wait => $"Wait {seconds:0.#} s",
        _ => kind.ToString()
    };
}

/// <summary>A named task: the blocks on the timeline, run from left to right.</summary>
[Serializable]
public class PendantTask
{
    public string name;
    public List<PendantStep> steps = new();
}

[Serializable]
public class PendantProgram
{
    public int version = 2;
    public string robotModel;
    public List<PendantPose> poses = new();
    public List<PendantTask> tasks = new();
    public int currentTask;

    /// <summary>Version 1 had one step list; only read, to turn it into the first task.</summary>
    public List<PendantStep> steps;
    public bool ShouldSerializesteps() => false;
}

/// <summary>
/// Saved poses and tasks, kept locally as JSON per user and robot model
/// (Application.persistentDataPath/pendant/&lt;user&gt;-&lt;model&gt;.tasks.json). The first time, the poses and steps of
/// the version 1 file (&lt;user&gt;-&lt;model&gt;.json) are taken over; that file itself is never changed, so an older
/// HANDZONe on the same computer keeps working. Server-side storage is an open question (meeting Q20).
/// </summary>
public class PendantProgramStore
{
    public PendantProgram Program { get; private set; } = new();
    public string FilePath { get; }
    private readonly string _version1Path;

    /// <summary>The task on the timeline.</summary>
    public PendantTask Task => Program.tasks[Program.currentTask];
    public List<PendantStep> Steps => Task.steps;
    public event Action OnChanged;

    public PendantProgramStore(string user, string robotModel)
    {
        var safe = new string($"{user}-{robotModel}".Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        FilePath = Path.Combine(Application.persistentDataPath, "pendant", safe + ".tasks.json");
        _version1Path = Path.Combine(Application.persistentDataPath, "pendant", safe + ".json");
        Program.robotModel = robotModel;
        Repair();
    }

    public void Load()
    {
        var model = Program.robotModel;
        var path = File.Exists(FilePath) ? FilePath : _version1Path;
        try
        {
            if (File.Exists(path))
                Program = JsonConvert.DeserializeObject<PendantProgram>(File.ReadAllText(path)) ?? new PendantProgram();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"PendantProgramStore: could not read {path}: {e.Message}");
            Program = new PendantProgram();
            KeepUnreadable(path);
        }

        Program.version = 2;
        Program.robotModel = model;
        Repair();
        OnChanged?.Invoke();
    }

    /// <summary>Always at least one task, and a valid current one; version 1 steps become the first task.</summary>
    private void Repair()
    {
        Program.poses ??= new List<PendantPose>();
        Program.tasks ??= new List<PendantTask>();
        Program.poses.RemoveAll(p => p?.q == null || string.IsNullOrEmpty(p.name));
        Program.tasks.RemoveAll(t => t == null);
        if (Program.tasks.Count == 0)
            Program.tasks.Add(new PendantTask { name = "Task 1", steps = Program.steps ?? new List<PendantStep>() });
        Program.steps = null;
        foreach (var task in Program.tasks)
        {
            task.steps ??= new List<PendantStep>();
            task.steps.RemoveAll(s => s == null);
        }

        Program.currentTask = Math.Clamp(Program.currentTask, 0, Program.tasks.Count - 1);
    }

    /// <summary>The next save would overwrite a file that could not be read: keep a copy.</summary>
    private static void KeepUnreadable(string path)
    {
        try
        {
            File.Copy(path, path + ".unreadable", true);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"PendantProgramStore: could not copy {path}: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- tasks

    public void OpenTask(int index)
    {
        if (index < 0 || index >= Program.tasks.Count) return;
        Program.currentTask = index;
        Save();
    }

    /// <summary>Adds an empty task, or a copy of the current one, and opens it.</summary>
    public PendantTask AddTask(bool clone = false)
    {
        var task = new PendantTask { name = UniqueTaskName(clone ? $"{Task.name} copy" : "Task") };
        if (clone)
            task.steps = Steps.Select(s => new PendantStep { kind = s.kind, pose = s.pose, seconds = s.seconds }).ToList();
        Program.tasks.Add(task);
        Program.currentTask = Program.tasks.Count - 1;
        Save();
        return task;
    }

    /// <summary>
    /// Opens the task with this name, made when there is none, and fills it with joint motions to these poses. A task
    /// and poses with these names are replaced; everything else the student saved stays.
    /// </summary>
    public void OpenPractice(string name, IEnumerable<(string pose, List<double> q)> motions)
    {
        var steps = new List<PendantStep>();
        foreach (var (poseName, q) in motions)
        {
            Program.poses.RemoveAll(p => p.name == poseName);
            Program.poses.Add(new PendantPose { name = poseName, q = q });
            steps.Add(new PendantStep { kind = PendantStepKind.MoveJoints, pose = poseName });
        }

        var index = Program.tasks.FindIndex(t => t.name == name);
        if (index < 0)
        {
            Program.tasks.Add(new PendantTask { name = name });
            index = Program.tasks.Count - 1;
        }

        Program.tasks[index].steps = steps;
        Program.currentTask = index;
        Save();
    }

    /// <summary>Renames the current task; false when the name is empty or taken.</summary>
    public bool RenameTask(string name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || Program.tasks.Any(t => t != Task && t.name == name)) return false;
        Task.name = name;
        Save();
        return true;
    }

    /// <summary>Deletes the current task; its poses stay. There is always a task left.</summary>
    public void DeleteTask()
    {
        Program.tasks.RemoveAt(Program.currentTask);
        Repair();
        Save();
    }

    private string UniqueTaskName(string stem)
    {
        for (var i = 1; ; i++)
        {
            var name = $"{stem} {i}";
            if (Program.tasks.All(t => t.name != name)) return name;
        }
    }

    // ---------------------------------------------------------------- poses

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

    /// <summary>Every step of every task that uses a pose.</summary>
    public int UsesOf(PendantPose pose) => Program.tasks.Sum(t => t.steps.Count(s => s.pose == pose.name));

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
        foreach (var step in Program.tasks.SelectMany(t => t.steps).Where(s => s.pose == pose.name)) step.pose = name;
        pose.name = name;
        Save();
        return true;
    }

    /// <summary>Deletes a pose; blocks that used it stay and need a new pose before they can run.</summary>
    public void Delete(PendantPose pose)
    {
        foreach (var step in Program.tasks.SelectMany(t => t.steps).Where(s => s.pose == pose.name)) step.pose = null;
        Program.poses.Remove(pose);
        Save();
    }
}
