using UnityEngine;
using UnityEngine.Events;
using TMPro;

namespace Level
{
    /// <summary>
    /// Marks the end of a level.  Fires PlayerReachedExit (static event listened
    /// to by GameController) and an optional per-instance UnityEvent for local FX.
    /// Place on a trigger collider tagged appropriately.
    /// </summary>
    public sealed class LevelExit : MonoBehaviour
    {
        /// <summary>Static event — GameController subscribes to this.</summary>
        public static event System.Action PlayerReachedExit;

        [SerializeField] private UnityEvent onPlayerEntered;

        private bool _triggered;

        private void Start()
        {
            if (Game.GameSessionState.CurrentLevelIndex >= Game.GameSessionState.MaxLevelIndex) return;
            var cue = new GameObject("Exit marker");
            cue.transform.SetParent(transform, false);
            cue.transform.localPosition = new Vector3(0f, 1.8f, 0f);
            var label = cue.AddComponent<TextMeshPro>();
            label.text = "EXIT";
            label.alignment = TextAlignmentOptions.Center;
            label.fontSize = 3.2f;
            label.fontStyle = FontStyles.Bold;
            label.outlineWidth = 0.14f;
            label.outlineColor = new Color32(13, 30, 18, 230);
            label.color = new Color32(218, 255, 215, 255);
            label.sortingOrder = 20;
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (_triggered) return;
            if (!other.CompareTag("Player")) return;

            _triggered = true;
            onPlayerEntered?.Invoke();
            PlayerReachedExit?.Invoke();
        }

        /// <summary>Call when the level resets / player respawns.</summary>
        public void ResetTrigger() => _triggered = false;
    }
}
