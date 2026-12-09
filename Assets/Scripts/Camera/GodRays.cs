using NSMB.Entities.Player;
using Photon.Deterministic;
using Quantum;
using UnityEngine;
using UnityEngine.Rendering;

namespace NSMB.Cameras {
    /// <summary>
    /// God rays blocked by the stage: a light map of the whole level, computed from the solid tiles (blocks and
    /// platforms with collisions). Every point of the air is lit if the line toward the sun doesn't go through a block,
    /// in the shade otherwise, so light shafts pass between the blocks and shadows stretch behind them. Blocks get
    /// darker the deeper they are under the surface. Shown as world-space quads (light added, shade blended) plus
    /// a glowing sun; copies on both sides for looping levels. Recomputed when the blocks change.
    /// </summary>
    public unsafe class GodRays : MonoBehaviour {

        private const float Texel = 0.25f;     // world units per light-map texel (half a tile)
        private const int MaxSize = 640;       // texels, per side
        private const int SortingOrder = 54;   // under the atmosphere (55) and the hit effects (60)

        public Color LightColor = new(1f, 0.88f, 0.6f, 0.4f);   // alpha = strength
        public Color ShadeColor = new(0.15f, 0.06f, 0.25f, 0.45f);
        public float SunX = 0.4f;                                 // 0..1 across the stage

        private Texture2D lightTexture, shadeTexture;
        private readonly GameObject[] copies = new GameObject[3];
        private MeshRenderer[] lightRenderers = new MeshRenderer[3], shadeRenderers = new MeshRenderer[3];
        private MeshRenderer sun;
        private MaterialPropertyBlock block;
        private long tilesHash = long.MinValue;
        private float nextCheck;
        private Vector2 origin, size;
        private Vector2 sunPosition;
        private float levelWidth;
        private bool wrapping, built, covered;

        public static GodRays Create(Transform parent) {
            GameObject root = new("GodRays");
            root.transform.SetParent(parent, false);
            GodRays rays = root.AddComponent<GodRays>();
            rays.block = new MaterialPropertyBlock();
            return rays;
        }

        public void SetMood(Color light, Color shade, float sunX) {
            LightColor = light;
            ShadeColor = shade;
            if (!Mathf.Approximately(SunX, sunX)) {
                SunX = sunX;
                tilesHash = long.MinValue; // sun moved: recompute
            }
        }

        public void LateUpdate() {
            QuantumGame game = QuantumRunner.DefaultGame;
            Frame f = game?.Frames?.Predicted;
            if (f == null || f.Map == null || f.StageTiles == null || !f.TryFindAsset(f.Map.UserAsset, out VersusStageData stage)) {
                SetVisible(false);
                return;
            }

            // Blocks changed (broken, refreshed...)? Checked twice a second
            if (Time.unscaledTime >= nextCheck) {
                nextCheck = Time.unscaledTime + 1f;
                long hash = HashTiles(f);
                if (hash != tilesHash) {
                    tilesHash = hash;
                    Build(f, stage);
                }
            }
            if (!built) {
                SetVisible(false);
                return;
            }
            SetVisible(true);

            // Gentle breathing of the light
            float breathe = 0.85f + 0.15f * Mathf.Sin(Time.time * 0.8f);
            Color light = LightColor;
            light.a *= breathe * (covered ? 0.7f : 1f);
            Color shadeColor = ShadeColor;
            shadeColor.a *= covered ? 0.35f : 1f;
            for (int i = 0; i < copies.Length; i++) {
                if (!copies[i]) {
                    continue;
                }
                // Only the real level: on looping levels the scroll camera already shows the other side (copies would
                // be seen twice by the two cameras and double the light on part of the screen)
                bool used = i == 0;
                copies[i].SetActive(used);
                SetColor(lightRenderers[i], light);
                SetColor(shadeRenderers[i], shadeColor);
            }
            if (sun) {
                // Soft glow peeking in at the top of the view (no HDR boost: the bloom would turn it into a white blob)
                sun.gameObject.SetActive(!covered);
                Color sunColor = new(LightColor.r, LightColor.g, LightColor.b, Mathf.Clamp01(LightColor.a * 1.2f) * breathe);
                SetColor(sun, sunColor);
                sun.transform.localScale = Vector3.one * (7f + Mathf.Sin(Time.time * 1.3f) * 0.3f);
            }
        }

        private void SetVisible(bool visible) {
            foreach (GameObject copy in copies) {
                if (copy && copy.activeSelf != visible && !visible) {
                    copy.SetActive(false);
                }
            }
            if (sun && sun.gameObject.activeSelf != visible) {
                sun.gameObject.SetActive(visible);
            }
        }

        private static long HashTiles(Frame f) {
            long hash = 17;
            var tiles = f.StageTiles;
            for (int i = 0; i < f.StageTilesLength; i++) {
                hash = hash * 31 + tiles[i].Tile.Id.Value;
            }
            return hash ^ f.StageTilesLength;
        }

        // ---- Light map ----

