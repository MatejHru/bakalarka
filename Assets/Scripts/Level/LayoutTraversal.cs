using System.Collections.Generic;
using Player;
using UnityEngine;

namespace Level
{
    internal static class LayoutTraversal
    {
        internal static bool HasRoute(LevelLayout layout, Transform player)
        {
            var movement = player.GetComponent<PlayerMovement2D>();
            var body = player.GetComponent<Rigidbody2D>();
            if (movement == null || body == null) return true;
            Vector2 size = new Vector2(0.7f, 1.8f);
            foreach (var shape in player.GetComponents<Collider2D>())
            {
                if (shape.isTrigger) continue;
                Vector3 scale = shape.transform.lossyScale;
                Vector2 dimensions = shape switch
                {
                    CapsuleCollider2D capsule => capsule.size,
                    BoxCollider2D box => box.size,
                    _ => Vector2.zero
                };
                if (dimensions.y > 0.1f)
                    size = Vector2.Scale(dimensions, new Vector2(Mathf.Abs(scale.x), Mathf.Abs(scale.y)));
                else if (shape.bounds.size.y > 0.1f)
                    size = shape.bounds.size;
                break;
            }
            float halfWidth = Mathf.Max(0.25f, size.x * 0.5f);
            float height = Mathf.Max(1f, size.y);
            float gravity = Mathf.Max(1f, -Physics2D.gravity.y * body.gravityScale);
            float riseTime = movement.JumpSpeed / gravity;
            float apex = movement.JumpSpeed * riseTime * 0.5f;
            float fallGravity = Mathf.Max(1f, -movement.FallGravity(body));
            float speed = movement.MoveSpeed * 0.88f; // leave a margin for timing and physics steps
            var columns = new Dictionary<int, List<Vector3Int>>();
            foreach (var cell in layout.terrainCells)
            {
                if (!Clear(layout.terrainCells, cell.x + 0.5f, cell.y + 1.03f, halfWidth, height))
                    continue;
                if (!columns.TryGetValue(cell.x, out var surfaces))
                    columns[cell.x] = surfaces = new List<Vector3Int>();
                surfaces.Add(cell);
            }
            var pending = new Queue<Vector3Int>();
            var reached = new HashSet<Vector3Int>();
            int spawnX = Mathf.FloorToInt(layout.playerSpawn.x);
            if (!columns.TryGetValue(spawnX, out var starts)) return false;
            foreach (var cell in starts)
                if (Mathf.Abs(cell.y + 2f - layout.playerSpawn.y) < 0.5f && reached.Add(cell)) pending.Enqueue(cell);

            int maxHorizontal = Mathf.Clamp(Mathf.FloorToInt(speed * (riseTime + Mathf.Sqrt(2f * (apex + 4f) / fallGravity))), 1, 9);
            while (pending.Count > 0)
            {
                var from = pending.Dequeue();
                if (Mathf.Abs(from.x + 0.5f - layout.exitPosition.x) < 1.2f &&
                    Mathf.Abs(from.y + 1f - layout.exitPosition.y) < 1.1f) return true;

                for (int dx = -maxHorizontal; dx <= maxHorizontal; dx++)
                {
                    if (dx == 0 || !columns.TryGetValue(from.x + dx, out var landings)) continue;
                    foreach (var to in landings)
                    {
                        if (reached.Contains(to)) continue;
                        int dy = to.y - from.y;
                        bool step = Mathf.Abs(dx) == 1 && dy == 0;
                        if (!step && !CanJump(layout.terrainCells, from, to, halfWidth, height,
                                riseTime, apex, gravity, fallGravity, speed))
                            continue;
                        reached.Add(to);
                        pending.Enqueue(to);
                    }
                }
            }
            return false;
        }

        private static bool CanJump(HashSet<Vector3Int> terrain, Vector3Int from, Vector3Int to,
            float halfWidth, float height, float riseTime, float apex, float gravity, float fallGravity, float speed)
        {
            int rise = to.y - from.y;
            if (rise > apex - 0.35f || rise < -4) return false;
            float endTime = riseTime + Mathf.Sqrt(2f * (apex - rise) / fallGravity);
            float distance = Mathf.Abs(to.x - from.x);
            float travelTime = distance / speed;
            if (travelTime > endTime) return false;

            // Try immediate travel and a vertical start before moving over the edge.
            for (int profile = 0; profile < 2; profile++)
            {
                float delay = profile == 0 ? 0f : Mathf.Min(0.21f, endTime - travelTime);
                bool clear = true;
                int samples = Mathf.Max(1, Mathf.CeilToInt(endTime / 0.035f));
                for (int sample = 1; sample < samples; sample++)
                {
                    float time = endTime * sample / samples;
                    float moved = Mathf.Clamp((time - delay) * speed, 0f, distance);
                    float x = from.x + 0.5f + Mathf.Sign(to.x - from.x) * moved;
                    float arc = time < riseTime
                        ? gravity * (riseTime * time - 0.5f * time * time)
                        : apex - 0.5f * fallGravity * (time - riseTime) * (time - riseTime);
                    if (Clear(terrain, x, from.y + 1.03f + arc, halfWidth, height)) continue;
                    clear = false;
                    break;
                }
                if (clear) return true;
            }
            return false;
        }

        private static bool Clear(HashSet<Vector3Int> terrain, float centerX, float feet,
            float halfWidth, float height)
        {
            int left = Mathf.FloorToInt(centerX - halfWidth);
            int right = Mathf.FloorToInt(centerX + halfWidth);
            int bottom = Mathf.FloorToInt(feet);
            int top = Mathf.FloorToInt(feet + height - 0.03f);
            for (int x = left; x <= right; x++)
            for (int y = bottom; y <= top; y++)
                if (terrain.Contains(new Vector3Int(x, y, 0))) return false;
            return true;
        }
    }
}
