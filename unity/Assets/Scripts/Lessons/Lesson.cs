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

    /// <summary>
    /// What has to stay true until the whole step is done, else the tick goes away again. Null for something that
    /// only has to happen once, such as letting go of a button.
    /// </summary>
    public readonly Func<LessonContext, bool> Keep;

    /// <summary>A task that is only right as long as it stays so, such as a speed setting.</summary>
    public static LessonTask State(string text, Func<LessonContext, bool> met, Func<LessonContext, string> progress = null) =>
        new(text, met, progress, met);

    public LessonTask(string text, Func<LessonContext, bool> met, Func<LessonContext, string> progress = null,
        Func<LessonContext, bool> keep = null)
    {
        Keep = keep;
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

    /// <summary>
    /// Makes sure that the tablet has what the step needs, e.g. a task on the timeline, also for a student who starts
    /// halfway. Called every frame until it returns true.
    /// </summary>
    public Func<LessonContext, bool> Prepare;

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

    /// <summary>What the closing page says first.</summary>
    public readonly string Closing;

    public Lesson(string id, string title, string closing, IReadOnlyList<LessonStep> steps)
    {
        Id = id;
        Title = title;
        Closing = closing;
        Steps = steps;
    }

    private static readonly Dictionary<string, Func<Lesson>> All = new()
    {
        [FR3KnowYourRobot.Id] = FR3KnowYourRobot.Create,
        [FR3FirstTask.Id] = FR3FirstTask.Create,
        [FR3TheTool.Id] = FR3TheTool.Create,
        [FR3AndItsTable.Id] = FR3AndItsTable.Create,
        [FR3PickAndPlace.Id] = FR3PickAndPlace.Create
    };

    /// <summary>A fresh copy of the lesson, or null when there is none with this id.</summary>
    public static Lesson Find(string id) =>
        !string.IsNullOrEmpty(id) && All.TryGetValue(id, out var create) ? create() : null;
}
