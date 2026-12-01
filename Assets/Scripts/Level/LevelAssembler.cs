using UnityEngine;
using UnityEngine.Tilemaps;

namespace Level
{
    /// <summary>
    /// Applies a <see cref="LevelBundle"/> to the Unity scene.
    ///
    /// Background: scales to fill screen and applies parallax via <see cref="ParallaxBackground"/>.
    ///
    /// Tiles: one generated terrain block is applied to one logical terrain tile.
    ///   - terrainTilemap contains both the floor and floating platforms.
    ///   - terrainBlockPPU controls how many pixels map to 1 Unity unit.
    ///   - A 256x128 texture at terrainBlockPPU=128 becomes exactly 2x1 Unity units.
    ///
    /// Sprites: player, enemies, pickups — white background removed by TextureUtils.
    ///
    /// Wire all references in the Inspector or via PlatformerSceneSetup.
    /// </summary>
    public class LevelAssembler : MonoBehaviour
    {
        [Header("Background")]
        public SpriteRenderer backgroundRenderer;

        [Header("Tilemaps")]
        public Tilemap terrainTilemap;

        [Header("Sprites")]
        [Tooltip("SpriteRenderer on the Player GameObject.")]
        public SpriteRenderer playerRenderer;

        [Tooltip("SpriteRenderers on every ground Enemy GameObject (share the same skin).")]
        public SpriteRenderer[] enemyRenderers;

        [Tooltip("SpriteRenderers on every FlyingEnemy GameObject (share the same skin).")]
        public SpriteRenderer[] flyingEnemyRenderers;

        [Tooltip("SpriteRenderers on every ShootingEnemy GameObject (share the same skin).")]
        public SpriteRenderer[] shootingEnemyRenderers;

        [Tooltip("Optional boss SpriteRenderer (uses enemy skin by default).")]
        public SpriteRenderer bossRenderer;

        [Tooltip("SpriteRenderers on every Pickup GameObject (share the same skin).")]
        public SpriteRenderer[] pickupRenderers;

        [Header("Pixels Per Unit")]
        [Tooltip("PPU for the background sprite (lower = larger visible area).")]
        public float backgroundPPU = 100f;

        [Tooltip("PPU for terrain block sprites. Usually equals generation resolution (e.g. 512).")]
        public float terrainBlockPPU = 512f;

        [Tooltip("PPU for character/pickup sprites. If character is 512px, PPU=256 makes it 2 units tall.")]
        public float spritePPU = 256f;

        // ── Runtime sprite/texture references ─────────────────────────────────
        private Sprite    _bgSprite;
        private Tile _terrainBodyTile, _terrainTopTile, _terrainLeftTile, _terrainRightTile, _terrainIslandTile;
        private readonly System.Collections.Generic.List<Sprite> _actorSprites = new();
        private Sprite    _playerSprite;
        private Sprite    _pickupSprite;
        private Texture2D _bgTex, _terrainTex, _playerTex, _pickupTex;

        private void Start()
        {
            EnsurePhysics(terrainTilemap, "Terrain");
            ApplyPlaceholderBackground();
        }

        /// <summary>Creates a simple sky-to-ground gradient so the screen is not black before AI loads.</summary>
        private void ApplyPlaceholderBackground()
        {
            if (backgroundRenderer == null || backgroundRenderer.sprite != null) return;

            const int W = 64, H = 32;
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;

            var skyTop    = new Color(0.28f, 0.52f, 0.82f);
            var skyBottom = new Color(0.55f, 0.72f, 0.90f);
            var gndTop    = new Color(0.22f, 0.48f, 0.14f);
            var gndBottom = new Color(0.14f, 0.30f, 0.09f);

            for (int y = 0; y < H; y++)
            {
                float t = (float)y / H;
                Color c = t > 0.25f
                    ? Color.Lerp(skyBottom, skyTop, (t - 0.25f) / 0.75f)
                    : Color.Lerp(gndBottom, gndTop, t / 0.25f);
                for (int x = 0; x < W; x++) tex.SetPixel(x, y, c);
            }
            tex.Apply();

            _bgTex    = tex;
            _bgSprite = ToSprite(tex, 16f);
            backgroundRenderer.sprite = _bgSprite;

            var parallax = backgroundRenderer.GetComponent<ParallaxBackground>();
            if (parallax != null) parallax.FitToScreen();
        }

