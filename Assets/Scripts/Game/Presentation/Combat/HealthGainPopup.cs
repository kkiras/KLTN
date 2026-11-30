using TMPro;
using UnityEngine;

namespace KLTN.Game.Presentation
{
    /// <summary>
    /// Creates and animates the shared floating Nexus healing label.
    /// The caller owns its lifetime and supplies coordinates in the parent layer.
    /// </summary>
    internal static class HealthGainPopup
    {
        public const float Duration = 0.65f;

        public static TMP_Text Create(RectTransform parent, int amount)
        {
            var popup = new GameObject(
                "NexusHealthGain", typeof(RectTransform), typeof(TextMeshProUGUI)
            );
            popup.layer = parent.gameObject.layer;
            popup.transform.SetParent(parent, false);
            TMP_Text label = popup.GetComponent<TextMeshProUGUI>();
            label.text = "+" + amount;
            label.fontSize = 42f;
            label.fontStyle = FontStyles.Bold;
            label.color = new Color(0.3f, 1f, 0.55f);
            label.alignment = TextAlignmentOptions.Center;
            label.raycastTarget = false;
            label.maskable = false;
            label.rectTransform.anchorMin = parent.pivot;
            label.rectTransform.anchorMax = parent.pivot;
            label.rectTransform.sizeDelta = new Vector2(180f, 80f);
            label.enabled = false;
            return label;
        }

        public static void Animate(TMP_Text label, Vector2 origin, float age)
        {
            label.enabled = age >= 0f && age < Duration;
            float progress = Mathf.Clamp01(age / Duration);
            label.rectTransform.anchoredPosition = origin
                + new Vector2(55f, 15f + progress * 45f);
            label.alpha = 1f - Mathf.Clamp01((age - 0.35f) / 0.3f);
        }
    }
}
