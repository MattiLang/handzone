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

/// <summary>
/// Follows one run of a task, for a lesson: whether all blocks ran, and how fast. Without Unity, so it can be tested on
/// its own.
/// </summary>
public sealed class TaskRun
{
    /// <summary>The run started at the first block. Stopping halfway and going on from there is fine.</summary>
    public bool Whole { get; private set; }

    /// <summary>The highest speed setting since the first block, 0 to 1.</summary>
    public float TopSpeed { get; private set; }

    private int _block = -1, _signature;

    /// <param name="block">The block it starts at, from 0.</param>
    /// <param name="signature">Of the task, see <see cref="TaskCheck.Signature"/>.</param>
    public void Start(int block, int signature)
    {
        if (block == 0)
        {
            Whole = true;
            TopSpeed = 0;
        }
        else if (block != _block || signature != _signature)
        {
            Whole = false; // blocks were skipped, or the task was changed in between
        }

        _signature = signature;
    }

    /// <summary>Called every frame of the run.</summary>
    public void Follow(int block, float speed)
    {
        _block = block;
        if (speed > TopSpeed) TopSpeed = speed;
    }
}
