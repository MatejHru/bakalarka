using UnityEngine;

namespace Gameplay
{
    /// <summary>
    /// A straight-flying projectile fired by <see cref="ShootingEnemyController"/>.
    /// Created at runtime (no prefab required).
    /// Destroys itself on player contact, on collision with any solid collider, or after
    /// its lifetime expires.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    public sealed class Projectile : MonoBehaviour
    {
        private int   _damage   = 1;
        private float _speed    = 5f;
        private Vector2 _direction = Vector2.right;
        private float _lifetime = 3f;

        private Rigidbody2D _rb;

        // ──────────────────────────────────────────────────────────────────────
        private void Awake()
        {
            _rb                          = GetComponent<Rigidbody2D>();
            _rb.gravityScale             = 0f;
            _rb.freezeRotation           = true;
            _rb.collisionDetectionMode   = CollisionDetectionMode2D.Continuous;
        }

        /// <summary>
        /// Initialise after adding the component.  Must be called before the
        /// projectile's first FixedUpdate.
        /// </summary>
        /// <param name="dirX">Horizontal direction: +1 = right, -1 = left.</param>
        /// <param name="damage">Damage dealt to the player on contact.</param>
        /// <param name="speed">Travel speed in Unity units per second.</param>
        /// <param name="lifetime">Seconds until auto-destroy.</param>
        public void Init(int dirX, int damage, float speed, float lifetime = 3f)
        {
            Init(Vector2.right * dirX, damage, speed, lifetime);
        }

        public void Init(Vector2 direction, int damage, float speed, float lifetime = 3f)
        {
            _direction = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector2.right;
            _damage  = damage;
            _speed   = speed;
            _lifetime = lifetime;
            Destroy(gameObject, _lifetime);
        }

        private void FixedUpdate()
        {
            _rb.linearVelocity = Game.GameController.ActorsFrozen ? Vector2.zero : _direction * _speed;
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (Game.GameController.ActorsFrozen) return;
            if (other.CompareTag("Player"))
            {
                Player.PlayerHealth.Instance?.TakeDamage(_damage);
                Destroy(gameObject);
            }
            else if (!other.isTrigger)
            {
                // Solid collider (wall, floor) — disappear
                Destroy(gameObject);
            }
        }
    }
}