        // ── Public API ────────────────────────────────────────────────────────

        public void ApplyBundle(LevelBundle bundle)
        {
            if (bundle == null)
            {
                Debug.LogWarning("[LevelAssembler] ApplyBundle called with null bundle.");
                return;
            }

            // Background — also triggers parallax rescale
            if (bundle.background != null && backgroundRenderer != null && bundle.background != _bgTex)
            {
                if (_bgSprite != null) Destroy(_bgSprite);
                _bgTex = bundle.background;
                _bgSprite = ToSprite(_bgTex, backgroundPPU);
                backgroundRenderer.sprite = _bgSprite;
                // Tell ParallaxBackground to refit the sprite to the current screen size
                var parallax = backgroundRenderer.GetComponent<ParallaxBackground>();
                if (parallax != null) parallax.FitToScreen();
            }

            // Single terrain texture — used for both floor and floating platforms.
            if (bundle.terrainTile != null && bundle.terrainTile != _terrainTex)
            {
                _terrainTex = bundle.terrainTile;
                ApplyTileTexture(terrainTilemap, _terrainTex, "Terrain");
            }

            // Player skin
            if (bundle.playerSkin != null && playerRenderer != null && bundle.playerSkin != _playerTex)
            {
                _playerTex = bundle.playerSkin;
                ReleaseOutlinedSprite(_playerSprite);
                _playerSprite = ToOutlinedSprite(_playerTex, 2f, new Color32(237, 220, 180, 191));
                playerRenderer.sprite = _playerSprite;
            }

            // Apply type-specific enemy skins
            ApplyActorSkin(bundle.groundEnemySkin, enemyRenderers);
            ApplyActorSkin(bundle.flyingEnemySkin, flyingEnemyRenderers);
            ApplyActorSkin(bundle.shootingEnemySkin, shootingEnemyRenderers);
            if (bossRenderer != null)
            {
                Texture2D skin = bundle.bossEnemySkin != null ? bundle.bossEnemySkin : bundle.groundEnemySkin;
                if (skin != null && (bossRenderer.sprite == null || bossRenderer.sprite.texture != skin))
                {
                    bossRenderer.sprite = ToSprite(skin, skin.height / (bundle.bossEnemySkin != null ? 3.2f : 2.6f));
                    _actorSprites.Add(bossRenderer.sprite);
                }
            }

            Game.GameSessionState.SetCurrentProjectileSkin(bundle.shootingProjectileSkin);
            // Pickup skins
            if (bundle.pickupSkin != null && pickupRenderers != null && bundle.pickupSkin != _pickupTex)
            {
                _pickupTex = bundle.pickupSkin;
                ReleaseOutlinedSprite(_pickupSprite);
                _pickupSprite = ToOutlinedSprite(_pickupTex, 1f, new Color32(255, 230, 150, 224));
                foreach (SpriteRenderer pr in pickupRenderers)
                    if (pr != null) pr.sprite = _pickupSprite;
            }
        }

        private void ApplyActorSkin(Texture2D texture, SpriteRenderer[] renderers)
        {
            if (texture == null || renderers == null) return;
            Sprite shared = null;
            foreach (var renderer in renderers)
            {
                if (renderer == null || (renderer.sprite != null && renderer.sprite.texture == texture)) continue;
                if (shared == null)
                {
                    shared = ToSprite(texture, texture.height / 1.8f);
                    _actorSprites.Add(shared);
                }
                renderer.sprite = shared;
            }
        }

        // ── Internal helpers ──────────────────────────────────────────────────

        /// <summary>
        /// Replace every logical terrain tile with a block sprite.
        /// The generated terrain texture is 128x128 and with terrainBlockPPU=128 it becomes
        /// exactly 1x1 Unity units, i.e. one block per tilemap cell.
        /// </summary>
        private void ApplyTileTexture(Tilemap tm, Texture2D tex, string label)
        {
            if (tm == null)
            {
                Debug.LogWarning($"[LevelAssembler] {label} tilemap not assigned!");
                return;
            }

            tex = CropTileTexture(tex);
            if (tex == null)
            {
                return;
            }

            ReleaseTerrainTiles();
            var cap = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false)
                { hideFlags = HideFlags.HideAndDontSave };
            Color32[] material = tex.GetPixels32();
            Color32[] surface = new Color32[material.Length];
            int width = tex.width;
            for (int y = 0; y < tex.height; y++)
            {
                float depth = (tex.height - 1 - y) / (float)tex.height;
                for (int x = 0; x < width; x++)
                {
                    int index = y * width + x;
                    Color source = material[index];
                    Color body = Color.Lerp(source, Color.black, 0.24f);
                    material[index] = (Color32)body;
                    // Contrast against both bright skies and dark caves, with a soft return to the body.
                    float falloff = 1f - Mathf.SmoothStep(0f, 1f, depth / 0.20f);
                    surface[index] = depth < 0.032f
                        ? (Color32)Color.Lerp(source, new Color(0.94f, 0.97f, 0.91f), 0.65f)
                        : (Color32)Color.Lerp(body, Color.Lerp(source, Color.white, 0.36f), falloff);
                }
            }

