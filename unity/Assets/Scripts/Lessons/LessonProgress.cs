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

using UnityEngine;

#endregion

/// <summary>How far the student is in each lesson, kept on this computer.</summary>
public static class LessonProgress
{
    private const string Finished = "finished"; // the closing page was open last

    /// <summary>The step that was open last; the number of steps when the closing page was.</summary>
    public static int LastStep(Lesson lesson)
    {
        var id = PlayerPrefs.GetString(LastKey(lesson), "");
        if (id == Finished) return lesson.Steps.Count;
        for (var i = 0; i < lesson.Steps.Count; i++)
            if (lesson.Steps[i].Id == id)
                return i;
        return 0;
    }

    public static void SaveLastStep(Lesson lesson, int step)
    {
        PlayerPrefs.SetString(LastKey(lesson), step < lesson.Steps.Count ? lesson.Steps[step].Id : Finished);
        PlayerPrefs.Save();
    }

    /// <summary>True when the student has finished the step once; skipping it does not count.</summary>
    public static bool IsDone(Lesson lesson, int step) => PlayerPrefs.GetInt(DoneKey(lesson, step), 0) == 1;

    public static void MarkDone(Lesson lesson, int step)
    {
        if (IsDone(lesson, step)) return;
        PlayerPrefs.SetInt(DoneKey(lesson, step), 1);
        PlayerPrefs.Save();
    }

    private static string LastKey(Lesson lesson) => $"handzone.lesson.{lesson.Id}.last";
    private static string DoneKey(Lesson lesson, int step) => $"handzone.lesson.{lesson.Id}.done.{lesson.Steps[step].Id}";
}
