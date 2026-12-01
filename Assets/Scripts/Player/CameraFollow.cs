using UnityEngine;

namespace Player
{
    /// <summary>
    /// Smooth 2D camera follow for a platformer.
    /// Attach to the Main Camera.  Drag the player Transform into 'target'.
    /// </summary>
    public sealed class CameraFollow : MonoBehaviour
    {
        [SerializeField] private Transform target;
        [SerializeField] private float     smoothSpeed    = 5f;
        [SerializeField] private Vector3   offset         = new Vector3(0f, 1.5f, -10f);
        [SerializeField] private float     lookAheadX     = 1.5f;  // shift camera in facing direction
        [SerializeField] private bool      clampEnabled   = false;
        [SerializeField] private Vector2   minBounds;
        [SerializeField] private Vector2   maxBounds;

        private float _fixedZ;
        private PlayerMovement2D _movement;
        private Vector3 _basePosition;
        private float _shakeUntil;

        private void Awake()
        {
            _fixedZ = offset.z;
        }

        private void Start()
        {
            // If no target was assigned in the Inspector, try to find the player.
            if (target == null)
            {
                var go = GameObject.FindGameObjectWithTag("Player");
                if (go != null) target = go.transform;
            }

            // Snap immediately so the camera does not slide in from (0,0,0) at level load.
            if (target != null) _movement = target.GetComponent<PlayerMovement2D>();
            SnapToTarget();
        }

        private void LateUpdate()
        {
            if (target == null) return;

            // Look-ahead: shift camera slightly in the direction the player is moving
            float facingDir = _movement != null && !_movement.IsFacingRight ? -1f : 1f;
            float lead = _movement != null && _movement.IsMoving ? Mathf.Max(lookAheadX, 2.4f) : 0f;
            Vector3 desired = new Vector3(target.position.x + facingDir * lead + offset.x,
                target.position.y + offset.y, _fixedZ);
            _basePosition = Vector3.Lerp(_basePosition, desired, 1f - Mathf.Exp(-smoothSpeed * Time.deltaTime));

            if (clampEnabled)
            {
                _basePosition.x = Mathf.Clamp(_basePosition.x, minBounds.x, maxBounds.x);
                _basePosition.y = Mathf.Clamp(_basePosition.y, minBounds.y, maxBounds.y);
            }

            float t = Mathf.Clamp01((_shakeUntil - Time.unscaledTime) / 0.18f);
            float phase = Time.unscaledTime * 110f;
            transform.position = _basePosition + new Vector3(Mathf.Sin(phase), Mathf.Sin(phase * 1.65f)) * (0.10f * t);
        }

        public void PlayHitShake() => _shakeUntil = Time.unscaledTime + 0.18f;

        /// <summary>Snap immediately to target (call on scene load).</summary>
        public void SnapToTarget()
        {
            if (target == null) return;
            _basePosition = new Vector3(target.position.x + offset.x, target.position.y + offset.y, _fixedZ);
            _shakeUntil = 0f;
            transform.position = _basePosition;
        }

        public void SetTarget(Transform t)
        {
            target = t;
            _movement = target != null ? target.GetComponent<PlayerMovement2D>() : null;
            SnapToTarget();
        }
    }
}
