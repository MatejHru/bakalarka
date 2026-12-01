using System.Collections.Generic;
using UnityEngine;

namespace Gameplay
{
    internal sealed class TerrainProbe
    {
        private readonly ContactFilter2D _filter;
        private readonly List<RaycastHit2D> _hits = new List<RaycastHit2D>(8);

        public TerrainProbe(LayerMask layers)
        {
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(layers);
            _filter = filter;
        }

        public bool BlocksLine(Vector2 from, Vector2 to)
        {
            Physics2D.Linecast(from, to, _filter, _hits);
            return FirstTerrainHit().collider != null;
        }

        public RaycastHit2D SweepBox(Vector2 center, Vector2 size, Vector2 direction, float distance)
        {
            Physics2D.BoxCast(center, size, 0f, direction, _filter, _hits, distance);
            return FirstTerrainHit();
        }

        private RaycastHit2D FirstTerrainHit()
        {
            // The authored enemies share Ground with the tilemap. Their bodies are not level geometry.
            foreach (RaycastHit2D hit in _hits)
            {
                Collider2D collider = hit.collider;
                if (collider == null) continue;
                Rigidbody2D body = collider.attachedRigidbody;
                if (body != null && body.bodyType != RigidbodyType2D.Static) continue;
                if (collider.GetComponentInParent<ShootingEnemyController>() != null) continue;
                return hit;
            }
            return default;
        }
    }
}
