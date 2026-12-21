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

using Schema.Socket.Unity;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Casters;

#endregion

namespace VNCScreen
{
    /// <summary>Routes the local XR rig's UI trigger to the pendant's VNC framebuffer.</summary>
    [RequireComponent(typeof(VNCScreen), typeof(MeshCollider))]
    public class VNCXRRaycaster : MonoBehaviour
    {
        private VNCScreen _screen;
        private MeshCollider _surface;
        private NearFarInteractor[] _hands;
        private NearFarInteractor _pointer;
        private Vector2 _textureCoord;
        private bool _pressed;

        public Vector2D TextureCoord => new Vector2D { X = _textureCoord.x, Y = _textureCoord.y };
        public bool IsHitting => _pointer;

        private void Start()
        {
            _screen = GetComponent<VNCScreen>();
            _surface = GetComponent<MeshCollider>();
            _hands = FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        }

        private void LateUpdate()
        {
            var session = SessionClient.Instance;
            if (!_screen.IsConnected || !session || string.IsNullOrEmpty(session.ClientId) ||
                !session.IsConnected || session.PendantOwner != session.ClientId)
            {
                Release();
                return;
            }

            UpdatePointer();
        }

        private void UpdatePointer()
        {
            NearFarInteractor next = null;
            var uv = Vector2.zero;
            bool pressed = false;
            foreach (var hand in _hands)
            {
                // Capture a drag until this hand releases or leaves the screen.
                if (!hand || !hand.isActiveAndEnabled || !hand.enableFarCasting || (_pressed && hand != _pointer))
                    continue;

                if (hand.farInteractionCaster is not CurveInteractionCaster caster) continue;
                var origin = hand.curveOrigin;
                // The rig excludes the VNC layer and the pendant's grab collider covers the screen.
                var ray = new Ray(origin.position, origin.forward);
                if (!_surface.Raycast(ray, out var hit, caster.castDistance)) continue;
                if (Physics.Raycast(ray, out var front, hit.distance, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore) && !transform.IsChildOf(front.collider.transform))
                    continue;
                if (hand.TryGetCurrentUIRaycastResult(out var ui) && ui.distance <= hit.distance)
                    continue;

                bool down = hand.uiPressInput.ReadIsPerformed();
                if (next && hand != _pointer && !down) continue;
                next = hand;
                uv = hit.textureCoord;
                pressed = down;
                if (down) break;
            }

            if (!next)
            {
                Release();
                return;
            }

            _pointer = next;
            _textureCoord = uv;
            _pressed = pressed;
            _screen.UpdateMouse(uv, _pressed);
        }

        private void OnDisable() => Release();

        private void Release()
        {
            if (_pressed && _screen && _screen.IsConnected)
                _screen.UpdateMouse(_textureCoord, false);
            _pressed = false;
            _pointer = null;
        }
    }
}
