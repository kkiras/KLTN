using System.Collections;
using DG.Tweening;
using UnityEngine;

namespace KLTN.Game.Presentation
{
    public sealed partial class MatchBoardPresenter
    {
        #region Combat Zone Transition

        [SerializeField] private float combatZoneHideDuration = 0.35f;
        [SerializeField] private float combatZoneReturnDuration = 0.7f;

        private RectTransform[] combatZoneRoots;
        private Vector2[] combatZoneOrigins;
        private Sequence combatZoneSequence;

        /// <summary>Slides hands out of view while preserving their layout roots.</summary>
        public void HideCombatZones()
        {
            ResetCombatZones();
            combatZoneRoots = new[]
            {
                selfHandRoot,
                selfReserveRoot != null ? selfReserveRoot.parent as RectTransform : null,
                opponentHandRoot,
                opponentReserveRoot != null ? opponentReserveRoot.parent as RectTransform : null
            };
            combatZoneOrigins = new Vector2[combatZoneRoots.Length];
            combatZoneSequence = DOTween.Sequence();
            for (int i = 0; i < combatZoneRoots.Length; i++)
            {
                RectTransform root = combatZoneRoots[i];
                if (root == null) continue;
                combatZoneOrigins[i] = root.anchoredPosition;
                Canvas canvas = root.GetComponentInParent<Canvas>().rootCanvas;
                RectTransform canvasRect = canvas.transform as RectTransform;
                Bounds bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                    canvasRect, root);
                float offset = i < 2
                    ? canvasRect.rect.yMin - bounds.max.y - 40f
                    : canvasRect.rect.yMax - bounds.min.y + 40f;
                Vector3 worldOffset = canvasRect.TransformVector(Vector3.up * offset);
                float localOffset = root.parent.InverseTransformVector(worldOffset).y;
                combatZoneSequence.Join(root.DOAnchorPosY(
                    root.anchoredPosition.y + localOffset, combatZoneHideDuration)
                    .SetEase(Ease.OutCubic));
            }
        }

        /// <summary>Returns zones concurrently with survivor and death ability playback.</summary>
        public void ReturnCombatZones()
        {
            if (combatZoneRoots == null) return;
            combatZoneSequence?.Kill();
            combatZoneSequence = DOTween.Sequence();
            for (int i = 0; i < combatZoneRoots.Length; i++)
            {
                if (combatZoneRoots[i] != null)
                    combatZoneSequence.Join(combatZoneRoots[i].DOAnchorPos(
                        combatZoneOrigins[i], combatZoneReturnDuration)
                        .SetEase(Ease.OutCubic));
            }
        }

        public IEnumerator WaitForCombatZones()
        {
            if (combatZoneSequence != null && combatZoneSequence.IsActive())
                yield return combatZoneSequence.WaitForCompletion();
        }

        public void ResetCombatZones()
        {
            combatZoneSequence?.Kill();
            combatZoneSequence = null;
            if (combatZoneRoots == null) return;
            for (int i = 0; i < combatZoneRoots.Length; i++)
                if (combatZoneRoots[i] != null)
                    combatZoneRoots[i].anchoredPosition = combatZoneOrigins[i];
            combatZoneRoots = null;
            combatZoneOrigins = null;
        }

        #endregion
    }
}