            tex.SetPixels32(material);
            tex.Apply(false);
            cap.SetPixels32(surface);
            cap.Apply(false);
            _terrainBodyTile = CreateTerrainTile(tex);
            _terrainTopTile = CreateTerrainTile(cap);
            _terrainLeftTile = CreateEdgeTile(cap, surface, true, false);
            _terrainRightTile = CreateEdgeTile(cap, surface, false, true);
            _terrainIslandTile = CreateEdgeTile(cap, surface, true, true);

            BoundsInt bounds = tm.cellBounds;
            foreach (Vector3Int pos in bounds.allPositionsWithin)
            {
                if (!tm.HasTile(pos)) continue;
                bool leftOpen = !tm.HasTile(pos + Vector3Int.left);
                bool rightOpen = !tm.HasTile(pos + Vector3Int.right);
                Tile face = tm.HasTile(pos + Vector3Int.up) ? _terrainBodyTile
                    : leftOpen && rightOpen ? _terrainIslandTile
                    : leftOpen ? _terrainLeftTile
                    : rightOpen ? _terrainRightTile : _terrainTopTile;
                tm.SetTile(pos, face);
            }

            tm.RefreshAllTiles();
            EnsurePhysics(tm, label);
        }

        private static Tile CreateEdgeTile(Texture2D cap, Color32[] normal, bool left, bool right)
        {
            var faces = (Color32[])normal.Clone();
            int width = cap.width;
            int edge = Mathf.Max(1, width / 11);
            for (int y = 0; y < cap.height; y++)
            for (int x = 0; x < edge; x++)
            {
                float depth = 1f - (float)x / edge;
                float shade = depth * Mathf.Lerp(0.58f, 0.08f, (float)y / cap.height);
                int index = y * width;
                if (left) faces[index + x] = Color.Lerp(faces[index + x], Color.black, shade);
                if (right) faces[index + width - 1 - x] = Color.Lerp(faces[index + width - 1 - x], Color.black, shade);
            }
            var texture = new Texture2D(width, cap.height, TextureFormat.RGBA32, false)
                { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixels32(faces);
            texture.Apply(false);
            return CreateTerrainTile(texture);
        }

        private static Tile CreateTerrainTile(Texture2D texture)
        {
            var tile = ScriptableObject.CreateInstance<Tile>();
            tile.hideFlags = HideFlags.HideAndDontSave;
            tile.sprite = MakeTileSprite(texture, texture.width);
            tile.colliderType = Tile.ColliderType.Sprite;
            return tile;
        }

        private void OnDestroy()
        {
            ReleaseTerrainTiles();
            ReleaseOutlinedSprite(_playerSprite);
            ReleaseOutlinedSprite(_pickupSprite);
            if (_bgSprite != null) Destroy(_bgSprite);
            foreach (var sprite in _actorSprites)
                if (sprite != null) Destroy(sprite);
        }

        private void ReleaseTerrainTiles()
        {
            foreach (Tile tile in new[] { _terrainBodyTile, _terrainTopTile, _terrainLeftTile, _terrainRightTile, _terrainIslandTile })
            {
                if (tile == null) continue;
                Destroy(tile.sprite.texture);
                Destroy(tile.sprite);
                Destroy(tile);
            }
            _terrainBodyTile = _terrainTopTile = _terrainLeftTile = _terrainRightTile = _terrainIslandTile = null;
        }

        private void EnsurePhysics(Tilemap tm, string label)
        {
            if (tm == null) return;

            var rb = tm.GetComponent<Rigidbody2D>();
            if (rb == null) { rb = tm.gameObject.AddComponent<Rigidbody2D>(); }
            rb.bodyType = RigidbodyType2D.Static;

            var tmCol = tm.GetComponent<TilemapCollider2D>();
            if (tmCol == null) { tmCol = tm.gameObject.AddComponent<TilemapCollider2D>(); }

            var compCol = tm.GetComponent<CompositeCollider2D>();
            if (compCol == null) { compCol = tm.gameObject.AddComponent<CompositeCollider2D>(); }

            tmCol.isTrigger          = false;
            tmCol.compositeOperation = Collider2D.CompositeOperation.Merge;
            compCol.isTrigger        = false;

            // Zero friction so player never sticks to tile edges or walls
            if (compCol.sharedMaterial == null)
            {
                var noFric = new PhysicsMaterial2D { friction = 0f, bounciness = 0f };
                noFric.hideFlags = HideFlags.HideAndDontSave;
                compCol.sharedMaterial = noFric;
            }

            // Fix tiles that have ColliderType.None (fall-through bug)
            BoundsInt bounds = tm.cellBounds;
            foreach (Vector3Int pos in bounds.allPositionsWithin)
            {
                if (!tm.HasTile(pos)) continue;
                var existing = tm.GetTile(pos) as Tile;
                if (existing != null && existing.colliderType == Tile.ColliderType.None)
                {
                    var fixed2 = ScriptableObject.CreateInstance<Tile>();
                    fixed2.hideFlags    = HideFlags.HideAndDontSave;
                    fixed2.sprite       = tm.GetSprite(pos);
                    fixed2.color        = tm.GetColor(pos);
                    fixed2.colliderType = Tile.ColliderType.Sprite;
                    tm.SetTile(pos, fixed2);
                }
            }

            tm.RefreshAllTiles();
            tmCol.enabled = false;
            tmCol.enabled = true;
            compCol.GenerateGeometry();
            Physics2D.SyncTransforms();
        }

        // ── Texture helpers ───────────────────────────────────────────────────

        /// <summary>
        /// Crops the centre-bottom region of the AI terrain image and returns a square
        /// Texture2D suitable for side-view block tiling.
        /// Uses a RenderTexture GPU blit so it works even when the source is non-readable.
        /// </summary>
        private static Texture2D CropTileTexture(Texture2D src)
        {
            if (src == null) return null;

            int outSize = Mathf.Clamp(Mathf.Min(src.width, src.height), 128, 512);

            // Use the full source area (or a centered square if non-square).
            // Previous aggressive zoom crop produced repeated artifacts from tiny source regions.
            float uScale = (float)outSize / Mathf.Max(1, src.width);
            float vScale = (float)outSize / Mathf.Max(1, src.height);
            float uOff = (1f - uScale) * 0.5f;
            float vOff = (1f - vScale) * 0.5f;

            var rt     = RenderTexture.GetTemporary(outSize, outSize, 0, RenderTextureFormat.ARGB32);
            var prevRt = RenderTexture.active;
            RenderTexture.active = rt;

            Graphics.Blit(src, rt, new Vector2(uScale, vScale), new Vector2(uOff, vOff));

            var result = new Texture2D(outSize, outSize, TextureFormat.RGBA32, false);
            result.hideFlags  = HideFlags.HideAndDontSave;
            result.ReadPixels(new Rect(0, 0, outSize, outSize), 0, 0);
            result.Apply();

            RenderTexture.active = prevRt;
            RenderTexture.ReleaseTemporary(rt);

            result = BuildReadableBlockTile(result);

            // Smooth out seams: blend 1px borders against opposite sides.
            SoftenTileSeams(result);

            result.filterMode = FilterMode.Point;
            result.wrapMode   = TextureWrapMode.Repeat;
            return result;
        }

        private static Texture2D BuildReadableBlockTile(Texture2D source)
        {
            if (source == null || !source.isReadable) return source;

            int s = source.width;
            Color[] px = source.GetPixels();

            // Ensure all pixels are fully opaque — terrain tiles must not have alpha gaps.
            for (int i = 0; i < px.Length; i++)
            {
                Color c = px[i];
                px[i] = new Color(c.r, c.g, c.b, 1f);
            }

            source.SetPixels(px);
            source.Apply(false, false);
            source.filterMode = FilterMode.Bilinear;
            source.wrapMode   = TextureWrapMode.Repeat;
            return source;
        }

        private static Color AverageRegion(Texture2D tex, float u0, float v0, float u1, float v1)
        {
            int w = tex.width;
            int h = tex.height;
            int x0 = Mathf.Clamp(Mathf.FloorToInt(u0 * (w - 1)), 0, w - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(v0 * (h - 1)), 0, h - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(u1 * (w - 1)), x0, w - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt(v1 * (h - 1)), y0, h - 1);

            float r = 0f, g = 0f, b = 0f;
            int count = 0;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    Color c = tex.GetPixel(x, y);
                    r += c.r; g += c.g; b += c.b;
                    count++;
                }
            }

