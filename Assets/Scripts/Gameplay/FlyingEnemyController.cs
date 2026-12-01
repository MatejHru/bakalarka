using UnityEngine;

namespace Gameplay
{
    /// <summary>
    /// Flying enemy that moves horizontally back and forth while oscillating vertically
    /// in a sinusoidal wave pattern.  Uses Rigidbody for collision detection but position is
    /// driven directly in Update.  Damages the player on contact.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    public sealed class FlyingEnemyController : MonoBehaviour
    {
        [SerializeField] private float moveSpeed     = 2.0f;
        [SerializeField] private float patrolRange   = 4.0f;
        [SerializeField] private float bobAmplitude  = 1.2f;
        [SerializeField] private float bobSpeed      = 1.8f;
        [SerializeField] private int   contactDamage = 1;
        [SerializeField] private float chaseRangeMultiplier = 1.5f;
        [SerializeField] private float turnDeadZone = 0.65f;
        [SerializeField] private float minTurnInterval = 0.25f;
        [SerializeField] private float maxVerticalChaseDifference = 5.0f;

        private Rigidbody2D    _rb;
        private SpriteRenderer _sr;
        private Vector3        _startPos;
        private int            _dir = 1;
        private float          _time;
        private bool           _dead;
        private Transform      _playerTransform;
        private Collider2D     _trigger;
        private float          _nextTurnAllowedAt;
        private float _flightTimer;
        private Vector2 _swoopTarget;
        private Vector2 _flightVelocity;
        private TerrainProbe _terrain;
        private const float TerrainSkin = 0.025f;
        private enum Flight { Patrol, Hover, Dive, Recover }
        private Flight _flight;

        // ── Animation
        private float _tilt = 0f;

        // ──────────────────────────────────────────────────────────────────────
        private void Awake()
        {
            _terrain = new TerrainProbe(LayerMask.GetMask("Ground"));
            _rb       = GetComponent<Rigidbody2D>();
            if (_rb == null)
            {
                _rb = gameObject.AddComponent<Rigidbody2D>();
            }
            _rb.bodyType = RigidbodyType2D.Kinematic;
            _rb.gravityScale = 0f;
            _rb.freezeRotation = true;

            _sr       = GetComponentInChildren<SpriteRenderer>();
            _startPos = transform.position;

            // Ensure there is a trigger collider for player contact detection.
            bool hasTrigger = false;
            foreach (Collider2D c in GetComponents<Collider2D>())
                if (c.isTrigger) { hasTrigger = true; _trigger = c; break; }

            if (!hasTrigger)
            {
                var col       = gameObject.AddComponent<CapsuleCollider2D>();
                col.isTrigger = true;
                col.size      = new Vector2(0.8f, 1.4f);
                _trigger      = col;
            }
        }

        private void Start()
        {
            var player = GameObject.FindWithTag("Player");
            if (player != null) _playerTransform = player.transform;
        }

        private void Update()
        {
            if (_dead || Game.GameController.ActorsFrozen || _sr == null) return;
            float bank = _flight == Flight.Dive ? -_dir * 13f : _dir * -3f;
            _tilt = Mathf.Lerp(_tilt, bank, Time.deltaTime * 6f);
            _sr.transform.localEulerAngles = new Vector3(0f, 0f, _tilt);
            _sr.flipX = _dir < 0;
            _sr.color = _flight == Flight.Hover ? new Color(1f, 0.84f, 0.56f) : Color.white;
        }

        private void FixedUpdate()
        {
            if (_dead) return;
            if (Game.GameController.ActorsFrozen)
            {
                _flightVelocity = _rb.linearVelocity = Vector2.zero;
                return;
            }

            _time += Time.fixedDeltaTime;
            _flightTimer -= Time.fixedDeltaTime;
            Vector2 position = _rb.position;
            Vector2 home = _startPos;
            Vector2 target = _playerTransform != null ? (Vector2)_playerTransform.position : home;
            Vector2 offset = target - position;
            float leash = Mathf.Max(4.5f, patrolRange * 1.35f);
            bool nearby = _playerTransform != null &&
                Mathf.Abs(offset.x) < Mathf.Max(6f, patrolRange * chaseRangeMultiplier) &&
                Mathf.Abs(offset.y) < maxVerticalChaseDifference &&
                Mathf.Abs(target.x - home.x) < leash + 0.5f;

            if (_flight == Flight.Patrol && nearby && !_terrain.BlocksLine(position, target))
            {
                _flight = Flight.Hover;
                _flightTimer = 0.42f;
                Game.GameAudio.Play(Game.GameSound.Alert);
            }

            Vector2 velocity;
            switch (_flight)
            {
                case Flight.Hover:
                    if (Mathf.Abs(offset.x) > turnDeadZone) TrySetDirection(offset.x > 0 ? 1 : -1);
                    velocity = new Vector2(0f, Mathf.Clamp(home.y + 0.7f - position.y, -1.2f, 1.2f));
                    if (_flightTimer <= 0f)
                    {
                        _swoopTarget = new Vector2(Mathf.Clamp(target.x, home.x - leash, home.x + leash),
                            Mathf.Clamp(target.y, home.y - 1.6f, home.y + 0.8f));
                        bool clearDive = nearby && !_terrain.BlocksLine(position, _swoopTarget);
                        _flight = clearDive ? Flight.Dive : Flight.Recover;
                        _flightTimer = clearDive ? 0.85f : 1f;
                    }
                    break;
                case Flight.Dive:
                    velocity = Vector2.ClampMagnitude((_swoopTarget - position) * 3.2f, moveSpeed * 1.6f);
                    if (Mathf.Abs(velocity.x) > 0.15f) TrySetDirection(velocity.x > 0 ? 1 : -1);
                    if (_flightTimer <= 0f || velocity.sqrMagnitude < 0.09f)
                    {
                        _flight = Flight.Recover;
                        _flightTimer = 1.1f;
                        velocity = Vector2.zero;
                    }
                    break;
                case Flight.Recover:
                    velocity = Vector2.ClampMagnitude((home - position) * 2f, moveSpeed);
                    if (_flightTimer <= 0f)
                        _flight = Flight.Patrol;
                    break;
                default:
                    float distance = position.x - home.x;
                    if (Mathf.Abs(distance) >= patrolRange && Mathf.Sign(distance) == _dir)
                        TrySetDirection(-_dir, force: true);
                    float bob = home.y + Mathf.Sin(_time * bobSpeed) * bobAmplitude;
                    velocity = new Vector2(_dir * moveSpeed * 0.72f, Mathf.Clamp((bob - position.y) * 4f, -3f, 3f));
                    break;
            }

            _flightVelocity = Vector2.Lerp(_flightVelocity, velocity, Time.fixedDeltaTime * 10f);
            Vector2 desired = _flightVelocity * Time.fixedDeltaTime;
            Vector2 displacement = SweepFlight(position, desired, out Vector2 hitNormal);
            if (hitNormal != Vector2.zero)
            {
                if (_flight == Flight.Dive)
                {
                    _flight = Flight.Recover;
                    _flightTimer = 1.1f;
                }
                else if (_flight == Flight.Patrol && Mathf.Abs(hitNormal.x) > 0.5f)
                    TrySetDirection(hitNormal.x > 0f ? 1 : -1, force: true);

                Vector2 remaining = desired - displacement;
                Vector2 slide = remaining - Vector2.Dot(remaining, hitNormal) * hitNormal;
                displacement += SweepFlight(position + displacement, slide, out _);
                _flightVelocity = displacement / Time.fixedDeltaTime;
            }
            _rb.MovePosition(position + displacement);
        }

        private Vector2 SweepFlight(Vector2 position, Vector2 desired, out Vector2 normal)
        {
            normal = Vector2.zero;
            float distance = desired.magnitude;
            if (distance < 0.0001f) return Vector2.zero;

            Bounds shape = _trigger.bounds;
            Vector2 center = position + ((Vector2)shape.center - _rb.position);
            Vector2 size = (Vector2)shape.size * 0.98f;
            Vector2 direction = desired / distance;
            RaycastHit2D hit = _terrain.SweepBox(center, size, direction, distance + TerrainSkin);
            if (!hit.collider) return desired;
            normal = hit.normal;
            return direction * Mathf.Clamp(hit.distance - TerrainSkin, 0f, distance);
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (_dead || Game.GameController.ActorsFrozen) return;
            if (!other.CompareTag("Player")) return;

            var playerRb = other.attachedRigidbody;
            bool movingDown = playerRb != null && playerRb.linearVelocity.y < -0.05f;
            var refBounds = _trigger != null ? _trigger.bounds : GetComponent<Collider2D>().bounds;
            bool aboveEnemy = other.bounds.min.y >= refBounds.center.y;
            bool stomped = movingDown && aboveEnemy;

            if (stomped)
            {
                _dead = true;
                Game.GameSessionState.AddScore(100);
                UI.ScorePopup.Spawn(transform.position, 100);
                UI.ParticleBurst.Spawn(transform.position, _sr != null ? _sr.color : new Color(0.4f, 0.8f, 1f), 8);
                if (playerRb != null)
                    playerRb.linearVelocity = new Vector2(playerRb.linearVelocity.x, 11f);
                gameObject.SetActive(false);
            }
            else
            {
                var ph = Player.PlayerHealth.Instance;
                if (ph?.TryTakeDamage(contactDamage) == true)
                    ph.ApplyKnockback(transform.position);
            }
        }

        // ── Public API ─────────────────────────────────────────────────────────

        /// <summary>Apply a generated sprite to this enemy's SpriteRenderer.</summary>
        public void ApplySprite(Sprite sprite)
        {
            if (_sr != null) _sr.sprite = sprite;
        }

        /// <summary>
        /// Set the spawn/patrol origin.  The enemy will fly around this point.
        /// The Y value should be above ground so the bob wave does not clip the floor.
        /// </summary>
        public void SetSpawnOrigin(Vector3 worldPos)
        {
            transform.position = worldPos;
            _startPos          = worldPos;
        }

        /// <summary>Apply gameplay stats from the current level plan.</summary>
        public void ApplyStats(float speed, float range, int damage)
        {
            moveSpeed     = Mathf.Max(0.3f, speed);
            patrolRange   = Mathf.Max(1.0f, range);
            contactDamage = Mathf.Max(1, damage);
        }

        private void TrySetDirection(int newDir, bool force = false)
        {
            newDir = newDir >= 0 ? 1 : -1;

            if (!force && newDir == _dir) return;
            if (!force && Time.time < _nextTurnAllowedAt) return;

            _dir = newDir;
            _nextTurnAllowedAt = Time.time + minTurnInterval;
        }
    }
}