        private void Build(Frame f, VersusStageData stage) {
            int tilesX = stage.TileDimensions.X, tilesY = stage.TileDimensions.Y;
            if (tilesX <= 0 || tilesY <= 0) {
                built = false;
                return;
            }
            Vector2 worldMin = stage.StageWorldMin.ToUnityVector2();
            Vector2 worldMax = stage.StageWorldMax.ToUnityVector2();
            wrapping = stage.IsWrappingLevel;
            levelWidth = worldMax.x - worldMin.x;

            // Solid tiles (blocks and platforms with collisions)
            bool[] solid = new bool[tilesX * tilesY];
            for (int y = 0; y < tilesY; y++) {
                for (int x = 0; x < tilesX; x++) {
                    StageTileInstance tile = stage.GetTileRelative(f, new IntVector2(x, y));
                    solid[x + y * tilesX] = tile.Tile.IsValid && f.TryFindAsset(tile.Tile, out StageTile stageTile) && tile.HasWorldPolygons(stageTile);
                }
            }

            // Area covered: the stage plus what the camera can see around it. Free cameras (Smash maps go up to
            // +-1000) are capped, the light stays continuous because it's computed the same way out there.
            float camMinX = stage.CameraMinPosition.X.AsFloat, camMaxX = stage.CameraMaxPosition.X.AsFloat;
            float camMinY = stage.CameraMinPosition.Y.AsFloat, camMaxY = stage.CameraMaxPosition.Y.AsFloat;
            float areaMinX = worldMin.x, areaWidth = levelWidth;
            if (!wrapping) {
                float padX = Mathf.Clamp(Mathf.Max(worldMin.x - camMinX, camMaxX - worldMax.x), 0, 40) + 12;
                areaMinX = worldMin.x - padX;
                areaWidth = levelWidth + padX * 2;
            }
            float minY = Mathf.Max(Mathf.Min(worldMin.y, camMinY) - 8, worldMin.y - 30);
            float viewTop = Mathf.Min(camMaxY + 4f, worldMax.y + 30);  // top of the view = camera max + half its height
            float sunY = Mathf.Max(worldMax.y, viewTop) + 2f;           // sun above everything the camera can show
            float maxY = sunY;
            float texel = Texel;
            int w = Mathf.CeilToInt(areaWidth / texel), h = Mathf.CeilToInt((maxY - minY) / texel);
            if (w > MaxSize || h > MaxSize) {
                texel *= Mathf.Max(w, h) / (float) MaxSize;
                w = Mathf.CeilToInt(areaWidth / texel);
                h = Mathf.CeilToInt((maxY - minY) / texel);
            }
            origin = new Vector2(areaMinX, minY);
            float texelX = areaWidth / w; // exactly the area width: no overlap at the loop seam
            size = new Vector2(areaWidth, h * texel);
            sunPosition = new Vector2(worldMin.x + levelWidth * SunX, sunY);

            bool Solid(float wx, float wy) {
                int tx = Mathf.FloorToInt((wx - worldMin.x) / 0.5f);
                int ty = Mathf.FloorToInt((wy - worldMin.y) / 0.5f);
                if (ty < 0 || ty >= tilesY) {
                    return false;
                }
                if (wrapping) {
                    tx = ((tx % tilesX) + tilesX) % tilesX;
                } else if (tx < 0 || tx >= tilesX) {
                    return false;
                }
                return solid[tx + ty * tilesX];
            }

            // Covered level (cave, castle...): most columns have a ceiling near the top of the view. No visible sun
            // there, and softer light / shade (light only comes in through the gaps of the ceiling)
            int coveredColumns = 0;
            for (int x = 0; x < tilesX; x++) {
                for (float wy = viewTop - 3f; wy <= viewTop; wy += 0.5f) {
                    if (Solid(worldMin.x + (x + 0.5f) * 0.5f, wy)) {
                        coveredColumns++;
                        break;
                    }
                }
            }
            covered = coveredColumns > tilesX * 0.4f;

            float[] light = new float[w * h];
            float[] shade = new float[w * h];
            // Directional sun (parallel rays, like a far away sun): same light everywhere along a ray, so the light
            // map is seamless across the loop of wrapping levels. The sun leans left or right depending on SunX.
            float slope = (SunX - 0.5f) * 1.2f;                 // x offset per unit of height, toward the sun
            Vector2 dir = new Vector2(slope, 1f).normalized;
            // Shafts: whole number of them across the level so the pattern loops exactly
            int shafts = Mathf.Max(3, Mathf.RoundToInt(levelWidth / 3.5f));
            float heightRange = Mathf.Max(1f, maxY - minY);
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    Vector2 p = origin + new Vector2((x + 0.5f) * texelX, (y + 0.5f) * texel);
                    int index = x + y * w;
                    if (Solid(p.x, p.y)) {
                        // Inside a block: darker the deeper under the surface
                        int depth = 0;
                        while (depth < 8 && Solid(p.x, p.y + (depth + 1) * 0.5f)) {
                            depth++;
                        }
                        shade[index] = Mathf.Clamp01(depth / 8f) * 0.6f;
                        continue;
                    }
                    // March toward the sun: blocked = in the shade
                    bool blocked = false;
                    for (float s = 0.3f; ; s += 0.35f) {
                        Vector2 q = p + dir * s;
                        if (q.y > worldMax.y) {
                            break; // above all the blocks
                        }
                        if (Solid(q.x, q.y)) {
                            blocked = true;
                            break;
                        }
                    }
                    if (blocked) {
                        shade[index] = 1;
                        continue;
                    }
                    // Lit: shafts along the light direction, brighter toward the top
                    float u = (p.x - p.y * slope - worldMin.x) / levelWidth; // same value along a ray, loops every 1
                    float phase = u * Mathf.PI * 2f;
                    float streak = 0.12f + 0.88f * Mathf.Pow(Mathf.Abs(Mathf.Sin(phase * shafts * 0.5f + Mathf.Sin(phase * 3f) * 1.5f)), 3);
                    float top = Mathf.Clamp01((p.y - minY) / heightRange);
                    light[index] = streak * (0.3f + 0.7f * top * top);
                    if (!wrapping) {
                        // Soft fade on the far sides of the area: never a hard edge, even with a free camera
                        float edge = Mathf.Min(p.x - areaMinX, areaMinX + areaWidth - p.x);
                        light[index] *= Mathf.SmoothStep(0, 1, edge / 10f);
                    }
                }
            }

