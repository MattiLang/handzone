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
using UnityEngine;

#endregion

/// <summary>
/// The labs students can choose from, in the order the lab menu shows them.
/// Lookups by id, server robot name and robot model let every part of the app
/// find the lab without knowing about specific robots.
/// </summary>
[CreateAssetMenu(fileName = "LabCatalog", menuName = "HANDZONe/Lab Catalog")]
public class LabCatalog : ScriptableObject
{
    [Tooltip("The labs, in the order they are shown.")]
    public List<LabDefinition> labs = new();

    /// <summary>The labs that are set, skipping empty entries.</summary>
    public IEnumerable<LabDefinition> Labs => labs.Where(lab => lab != null);

    /// <summary>The lab with this id, or null.</summary>
    public LabDefinition FindById(string id) =>
        string.IsNullOrEmpty(id) ? null : Labs.FirstOrDefault(lab => string.Equals(lab.id, id, StringComparison.Ordinal));

    /// <summary>The lab a server robot belongs to, or null.</summary>
    public LabDefinition FindByRobot(string robotName) => Labs.FirstOrDefault(lab => lab.HasRobot(robotName));

    /// <summary>The first lab that expects this robot:description model, or null.</summary>
    public LabDefinition FindByModel(string model) => Labs.FirstOrDefault(lab => lab.MatchesModel(model));

    private void OnValidate()
    {
        var duplicates = Labs.GroupBy(lab => lab.id).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
        if (duplicates.Count > 0)
            Debug.LogWarning($"LabCatalog: duplicate lab ids: {string.Join(", ", duplicates)}", this);

        var sharedRobots = Labs.SelectMany(lab => lab.realRobots.Append(lab.virtualRobot).Where(name => !string.IsNullOrEmpty(name)).Distinct())
            .GroupBy(name => name).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
        if (sharedRobots.Count > 0)
            Debug.LogWarning($"LabCatalog: robots listed in more than one lab: {string.Join(", ", sharedRobots)}", this);
    }
}
