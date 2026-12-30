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
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

#endregion

/// <summary>
/// A "keep pressed" button of the FR3 pendant (Desk's "Keep pressed to test"): one call when it goes down, one when it
/// is let go of. Leaving the button, disabling it and losing the application's focus count as letting go.
/// </summary>
public class PendantHoldAction : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
{
    public Action pressed;
    public Action released;

    private Selectable _selectable;
    private bool _held;

    private void Awake() => _selectable = GetComponent<Selectable>();

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left) return;
        if (_held || (_selectable != null && !_selectable.IsInteractable())) return;
        _held = true;
        pressed?.Invoke();
    }

    public void OnPointerUp(PointerEventData eventData) => End();

    public void OnPointerExit(PointerEventData eventData) => End();

    private void OnDisable() => End();

    private void OnApplicationFocus(bool focus)
    {
        if (!focus) End();
    }

    private void End()
    {
        if (!_held) return;
        _held = false;
        released?.Invoke();
    }
}
