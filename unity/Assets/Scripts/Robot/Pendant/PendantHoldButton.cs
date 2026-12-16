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

using Schema.Socket.Robot;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

#endregion

/// <summary>
/// A jog button of the FR3 pendant: pressing starts a jog (or one step in step mode). The jog ends on release, when
/// the pointer leaves the button, when the button is disabled, and when the application loses focus.
/// The driver's deadman time ends it as well if none of these arrive.
/// </summary>
public class PendantHoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
{
    public PendantJogger jogger;
    public RobotJogModeEnum mode;
    public int axis;
    public int direction = 1;

    private Selectable _selectable;
    private bool _held;

    private void Awake() => _selectable = GetComponent<Selectable>();

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left) return;
        if (_selectable != null && !_selectable.IsInteractable()) return;
        _held = true;
        jogger.Press(mode, axis, direction, this);
    }

    public void OnPointerUp(PointerEventData eventData) => End("jog button released (pointer up)");

    public void OnPointerExit(PointerEventData eventData) => End("pointer left the jog button");

    private void OnDisable() => End("jog button disabled");

    private void OnApplicationFocus(bool focus)
    {
        if (!focus) End("application lost focus");
    }

    private void End(string why)
    {
        if (!_held) return;
        _held = false;
        if (jogger != null) jogger.Release(this, why);
    }
}
