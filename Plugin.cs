using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace GrenadeAlert
{
    [BepInPlugin("com.sirhroflstomp.grenadealert", "sirhroflstomp-GrenadeAlert", "1.0.0")]
    public class Plugin : BasePlugin
    {
        internal static Indicator Instance;

        public override void Load()
        {
            Instance = new Indicator(Config, Log);
            ClassInjector.RegisterTypeInIl2Cpp<Runner>();
            Instance.Runner = AddComponent<Runner>();
        }
    }

    // Only enabled while a grenade is live, so the game makes no calls into the mod the rest of the time
    public class Runner : MonoBehaviour
    {
        public Runner(IntPtr pointer) : base(pointer) { }
        void Awake() => useGUILayout = false; // skips Unity's layout pass, which this mod doesn't use
        void Update() => Plugin.Instance.Update();
        void OnGUI() => Plugin.Instance.OnGUI();
    }

    // The F12 menu finds this class by name. Higher Order is shown first
    internal class ConfigurationManagerAttributes
    {
        public int? Order;
    }

    internal class Indicator
    {
        const float MaxDistance = 40f;   // icons are fully faded out here
        const float CoverSize = 1f;      // smaller objects don't hide the icon
        const float DefaultRadius = 10f; // injury range for grenades without an explosion radius
        const float DefaultFuse = 3.5f;  // for grenades without a fuze time

        // Icon and settings for one type of grenade
        class Kind
        {
            public ConfigEntry<bool> Show;
            public ConfigEntry<Color> Color;
            public Texture2D Icon;
        }

        class Tracked
        {
            public GameObject Object;
            public Transform Transform;
            public Vector3 Position;
            public float Start, Fuse, Phase, Flashing, Alpha, Radius, NextCheck;
            public Kind Kind;
            public bool Covered, Gone;
        }

        internal Runner Runner;
        readonly Dictionary<IntPtr, Tracked> _tracked = new Dictionary<IntPtr, Tracked>();
        readonly List<IntPtr> _finished = new List<IntPtr>();
        readonly ConfigEntry<bool> _enabled;
        readonly ConfigEntry<float> _distanceFade, _fadeTime, _radius, _iconSize;
        readonly Kind _frag, _flash, _smoke;
        readonly ConfigFile Config;
        readonly ManualLogSource Logger;
        readonly Texture2D[] _arrows = new Texture2D[24];
        Camera _camera;
        int _coverMask, _order;
        bool _iconsReady, _anyVisible, _coverFailed;

        public Indicator(ConfigFile config, ManualLogSource logger)
        {
            Config = config;
            Logger = logger;
            // The menu lists settings in the order they are added here
            _enabled = Add("General", "Enable mod", true, "Show grenade icons");
            _distanceFade = Slider("General", "Distance fade strength", "Higher fades the icon sooner once you are out of injury range", 4f, 1f, 10f);
            _fadeTime = Slider("General", "Fade time", "Seconds an icon takes to appear and disappear", 0.2f, 0.05f, 1f);
            _radius = Slider("General", "Pointer radius", "How far from the middle of the screen the offscreen pointers sit, as a part of screen height", 0.22f, 0.08f, 0.45f);

            _iconSize = Slider("Icons", "Icon size", "Size on screen, in pixels", 40f, 16f, 96f);
            _frag = AddKind("frag", new Color(1f, 0.08f, 0.05f));
            _flash = AddKind("flash", Color.white);
            _smoke = AddKind("smoke", new Color(0.6f, 1f, 0.6f));
            Hook();
        }

        Kind AddKind(string name, Color color) => new Kind
        {
            Show = Add("Icons", $"Show icons for {name} grenades", true, ""),
            Color = Add("Icons", $"Colour for {name} grenades", color, "")
        };

        ConfigEntry<float> Slider(string section, string name, string description, float value, float min, float max) =>
            Add(section, name, value, description, new AcceptableValueRange<float>(min, max));

        ConfigEntry<T> Add<T>(string section, string name, T value, string description, AcceptableValueBase range = null) =>
            Config.Bind(section, name, value, new ConfigDescription(description, range, new ConfigurationManagerAttributes { Order = --_order }));

        // Every grenade type runs Grenade.Init. Don't hook Throwable.Init: it shares its native code with about
        // a hundred unrelated methods, and the hook would run for all of them.
        void Hook()
        {
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(Grenade), nameof(Grenade.Init));
                if (target == null)
                {
                    Logger.LogError("Grenade.Init not found; no indicators will show.");
                    return;
                }
                new Harmony("com.sirhroflstomp.grenadealert").Patch(target,
                    postfix: new HarmonyMethod(typeof(Indicator), nameof(OnInit)));
            }
            catch (Exception e) { Logger.LogError("Could not hook Grenade.Init; no indicators will show: " + e); }
        }

        static void OnInit(Grenade __instance)
        {
            try { Plugin.Instance.Track(__instance); }
            catch (Exception e) { Plugin.Instance.Logger.LogError(e); }
        }

        void Track(Grenade grenade)
        {
            if (!_enabled.Value || grenade == null) return;
            // Init can run more than once for one throw
            float now = Time.time;
            if (_tracked.TryGetValue(grenade.Pointer, out var known) && !known.Gone && now - known.Start < 0.5f) return;

            var weapon = grenade.WeaponSource;
            var type = weapon == null ? ThrowWeapType.frag_grenade : weapon.ThrowType;
            var kind = type == ThrowWeapType.smoke_grenade ? _smoke
                : type == ThrowWeapType.flash_grenade || type == ThrowWeapType.stun_grenade ? _flash
                : _frag;

            float fuse = weapon == null ? 0f : weapon.GetExplDelay;
            float radius = weapon == null ? 0f : weapon.MaxExplosionDistance;
            var transform = grenade.transform;
            _tracked[grenade.Pointer] = new Tracked
            {
                Object = grenade.gameObject,
                Transform = transform,
                Position = transform.position,
                Start = now,
                Fuse = fuse > 0.1f ? fuse : DefaultFuse,
                Radius = radius > 1f ? radius : DefaultRadius,
                Kind = kind
            };
            if (!Runner.enabled) Runner.enabled = true;
        }

        public void Update()
        {
            if (!_iconsReady) MakeIcons(); // done at startup, so the first throw doesn't pay for it
            if (_enabled.Value) Tick();
            else _tracked.Clear();

            if (_tracked.Count > 0) return;
            _anyVisible = false;
            Runner.enabled = false;
        }

        void MakeIcons()
        {
            _iconsReady = true;
            _frag.Icon = MakeTexture(IsGrenadePixel);
            _flash.Icon = MakeTexture(IsFlashbangPixel);
            _smoke.Icon = MakeTexture(IsSmokePixel);
            for (int i = 0; i < _arrows.Length; i++) _arrows[i] = MakeArrow(i * 15f * Mathf.Deg2Rad);
        }

        void Tick()
        {
            _anyVisible = false;
            if (_tracked.Count == 0) return;

            float now = Time.time, delta = Time.deltaTime;
            _camera = Camera.main;
            bool hasCamera = _camera != null;
            Vector3 eye = hasCamera ? _camera.transform.position : Vector3.zero;

            foreach (var pair in _tracked)
            {
                var t = pair.Value;
                float age = now - t.Start;
                bool expired = age > t.Fuse + 0.1f;
                float progress = Mathf.Clamp01(age / t.Fuse);
                // Pulse rate: 2 per second at the throw, 12 per second at detonation
                t.Phase += delta * Mathf.Lerp(2f, 12f, progress * progress);

                // A removed grenade keeps its last position while it fades out
                t.Gone = t.Gone || t.Object == null || !t.Object.activeInHierarchy;
                if (!t.Gone) t.Position = t.Transform.position;

                float target = 0f;
                if (!t.Gone && !expired && hasCamera && t.Kind.Show.Value)
                {
                    float distance = Vector3.Distance(t.Position, eye);
                    // Flash only while the player can be hurt. Smoke never hurts, so it stays steady
                    bool inDanger = t.Kind != _smoke && distance <= t.Radius;
                    if (inDanger && t.Flashing <= 0f) t.Phase = 0f; // start from full brightness
                    t.Flashing = Mathf.MoveTowards(t.Flashing, inDanger ? 1f : 0f, delta / _fadeTime.Value);
                    // Full opacity inside the injury radius, then drops off quickly and is gone by max distance
                    float strength = 1f - Mathf.InverseLerp(t.Radius, Mathf.Max(MaxDistance, t.Radius + 1f), distance);
                    strength = Mathf.Pow(strength, _distanceFade.Value);
                    if (strength > 0f && now >= t.NextCheck)
                    {
                        t.NextCheck = now + 0.2f;
                        t.Covered = !_coverFailed && IsCovered(eye, t.Position + Vector3.up * 0.1f);
                    }
                    if (!t.Covered) target = strength;
                }
                t.Alpha = Mathf.MoveTowards(t.Alpha, target, delta / _fadeTime.Value);

                if (t.Alpha > 0f) _anyVisible = true;
                // Smoke grenades stay in the world long after they go off, so don't wait for them to be removed
                else if (t.Gone || expired) _finished.Add(pair.Key);
            }
            foreach (var id in _finished) _tracked.Remove(id);
            _finished.Clear();
        }

        // True if something big enough sits between the camera and the grenade
        bool IsCovered(Vector3 from, Vector3 to)
        {
            try
            {
                if (_coverMask == 0)
                {
                    foreach (var layer in new[] { "Terrain", "HighPolyCollider", "LowPolyCollider" })
                    {
                        int index = LayerMask.NameToLayer(layer);
                        if (index >= 0) _coverMask |= 1 << index;
                    }
                    if (_coverMask == 0) _coverMask = ~0;
                }

                Vector3 direction = (to - from).normalized;
                // Step through small objects until something large or the grenade is reached
                for (int i = 0; i < 4 && Vector3.Distance(from, to) > 0.2f; i++)
                {
                    if (!Physics.Linecast(from, to, out RaycastHit hit, _coverMask, QueryTriggerInteraction.Ignore)) return false;
                    Vector3 size = hit.collider.bounds.size;
                    // The middle dimension: walls and crates pass, poles and railings don't
                    float middle = size.x + size.y + size.z
                                   - Mathf.Max(size.x, Mathf.Max(size.y, size.z))
                                   - Mathf.Min(size.x, Mathf.Min(size.y, size.z));
                    if (middle >= CoverSize) return true;
                    from = hit.point + direction * 0.05f;
                }
            }
            catch (Exception e)
            {
                _coverFailed = true;
                Logger.LogWarning("Cover check failed and was turned off: " + e);
            }
            return false;
        }

        public void OnGUI()
        {
            if (!_anyVisible || Event.current.type != EventType.Repaint || _camera == null) return;

            var oldColor = GUI.color;
            float size = _iconSize.Value, width = Screen.width, height = Screen.height;

            foreach (var t in _tracked.Values)
            {
                if (t.Alpha <= 0f) continue;
                Vector3 pos = t.Position;

                // Smooth pulse instead of a hard blink
                float pulse = Mathf.Lerp(0.35f, 1f, 0.5f + 0.5f * Mathf.Cos(t.Phase * 2f * Mathf.PI));
                pulse = Mathf.Lerp(1f, pulse, t.Flashing); // steady outside the injury radius
                Color color = t.Kind.Color.Value;
                color.a *= t.Alpha * pulse;
                GUI.color = color;
                Vector3 view = _camera.WorldToViewportPoint(pos);
                var icon = t.Kind.Icon;

                if (view.z > 0f && view.x >= 0f && view.x <= 1f && view.y >= 0f && view.y <= 1f)
                {
                    Draw(icon, new Vector2(view.x * width, (1f - view.y) * height), size);
                    continue;
                }

                // Bearing around the player: up = ahead, down = behind
                Vector3 local = _camera.transform.InverseTransformPoint(pos);
                float angle = Mathf.Atan2(local.x, local.z);
                var center = new Vector2(width / 2f, height / 2f);
                var dir = new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle));
                float radius = height * _radius.Value;

                Draw(icon, center + dir * radius, size * 0.75f);
                Vector2 tip = center + dir * (radius + size * 0.7f);
                int step = (Mathf.RoundToInt(angle * Mathf.Rad2Deg / 15f) + 24) % 24;
                Draw(_arrows[step], tip, size * 0.8f);
            }
            GUI.color = oldColor;
        }

        static void Draw(Texture2D texture, Vector2 center, float size) =>
            GUI.DrawTexture(new Rect(center.x - size / 2f, center.y - size / 2f, size, size), texture);

        // x, y in 0..1, y going up
        static bool IsGrenadePixel(float x, float y)
        {
            bool body = Mathf.Pow((x - 0.46f) / 0.29f, 2) + Mathf.Pow((y - 0.38f) / 0.34f, 2) <= 1f;
            bool cap = x > 0.34f && x < 0.58f && y > 0.68f && y < 0.86f;
            bool lever = (x >= 0.55f && x < 0.8f && y > 0.77f && y < 0.86f) || (x > 0.72f && x < 0.82f && y > 0.45f && y < 0.86f);
            return body || cap || lever;
        }

        // Upright canister with vent holes, a fuze cap and a side lever
        static bool IsFlashbangPixel(float x, float y)
        {
            bool body = x > 0.3f && x < 0.64f && y > 0.08f && y < 0.7f;
            bool rings = x > 0.24f && x < 0.7f && ((y > 0.06f && y < 0.18f) || (y > 0.6f && y < 0.72f));
            bool cap = x > 0.37f && x < 0.57f && y >= 0.7f && y < 0.9f;
            bool lever = (x >= 0.55f && x < 0.82f && y > 0.82f && y < 0.9f) || (x > 0.74f && x < 0.82f && y > 0.35f && y < 0.9f);
            bool hole = false;
            foreach (float holeY in new[] { 0.29f, 0.48f })
                foreach (float holeX in new[] { 0.39f, 0.55f })
                    hole |= (x - holeX) * (x - holeX) + (y - holeY) * (y - holeY) < 0.0036f;
            return (body || rings || cap || lever) && !hole;
        }

        // Wide canister with a painted band, a pull ring over the fuze cap and a lever slanting off to the left
        static bool IsSmokePixel(float x, float y)
        {
            bool body = x > 0.44f && x < 0.84f && y > 0.06f && y < 0.74f;
            bool rims = x > 0.4f && x < 0.88f && ((y > 0.05f && y < 0.12f) || (y > 0.67f && y < 0.74f));
            bool cap = x > 0.5f && x < 0.78f && y >= 0.74f && y < 0.95f;
            float leverX = 0.12f + (y - 0.34f) * 0.3f; // left edge, leaning towards the cap
            bool lever = y > 0.34f && y < 0.95f && x > leverX && (x < leverX + 0.1f || (y > 0.86f && x < 0.55f));

            // Cut out of the shape, like the flashbang's holes
            bool band = y > 0.26f && y < 0.35f && x > 0.4f;
            float ringDistance = Mathf.Sqrt((x - 0.64f) * (x - 0.64f) + (y - 0.755f) * (y - 0.755f));
            bool ring = ringDistance > 0.085f && ringDistance < 0.13f;
            return (body || rims || cap || lever) && !band && !ring;
        }

        // Pre-rotated triangles (clockwise from up), so no GUI matrix calls are needed
        static Texture2D MakeArrow(float angle)
        {
            float sin = Mathf.Sin(angle), cos = Mathf.Cos(angle);
            return MakeTexture((x, y) =>
            {
                float dx = x - 0.5f, dy = y - 0.5f;
                float u = dx * cos - dy * sin, v = dx * sin + dy * cos;
                return v > -0.3f && v < 0.35f && Mathf.Abs(u) < (0.35f - v) * 0.5f;
            });
        }

        static Texture2D MakeTexture(Func<float, float, bool> filled)
        {
            const int n = 64;
            var pixels = new Il2CppStructArray<Color32>(n * n);
            for (int x = 0; x < n; x++)
                for (int y = 0; y < n; y++)
                {
                    byte a = (byte)(filled((x + 0.5f) / n, (y + 0.5f) / n) ? 255 : 0);
                    pixels[y * n + x] = new Color32 { r = 255, g = 255, b = 255, a = a };
                }
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave; // survive scene changes
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }
    }
}
