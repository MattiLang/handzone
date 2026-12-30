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
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

#endregion

/// <summary>
/// The lesson's card: a small screen standing on the tablet's top edge, so it moves with the tablet and hides neither
/// the robot nor the safety devices. It only draws what <see cref="LessonRunner"/> tells it.
/// </summary>
public sealed class LessonCard
{
    private const int TaskRows = 3;
    private const int ExtraButtons = 3;
    private static readonly Vector2 Size = new(960, 600);

    private readonly GameObject _root, _page, _show;
    private readonly TMP_Text _title, _count, _text, _feedback;
    private readonly List<(GameObject row, Image box, GameObject tick, TMP_Text text, TMP_Text progress)> _tasks = new();
    private readonly List<Button> _extra = new();
    private readonly Button _back, _next;
    private Action<int> _onExtra;

    public LessonCard(PendantTablet tablet, Action back, Action next, Action contents, Action<bool> hide)
    {
        _root = new GameObject("Lesson card", typeof(RectTransform)) { layer = tablet.gameObject.layer };
        var rect = (RectTransform)_root.transform;
        rect.SetParent(tablet.transform, false);
        rect.sizeDelta = Size;
        rect.localScale = Vector3.one * tablet.metresPerPixel;

        // Upright on the tablet's top edge: the tablet leans back 30 degrees, the card does not.
        rect.localRotation = Quaternion.Euler(-30, 0, 0);
        var bottom = new Vector3(0, tablet.screenSize.y / 2 * tablet.metresPerPixel + 0.015f, 0);
        rect.localPosition = bottom + rect.localRotation * Vector3.up * (Size.y / 2 * tablet.metresPerPixel);

        var canvas = _root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = Camera.main;
        _root.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 2;
        _root.AddComponent<TrackedDeviceGraphicRaycaster>(); // XR rays
        _root.AddComponent<GraphicRaycaster>(); // mouse

        // Put away, the card leaves this button on the tablet's edge, so the way back is always in sight.
        var show = PendantUi.Button(rect, "Show lesson", 220, () => hide(false), PendantUi.Selected, 22);
        var showRect = (RectTransform)show.transform;
        showRect.anchorMin = showRect.anchorMax = showRect.pivot = new Vector2(0.5f, 0);
        showRect.anchoredPosition = Vector2.zero;
        showRect.sizeDelta = new Vector2(220, 56);
        _show = show.gameObject;

        var background = PendantUi.Image(rect, "Page", PendantUi.Background);
        PendantUi.Stretch(background.rectTransform);
        _page = background.gameObject;
        var column = PendantUi.Stretch(PendantUi.Column(background.transform, "Content", 6, 18));

        var header = PendantUi.Row(column, "Header", 42, 12);
        _title = PendantUi.Label(header, "", 28);
        _title.fontStyle = FontStyles.Bold;
        _count = PendantUi.Label(header, "", 18, 130, TextAlignmentOptions.MidlineRight, PendantUi.Muted);
        PendantUi.Button(header, "Contents", 110, contents, null, 17);
        PendantUi.Button(header, "Hide", 80, () => hide(true), null, 17);

        _text = PendantUi.Label(column, "", 24, -1, TextAlignmentOptions.TopLeft);
        PendantUi.Size(_text, -1, -1, 1, 1);

        for (var i = 0; i < TaskRows; i++) _tasks.Add(BuildTask(column));

        _feedback = PendantUi.Label(column, "", 19, -1, TextAlignmentOptions.MidlineLeft, PendantUi.Warning);
        PendantUi.Size(_feedback, -1, 28, 1);

        var buttons = PendantUi.Row(column, "Buttons", 48, 10);
        _back = PendantUi.Button(buttons, "Back", 110, back, null, 19);
        for (var i = 0; i < ExtraButtons; i++)
        {
            var index = i;
            _extra.Add(PendantUi.Button(buttons, "", 190, () => _onExtra?.Invoke(index), PendantUi.Selected, 19));
        }

        PendantUi.Size(PendantUi.Rect(buttons, "Space"), -1, -1, 1);
        _next = PendantUi.Button(buttons, "Next", 150, next, PendantUi.Good, 21);
        SetHidden(false);
    }

    public void SetHidden(bool hidden)
    {
        _page.SetActive(!hidden);
        _show.SetActive(hidden);
    }

    private static (GameObject, Image, GameObject, TMP_Text, TMP_Text) BuildTask(Transform parent)
    {
        var row = PendantUi.Row(parent, "Task", 32, 12);
        var holder = PendantUi.Rect(row, "Box");
        PendantUi.Size(holder, 26);
        var box = PendantUi.Image(holder, "Square", PendantUi.ButtonColour);
        box.rectTransform.sizeDelta = new Vector2(26, 26);

        // The font has no tick sign: two strokes make one.
        var tick = PendantUi.Stretch(PendantUi.Rect(box.transform, "Tick")).gameObject;
        Stroke(tick.transform, new Vector2(-5, -3), 10, -45);
        Stroke(tick.transform, new Vector2(3, 0), 18, 50);

        var text = PendantUi.Label(row, "", 22);
        var progress = PendantUi.Label(row, "", 18, 170, TextAlignmentOptions.MidlineRight, PendantUi.Muted);
        return (row.gameObject, box, tick, text, progress);
    }

    private static void Stroke(Transform parent, Vector2 position, float length, float angle)
    {
        var stroke = PendantUi.Image(parent, "Stroke", Color.white);
        stroke.rectTransform.anchoredPosition = position;
        stroke.rectTransform.sizeDelta = new Vector2(length, 4);
        stroke.rectTransform.localRotation = Quaternion.Euler(0, 0, angle);
    }

    /// <summary>Shows a page: a step, or the closing page of the lesson.</summary>
    public void ShowPage(string title, string count, string text, IReadOnlyList<string> tasks, IReadOnlyList<string> extra,
        Action<int> onExtra, bool canGoBack)
    {
        _title.text = title;
        _count.text = count;
        _text.text = text;
        for (var i = 0; i < _tasks.Count; i++)
        {
            _tasks[i].row.SetActive(i < tasks.Count);
            if (i < tasks.Count) _tasks[i].text.text = tasks[i];
        }

        _onExtra = onExtra;
        for (var i = 0; i < _extra.Count; i++)
        {
            _extra[i].gameObject.SetActive(i < extra.Count);
            if (i < extra.Count) PendantUi.SetButton(_extra[i], extra[i]);
        }

        _back.gameObject.SetActive(canGoBack);
    }

    public void SetTask(int index, bool done, string progress)
    {
        if (index >= _tasks.Count) return;
        var (_, box, tick, _, progressLabel) = _tasks[index];
        box.color = done ? PendantUi.Good : PendantUi.ButtonColour;
        if (tick.activeSelf != done) tick.SetActive(done);
        progressLabel.text = done ? "Done" : progress ?? "";
    }

    public void SetFeedback(string text) => _feedback.text = text ?? "";

    public void SetNext(string text, bool ready) =>
        PendantUi.SetButton(_next, text, ready ? PendantUi.Good : PendantUi.ButtonColour);

    public void Destroy()
    {
        if (_root != null) UnityEngine.Object.Destroy(_root);
    }
}
