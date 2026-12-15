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
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

#endregion

/// <summary>Small helpers that build the pendant's uGUI elements in code (layout groups, buttons, sliders).</summary>
public static class PendantUi
{
    public static readonly Color Background = new(0.11f, 0.12f, 0.14f, 0.97f);
    public static readonly Color Panel = new(0.17f, 0.18f, 0.21f, 1f);
    public static readonly Color ButtonColour = new(0.28f, 0.30f, 0.35f, 1f);
    public static readonly Color Selected = new(0.20f, 0.45f, 0.80f, 1f);
    public static readonly Color Danger = new(0.82f, 0.12f, 0.10f, 1f);
    public static readonly Color Good = new(0.18f, 0.55f, 0.30f, 1f);
    public static readonly Color Warning = new(0.90f, 0.62f, 0.10f, 1f);
    public static readonly Color Text = new(0.95f, 0.96f, 0.98f, 1f);
    public static readonly Color Muted = new(0.68f, 0.70f, 0.75f, 1f);

    public static RectTransform Rect(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = parent.gameObject.layer;
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    public static RectTransform Stretch(RectTransform rect, float inset = 0)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(inset, inset);
        rect.offsetMax = new Vector2(-inset, -inset);
        return rect;
    }

    public static Image Image(Transform parent, string name, Color colour)
    {
        var image = Rect(parent, name).gameObject.AddComponent<Image>();
        image.color = colour;
        return image;
    }

    /// <summary>
    /// Fixes an element's size in its layout group. Flexible height is 0 unless given: a row must never take
    /// leftover height from the page (a forced-expand row otherwise reports flexible height 1).
    /// </summary>
    public static LayoutElement Size(Component c, float width = -1, float height = -1, float flexibleWidth = -1,
        float flexibleHeight = 0)
    {
        // Not "GetComponent ?? AddComponent": in the Editor a missing component is a fake null that ?? keeps.
        if (!c.gameObject.TryGetComponent<LayoutElement>(out var element))
            element = c.gameObject.AddComponent<LayoutElement>();
        if (width >= 0) element.preferredWidth = element.minWidth = width;
        if (height >= 0) element.preferredHeight = element.minHeight = height;
        element.flexibleWidth = flexibleWidth;
        element.flexibleHeight = flexibleHeight;
        return element;
    }

    /// <summary>A horizontal row of fixed height; children keep their preferred widths.</summary>
    public static RectTransform Row(Transform parent, string name, float height, float spacing = 6)
    {
        var rect = Rect(parent, name);
        var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = spacing;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;
        Size(rect, -1, height, 1);
        return rect;
    }

    /// <summary>A vertical column; children keep their preferred heights.</summary>
    public static RectTransform Column(Transform parent, string name, float spacing = 6, int padding = 0)
    {
        var rect = Rect(parent, name);
        var layout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = spacing;
        layout.padding = new RectOffset(padding, padding, padding, padding);
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        return rect;
    }

    public static TMP_Text Label(Transform parent, string text, float fontSize, float width = -1,
        TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft, Color? colour = null)
    {
        var rect = Rect(parent, "Label");
        var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
        label.text = text;
        label.fontSize = fontSize;
        label.alignment = align;
        label.color = colour ?? Text;
        label.textWrappingMode = TextWrappingModes.Normal;
        label.overflowMode = TextOverflowModes.Truncate; // the default font has no ellipsis glyph
        label.raycastTarget = false;
        Size(label, width, -1, width < 0 ? 1 : -1);
        return label;
    }

    public static Button Button(Transform parent, string text, float width, Action onClick, Color? colour = null,
        float fontSize = 20)
    {
        var image = Image(parent, "Button " + text, colour ?? ButtonColour);
        var button = image.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        var colours = button.colors;
        colours.normalColor = Color.white;
        colours.highlightedColor = new Color(0.88f, 0.92f, 1f, 1f);
        colours.pressedColor = new Color(0.65f, 0.70f, 0.80f, 1f);
        colours.selectedColor = Color.white;
        colours.disabledColor = new Color(1f, 1f, 1f, 0.35f);
        button.colors = colours;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        if (onClick != null) button.onClick.AddListener(new UnityAction(onClick));

        var label = Label(image.transform, text, fontSize, -1, TextAlignmentOptions.Center);
        label.textWrappingMode = TextWrappingModes.NoWrap;
        Destroy(label.GetComponent<LayoutElement>());
        Stretch(label.rectTransform, 2);
        Size(image, width, -1, width < 0 ? 1 : -1);
        return button;
    }

    public static void SetButton(Button button, string text = null, Color? colour = null)
    {
        if (text != null) button.GetComponentInChildren<TMP_Text>().text = text;
        if (colour != null) ((Image)button.targetGraphic).color = colour.Value;
    }

    public static Slider Slider(Transform parent, float width, float min, float max, float value, Action<float> onChange)
    {
        var root = Rect(parent, "Slider");
        Size(root, width);
        var background = Image(root, "Background", Panel);
        var bgRect = Stretch(background.rectTransform);
        bgRect.anchorMin = new Vector2(0, 0.35f);
        bgRect.anchorMax = new Vector2(1, 0.65f);

        var fillArea = Stretch(Rect(root, "Fill Area"));
        fillArea.anchorMin = new Vector2(0, 0.35f);
        fillArea.anchorMax = new Vector2(1, 0.65f);
        fillArea.offsetMin = new Vector2(5, 0);
        fillArea.offsetMax = new Vector2(-15, 0);
        var fill = Image(fillArea, "Fill", Selected);
        fill.rectTransform.sizeDelta = new Vector2(10, 0);

        var handleArea = Stretch(Rect(root, "Handle Slide Area"));
        handleArea.offsetMin = new Vector2(10, 0);
        handleArea.offsetMax = new Vector2(-10, 0);
        var handle = Image(handleArea, "Handle", Text);
        handle.rectTransform.sizeDelta = new Vector2(22, 0);

        var slider = root.gameObject.AddComponent<Slider>();
        slider.fillRect = fill.rectTransform;
        slider.handleRect = handle.rectTransform;
        slider.targetGraphic = handle;
        slider.direction = UnityEngine.UI.Slider.Direction.LeftToRight;
        slider.minValue = min;
        slider.maxValue = max;
        slider.value = value;
        slider.navigation = new Navigation { mode = Navigation.Mode.None };
        slider.onValueChanged.AddListener(v => onChange(v));
        return slider;
    }

    public static TMP_InputField Input(Transform parent, float width, string text, float fontSize = 20)
    {
        var image = Image(parent, "Input", Panel);
        Size(image, width, -1, width < 0 ? 1 : -1);
        var area = Stretch(Rect(image.transform, "Text Area"), 6);
        area.gameObject.AddComponent<RectMask2D>();

        var placeholder = Label(area, "Name", fontSize, -1, TextAlignmentOptions.MidlineLeft, Muted);
        Destroy(placeholder.GetComponent<LayoutElement>());
        Stretch(placeholder.rectTransform);
        placeholder.fontStyle = FontStyles.Italic;

        var label = Label(area, "", fontSize);
        Destroy(label.GetComponent<LayoutElement>());
        Stretch(label.rectTransform);
        label.textWrappingMode = TextWrappingModes.NoWrap;

        var input = image.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = area;
        input.textComponent = label;
        input.placeholder = placeholder;
        input.targetGraphic = image;
        input.characterLimit = 32;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.text = text;
        return input;
    }

    private static void Destroy(UnityEngine.Object o)
    {
        if (o != null) UnityEngine.Object.DestroyImmediate(o);
    }
}
