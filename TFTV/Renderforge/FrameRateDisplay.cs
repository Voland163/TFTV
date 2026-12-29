using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.Renderforge
{
    /// <summary>Frames per second and frame time at the top of the screen: Renderforge's overlay without its upscaler lines.</summary>
    internal sealed class FrameRateDisplay : MonoBehaviour
    {
        private const float Refresh = 0.25f;
        private const float Window = 0.5f;
        private const float Pad = 6f;

        private static FrameRateDisplay _shown;

        private readonly Queue<float> _frames = new Queue<float>(256);
        private RectTransform _box;
        private Text _text;
        private float _sum;
        private float _sinceRefresh;

        internal static void Show(bool on)
        {
            if (!on)
            {
                if (_shown != null)
                {
                    Destroy(_shown.gameObject);
                    _shown = null;
                }

                return;
            }

            if (_shown != null)
            {
                return;
            }

            GameObject root = new GameObject("TFTV_FrameRate") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(root);
            Canvas canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30000;
            _shown = root.AddComponent<FrameRateDisplay>();
            _shown.Build();
        }

        private void Build()
        {
            GameObject box = new GameObject("Box", typeof(RectTransform), typeof(Image));
            box.transform.SetParent(transform, false);
            Image back = box.GetComponent<Image>();
            back.color = new Color(0f, 0f, 0f, 0.55f);
            back.raycastTarget = false;
            _box = box.GetComponent<RectTransform>();
            _box.anchorMin = _box.anchorMax = _box.pivot = new Vector2(0.5f, 1f);
            _box.anchoredPosition = new Vector2(0f, -Pad);

            GameObject text = new GameObject("Text", typeof(RectTransform), typeof(Text));
            text.transform.SetParent(box.transform, false);
            RectTransform area = text.GetComponent<RectTransform>();
            area.anchorMin = Vector2.zero;
            area.anchorMax = Vector2.one;
            area.offsetMin = new Vector2(Pad, Pad);
            area.offsetMax = new Vector2(-Pad, -Pad);
            _text = text.GetComponent<Text>();
            _text.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            _text.raycastTarget = false;
            _text.color = Color.white;
            _text.alignment = TextAnchor.MiddleCenter;
            _text.horizontalOverflow = HorizontalWrapMode.Overflow;
            _text.verticalOverflow = VerticalWrapMode.Overflow;
        }

        private void Update()
        {
            float frame = Time.unscaledDeltaTime;
            _frames.Enqueue(frame);
            _sum += frame;
            while (_frames.Count > 1 && _sum - _frames.Peek() >= Window)
            {
                _sum -= _frames.Dequeue();
            }

            _sinceRefresh += frame;
            if (_sinceRefresh < Refresh && _text.text.Length > 0)
            {
                return;
            }

            _sinceRefresh = 0f;
            float average = _sum / _frames.Count;
            _text.fontSize = Mathf.RoundToInt(14f * Screen.height / 1080f);
            _text.text = average > 0f ? $"{Mathf.RoundToInt(1f / average)} FPS   {average * 1000f:0.0} ms" : "";
            _box.sizeDelta = new Vector2(_text.preferredWidth + 2f * Pad, _text.preferredHeight + 2f * Pad);
        }
    }
}