            if (count <= 0) return new Color(0.4f, 0.35f, 0.3f, 1f);
            return new Color(r / count, g / count, b / count, 1f);
        }

        internal static bool IsWeakTerrainTexture(Texture2D tex)
        {
            if (tex == null || !tex.isReadable) return true;

            Color32[] px = tex.GetPixels32();
            if (px == null || px.Length == 0) return true;

            Color32 first = px[0];
            bool allSame = true;
            int minR = 255, minG = 255, minB = 255;
            int maxR = 0, maxG = 0, maxB = 0;
            int nearWhite = 0;

            for (int i = 0; i < px.Length; i++)
            {
                Color32 c = px[i];
                if (c.r != first.r || c.g != first.g || c.b != first.b) allSame = false;
                if (c.r < minR) minR = c.r; if (c.r > maxR) maxR = c.r;
                if (c.g < minG) minG = c.g; if (c.g > maxG) maxG = c.g;
                if (c.b < minB) minB = c.b; if (c.b > maxB) maxB = c.b;
                if (c.r >= 242 && c.g >= 242 && c.b >= 242) nearWhite++;
            }

            if (allSame) return true;

            int channelRange = (maxR - minR) + (maxG - minG) + (maxB - minB);
            if (channelRange < 30) return true;

            // If a terrain tile is mostly white, SD likely returned an isolated object on white bg.
            // Threshold raised to 0.45 so light-coloured themes (sand, snow, stone, marble)
            // are not incorrectly rejected and replaced with the fallback tile.
            float whiteRatio = (float)nearWhite / px.Length;
            if (whiteRatio > 0.45f) return true;

            if (HasIsolatedTerrainShape(tex))
                return true;

            if (HasNonRepeatingStructure(tex)) return true;

            // Reject photo-like terrain scenes (horizon bands / strong top-vs-bottom split).
            if (LooksLikeSceneTexture(tex)) return true;

            return false;
        }

        private static bool HasNonRepeatingStructure(Texture2D texture)
        {
            const int size = 64;
            var samples = new Color[size, size];
            var pixels = texture.GetPixels32();
            int width = texture.width, height = texture.height;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int firstX = x * width / size, firstY = y * height / size;
                int lastX = Mathf.Max(firstX + 1, (x + 1) * width / size);
                int lastY = Mathf.Max(firstY + 1, (y + 1) * height / size);
                Color sum = Color.clear;
                for (int sy = firstY; sy < lastY; sy++)
                for (int sx = firstX; sx < lastX; sx++)
                    sum += (Color)pixels[sy * width + sx];
                samples[x, y] = sum / ((lastX - firstX) * (lastY - firstY));
            }

            float seam = 0f;
            for (int i = 2; i < size - 2; i++)
                seam += ColorDistance(samples[1, i], samples[size - 2, i]) +
                    ColorDistance(samples[i, 1], samples[i, size - 2]);
            if (seam / (6 * (size - 4)) > 0.20f) return true;

            for (int axis = 0; axis < 2; axis++)
            for (int position = 8; position < size - 8; position++)
            {
                // Long, very high-contrast architecture edges are typical of windows or doors.
                float strength = 0f;
                int pronounced = 0;
                for (int i = 5; i < size - 5; i++)
                {
                    float difference = axis == 0
                        ? ColorDistance(samples[position - 2, i], samples[position + 2, i])
                        : ColorDistance(samples[i, position - 2], samples[i, position + 2]);
                    strength += difference;
                    if (difference > 0.36f) pronounced++;
                }
                if (strength / (3 * (size - 10)) > 0.29f && pronounced > (size - 10) * 0.56f)
                    return true;
            }
            return false;
        }

        private static bool HasIsolatedTerrainShape(Texture2D tex)
        {
            Color center = AverageRegion(tex, 0.40f, 0.40f, 0.60f, 0.60f);
            Color a = AverageRegion(tex, 0.02f, 0.02f, 0.16f, 0.16f);
            Color b = AverageRegion(tex, 0.84f, 0.02f, 0.98f, 0.16f);
            Color c = AverageRegion(tex, 0.02f, 0.84f, 0.16f, 0.98f);
            Color d = AverageRegion(tex, 0.84f, 0.84f, 0.98f, 0.98f);
            Color corners = (a + b + c + d) * 0.25f;
            float centerDistance = ColorDistance(center, corners);
            float lightDifference = Mathf.Abs(center.grayscale - corners.grayscale);
            if (centerDistance > 0.58f && lightDifference > 0.16f)
                return true;
            float cornerVariation = (ColorDistance(a, corners) + ColorDistance(b, corners) +
                ColorDistance(c, corners) + ColorDistance(d, corners)) * 0.25f;
            if (centerDistance > 0.54f && cornerVariation < 0.22f && centerDistance > 3.2f * cornerVariation)
                return true;

            if (!HasDecorativeSymmetry(tex))
                return false;
            if (centerDistance > 0.38f && lightDifference > 0.12f)
                return true;

            // Round swatches and frames can have nearly the same color in the middle and corners.
            Color rim = (AverageRegion(tex, 0.175f, 0.445f, 0.285f, 0.555f) +
                         AverageRegion(tex, 0.715f, 0.445f, 0.825f, 0.555f) +
                         AverageRegion(tex, 0.445f, 0.175f, 0.555f, 0.285f) +
                         AverageRegion(tex, 0.445f, 0.715f, 0.555f, 0.825f)) * 0.25f;
            return centerDistance < 0.22f && ColorDistance(rim, center) > 0.36f &&
                   ColorDistance(rim, corners) > 0.36f;
        }

        private static float ColorDistance(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);
        }

        private static bool HasDecorativeSymmetry(Texture2D tex)
        {
            if (tex == null || !tex.isReadable) return false;

            Color32[] px = tex.GetPixels32();
            int w = tex.width;
            int h = tex.height;
            int step = Mathf.Clamp(Mathf.Min(w, h) / 64, 2, 8);

            float horiz = AverageMirrorColorDistance(px, w, h, step, mode: 0);
            float vert  = AverageMirrorColorDistance(px, w, h, step, mode: 1);
            float rot90 = AverageMirrorColorDistance(px, w, h, step, mode: 2);

            // Lower sensitivity so natural repeating grain does not get treated as decorative motif.
            return horiz < 56f || vert < 56f || rot90 < 52f;
        }

        private static bool LooksLikeSceneTexture(Texture2D tex)
        {
            if (tex == null || !tex.isReadable) return false;

            Color top = AverageRegion(tex, 0f, 0f, 1f, 0.22f);
            Color mid = AverageRegion(tex, 0f, 0.39f, 1f, 0.61f);
            Color bot = AverageRegion(tex, 0f, 0.78f, 1f, 1f);

            float topMid = Mathf.Abs(top.r - mid.r) + Mathf.Abs(top.g - mid.g) + Mathf.Abs(top.b - mid.b);
            float midBot = Mathf.Abs(mid.r - bot.r) + Mathf.Abs(mid.g - bot.g) + Mathf.Abs(mid.b - bot.b);
            float topBot = Mathf.Abs(top.r - bot.r) + Mathf.Abs(top.g - bot.g) + Mathf.Abs(top.b - bot.b);

            // Broad horizontal scene split (sky/terrain or foreground/background).
            if (topBot > 0.52f && (topMid > 0.20f || midBot > 0.20f))
                return true;

            // Horizon-like low-variance row with strong vertical jump.
            return HasHorizonLikeRow(tex);
        }

        private static bool HasHorizonLikeRow(Texture2D tex)
        {
            if (tex == null || !tex.isReadable) return false;

            Color32[] px = tex.GetPixels32();
            int w = tex.width;
            int h = tex.height;
            if (w < 32 || h < 16) return false;

            float[] lum = new float[h];
            float[] var = new float[h];

            for (int y = 0; y < h; y++)
            {
                float sum = 0f;
                float sum2 = 0f;
                for (int x = 0; x < w; x++)
                {
                    Color32 c = px[y * w + x];
                    float l = (0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b) / 255f;
                    sum += l;
                    sum2 += l * l;
                }
                float mean = sum / w;
                lum[y] = mean;
                var[y] = Mathf.Max(0f, (sum2 / w) - (mean * mean));
            }

            int start = Mathf.FloorToInt(h * 0.18f);
            int end = Mathf.CeilToInt(h * 0.82f);
            for (int y = start; y < end - 1; y++)
            {
                float jump = Mathf.Abs(lum[y + 1] - lum[y]);
                if (jump > 0.08f && var[y] < 0.0035f)
                    return true;
            }

            return false;
        }

        private static float AverageMirrorColorDistance(Color32[] px, int w, int h, int step, int mode)
        {
            int total = 0;
            long sum = 0;

            for (int y = 0; y < h; y += step)
            {
                for (int x = 0; x < w; x += step)
                {
                    int mx = x;
                    int my = y;

                    if (mode == 0)
                    {
                        mx = w - 1 - x;
                    }
                    else if (mode == 1)
                    {
                        my = h - 1 - y;
                    }
                    else
                    {
                        // 90-degree rotational match around center.
                        mx = w - 1 - y;
                        my = x;
                        if (mx < 0 || mx >= w || my < 0 || my >= h) continue;
                    }

                    int i0 = y * w + x;
                    int i1 = my * w + mx;
                    Color32 a = px[i0];
                    Color32 b = px[i1];
                    sum += Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);
                    total++;
                }
            }

            if (total <= 0) return 255f;
            return (float)sum / total;
        }

        private static void SoftenTileSeams(Texture2D tex)
        {
            if (tex == null || !tex.isReadable) return;
            int w = tex.width;
            int h = tex.height;
            if (w < 4 || h < 4) return;

            Color32[] px = tex.GetPixels32();

            for (int y = 0; y < h; y++)
            {
                int left = y * w;
                int right = y * w + (w - 1);
                Color32 blended = Color32.Lerp(px[left], px[right], 0.5f);
                px[left] = blended;
                px[right] = blended;
            }

            for (int x = 0; x < w; x++)
            {
                int bottom = x;
                int top = (h - 1) * w + x;
                Color32 blended = Color32.Lerp(px[bottom], px[top], 0.5f);
                px[bottom] = blended;
                px[top] = blended;
            }

            tex.SetPixels32(px);
            tex.Apply(false, false);
        }

        internal static Texture2D BuildFallbackTerrainTile(int size, Texture2D source, string theme, string palette, string material, int runSeed)
        {
            int s = Mathf.Clamp(size, 64, 512);
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Point;

            Color themeA = ThemeColorFromString(theme, 0.45f, 0.40f, 0);
            Color themeB = ThemeColorFromString(theme, 0.35f, 0.58f, 1);
            Color themeAccent = ThemeColorFromString(theme, 0.62f, 0.78f, 2);

            Color baseA = themeA;
            Color baseB = themeB;
            Color accent = themeAccent;

            if (AI.TextureUtils.TryPalette(palette, out Color a, out Color b))
            {
                baseA = Color.Lerp(b, Color.black, 0.38f);
                baseB = Color.Lerp(a, Color.white, 0.12f);
                accent = Color.Lerp(a, Color.white, 0.35f);
            }
            else if (source != null && source.isReadable)
            {
                Color avg = AverageRegion(source, 0f, 0f, 1f, 1f);
                Color center = AverageRegion(source, 0.30f, 0.30f, 0.70f, 0.70f);
                Color.RGBToHSV(avg, out _, out float sat, out _);

                if (sat < 0.12f)
                {
                    // Source is too gray/washed out — keep strong theme palette.
                    baseA = themeA;
                    baseB = themeB;
                    accent = themeAccent;
                }
                else
                {
                    baseA = Color.Lerp(themeA, Color.Lerp(avg, Color.black, 0.30f), 0.70f);
                    baseB = Color.Lerp(themeB, Color.Lerp(avg, Color.white, 0.18f), 0.70f);
                    accent = Color.Lerp(themeAccent, Color.Lerp(center, avg, 0.45f), 0.65f);
                }

                baseA.a = baseB.a = accent.a = 1f;
            }

            string materialName = (material ?? "").ToLowerInvariant();
            bool grain = materialName.Contains("wood") || materialName.Contains("bark") || materialName.Contains("plank");
            float offset = (runSeed & 65535) * 0.013f;
            var pixels = new Color32[s * s];
            for (int y = 0; y < s; y++)
            {
                float v = (float)y / s;
                for (int x = 0; x < s; x++)
                {
                    float u = (float)x / s;
                    float warp = Mathf.PerlinNoise(u * 4f + offset, v * 4f + 2.7f);
                    float bands = Mathf.PerlinNoise(u * (grain ? 24f : 7f) + warp * 1.8f,
                        v * (grain ? 2.2f : 7f) + offset);
                    float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((bands * 0.72f + warp * 0.28f - 0.20f) * 1.5f));
                    Color c = Color.Lerp(baseA, baseB, t);
                    if (bands > 0.73f) c = Color.Lerp(c, accent, 0.20f);
                    pixels[y * s + x] = c;
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false);
            SoftenTileSeams(tex);
            return tex;
        }

        private static Color ThemeColorFromString(string theme, float saturation, float value, int salt)
        {
            string t = string.IsNullOrWhiteSpace(theme) ? "fantasy" : theme.Trim().ToLowerInvariant();
            int hash = Mathf.Abs((t + "|" + salt).GetHashCode());
            float hue = (hash % 360) / 360f;
            return Color.HSVToRGB(hue, Mathf.Clamp01(saturation), Mathf.Clamp01(value));
        }

        // ── Sprite helpers ────────────────────────────────────────────────────

        private static Sprite ToOutlinedSprite(Texture2D source, float worldHeight, Color32 rim)
        {
            Color32[] original = source.GetPixels32();
            int radius = Mathf.Clamp(Mathf.RoundToInt(source.height * 0.009f), 1, 4);
            int width = source.width + radius * 2;
            int height = source.height + radius * 2;
            var pixels = new Color32[width * height];
            for (int y = 0; y < source.height; y++)
            for (int x = 0; x < source.width; x++)
            {
                Color32 pixel = original[y * source.width + x];
                int center = (y + radius) * width + x + radius;
                if (pixel.a < 128) continue;
                for (int dy = -radius; dy <= radius; dy++)
                for (int dx = -radius; dx <= radius; dx++)
                    if (dx * dx + dy * dy <= radius * radius)
                        pixels[center + dy * width + dx] = rim;
            }
            for (int y = 0; y < source.height; y++)
            for (int x = 0; x < source.width; x++)
            {
                int index = (y + radius) * width + x + radius;
                Color32 pixel = original[y * source.width + x];
                if (pixel.a >= 42) pixels[index] = pixel;
            }
            var outlined = new Texture2D(width, height, TextureFormat.RGBA32, false)
                { hideFlags = HideFlags.HideAndDontSave };
            outlined.SetPixels32(pixels);
            outlined.Apply(false);
            return ToSprite(outlined, source.height / worldHeight);
        }

        private static void ReleaseOutlinedSprite(Sprite sprite)
        {
            if (sprite == null) return;
            Destroy(sprite.texture);
            Destroy(sprite);
        }

        /// <summary>Generic sprite — bilinear, clamped (for background and character sprites).</summary>
        private static Sprite ToSprite(Texture2D tex, float ppu)
        {
            if (tex == null) return null;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode   = TextureWrapMode.Clamp;
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                   new Vector2(0.5f, 0.5f), ppu);
            // Prevent Unity's asset GC from silently destroying runtime sprites
            // (root cause of the "background disappears then tiles vanish" glitch).
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }

        /// <summary>
        /// Tile sprite — point filter, repeat wrap.
        /// Setting ppu = texture pixel width makes 1 tile cell = 1 full texture image.
        /// </summary>
        private static Sprite MakeTileSprite(Texture2D tex, float ppu)
        {
            if (tex == null) return null;
            tex.filterMode = FilterMode.Point;
            tex.wrapMode   = TextureWrapMode.Repeat;
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                   new Vector2(0.5f, 0.5f), ppu);
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }

        /// <summary>
        /// Rebuild the terrain tilemap's physics colliders after the level generator
        /// has placed new tiles. Called by <see cref="Game.GameController"/> immediately
        /// after <see cref="Level.LevelGenerator.Generate"/>.
        /// </summary>
        public void RebuildColliders() => EnsurePhysics(terrainTilemap, "Terrain");
    }
}