            // Soft edges
            Blur(light, w, h, 2, wrapping);
            Blur(shade, w, h, 2, wrapping);

            lightTexture = Fill(lightTexture, w, h, light);
            shadeTexture = Fill(shadeTexture, w, h, shade);
            EnsureQuads();
            for (int i = 0; i < copies.Length; i++) {
                float offset = i == 0 ? 0 : i == 1 ? -levelWidth : levelWidth;
                copies[i].transform.position = new Vector3(origin.x + size.x * 0.5f + offset, origin.y + size.y * 0.5f, -0.5f);
                lightRenderers[i].transform.localScale = new Vector3(size.x, size.y, 1);
                shadeRenderers[i].transform.localScale = new Vector3(size.x, size.y, 1);
                lightRenderers[i].sharedMaterial = SmashVfx.GetMaterial(lightTexture, true);
                shadeRenderers[i].sharedMaterial = SmashVfx.GetMaterial(shadeTexture, false);
            }
            sun.transform.position = new Vector3(sunPosition.x, sunPosition.y, -0.6f);
            built = true;
        }

        private static void Blur(float[] values, int w, int h, int radius, bool wrapX) {
            float[] temp = new float[values.Length];
            // Horizontal
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    float sum = 0;
                    int count = 0;
                    for (int k = -radius; k <= radius; k++) {
                        int xx = x + k;
                        if (wrapX) {
                            xx = ((xx % w) + w) % w;
                        } else if (xx < 0 || xx >= w) {
                            continue;
                        }
                        sum += values[xx + y * w];
                        count++;
                    }
                    temp[x + y * w] = sum / count;
                }
            }
            // Vertical
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    float sum = 0;
                    int count = 0;
                    for (int k = -radius; k <= radius; k++) {
                        int yy = y + k;
                        if (yy < 0 || yy >= h) {
                            continue;
                        }
                        sum += temp[x + yy * w];
                        count++;
                    }
                    values[x + y * w] = sum / count;
                }
            }
        }

        private static Texture2D Fill(Texture2D texture, int w, int h, float[] alpha) {
            if (!texture || texture.width != w || texture.height != h) {
                if (texture) {
                    Destroy(texture);
                }
                texture = new Texture2D(w, h, TextureFormat.RGBA32, false) {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    name = "GodRays",
                };
            }
            Color32[] pixels = new Color32[w * h];
            for (int i = 0; i < pixels.Length; i++) {
                pixels[i] = new Color32(255, 255, 255, (byte) Mathf.RoundToInt(Mathf.Clamp01(alpha[i]) * 255));
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        private void EnsureQuads() {
            for (int i = 0; i < copies.Length; i++) {
                if (copies[i]) {
                    continue;
                }
                copies[i] = new GameObject("LightMap" + i);
                copies[i].transform.SetParent(transform, false);
                shadeRenderers[i] = Quad("Shade", copies[i].transform, SortingOrder);
                lightRenderers[i] = Quad("Light", copies[i].transform, SortingOrder + 0);
                lightRenderers[i].transform.localPosition = new Vector3(0, 0, -0.01f);
            }
            if (!sun) {
                sun = Quad("Sun", transform, SortingOrder);
                sun.sharedMaterial = SmashVfx.GetMaterial(SmashVfx.GetSoftTexture(), true);
            }
        }

        private static MeshRenderer Quad(string name, Transform parent, int order) {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(go.GetComponent<Collider>());
            go.name = name;
            go.transform.SetParent(parent, false);
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.sortingOrder = order;
            return r;
        }

        private void SetColor(MeshRenderer r, Color c) {
            if (!r) {
                return;
            }
            block.Clear();
            block.SetColor("_BaseColor", c);
            block.SetColor("_Color", c);
            r.SetPropertyBlock(block);
        }

        public void OnDestroy() {
            if (lightTexture) {
                Destroy(lightTexture);
            }
            if (shadeTexture) {
                Destroy(shadeTexture);
            }
        }
    }
}
