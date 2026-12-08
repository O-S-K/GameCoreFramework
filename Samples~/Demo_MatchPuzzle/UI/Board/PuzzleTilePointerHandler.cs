using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameCore.Demo.MatchPuzzle
{
    /// <summary>
    /// Supports both Click-to-Swap AND Drag-Swipe on a Match-3 tile without double-firing.
    /// </summary>
    public sealed class PuzzleTilePointerHandler : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerClickHandler
    {
        private const float SwipeThresholdPixels = 26f;

        private int _row;
        private int _col;
        private Vector2 _downPos;
        private bool _dragTriggered;

        public Action<int, int> Clicked;
        public Action<int, int, int, int> Swiped;

        public void SetCoords(int row, int col)
        {
            _row = row;
            _col = col;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            _downPos = eventData.position;
            _dragTriggered = false;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (_dragTriggered) return;
            Vector2 delta = eventData.position - _downPos;
            if (delta.sqrMagnitude < SwipeThresholdPixels * SwipeThresholdPixels) return;

            _dragTriggered = true;
            int dr = 0;
            int dc = 0;
            if (Mathf.Abs(delta.x) >= Mathf.Abs(delta.y))
                dc = delta.x > 0f ? 1 : -1;
            else
                dr = delta.y > 0f ? -1 : 1; // UI Y+ is up -> row decreases

            Swiped?.Invoke(_row, _col, _row + dr, _col + dc);
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (_dragTriggered)
            {
                _dragTriggered = false;
                return;
            }
            Clicked?.Invoke(_row, _col);
        }
    }
}
