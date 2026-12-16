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
using System.Globalization;
using System.IO;
using System.Linq;
using Schema.Socket.Robot;
using UnityEngine;

#endregion

/// <summary>
/// One line per pendant event in the Unity log, with the wall-clock time, so it can be matched with the server's and
/// the driver's logs: "[FR3 Pendant] 17:52:03.481 jog start ...". No stack trace (Editor.log stays readable), no
/// refreshes (one line at the start of a jog, one at its end).
/// </summary>
public static class PendantLog
{
    public const string Prefix = "[FR3 Pendant]";

    public static void Log(string text) =>
        Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0} {1} {2}", Prefix,
            DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), text);

    /// <summary>The latest robot:state as "q=[...] tcp=[...]" (m, rad), or a note that there is none.</summary>
    public static string Pose(SessionClient session)
    {
        var state = session != null ? session.RobotState : null;
        if (state == null) return "no robot state";
        return $"mode={state.Mode} q=[{Join(state.Q)}] tcp=[{Join(state.TcpPosition)}]";
    }

    /// <summary>A result as "status code: message".</summary>
    public static string Result(RobotResultOut result) =>
        result == null
            ? "no result"
            : $"{result.Command} {result.Id} {result.Status} {result.Code}" +
              (string.IsNullOrEmpty(result.Message) ? "" : $": {result.Message}");

    /// <summary>"File.cs:123" of a call site.</summary>
    public static string Site(string file, int line) => $"{Path.GetFileName(file)}:{line}";

    public static string Join(IEnumerable<double> values) =>
        values == null ? "" : string.Join(", ", values.Select(v => v.ToString("0.0000", CultureInfo.InvariantCulture)));
}
