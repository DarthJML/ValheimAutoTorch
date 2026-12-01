using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DarthJML.AutoTorch
{
    // Keeps torches, sconces, braziers and fires burning by taking fuel from nearby chests.
    //
    // No new pieces and no custom network messages: it does what a player does by hand
    // (take one fuel item out of a chest, press Use on the fire), so it works on any server
    // and nobody else needs the mod.
    //
    // Multiplayer: only the client that owns the fire acts, and it only takes fuel from a chest
    // it owns, that nobody has open, and whose contents are up to date. One actor per fire means
    // no double feeding; fuel is removed first and only the removed amount is added.
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class AutoTorchPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.darthjml.autotorch";
        public const string PluginName = "AutoTorch";
        public const string PluginVersion = "1.1.0";

        public static AutoTorchPlugin Instance { get; private set; }

        public static ConfigEntry<bool> Enabled, DebugLog, WoodFires, OnlyAtNight, AlwaysLit, ColorWoodFires, ShowColorHintInHover;
        public static ConfigEntry<float> Radius, CheckSeconds, FlameSpeed;
        public static ConfigEntry<int> KeepInChest;
        public static ConfigEntry<string> NeverUse, FlameColor, FlameEffect;
        public static ConfigEntry<KeyboardShortcut> CycleColorKey;

        internal static readonly List<Fireplace> Fires = new List<Fireplace>();
        internal static readonly List<Container> Containers = new List<Container>();

        static readonly AccessTools.FieldRef<Fireplace, ZNetView> FireNView = AccessTools.FieldRefAccess<Fireplace, ZNetView>("m_nview");
        static readonly AccessTools.FieldRef<Container, ZNetView> ContainerNView = AccessTools.FieldRefAccess<Container, ZNetView>("m_nview");
        static readonly AccessTools.FieldRef<Container, uint> ContainerLastRevision = AccessTools.FieldRefAccess<Container, uint>("m_lastRevision");
        static readonly Func<Container, long, bool> ContainerCheckAccess = AccessTools.MethodDelegate<Func<Container, long, bool>>(AccessTools.Method(typeof(Container), "CheckAccess"));

        float _timer = 110f; // first check about 10 seconds after loading in
        bool _errorLogged;
        string _neverRaw;
        HashSet<string> _never = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Container> _near = new List<Container>();

        void Awake()
        {
            Instance = this;
            Enabled = Config.Bind("General", "Enabled", true, "Keep fires fuelled from nearby chests.");
            Radius = Config.Bind("General", "Radius", 32f, new ConfigDescription("How far (meters) from each torch or fire to look for a chest with fuel. One floor tile = 2 m, so 32 m = 16 tiles.", new AcceptableValueRange<float>(1f, 64f)));
            CheckSeconds = Config.Bind("General", "CheckSeconds", 120f, new ConfigDescription("Seconds between checks. Fires burn slowly, so a check every couple of minutes is plenty.", new AcceptableValueRange<float>(5f, 600f)));
            OnlyAtNight = Config.Bind("General", "RefuelOnlyAtNight", false, "Only top fires up while it is night. During the day they burn what they have and are not refilled.");
            DebugLog = Config.Bind("General", "Debug", false, "Write a log line for every refuel.");
            WoodFires = Config.Bind("Fuel", "IncludeWoodFires", true, "Also feed fires that burn wood (campfire, hearth, bonfire, hot tub). Turn off to feed only torches, sconces and braziers.");
            KeepInChest = Config.Bind("Fuel", "KeepInChest", 1, new ConfigDescription("Always leave at least this many of the fuel item in each chest, so the chest still counts as the home for that item when sorting.", new AcceptableValueRange<int>(0, 500)));
            NeverUse = Config.Bind("Fuel", "NeverUseTheseItems", "", "Comma-separated fuel items that are never taken from chests, by in-game name or prefab name (for example: Coal, Guck).");
            AlwaysLit = Config.Bind("Cheat", "AlwaysLitNoFuel", false, "Keep every fire full without using any fuel at all.");
            FlameColor = Config.Bind("Visual", "FlameColor", "Vanilla", "Tint torch and brazier flames and light. Presets: Vanilla, Cyan (CyberCyan), Gold, Green, Purple, Red, Blue, Orange, Pink, White, or any #RRGGBB hex code. Client-only, applies live.");
            FlameEffect = Config.Bind("Visual", "FlameEffect", "Solid", "Animation mode for torch flames and lights: Solid, Pulse (breathing), Rainbow (RGB wave), or Aurora (Northern Lights wave). Client-only, applies live.");
            FlameSpeed = Config.Bind("Visual", "FlameSpeed", 1f, new ConfigDescription("Animation speed multiplier for Pulse, Rainbow, and Aurora effects (0.2 = very slow, 1 = normal, 3 = fast). Client-only.", new AcceptableValueRange<float>(0.2f, 3f)));
            ColorWoodFires = Config.Bind("Visual", "ColorWoodFires", false, "Also tint wood-burning fires (campfires, hearths, bonfires, hot tubs) when FlameColor is set. Off by default so hearths stay warm orange.");
            CycleColorKey = Config.Bind("Visual", "CycleColorKey", new KeyboardShortcut(KeyCode.F8), "In-game hotkey to cycle AutoTorch flame color and RGB modes live (client-only, saves to config). Set to None to disable.");
            ShowColorHintInHover = Config.Bind("Visual", "ShowColorHintInHover", true, "Show the flame color hotkey hint when hovering over a torch or brazier. Client-only.");
            FlameColor.SettingChanged += (_, __) => FireColorizer.ApplyAll(Fires);
            FlameEffect.SettingChanged += (_, __) => FireColorizer.ApplyAll(Fires);
            FlameSpeed.SettingChanged += (_, __) => FireColorizer.ApplyAll(Fires);
            ColorWoodFires.SettingChanged += (_, __) => FireColorizer.ApplyAll(Fires);
            new Harmony(PluginGuid).PatchAll();
            Logger.LogInfo($"{PluginName} v{PluginVersion} loaded.");
        }

        public static void SetTheme(string color, string effect, float speed, bool colorWoodFires)
        {
            if (!string.IsNullOrWhiteSpace(color) && FlameColor != null) FlameColor.Value = color.Trim();
            if (!string.IsNullOrWhiteSpace(effect) && FlameEffect != null) FlameEffect.Value = effect.Trim();
            if (FlameSpeed != null) FlameSpeed.Value = Mathf.Clamp(speed, 0.2f, 3f);
            if (ColorWoodFires != null) ColorWoodFires.Value = colorWoodFires;
            FireColorizer.ApplyAll(Fires);
            Instance?.Config.Save();
        }

        void Update()
        {
            try { CheckColorHotkey(); }
            catch (Exception e) { if (DebugLog.Value) Logger.LogWarning(e); }
            try { FireColorizer.TickAnimated(Fires, Time.unscaledDeltaTime); }
            catch (Exception e) { if (DebugLog.Value) Logger.LogWarning(e); }
            if (!Enabled.Value) return;
            _timer += Time.deltaTime;
            if (_timer < CheckSeconds.Value) return;
            _timer = 0f;
            try { Tick(); }
            catch (Exception e)
            {
                if (DebugLog.Value || !_errorLogged) Logger.LogError(e);
                _errorLogged = true;
            }
        }

        void CheckColorHotkey()
        {
            if (CycleColorKey == null || CycleColorKey.Value.MainKey == KeyCode.None) return;
            if (Player.m_localPlayer == null) return;
            if (Chat.instance != null && Chat.instance.HasFocus()) return;
            if (Console.IsVisible() || Menu.IsVisible() || TextInput.IsVisible() || Minimap.IsOpen()) return;
            if (!CycleColorKey.Value.IsDown()) return;

            FireColorizer.CycleHotkeyPreset(out string nextColor, out string nextEffect);
            FlameColor.Value = nextColor;
            FlameEffect.Value = nextEffect;
            FireColorizer.ApplyAll(Fires);
            Config.Save();
            if (MessageHud.instance != null)
            {
                string hex = FireColorizer.CurrentLabelHex();
                MessageHud.instance.ShowMessage(MessageHud.MessageType.TopLeft, $"AutoTorch flame: <color=#{hex}>{FireColorizer.CurrentColorLabel()}</color>");
            }
        }

        static bool CanWrite(Container c)
        {
            if (!c.IsOwner() || c.IsInUse() || c.GetInventory() == null) return false;
            var nview = ContainerNView(c);
            return nview != null && nview.IsValid() && ContainerLastRevision(c) == nview.GetZDO().DataRevision;
        }

        bool Blocked(ItemDrop fuel)
        {
            if (NeverUse.Value != _neverRaw)
            {
                _neverRaw = NeverUse.Value;
                _never = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var part in (_neverRaw ?? "").Split(','))
                    if (part.Trim().Length > 0) _never.Add(part.Trim());
            }
            if (_never.Count == 0) return false;
            string token = fuel.m_itemData.m_shared.m_name;
            string shown = Localization.instance != null ? Localization.instance.Localize(token) : token;
            return _never.Contains(fuel.gameObject.name) || _never.Contains(shown) || _never.Contains(token);
        }

        void Tick()
        {
            var player = Player.m_localPlayer;
            if (player == null) return; // menu or dedicated server: the client that owns the fire does the work
            if (OnlyAtNight.Value && !AlwaysLit.Value && !EnvMan.IsNight()) return;
            Fires.RemoveAll(f => f == null);
            Containers.RemoveAll(c => c == null);
            long playerId = player.GetPlayerID();
            float r2 = Radius.Value * Radius.Value;

            foreach (var fire in Fires)
            {
                var nview = FireNView(fire);
                if (nview == null || !nview.IsValid() || !nview.IsOwner()) continue;
                if (fire.m_infiniteFuel || !fire.m_canRefill || fire.m_fuelItem == null) continue;
                float fuel = nview.GetZDO().GetFloat(ZDOVars.s_fuel);
                int missing = (int)fire.m_maxFuel - Mathf.CeilToInt(fuel);
                if (missing <= 0) continue;

                if (AlwaysLit.Value)
                {
                    fire.SetFuel(fire.m_maxFuel);
                    if (DebugLog.Value) Logger.LogInfo($"AutoTorch: {fire.name} kept full (AlwaysLitNoFuel)");
                    continue;
                }

                string fuelName = fire.m_fuelItem.m_itemData.m_shared.m_name;
                if (!WoodFires.Value && fuelName == "$item_wood") continue;
                if (Blocked(fire.m_fuelItem)) continue;

                var pos = fire.transform.position;
                _near.Clear();
                foreach (var c in Containers)
                {
                    if ((c.transform.position - pos).sqrMagnitude > r2) continue;
                    if (!CanWrite(c) || !ContainerCheckAccess(c, playerId)) continue;
                    if (c.GetComponentInParent<TombStone>() != null) continue;
                    if (c.GetInventory().CountItems(fuelName) <= KeepInChest.Value) continue;
                    _near.Add(c);
                }
                if (_near.Count == 0) continue;
                _near.Sort((a, b) => (a.transform.position - pos).sqrMagnitude.CompareTo((b.transform.position - pos).sqrMagnitude));

                foreach (var c in _near)
                {
                    if (missing <= 0) break;
                    var inv = c.GetInventory();
                    int have = inv.CountItems(fuelName);
                    int take = Math.Min(missing, have - KeepInChest.Value);
                    if (take <= 0) continue;
                    inv.RemoveItem(fuelName, take);
                    int removed = have - inv.CountItems(fuelName); // add exactly what left the chest
                    for (int i = 0; i < removed; i++) nview.InvokeRPC("RPC_AddFuel");
                    missing -= removed;
                    if (DebugLog.Value && removed > 0)
                        Logger.LogInfo($"AutoTorch: {removed}x {fuelName} from {c.name} -> {fire.name}");
                }
            }
        }
    }

    [HarmonyPatch(typeof(Fireplace), nameof(Fireplace.Awake))]
    static class Fireplace_Awake_Patch
    {
        // Placement ghosts have no ZDO; skip them.
        static void Postfix(Fireplace __instance)
        {
            var nview = __instance.GetComponent<ZNetView>();
            if (nview != null && nview.GetZDO() != null)
            {
                AutoTorchPlugin.Fires.Add(__instance);
                FireColorizer.Apply(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(Fireplace), nameof(Fireplace.GetHoverText))]
    static class Fireplace_GetHoverText_Patch
    {
        static void Postfix(Fireplace __instance, ref string __result)
        {
            if (string.IsNullOrEmpty(__result)) return;
            if (AutoTorchPlugin.ShowColorHintInHover == null || !AutoTorchPlugin.ShowColorHintInHover.Value) return;
            if (AutoTorchPlugin.CycleColorKey == null || AutoTorchPlugin.CycleColorKey.Value.MainKey == KeyCode.None) return;
            if (FireColorizer.IsWoodFire(__instance) && (AutoTorchPlugin.ColorWoodFires == null || !AutoTorchPlugin.ColorWoodFires.Value)) return;

            string hex = FireColorizer.CurrentLabelHex();
            string label = FireColorizer.CurrentColorLabel();
            __result += $"\n[<color=yellow><b>{AutoTorchPlugin.CycleColorKey.Value}</b></color>] Flame color: <color=#{hex}>{label}</color>";
        }
    }

    internal static class FireColorizer
    {
        internal static readonly string[] ColorPresets =
            { "Vanilla", "Cyan", "Gold", "Green", "Purple", "Red", "Blue", "Orange", "Pink", "White" };

        static readonly string[] HotkeyCycle =
            { "Vanilla", "Cyan", "Gold", "Green", "Purple", "Red", "Blue", "Orange", "Pink", "White", "Rainbow", "Aurora" };

        struct OriginalLightState
        {
            public Color Color;
            public float Intensity;
        }

        struct OriginalParticleState
        {
            public ParticleSystem.MinMaxGradient StartColor;
            public bool HadColorOverLifetime;
            public ParticleSystem.MinMaxGradient OverLifetimeColor;
        }

        static readonly Dictionary<int, OriginalLightState> OriginalLights = new Dictionary<int, OriginalLightState>();
        static readonly Dictionary<int, OriginalParticleState> OriginalParticles = new Dictionary<int, OriginalParticleState>();
        static float _particleAccum;

        internal static string ActiveEffectMode()
        {
            string eff = (AutoTorchPlugin.FlameEffect?.Value ?? "").Trim();
            string col = (AutoTorchPlugin.FlameColor?.Value ?? "").Trim();
            if (col.Equals("Rainbow", StringComparison.OrdinalIgnoreCase)) return "Rainbow";
            if (col.Equals("Aurora", StringComparison.OrdinalIgnoreCase)) return "Aurora";
            if (eff.Equals("Rainbow", StringComparison.OrdinalIgnoreCase)) return "Rainbow";
            if (eff.Equals("Aurora", StringComparison.OrdinalIgnoreCase)) return "Aurora";
            if (eff.Equals("Pulse", StringComparison.OrdinalIgnoreCase)) return "Pulse";
            return "Solid";
        }

        internal static string CurrentColorLabel()
        {
            string eff = ActiveEffectMode();
            if (eff == "Rainbow" || eff == "Aurora") return eff;
            string raw = (AutoTorchPlugin.FlameColor?.Value ?? "").Trim();
            string name = raw.Length == 0 ? "Vanilla" : raw;
            return eff == "Pulse" ? name + " (Pulse)" : name;
        }

        internal static string CurrentLabelHex()
        {
            string eff = ActiveEffectMode();
            if (eff == "Rainbow" || eff == "Aurora")
                return ColorUtility.ToHtmlStringRGB(EvaluateAnimatedColor(eff, 0f));
            return TryParseFlameColor(AutoTorchPlugin.FlameColor?.Value, out Color c)
                ? ColorUtility.ToHtmlStringRGB(c)
                : "FFB454";
        }

        internal static void CycleHotkeyPreset(out string nextColor, out string nextEffect)
        {
            string eff = ActiveEffectMode();
            string cur = (eff == "Rainbow" || eff == "Aurora")
                ? eff
                : ((AutoTorchPlugin.FlameColor?.Value ?? "").Trim());
            int idx = -1;
            for (int i = 0; i < HotkeyCycle.Length; i++)
            {
                if (cur.Equals(HotkeyCycle[i], StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            string pick = HotkeyCycle[(idx + 1) % HotkeyCycle.Length];
            if (pick == "Rainbow" || pick == "Aurora")
            {
                nextColor = AutoTorchPlugin.FlameColor != null ? AutoTorchPlugin.FlameColor.Value : "Cyan";
                if (nextColor.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) ||
                    nextColor.Equals("Rainbow", StringComparison.OrdinalIgnoreCase) ||
                    nextColor.Equals("Aurora", StringComparison.OrdinalIgnoreCase))
                    nextColor = "Cyan";
                nextEffect = pick;
            }
            else if (pick == "Vanilla")
            {
                nextColor = "Vanilla";
                nextEffect = "Solid";
            }
            else
            {
                nextColor = pick;
                nextEffect = eff == "Pulse" ? "Pulse" : "Solid";
            }
        }

        internal static bool IsWoodFire(Fireplace fire)
        {
            return fire != null &&
                   fire.m_fuelItem != null &&
                   fire.m_fuelItem.m_itemData != null &&
                   fire.m_fuelItem.m_itemData.m_shared != null &&
                   fire.m_fuelItem.m_itemData.m_shared.m_name == "$item_wood";
        }

        static Color EvaluateAurora(float t)
        {
            float p = Mathf.Repeat(t, 3f);
            Color cCyan = new Color(0.18f, 0.94f, 1.00f, 1f);
            Color cGreen = new Color(0.20f, 1.00f, 0.52f, 1f);
            Color cPurple = new Color(0.72f, 0.34f, 1.00f, 1f);
            if (p < 1f) return Color.Lerp(cCyan, cGreen, Mathf.SmoothStep(0f, 1f, p));
            if (p < 2f) return Color.Lerp(cGreen, cPurple, Mathf.SmoothStep(0f, 1f, p - 1f));
            return Color.Lerp(cPurple, cCyan, Mathf.SmoothStep(0f, 1f, p - 2f));
        }

        static Color EvaluateAnimatedColor(string eff, float spatialPhase)
        {
            float speed = AutoTorchPlugin.FlameSpeed != null ? Mathf.Clamp(AutoTorchPlugin.FlameSpeed.Value, 0.2f, 3f) : 1f;
            if (eff == "Rainbow")
                return Color.HSVToRGB(Mathf.Repeat(Time.unscaledTime * 0.16f * speed + spatialPhase, 1f), 0.90f, 1f);
            return EvaluateAurora(Time.unscaledTime * 0.35f * speed + spatialPhase * 2.5f);
        }

        static bool TryResolveFireVisual(Fireplace fire, out bool shouldTintColor, out Color targetColor, out float intensityMult)
        {
            shouldTintColor = false;
            targetColor = Color.white;
            intensityMult = 1f;
            if (fire == null) return false;

            bool isWood = IsWoodFire(fire);
            bool allowWood = AutoTorchPlugin.ColorWoodFires != null && AutoTorchPlugin.ColorWoodFires.Value;
            if (isWood && !allowWood) return false;

            string eff = ActiveEffectMode();
            float speed = AutoTorchPlugin.FlameSpeed != null ? Mathf.Clamp(AutoTorchPlugin.FlameSpeed.Value, 0.2f, 3f) : 1f;
            var pos = fire.transform.position;
            float spatialPhase = (pos.x + pos.z) * 0.04f;

            if (eff == "Rainbow" || eff == "Aurora")
            {
                shouldTintColor = true;
                targetColor = EvaluateAnimatedColor(eff, spatialPhase);
                intensityMult = 0.88f + 0.18f * Mathf.Sin(Time.unscaledTime * 2.2f * speed + spatialPhase * 6.28f);
                return true;
            }

            bool hasCustom = TryParseFlameColor(AutoTorchPlugin.FlameColor?.Value, out Color parsed);
            if (eff == "Pulse")
            {
                shouldTintColor = hasCustom;
                targetColor = parsed;
                intensityMult = 0.40f + 0.75f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 2.6f * speed));
                return true;
            }

            if (hasCustom)
            {
                shouldTintColor = true;
                targetColor = parsed;
                return true;
            }
            return false;
        }

        internal static void TickAnimated(List<Fireplace> fires, float dt)
        {
            if (fires == null || fires.Count == 0) return;
            string eff = ActiveEffectMode();
            if (eff == "Solid") return;

            _particleAccum += dt;
            bool updateParticles = _particleAccum >= 0.125f;
            if (updateParticles) _particleAccum = 0f;

            for (int i = fires.Count - 1; i >= 0; i--)
            {
                var fire = fires[i];
                if (fire == null) { fires.RemoveAt(i); continue; }
                Apply(fire, updateParticles: updateParticles);
            }
        }

        internal static bool TryParseFlameColor(string raw, out Color color)
        {
            color = Color.white;
            string key = (raw ?? "").Trim();
            if (key.Length == 0 ||
                key.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Off", StringComparison.OrdinalIgnoreCase))
                return false;

            if (key.Equals("Cyan", StringComparison.OrdinalIgnoreCase) || key.Equals("CyberCyan", StringComparison.OrdinalIgnoreCase)) { color = new Color(0.23f, 0.91f, 1.00f, 1f); return true; }
            if (key.Equals("Gold", StringComparison.OrdinalIgnoreCase)) { color = new Color(1.00f, 0.78f, 0.27f, 1f); return true; }
            if (key.Equals("Green", StringComparison.OrdinalIgnoreCase)) { color = new Color(0.23f, 1.00f, 0.48f, 1f); return true; }
            if (key.Equals("Purple", StringComparison.OrdinalIgnoreCase)) { color = new Color(0.76f, 0.36f, 1.00f, 1f); return true; }
            if (key.Equals("Red", StringComparison.OrdinalIgnoreCase)) { color = new Color(1.00f, 0.25f, 0.25f, 1f); return true; }
            if (key.Equals("Blue", StringComparison.OrdinalIgnoreCase)) { color = new Color(0.24f, 0.55f, 1.00f, 1f); return true; }
            if (key.Equals("Orange", StringComparison.OrdinalIgnoreCase)) { color = new Color(1.00f, 0.53f, 0.15f, 1f); return true; }
            if (key.Equals("Pink", StringComparison.OrdinalIgnoreCase)) { color = new Color(1.00f, 0.36f, 0.78f, 1f); return true; }
            if (key.Equals("White", StringComparison.OrdinalIgnoreCase)) { color = Color.white; return true; }

            string html = key.StartsWith("#", StringComparison.Ordinal) ? key : "#" + key;
            if (ColorUtility.TryParseHtmlString(html, out Color parsed))
            {
                parsed.a = 1f;
                color = parsed;
                return true;
            }
            return false;
        }

        internal static void ApplyAll(List<Fireplace> fires)
        {
            if (fires == null) return;
            fires.RemoveAll(f => f == null);
            for (int i = 0; i < fires.Count; i++) Apply(fires[i], updateParticles: true);
        }

        internal static void Apply(Fireplace fire, bool updateParticles = true)
        {
            if (fire == null) return;
            try
            {
                bool active = TryResolveFireVisual(fire, out bool shouldTintColor, out Color target, out float intensityMult);

                var lights = fire.GetComponentsInChildren<Light>(true);
                for (int i = 0; i < lights.Length; i++)
                {
                    var l = lights[i];
                    if (l == null) continue;
                    int id = l.GetInstanceID();
                    if (!OriginalLights.TryGetValue(id, out var origLight))
                    {
                        if (!active) continue;
                        origLight = new OriginalLightState { Color = l.color, Intensity = l.intensity };
                        OriginalLights[id] = origLight;
                    }
                    l.color = shouldTintColor ? target : origLight.Color;
                    l.intensity = active ? origLight.Intensity * intensityMult : origLight.Intensity;
                }

                if (!updateParticles) return;

                var systems = fire.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    var ps = systems[i];
                    if (ps == null) continue;
                    if (ps.name != null && ps.name.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    int id = ps.GetInstanceID();
                    var main = ps.main;
                    var col = ps.colorOverLifetime;
                    if (!OriginalParticles.TryGetValue(id, out var orig))
                    {
                        if (!shouldTintColor) continue;
                        orig = new OriginalParticleState
                        {
                            StartColor = CloneMinMaxGradient(main.startColor),
                            HadColorOverLifetime = col.enabled,
                            OverLifetimeColor = CloneMinMaxGradient(col.color)
                        };
                        OriginalParticles[id] = orig;
                    }

                    if (!shouldTintColor)
                    {
                        main.startColor = CloneMinMaxGradient(orig.StartColor);
                        if (orig.HadColorOverLifetime) col.color = CloneMinMaxGradient(orig.OverLifetimeColor);
                    }
                    else
                    {
                        main.startColor = TintMinMaxGradient(orig.StartColor, target);
                        if (orig.HadColorOverLifetime) col.color = TintMinMaxGradient(orig.OverLifetimeColor, target);
                    }
                }
            }
            catch (Exception e)
            {
                if (AutoTorchPlugin.DebugLog != null && AutoTorchPlugin.DebugLog.Value)
                    Debug.LogWarning("AutoTorch: FlameColor error on " + fire.name + ": " + e.Message);
            }
        }

        static ParticleSystem.MinMaxGradient CloneMinMaxGradient(ParticleSystem.MinMaxGradient src)
        {
            switch (src.mode)
            {
                case ParticleSystemGradientMode.Color:
                    return new ParticleSystem.MinMaxGradient(src.color);
                case ParticleSystemGradientMode.TwoColors:
                    return new ParticleSystem.MinMaxGradient(src.colorMin, src.colorMax);
                case ParticleSystemGradientMode.Gradient:
                    return new ParticleSystem.MinMaxGradient(CloneGradient(src.gradient));
                case ParticleSystemGradientMode.TwoGradients:
                    return new ParticleSystem.MinMaxGradient(CloneGradient(src.gradientMin), CloneGradient(src.gradientMax));
                case ParticleSystemGradientMode.RandomColor:
                    var rc = new ParticleSystem.MinMaxGradient(CloneGradient(src.gradient));
                    rc.mode = ParticleSystemGradientMode.RandomColor;
                    return rc;
                default:
                    return src;
            }
        }

        static Gradient CloneGradient(Gradient g)
        {
            var copy = new Gradient();
            if (g != null) copy.SetKeys(g.colorKeys, g.alphaKeys);
            return copy;
        }

        static Color ShiftColor(Color orig, Color target)
        {
            float lum = Mathf.Clamp(Mathf.Max(orig.r, Mathf.Max(orig.g, orig.b)), 0.35f, 1f);
            return new Color(target.r * lum, target.g * lum, target.b * lum, orig.a);
        }

        static Gradient TintGradient(Gradient g, Color target)
        {
            var copy = new Gradient();
            if (g == null) return copy;
            var ck = g.colorKeys;
            var outCk = new GradientColorKey[ck.Length];
            for (int i = 0; i < ck.Length; i++)
                outCk[i] = new GradientColorKey(ShiftColor(ck[i].color, target), ck[i].time);
            copy.SetKeys(outCk, g.alphaKeys);
            return copy;
        }

        static ParticleSystem.MinMaxGradient TintMinMaxGradient(ParticleSystem.MinMaxGradient src, Color target)
        {
            switch (src.mode)
            {
                case ParticleSystemGradientMode.Color:
                    return new ParticleSystem.MinMaxGradient(ShiftColor(src.color, target));
                case ParticleSystemGradientMode.TwoColors:
                    return new ParticleSystem.MinMaxGradient(ShiftColor(src.colorMin, target), ShiftColor(src.colorMax, target));
                case ParticleSystemGradientMode.Gradient:
                    return new ParticleSystem.MinMaxGradient(TintGradient(src.gradient, target));
                case ParticleSystemGradientMode.TwoGradients:
                    return new ParticleSystem.MinMaxGradient(TintGradient(src.gradientMin, target), TintGradient(src.gradientMax, target));
                case ParticleSystemGradientMode.RandomColor:
                    var rc = new ParticleSystem.MinMaxGradient(TintGradient(src.gradient, target));
                    rc.mode = ParticleSystemGradientMode.RandomColor;
                    return rc;
                default:
                    return src;
            }
        }
    }

    [HarmonyPatch(typeof(Container), "Awake")]
    static class Container_Awake_Patch
    {
        static void Postfix(Container __instance)
        {
            if (__instance.GetInventory() != null) AutoTorchPlugin.Containers.Add(__instance);
        }
    }
}
