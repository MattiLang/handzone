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

/// <summary>One thing the student does in a step. It ticks itself off when <see cref="Met"/> has been true once.</summary>
public sealed class LessonTask
{
    public readonly string Text;
    public readonly Func<LessonContext, bool> Met;

    /// <summary>How far the student is, e.g. "2 / 3"; null when there is nothing to count.</summary>
    public readonly Func<LessonContext, string> Progress;

    public LessonTask(string text, Func<LessonContext, bool> met, Func<LessonContext, string> progress = null)
    {
        Text = text;
        Met = met;
        Progress = progress;
    }
}

/// <summary>
/// One card of a lesson: a short text, what to do, and what is shown on the robot meanwhile. A step without tasks is
/// for reading and looking: Next finishes it.
/// </summary>
public sealed class LessonStep
{
    /// <summary>Stable within the lesson: the saved progress refers to it, so steps can be added and moved.</summary>
    public string Id;
    public string Title;

    /// <summary>What the step is about, for the contents page.</summary>
    public string Summary;

    public string Text;
    public List<LessonTask> Tasks = new();

    /// <summary>The student moves the robot: the card says so when the robot is locked or stopped.</summary>
    public bool NeedsMotion;

    /// <summary>The step uses the small practice task, which is put on the tablet's timeline.</summary>
    public bool PracticeTask;

    /// <summary>Extra buttons on the card, e.g. the answers to a question.</summary>
    public List<(string label, Action<LessonContext> press)> Buttons = new();

    /// <summary>Called when the step opens. Whatever it shows on the robot is removed when the step closes.</summary>
    public Action<LessonContext> Enter;

    /// <summary>Called every frame while the step is open.</summary>
    public Action<LessonContext> Tick;
}

/// <summary>A hands-on lesson: steps the student does on a virtual robot. Add one by listing it in <see cref="All"/>.</summary>
public sealed class Lesson
{
    /// <summary>Stable: the lab asset and the saved progress refer to it.</summary>
    public readonly string Id;
    public readonly string Title;
    public readonly IReadOnlyList<LessonStep> Steps;

    public Lesson(string id, string title, IReadOnlyList<LessonStep> steps)
    {
        Id = id;
        Title = title;
        Steps = steps;
    }

    private static readonly Dictionary<string, Func<Lesson>> All = new()
    {
        [FR3KnowYourRobot.Id] = FR3KnowYourRobot.Create
    };

    /// <summary>A fresh copy of the lesson, or null when there is none with this id.</summary>
    public static Lesson Find(string id) =>
        !string.IsNullOrEmpty(id) && All.TryGetValue(id, out var create) ? create() : null;
}
