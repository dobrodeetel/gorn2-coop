using System.Text;
using System.Text.Json.Nodes;
using Il2CppCortopia.Scripts.AI.ABT;
using Il2CppCortopia.Scripts.BehaviorTree.Spawning;
using Il2CppCortopia.Scripts.Character;
using Il2CppCortopia.Scripts.Gameplay;
using Il2CppCortopia.Scripts.ReactiveComponents;
using Il2CppCortopia.Scripts.Reactivity;
using UnityEngine;
using UnityEngine.InputSystem;

namespace GornCoop;

// Local party mode (GORN 1 style): gamepad players take over arena gladiators (Rokibe) next to the VR player.
public static class PartyMode
{
    public const int MaxSlots = 4;
    public static float RespawnDelay => Settings.RespawnSeconds == null ? 5f : Mathf.Clamp(Settings.RespawnSeconds.Value, 0f, 5f);
    const string AiPath = "AliveAI/EnemyAISpawner";
    const string VarsPath = "Rokibe Variables";

    // What one controller says this frame, whatever device it came from.
    public struct PadInput
    {
        public Vector2 Move;      // left stick, world X/Z on the top-down camera
        public bool Attack;       // south button (A / cross)
        public bool Start;        // join
        public bool North;        // Y / triangle: next view
        public Vector2 Look;      // right stick: turn (first person)
        public bool Spin;         // X / square
        public bool Jump;         // B / circle
        public bool Kick;         // RB / R1
        public bool Lock;         // LB / L1: target lock
    }

    public sealed class Slot
    {
        public int Index;
        public bool Joined;
        public Gamepad Pad;                 // real device, or null
        public bool Virtual;
        public bool PadLost;                // driven by the "pad" bridge command (bots)
        public PadInput VirtualInput;
        public GameObject Root;             // spawned Rokibe(Clone)
        public Life Life;
        public ReactiveSourceFloat MoveSpeed, StrafeSpeed, TurnSpeed;
        public ReactiveCounter AttackTrigger;
        public Transform Facing;
        public float MaxMove = 2f, MaxTurn = 1f;
        public bool WasAlive;
        public Transform AimTarget;
        public float AimUntil;
        public float DeadSince = -1f;
        public bool Spawning;
        public float SpawnStarted, SpawnedAt, LastZoneCheck;
        public int Spawns, Deaths, Attacks, GateKillsBlocked;
        public EnemySpawnBehavior Spawner; public IntPtr SpawnerOf;
        public Screens.View View = Screens.View.Third;
        public Transform HeadBone;
        public bool LastNorth;
        public PadInput Last;
        public Animator Anim;
        public float LastAttackAt = -10f, NextSpeedCheck;
        public readonly float[] SpecialAt = { -100f, -100f, -100f };
        public int Specials;
        public ReactiveSourceFloat AnimSpeedVar;
        public Transform Vars;
        public Transform Target;
        public float LastYaw, YawRate, CheckClipAt, PendingSince;
        public bool PendingStarted, SpeedDirty;
        public bool LastAttack;
        public string Status = "idle";
        // The game's "free for all" (custom game menu) off: the arena's gladiators are all team 0 and only go for the
        // headset player (team 1). Player gladiators join them, so the arena's gladiators leave them alone.
        // Free for all on: everyone on their own team.
        public int Team => FreeForAll() ? 10 + Index : 0;
    }

    public static readonly Slot[] Slots = Enumerable.Range(0, MaxSlots).Select(i => new Slot { Index = i }).ToArray();
    static Camera _cam;
    public static Camera PartyCam => Screens.CamOf(0);
    static ResettableCancellation _cancel;
    public static bool GodMode;

    // Player settings: UserData/MelonPreferences.cfg, section [GornCoop].
    public static class Settings
    {
        static MelonLoader.MelonPreferences_Category _cat;
        public static MelonLoader.MelonPreferences_Entry<string> Hotkey, Arena, ScreensHotkey;
        public static MelonLoader.MelonPreferences_Entry<bool> NoEnemyWaves, FollowCamera, Corridor;
        public static MelonLoader.MelonPreferences_Entry<float> AnimSpeed, TurnBoost, DyingStep, DyingMin;
        public static MelonLoader.MelonPreferences_Entry<float> FollowDistance, FollowHeight, RespawnSeconds;
        public static void Load()
        {
            _cat = MelonLoader.MelonPreferences.CreateCategory("GornCoop");
            Hotkey = _cat.CreateEntry("Hotkey", "F8", description: "Keyboard key that opens the GornCoop menu: F1..F24, a letter or digit, Insert, Home, End, PageUp, PageDown, Pause. Select/Share on a gamepad opens it too");
            Arena = _cat.CreateEntry("Arena", "FleshArenaCustom", description: "Arena scene (the Hub's custom game arenas, no story scripts): FleshArenaCustom, BloodArenaCustom, BoneArenaCustom, BrainArenaCustom, GutsArenaCustom, OGArenaCustom");
            // 0.2-0.4 used the endless scenes, which carry story/boss logic: move old settings to the custom game ones.
            if (Arena.Value.EndsWith("ArenaEndless")) Arena.Value = Arena.Value.Replace("ArenaEndless", "ArenaCustom");
            NoEnemyWaves = _cat.CreateEntry("NoEnemyWaves", true, description: "Switch off the arena's own enemy waves while party mode runs");
            Corridor = _cat.CreateEntry("Corridor", true, description: "Start in the armory corridor (take weapons there, walk through the portal into the arena)");
            FollowCamera = _cat.CreateEntry("FollowCamera", true, description: "One gamepad player: third-person camera behind the gladiator (false = view from above)");
            FollowDistance = _cat.CreateEntry("FollowDistance", 4.5f, description: "Third-person camera: metres behind the gladiator");
            FollowHeight = _cat.CreateEntry("FollowHeight", 2.0f, description: "Third-person camera: metres above the gladiator's chest");
            RespawnSeconds = _cat.CreateEntry("RespawnSeconds", 5f, description: "Seconds before a dead player gladiator comes back, 0 to 5");
            DyingStep = _cat.CreateEntry("DyingStepSeconds", 1f, description: "Headset player: each dying after a rescue is this many seconds shorter (0 = as the game)");
            DyingMin = _cat.CreateEntry("DyingMinSeconds", 3f, description: "Headset player: dying never gets shorter than this");
            AnimSpeed = _cat.CreateEntry("PlayerAnimSpeed", 1.4f, description: "Player gladiators: animation speed (walking, running, attacks), 1 = like the arena's gladiators");
            TurnBoost = _cat.CreateEntry("PlayerTurnSpeed", 2.5f, description: "Player gladiators: turning speed, 1 = like the arena's gladiators");
            ScreensHotkey = _cat.CreateEntry("ScreensHotkey", "F7", description: "Keyboard key that opens the players' screens menu (split screen)");
            Screens.LoadSettings(_cat);
            Pads.LoadSettings(_cat);
            Moves.LoadSettings(_cat);
            _cat.SaveToFile(false);
        }
    }

    static bool _partyRequested;
    static string _waitScene;

    // F8 (or Select/Share on a gamepad): open the menu. "Start" in the menu does what F8 did in 0.2.0.
    static void PollHotkey()
    {
        bool pad = false;
        foreach (var g in Gamepad.all) if (g.added && g.selectButton.wasPressedThisFrame) pad = true;
        if (WinKeys.Pressed(WinKeys.Parse(Settings.Hotkey.Value)) || pad) Menu.Toggle();
        if (WinKeys.Pressed(WinKeys.Parse(Settings.ScreensHotkey.Value))) Menu.Toggle(1);
    }

    // Go to the party arena (or stay, if already in an arena), switch the waves off, give the first gamepad a gladiator.
    public static void StartParty(bool reload = false)
    {
        Mod.I.LoggerInstance.Msg("party: start" + (reload ? " (new round)" : ""));
        _partyRequested = true;
        if (!reload && FindSpawner() != null && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == ChosenArena()) { StartPartyHere(); return; }
        _waitScene = ChosenArena();
        // Through the armory corridor of the arena's world first: the VR player takes weapons there and walks
        // into the arena through the corridor's portal (pointed at our arena on load, see PatchCorridor).
        var first = Settings.Corridor.Value ? CorridorFor(_waitScene) : _waitScene;
        _corridorScene = first != _waitScene ? first : null;
        try { Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance.LoadSceneWithTransition(first, Color.black, 0.2f, 0); }
        catch (Exception e) { Mod.I.LoggerInstance.Error("party: cannot load " + first + ": " + e.Message); _partyRequested = false; }
    }

    static string _corridorScene;
    static float _corridorPatchUntil = -1f;

    // The arena is the one picked in the Hub's custom game menu: the IntGlobalVariable CustomGameSelectedLevel (saved),
    // an index into the custom portal's list. The list is read from the Hub when we see it; the fallback is its order
    // as observed in GORN 2 (Steam build of 2026-12).
    static string[] _customLevels = { "GutsArenaCustom", "FleshArenaCustom", "BoneArenaCustom", "BloodArenaCustom", "BrainArenaCustom", "OGArenaCustom" };
    static string _chosen; static float _chosenAt = -10f;
    public static string ChosenArena()
    {
        if (_chosen != null && Time.unscaledTime - _chosenAt < 1f) return _chosen;
        _chosenAt = Time.unscaledTime;
        return _chosen = ReadChosenArena();
    }

    static string ReadChosenArena()
    {
        int idx = -1;
        try
        {
            foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.IntGlobalVariable>())
                if (v.name == "CustomGameSelectedLevel") { idx = v.Variable.Value; break; }
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("custom level read: " + e.Message); }
        try
        {
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Il2CppCortopia.Scripts.Reactivity.Converters.ReactiveStringList>(true))
            {
                if (l.name != "PortalLogicCustom" || l.strings == null || l.strings.Count == 0) continue;
                var a = new string[l.strings.Count];
                for (int i = 0; i < a.Length; i++) a[i] = l.strings[i];
                _customLevels = a;
                break;
            }
        }
        catch { }
        if (idx >= 0 && idx < _customLevels.Length) return _customLevels[idx];
        return Settings.Arena.Value;
    }

    // Test helper: read or set a game global variable (int, float or bool) by name, e.g. CustomGameSetPlayerScale.
    static string ScreenFx()
    {
        var go = GameObject.Find("Player(Clone)/XR Origin/Rotation/Camera Offset/Main Camera/ScreenEffectAnimator");
        if (go == null) return "no ScreenEffectAnimator";
        var an = go.GetComponent<Animator>();
        var sb = new System.Text.StringBuilder();
        var st = an.GetCurrentAnimatorStateInfo(0);
        sb.Append($"speed {an.speed} state {st.fullPathHash} t {st.normalizedTime:0.000} len {st.length:0.00} sp {st.speed:0.000} spm {st.speedMultiplier:0.000} layers {an.layerCount}");
        for (int l = 1; l < an.layerCount; l++) { var s2 = an.GetCurrentAnimatorStateInfo(l); sb.Append($" | L{l} {s2.fullPathHash} t {s2.normalizedTime:0.000} len {s2.length:0.00} w {an.GetLayerWeight(l):0.00}"); }
        foreach (var p in an.parameters)
        {
            sb.Append(" | ").Append(p.name).Append('=');
            if (p.type == AnimatorControllerParameterType.Float) sb.Append(an.GetFloat(p.name).ToString("0.000"));
            else if (p.type == AnimatorControllerParameterType.Int) sb.Append(an.GetInteger(p.name));
            else if (p.type == AnimatorControllerParameterType.Bool) sb.Append(an.GetBool(p.name));
            else sb.Append("trig");
        }
        return sb.ToString();
    }

    static string GlobalVars(string part)
    {
        var sb = new System.Text.StringBuilder();
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.FloatGlobalVariable>())
            if (v.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) sb.Append("f ").Append(v.name).Append('=').Append(v.Variable.Value.ToString(ci)).Append('\n');
        foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.IntGlobalVariable>())
            if (v.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) sb.Append("i ").Append(v.name).Append('=').Append(v.Variable.Value).Append('\n');
        foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.BoolGlobalVariable>())
            if (v.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) sb.Append("b ").Append(v.name).Append('=').Append(v.Variable.Value).Append('\n');
        return sb.ToString();
    }

    static string GlobalVar(string name, string value)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.FloatGlobalVariable>())
            if (v.name == name) { if (value != null) v.Set(float.Parse(value, ci)); return name + "=" + v.Variable.Value.ToString(ci); }
        foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.IntGlobalVariable>())
            if (v.name == name) { if (value != null) v.Set(int.Parse(value)); return name + "=" + v.Variable.Value; }
        foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.BoolGlobalVariable>())
            if (v.name == name) { if (value != null) v.Set(value == "1" || value == "true"); return name + "=" + v.Variable.Value; }
        return "no global variable " + name;
    }

    public static string ChosenArenaTitle()
    {
        var a = ChosenArena();
        foreach (var (k, n) in new[] { ("Flesh", "Плоть"), ("Blood", "Кровь"), ("Bone", "Кости"), ("Brain", "Мозг"), ("Guts", "Кишки"), ("OG", "Классика") })
            if (a.StartsWith(k)) return n;
        return a;
    }

    public static string CorridorFor(string arena)
    {
        foreach (var w in new[] { "Flesh", "Blood", "Bone", "Brain", "Guts" })
            if (arena.StartsWith(w)) return w + "Corridor";
        return "FleshCorridor";
    }

    // Point every scene the corridor's portals can open at our arena.
    static void PatchCorridor()
    {
        if (_corridorPatchUntil < 0 || Time.time > _corridorPatchUntil) return;
        if (Time.frameCount % 30 != 0) return;
        int n = 0;
        try
        {
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Il2CppCortopia.Scripts.Reactivity.Converters.ReactiveStringList>(true))
            {
                var go = l.gameObject.name;
                if (go != "TunnelPortal" && go != "RoomPortal") continue;
                var list = l.strings;
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++) if (list[i] != _waitScene) { list[i] = _waitScene; n++; }
            }
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("party: corridor patch: " + e.Message); _corridorPatchUntil = -1f; return; }
        if (n > 0) Mod.I.LoggerInstance.Msg($"party: corridor portal now leads to {_waitScene} ({n} entries)");
    }

    // Leave party mode and go back to the Hub.
    public static void EndParty()
    {
        Mod.I.LoggerInstance.Msg("party: end, back to the Hub");
        _partyRequested = false; _startAt = -1f;
        foreach (var s in Slots) if (s.Joined) Leave(s);
        try { Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance.LoadSceneWithTransition("Hub", Color.black, 0.2f, 0); }
        catch (Exception e) { Mod.I.LoggerInstance.Error("party: cannot load Hub: " + e.Message); }
    }

    public static bool InParty => Slots.Any(s => s.Joined);

    static void StartPartyHere()
    {
        if (Settings.NoEnemyWaves.Value) StopEnemyWaves();
        if (!Slots.Any(s => s.Joined))
        {
            // Every connected gamepad joins, in the order Windows connected them: the first one is player 1 (screen 1).
            foreach (var pad in PadsInOrder())
            {
                var free = Slots.FirstOrDefault(x => !x.Joined && x.Index < Screens.ScreenCount);
                if (free == null) break;
                free.Pad = pad; Join(free, false);
            }
            if (!Slots.Any(s => s.Joined)) Mod.I.LoggerInstance.Msg("party: no gamepad found; connect one and it joins");
        }
        _partyRequested = false;
    }

    // The endless waves are a behaviour tree "<Name>Endless(Clone)/EndlessBT" in the arena scene. Turning it off
    // stops the waves (and the salute wait); the spawners under it still work when the mod calls them.
    static float _wavesWatchUntil = -1f;
    // Some maps instantiate the wave prefab a moment after the scene loads: keep looking for a while.
    static void WatchEnemyWaves()
    {
        if (Time.time > _wavesWatchUntil || Time.frameCount % 30 != 0) return;
        if (!InParty || !Settings.NoEnemyWaves.Value) return;
        StopEnemyWaves();
    }

    static void StopEnemyWaves()
    {
        // Endless: <World>Endless(Clone)/EndlessBT. Custom game: CustomGame<World>(Clone)/CustomGameBehavior, wherever the
        // prefab sits (its CustomGameSettings sibling, which applies the Hub menu's settings, stays on).
        foreach (var t in UnityEngine.Object.FindObjectsOfType<Transform>())
        {
            if (t.name != "EndlessBT" && t.name != "CustomGameBehavior") continue;
            var p = t.parent;
            if (p == null || !p.name.EndsWith("(Clone)")) continue;
            if (t.name == "EndlessBT" && !p.name.EndsWith("Endless(Clone)")) continue;
            if (t.name == "CustomGameBehavior" && !p.name.StartsWith("CustomGame")) continue;
            if (t.name == "CustomGameBehavior")
            {
                // Keep the custom game tree active: its weapon lists (RandomizeRight/LeftWeapon) only load the picked
                // weapon while active, and Spawn waits for that. Its waves start after the salute: switch off the
                // salute step instead, so the waves never start.
                var sal = t.Find("Sequence/SaluteSequence");
                if (sal == null || !sal.gameObject.activeSelf) continue;
                sal.gameObject.SetActive(false);
                Mod.I.LoggerInstance.Msg("party: enemy waves off (" + p.name + ", salute step off)");
                continue;
            }
            t.gameObject.SetActive(false);
            Mod.I.LoggerInstance.Msg("party: enemy waves off (" + p.name + ")");
        }
    }

    public static void OnSceneLoaded(string sceneName = null)
    {
        if (_partyRequested && sceneName == _waitScene) _startAt = Time.time + 1f;
        // Keep patching for a few seconds: some corridor objects fill their lists a moment after the scene event.
        _corridorPatchUntil = _partyRequested && sceneName != null && sceneName == _corridorScene ? float.MaxValue : -1f;
        _wavesWatchUntil = Time.time + 30f;
        VrBody.Reset(); _fx = null; VrDyingLeft = -1f;
        Markers.Reset();
        MatchOver = false; VrHp = -1;
        foreach (var s in Slots)
        {
            s.Root = null; s.Life = null; s.Spawning = false; s.DeadSince = -1f;
            if (s.Joined) s.Status = "waiting for arena";
        }
        _cam = null;
        Screens.Reset();
        _preloaded = false;
        _spawner = null; _spawnerScan = -10f; _hadArena = false;
        ResetDying();
    }

    // The game loads Addressables at BelowNormal priority: on the test VM a fresh arena keeps ~200 FX/SFX loads open
    // for minutes and a spawned gladiator waits behind them. High priority drains them in seconds. Only while a
    // party gladiator is spawning; afterwards the game's own priority comes back.
    static UnityEngine.ThreadPriority? _savedPriority;
    static void BoostLoading(bool on)
    {
        try
        {
            if (on)
            {
                if (Application.backgroundLoadingPriority != UnityEngine.ThreadPriority.High)
                {
                    _savedPriority ??= Application.backgroundLoadingPriority;
                    Application.backgroundLoadingPriority = UnityEngine.ThreadPriority.High;
                }
            }
            else if (_savedPriority != null)
            {
                Application.backgroundLoadingPriority = _savedPriority.Value;
                _savedPriority = null;
            }
        }
        catch { }
    }

    static bool _preloaded;
    static void Preload()
    {
        if (_preloaded) return;
        var sp = FindSpawner();
        if (sp == null) return;
        _preloaded = true;
        try { UnityEngine.AddressableAssets.Addressables.LoadAssetAsync<GameObject>(sp.enemyPrefab.RuntimeKey); } catch { }
    }

    static float _startAt = -1f;

    public static void Update()
    {
        PollHotkey();
        Menu.Poll();
        PatchCorridor();
        WatchEnemyWaves();
        if (_startAt > 0 && Time.time >= _startAt)
        {
            // The arena's own objects (spawners, the endless tree) can appear a little after the scene event.
            if (FindSpawner() != null) { _startAt = -1f; StartPartyHere(); }
            else if (Time.time - _startAt > 20f) { _startAt = -1f; _partyRequested = false; Mod.I.LoggerInstance.Warning("party: no arena spawner found"); }
        }
        PollRealPads();
        // An arena is a scene named *Arena* with a spawner found in it once (the scan runs every 2 s, so remember it
        // for this scene; 0.6.0 kept it forever and the Hub kept showing the players' screens).
        bool arena = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name.Contains("Arena") && (_hadArena || FindSpawner() != null);
        _hadArena = arena;
        if (arena) Preload();
        if (arena && Slots.Any(s => s.Joined)) WatchVrHealth();
        foreach (var s in Slots)
        {
            if (!s.Joined) continue;
            if (!arena) { s.Status = "no arena here"; continue; }
            Tick(s);
        }
        Screens.Update(arena && Slots.Any(s => s.Joined));
        BoostLoading(Slots.Any(s => s.Joined && (s.Spawning || (s.Root != null && s.MoveSpeed == null))));
    }

    // ---------- input ----------
    // A VR player is in the headset, not at the desktop window, so the game window is usually not focused.
    // Unity's default (ResetAndDisableNonBackgroundDevices) then switches gamepads off. Keep them on.
    static float _focusFix = -10f;
    static void KeepPadsInBackground()
    {
        if (Time.unscaledTime - _focusFix < 1f) return;
        _focusFix = Time.unscaledTime;
        try
        {
            var st = InputSystem.settings;
            var mode = Environment.GetEnvironmentVariable("GORNCOOP_BG") ?? "ignore";
            if (mode == "default") { foreach (var d0 in InputSystem.devices) if (d0 is Gamepad && !d0.enabled) InputSystem.EnableDevice(d0); return; }
            if (st.backgroundBehavior != InputSettings.BackgroundBehavior.IgnoreFocus)
            {
                st.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                Mod.I.LoggerInstance.Msg("party: gamepads now work while the window is not focused");
            }
            foreach (var d in InputSystem.devices)
                if (d is Gamepad && !d.enabled) InputSystem.EnableDevice(d);
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("party: background input: " + e.Message); }
    }

    static bool _deviceLog;
    public static void HookDeviceLog()
    {
        if (_deviceLog) return;
        _deviceLog = true;
        try
        {
            InputSystem.add_onDeviceChange((Il2CppSystem.Action<InputDevice, InputDeviceChange>)new Action<InputDevice, InputDeviceChange>((d, c) =>
            {
                try { Mod.I.LoggerInstance.Msg($"input: {c} {d?.name} ({d?.description.product}) frame={Time.frameCount} focused={Application.isFocused}"); } catch { }
            }));
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("input log: " + e.Message); }
        // Who removes devices: log managed callers of InputSystem.RemoveDevice / DisableDevice.
        try
        {
            var h = new HarmonyLib.Harmony("gorncoop.inputlog");
            var pre = new HarmonyLib.HarmonyMethod(typeof(PartyMode).GetMethod(nameof(DeviceCallPrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
            foreach (var m in typeof(InputSystem).GetMethods())
                if ((m.Name == "RemoveDevice" || m.Name == "DisableDevice") && !m.ContainsGenericParameters) h.Patch(m, prefix: pre);
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("input log patch: " + e.Message); }
    }

    static void DeviceCallPrefix(System.Reflection.MethodBase __originalMethod, object[] __args)
    {
        try
        {
            var d = __args.Length > 0 ? __args[0] as InputDevice : null;
            Mod.I.LoggerInstance.Msg($"input: {__originalMethod.Name}({d?.name}) called");
            UnityEngine.Debug.Log("GORNCOOP-INPUT " + __originalMethod.Name + " " + d?.name);
        }
        catch { }
    }

    public static string PadsReport()
    {
        var sb = new StringBuilder();
        sb.Append($"focused={Application.isFocused} background={InputSystem.settings.backgroundBehavior}\n");
        var all = Gamepad.all;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            sb.Append($"{i} {p.displayName} enabled={p.enabled} stick={p.leftStick.ReadValue()} south={p.buttonSouth.isPressed} r2={p.rightTrigger.ReadValue():F2} start={p.startButton.isPressed}\n");
        }
        return sb.ToString();
    }

    // Gamepads in the order Windows connected them (the Input System numbers devices as they are added).
    static List<Gamepad> PadsInOrder()
    {
        var l = new List<Gamepad>();
        foreach (var g in Gamepad.all) if (g != null && g.added && !Pads.Ignored(g)) l.Add(g);
        l.Sort((a, b) => a.deviceId.CompareTo(b.deviceId));
        return l;
    }

    // One gamepad line of the screens menu.
    public static string PadLine(Gamepad g)
    {
        string state;
        if (Pads.Ignored(g)) state = Pads.TwinOf.ContainsKey(g.deviceId) ? "не играет (двойник другого геймпада)" : "не играет";
        else
        {
            var s = Slots.FirstOrDefault(x => x.Pad != null && x.Pad.deviceId == g.deviceId);
            int order = PadsInOrder().FindIndex(p => p.deviceId == g.deviceId);
            state = s != null ? "игрок " + (s.Index + 1) : "станет игроком " + (order + 1) + " в бою";
        }
        return $"«{g.displayName}»  —  {state}";
    }

    // Who plays on screen i (players and screens share numbers).
    public static string ScreenOwner(int i)
    {
        var s = Slots[i];
        if (s.Joined) return "игрок " + (i + 1) + (s.Virtual ? " (бот)" : s.Pad != null ? " — " + s.Pad.displayName : "");
        var pads = PadsInOrder();
        return i < pads.Count ? "игрок " + (i + 1) + " — " + pads[i].displayName : "свободен";
    }

    static void PollRealPads()
    {
        Pads.Watch();
        // Fewer screens chosen than players: the players without a screen leave (bots of the tests stay).
        foreach (var s in Slots)
            if (s.Joined && !s.Virtual && s.Index >= Screens.ScreenCount) { Mod.I.LoggerInstance.Msg($"party: slot {s.Index} has no screen in this layout, leaves"); Leave(s); }
        // A gamepad marked as unused (a twin of another, or by hand in the screens menu) gives up its player:
        // that player's gladiator goes to the last player's gamepad, and the last player leaves.
        foreach (var s in Slots)
        {
            if (!s.Joined || s.Virtual || s.Pad == null || !Pads.Ignored(s.Pad)) continue;
            var last = Slots.Where(o => o.Joined && !o.Virtual && o.Index > s.Index && o.Pad != null && !Pads.Ignored(o.Pad)).OrderByDescending(o => o.Index).FirstOrDefault();
            Mod.I.LoggerInstance.Msg($"party: slot {s.Index} gamepad {s.Pad.displayName} is not used; " + (last != null ? $"slot {last.Index}'s gamepad takes it over" : "slot leaves"));
            if (last != null) { s.Pad = last.Pad; s.PadLost = false; Leave(last); }
            else Leave(s);
        }
        HookDeviceLog();
        KeepPadsInBackground();
        bool party = InParty;
        foreach (var pad in PadsInOrder())
        {
            var owner = Slots.FirstOrDefault(s => s.Pad != null && s.Pad.deviceId == pad.deviceId);
            if (owner != null) continue;
            // A player whose gamepad dropped out gets the next gamepad that shows up: same player, same screen.
            var orphan = Slots.Where(s => s.Joined && s.PadLost).OrderBy(s => s.Index).FirstOrDefault();
            if (orphan != null)
            {
                orphan.Pad = pad; orphan.PadLost = false;
                Mod.I.LoggerInstance.Msg($"party: slot {orphan.Index} gamepad back ({pad.displayName})");
                continue;
            }
            // During a party every new gamepad joins by itself (connection order = player number); before it, Start.
            if (party || pad.startButton.wasPressedThisFrame)
            {
                // As many players as the layout has screens.
                var free = Slots.FirstOrDefault(s => !s.Joined && s.Index < Screens.ScreenCount);
                if (free != null) { free.Pad = pad; Join(free, false); }
            }
        }
    }

    static bool AnyButton(Gamepad p) =>
        p.startButton.wasPressedThisFrame || p.buttonSouth.wasPressedThisFrame || p.buttonEast.wasPressedThisFrame ||
        p.buttonWest.wasPressedThisFrame || p.buttonNorth.wasPressedThisFrame || p.rightTrigger.wasPressedThisFrame;

    static PadInput Read(Slot s)
    {
        if (s.Virtual) return s.VirtualInput;
        if (s.Pad == null) return default;
        if (!s.Pad.added)
        {
            // Unity removed the device (unplugged, or a USB hiccup). Keep the gladiator; the next gamepad that
            // presses a button takes it back (see PollRealPads).
            Mod.I.LoggerInstance.Msg($"party: slot {s.Index} lost its gamepad; press any button on a gamepad to take it back");
            s.Pad = null;
            s.PadLost = true;
            return default;
        }
        return new PadInput
        {
            Move = s.Pad.leftStick.ReadValue(),
            Attack = s.Pad.buttonSouth.isPressed || s.Pad.rightTrigger.isPressed,
            Start = s.Pad.startButton.isPressed,
            North = s.Pad.buttonNorth.isPressed,
            Spin = s.Pad.buttonWest.isPressed,
            Jump = s.Pad.buttonEast.isPressed,
            Kick = s.Pad.rightShoulder.isPressed,
            Lock = s.Pad.leftShoulder.isPressed,
            Look = s.Pad.rightStick.ReadValue(),
        };
    }

    public static string Join(Slot s, bool isVirtual)
    {
        InstallPatches();
        if (s.Joined) return "slot " + s.Index + " already in";
        s.Joined = true;
        s.Virtual = isVirtual;
        s.View = (Screens.View)Mathf.Clamp(Screens.DefaultView?.Value ?? 1, 0, 2);
        s.Status = "joining";
        Mod.I.LoggerInstance.Msg($"party: slot {s.Index} joined ({(isVirtual ? "virtual" : s.Pad?.displayName)})");
        Mod.I.Bridge?.PushEvent("join", s.Index);
        return "slot " + s.Index + " joined";
    }

    public static string Leave(Slot s)
    {
        if (s.Root != null) UnityEngine.Object.Destroy(s.Root);
        s.Joined = false; s.Virtual = false; s.Pad = null; s.Root = null; s.Life = null; s.Status = "idle";
        return "slot " + s.Index + " left";
    }

    // ---------- match ----------
    // The VR player's death ends the match: gladiators freeze and stop respawning. The game itself then
    // restarts the arena (about 35 s later in endless mode), which starts a new round.
    public static bool MatchOver;
    public static float MatchOverAt;
    public static int VrHp = -1, VrHpMax = -1;
    static void WatchVrHealth()
    {
        try
        {
            var slm = Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance;
            int hp = slm.playerHealth.Reactive.Value;
            VrHpMax = slm.playerHealthMax.Reactive.Value;
            // Tests only (party god on): refill the headset player's health whenever a hit takes some.
            if (GodMode && hp > 0 && hp < VrHpMax) { int max = VrHpMax; slm.playerHealth.SetValue(ref max); hp = max; }
            if (!MatchOver && VrHp > 0 && hp <= 0)
            {
                MatchOver = true; MatchOverAt = Time.time;
                foreach (var s in Slots) s.VirtualInput = default;
                Mod.I.LoggerInstance.Msg("party: the VR player died, match over");
                Mod.I.Bridge?.PushEvent("matchover", 0);
            }
            VrHp = hp;
            ReadDying(hp);
        }
        catch { }
    }

    // Dying (hardcore: the first hit; normal: the last heart): the game plays a 15 s clip on the headset's
    // ScreenEffectAnimator (speed DyingAnimationSpeed) and kills the player at its end (PlayerFadedToDead) unless they
    // kill an enemy first. Remaining time = rest of that clip, in game seconds.
    public static float VrDyingLeft = -1f, VrDyingFrac;
    static Animator _fx;
    static Il2CppCortopia.Scripts.Reactivity.Singletons.Types.BoolGlobalVariable _dyingVar;
    static bool _wasDying;
    static int _dyingCount;
    static float _dyingStart, _dyingTotal = 16f, _baseDeathTime = -1f;
    static Il2CppCortopia.Scripts.Reactivity.Singletons.Types.FloatGlobalVariable _deathTimeVar;
    static bool _deathTimeChanged;

    /// A new match (or a new arena): dying starts again from the full time.
    public static void ResetDying() { _dyingCount = 0; _wasDying = false; ApplyDeathTime(); }

    // The game's dying timer is the global PlayerDeathTime (16 s; the screen effect only shows it). For the n-th
    // dying of a match it is set to base - step * n, not below the minimum; it is changed only while not dying.
    // Measured on the VM (hardcore hit until death): DeathTime 16 -> 23.8-26.6 s, 11 -> 16.9 s, 6 -> 10.9 s.
    static float Real(float deathTime) => 1.3f * deathTime + 2.8f;

    static void ApplyDeathTime()
    {
        try
        {
            if (_deathTimeVar == null)
                foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.FloatGlobalVariable>())
                    if (v.name == "PlayerDeathTime") { _deathTimeVar = v; break; }
            if (_deathTimeVar == null) return;
            if (_baseDeathTime < 0f) _baseDeathTime = _deathTimeVar.Variable.Value;
            float step = Mathf.Max(0f, Settings.DyingStep.Value);
            if (step <= 0f && !_deathTimeChanged) return;   // "as the game": leave the game's own value alone
            _deathTimeChanged = step > 0f;
            // DeathTime is not seconds: the dying screen effect runs at 16 / DeathTime speed (see Real()).
            float baseSec = Real(_baseDeathTime);
            float wantSec = Mathf.Max(Mathf.Min(Settings.DyingMin.Value, baseSec), baseSec - step * _dyingCount);
            float want = step > 0f ? Mathf.Max(0.3f, (wantSec - 2.8f) / 1.3f) : _baseDeathTime;
            // The game shortens it after a rescue too: never give more time than the game would.
            if (step > 0f && _dyingCount > 0) want = Mathf.Min(want, _deathTimeVar.Variable.Value);
            if (Mathf.Abs(_deathTimeVar.Variable.Value - want) > 0.01f)
            {
                _deathTimeVar.Set(want);
                Mod.I.LoggerInstance.Msg($"party: headset dying time for the next dying about {Real(want):F1}s (DeathTime {want:F2}, dying #{_dyingCount + 1} of this match)");
            }
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("party: dying time: " + e.Message); _deathTimeVar = null; }
    }

    static void ReadDying(int hp)
    {
        VrDyingLeft = -1f;
        if (_dyingVar == null)
            foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.BoolGlobalVariable>())
                if (v.name == "PlayerInDyingMode") { _dyingVar = v; break; }
        bool dying = _dyingVar != null && _dyingVar.Variable.Value && hp > 0 && !MatchOver;
        if (!dying)
        {
            if (_wasDying) { _wasDying = false; if (hp > 0 && !MatchOver) ApplyDeathTime(); }   // rescued: next dying is shorter
            else if (Time.frameCount % 30 == 0) ApplyDeathTime();
            return;
        }
        if (!_wasDying)
        {
            _wasDying = true;
            _dyingStart = Time.unscaledTime;   // the game slows time down while dying
            _dyingTotal = _deathTimeVar != null ? _deathTimeVar.Variable.Value : 16f;
            _dyingCount++;
            Mod.I.LoggerInstance.Msg($"party: headset dying #{_dyingCount}, about {Real(_dyingTotal):F1}s (DeathTime {_dyingTotal:F2})");
        }
        // Own countdown: the screen effect's clip time did not match (showed 1.6 s left with 8 s to go).
        float total = Real(_dyingTotal);
        VrDyingLeft = Mathf.Max(0f, total - (Time.unscaledTime - _dyingStart));
        VrDyingFrac = Mathf.Clamp01(VrDyingLeft / Mathf.Max(0.1f, total));
    }

    // ---------- per-slot ----------
    static void Tick(Slot s)
    {
        if (s.Root == null)
        {
            if (MatchOver) { s.Status = "match over"; return; }
            if (!ArenaStarted()) { s.Status = "waiting for the salute"; return; }
            if (!s.Spawning && !Slots.Any(o => o.Spawning) && !SpawnCallBusy() && (s.DeadSince < 0 || Time.time - s.DeadSince >= RespawnDelay)) BeginSpawn(s);
            if (s.Spawning) PollSpawn(s);
            return;
        }
        bool alive = s.Life != null && s.Life.IsAliveNonReactive;
        if (alive) s.WasAlive = true;
        if (s.Life != null && !alive && s.WasAlive)
        {
            if (s.DeadSince < 0)
            {
                s.DeadSince = Time.time; s.Deaths++; s.Status = "dead";
                Mod.I.LoggerInstance.Msg($"party: slot {s.Index} died {Time.time - s.SpawnedAt:F1}s after spawn");
                Mod.I.Bridge?.PushEvent("death", s.Index);
            }
            if (Time.time - s.DeadSince >= RespawnDelay) { s.Root = null; s.Life = null; s.MoveSpeed = null; }
            return;
        }
        if (s.MoveSpeed == null && !Possess(s)) return;
        if (!VrBody.Exists) VrBody.Ensure(s.Root);
        Drive(s, MatchOver || Menu.BlocksInput ? default : Read(s));
    }

    static bool _hadArena;
    static EnemySpawnBehavior _spawner;
    static float _spawnerScan = -10f;
    static EnemySpawnBehavior FindSpawner()
    {
        if (_spawner != null) return _spawner;
        if (Time.time - _spawnerScan < 2f) return null;
        _spawnerScan = Time.time;
        return _spawner = ScanSpawner();
    }

    static EnemySpawnBehavior ScanSpawner()
    {
        // A melee Rokibe spawn step of the arena's own wave logic: it brings weapons, armour and spawn FX.
        // Custom game arenas: CustomGame<World>(Clone)/.../SpawnRandomizedRokibeCustomGame/Spawn. Map gimmicks have
        // their own spawners (Bone: "Sequence (BoneElite)/SpawnEnemy"), never use those.
        bool custom = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name.EndsWith("Custom");
        EnemySpawnBehavior best = null;
        foreach (var o in UnityEngine.Object.FindObjectsOfType<EnemySpawnBehavior>(true))
        {
            string n, root;
            try { n = o.transform.parent?.name ?? ""; root = o.transform.root.name; } catch { continue; }
            if (custom)
            {
                if (o.name == "Spawn" && UnderCustomGame(o.transform))
                {
                    if (o.transform.parent != null && o.transform.parent.name == "SpawnRandomizedRokibeCustomGame") return Chosen(o);
                    best ??= o;
                }
                continue;
            }
            string gp; try { gp = o.transform.parent?.parent?.name ?? ""; } catch { gp = ""; }
            if (gp.StartsWith("Sequence(RandomWave01")) return Chosen(o);
            if (o.name.Contains("Creature")) continue;
            if (best == null || (best.name.Contains("Elite") && !o.name.Contains("Elite"))) best = o;
        }
        return best == null ? null : Chosen(best);
    }

    // Custom game wave prefab CustomGame<World>(Clone): a scene root on most maps, GameplayLogic/CustomGameSpawner/... on Bone.
    static bool UnderCustomGame(Transform t)
    {
        for (; t != null; t = t.parent)
            if (t.name.StartsWith("CustomGame") && t.name.EndsWith("(Clone)")) return true;
        return false;
    }

    static EnemySpawnBehavior Chosen(EnemySpawnBehavior o)
    {
        try { Mod.I.LoggerInstance.Msg($"party: spawner {o.transform.parent?.name}/{o.name} amount={o.enemyAmount} awaitAllDead={o.awaitAllDead}"); } catch { }
        return o;
    }

    // The custom game spawns a gladiator with a sequence: RandomizeArmorSet, RandomizeArmorLocations,
    // RandomizeRightWeapon, RandomizeLeftWeapon, then Spawn. The Randomize* steps write random ints that Spawn reads
    // (weapon list index, armour set index) and pick armour pieces. Calling Spawn alone gave every player gladiator
    // the same rock and shield and no armour: run the same steps first.
    static void RandomizeLoadout(EnemySpawnBehavior sp)
    {
        var seq = sp.transform.parent;
        if (seq == null) return;
        var picks = new List<string>();
        for (int i = 0; i < seq.childCount; i++)
        {
            var c = seq.GetChild(i);
            if (c == sp.transform) break;
            try
            {
                var r = c.GetComponent<Il2CppCortopia.Scripts.BehaviorTree.Common.SetRandomIntValueBehavior>();
                if (r != null)
                {
                    int step = 0;
                    try
                    {
                        int min = r.minValue.Reactive.Value; step = 1;
                        int max = r.maxValue.Reactive.Value, v = min; step = 2;
                        var coll = r.valueCollection; step = 3;
                        if (coll != null) { if (!coll.TryPullRandom(out v)) v = r.emptyCollectionFallbackValue; }
                        else v = max > min ? UnityEngine.Random.Range(min, max) : min;
                        step = 4;
                        // The weapon steps write to a ReactiveSourceInt on the same object; set that directly
                        // (their WritableBoundValue throws when used from here).
                        var src = c.GetComponent<Il2CppCortopia.Scripts.ReactiveComponents.ReactiveSourceInt>(); step = 5;
                        if (src != null) src.Set(v);
                        else
                        {
                            // The armour set index is a global variable (CustomGameRandomizedArmorIndex).
                            var w = r.value; step = 6;
                            string name = w.ReferenceName; step = 7;
                            if (!SetIntGlobal(name, v)) { step = 8; if (!w.TrySetValue(ref v)) w.SetValue(ref v); }
                        }
                        picks.Add(c.name + "=" + v);
                    }
                    catch (Exception e) { picks.Add(c.name + " failed at step " + step + ": " + e.GetType().Name); }
                    continue;
                }
                var a = c.GetComponent<Il2CppCortopia.Scripts.Character.ArmorLocationRandomizer>();
                if (a != null) { a.Randomize(); picks.Add(c.name); }
            }
            catch (Exception e) { picks.Add(c.name + " failed: " + e.Message); }
        }
        if (picks.Count > 0) Mod.I.LoggerInstance.Msg("party: loadout " + string.Join(", ", picks));
    }

    static readonly Dictionary<string, Il2CppCortopia.Scripts.Reactivity.Singletons.Types.IntGlobalVariable> IntGlobals = new();
    static bool SetIntGlobal(string name, int v)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (!IntGlobals.TryGetValue(name, out var g) || g == null)
        {
            g = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.IntGlobalVariable>())
                if (x.name == name) { g = x; break; }
            if (g == null) return false;
            IntGlobals[name] = g;
        }
        g.Set(v);
        return true;
    }

    static readonly HashSet<IntPtr> Known = new();

    public static bool UseSpawnCopies = false;
    // The game's spawn call runs on after the gladiator appears (spawn FX, gate). Starting the next spawn while it
    // runs cuts the previous one short and its gladiator dies (seen: "died 0.6 s after spawn" when two players spawn
    // within a second) and the new spawn never finishes. So the next spawn waits for the previous call to end.
    static Il2CppCysharp.Threading.Tasks.UniTask _spawnTask;
    static float _spawnTaskAt;
    static bool _spawnTaskLive;
    static bool SpawnCallBusy()
    {
        if (!_spawnTaskLive) return false;
        bool done;
        try { done = _spawnTask.Status != Il2CppCysharp.Threading.Tasks.UniTaskStatus.Pending; } catch { done = true; }
        if (done || Time.time - _spawnTaskAt > 30f)
        {
            _spawnTaskLive = false;
            Mod.I.LoggerInstance.Msg($"party: spawn call ended after {Time.time - _spawnTaskAt:F1}s ({(done ? "done" : "gave up waiting")})");
            return false;
        }
        return true;
    }
    // The arena picks a spawn gate that was not used for freeRandomSpawnPointDelay (12 s). The first spawn in an
    // arena takes about 15 s, so its gate counts as free again while that gladiator still stands in it, and the next
    // spawn there kills it (seen: 4 players, 3 gates used, slot 0 dead 1 s later). Mark every gate with a living
    // gladiator in it as just used.
    static void BlockOccupiedGates()
    {
        try
        {
            var ac = UnityEngine.Object.FindObjectOfType<Il2CppCortopia.Scripts.Arena.ArenaController>();
            if (ac == null) return;
            var pts = ac.spawningPoints; var last = ac._spawnPointsLastTimeSpawned;
            if (pts == null || last == null) return;
            var lives = UnityEngine.Object.FindObjectsOfType<Life>();
            for (int i = 0; i < pts.Length && i < last.Length; i++)
            {
                if (pts[i] == null) continue;
                var p = pts[i].position;
                foreach (var l in lives)
                {
                    if (l == null || !l.IsAliveNonReactive) continue;
                    // The gladiator's root stays where it spawned; its "Controller" child is where it really is.
                    var at = l.transform.Find("Controller"); 
                    var d = (at != null ? at.position : l.transform.position) - p; d.y = 0;
                    if (d.sqrMagnitude < 3.5f * 3.5f) { last[i] = Time.time; Mod.I.LoggerInstance.Msg($"party: gate {pts[i].name} busy ({l.name})"); break; }
                }
            }
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("party: gate check: " + e.Message); }
    }

    static void BeginSpawn(Slot s)
    {
        var shared = FindSpawner();
        if (shared == null) return;
        BlockOccupiedGates();
        // One spawn node per player: a new spawn from a node ends the gladiator that node spawned before (seen as a
        // player gladiator dying 0.6 s after another player's spawn, and the arena's spawns killing or holding back
        // the player's). The copy sits next to the original so it reads the same randomized loadout.
        if (UseSpawnCopies && (s.Spawner == null || s.SpawnerOf != shared.Pointer))
        {
            try
            {
                var go = UnityEngine.Object.Instantiate(shared.gameObject, shared.transform.parent);
                go.name = "GornCoopSpawn" + s.Index;
                s.Spawner = go.GetComponent<EnemySpawnBehavior>();
                s.SpawnerOf = shared.Pointer;
            }
            catch (Exception e) { Mod.I.LoggerInstance.Warning("party: spawn copy failed: " + e.Message); s.Spawner = null; }
        }
        var sp = UseSpawnCopies && s.Spawner != null ? s.Spawner : shared;
        Known.Clear();
        foreach (var tm in UnityEngine.Object.FindObjectsOfType<TeamMember>()) Known.Add(tm.Pointer);
        _cancel ??= new ResettableCancellation(false);
        RandomizeLoadout(shared);
        try { _spawnTask = sp.SpawnEnemies(_cancel.CancellationToken); _spawnTaskAt = Time.time; _spawnTaskLive = true; }
        catch (Exception e) { s.Status = "spawn failed: " + e.Message; return; }
        s.Spawning = true; s.SpawnStarted = Time.time; s.Status = "spawning";
    }

    static float _lastPoll;
    static void PollSpawn(Slot s)
    {
        if (Time.time - _lastPoll < 0.5f) return;
        _lastPoll = Time.time;
        // Take the gladiator only once the spawn call is over: while it runs, a short-lived Rokibe can show up and
        // die at once (seen on the first spawn in an arena), and possessing that one left the player dead.
        if (SpawnCallBusy()) return;
        foreach (var tm in UnityEngine.Object.FindObjectsOfType<TeamMember>())
        {
            if (Known.Contains(tm.Pointer)) continue;
            var life = tm.GetComponent<Life>();
            if (life == null || !life.IsAliveNonReactive) continue;
            if (Slots.Any(o => o.Root != null && o.Root.Pointer == tm.gameObject.Pointer)) continue;
            if (!tm.gameObject.name.StartsWith("Rokibe")) { Known.Add(tm.Pointer); continue; }
            s.Root = tm.gameObject;
            s.Life = tm.GetComponent<Life>();
            s.MoveSpeed = null;
            s.Spawning = false; s.DeadSince = -1f; s.Spawns++; s.WasAlive = false; s.SpawnedAt = Time.time;
            SetTeam(tm, s.Team);
            s.Status = "spawned";
            Mod.I.Bridge?.PushEvent("spawn", s.Index);
            return;
        }
        // Addressables loads have been seen to sit at 99% with no player input until another load is issued.
        if (Time.time - s.SpawnStarted > 600f) { s.Spawning = false; s.Status = "spawn timed out"; }
    }

    static float _lastKick;
    static void KickLoads()
    {
        if (Time.time - _lastKick < 1f) return;
        _lastKick = Time.time;
        try
        {
            var sp = FindSpawner();
            var key = sp?.enemyPrefab?.RuntimeKey;
            if (key != null) UnityEngine.AddressableAssets.Addressables.LoadAssetAsync<GameObject>(key);
        }
        catch { }
    }

    // Arena gates have TimedKillZones: a body entering one gets a KillTimer component that calls Life.Kill() after
    // about 12 s. Party gladiators spawn in the gates, so their KillTimers are skipped (enemies keep the vanilla rule).
    static HarmonyLib.Harmony _harmony;
    public static void InstallPatches()
    {
        if (_harmony != null) return;
        _harmony = new HarmonyLib.Harmony("gorncoop.party");
        var kill = typeof(Life).GetMethod("Kill", Type.EmptyTypes);
        _harmony.Patch(kill, prefix: new HarmonyLib.HarmonyMethod(typeof(PartyMode).GetMethod(nameof(KillPrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
        try
        {
            var kill2 = typeof(Life).GetMethods().First(m => m.Name == "Kill" && m.GetParameters().Length == 1);
            _harmony.Patch(kill2, prefix: new HarmonyLib.HarmonyMethod(typeof(PartyMode).GetMethod(nameof(KillWithEventPrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("party: Kill(event) patch: " + e.Message); }
    }

    // Log what killed a player gladiator (damage event contents), to tell weapon hits from falls and hazards.
    static void KillWithEventPrefix(Life __instance, object[] __args)
    {
        try
        {
            var owner = Slots.FirstOrDefault(x => x.Root != null && x.Root.Pointer == __instance.gameObject.Pointer);
            if (owner == null) return;
            var sb = new StringBuilder();
            object ev = __args.Length > 0 ? __args[0] : null;
            if (ev != null)
            {
                var hv = ev.GetType().GetProperty("HasValue")?.GetValue(ev);
                var val = ev.GetType().GetProperty("Value")?.GetValue(ev) ?? ev.GetType().GetField("value")?.GetValue(ev);
                sb.Append("hasValue=").Append(hv);
                if (val != null)
                    foreach (var pr in val.GetType().GetProperties())
                    {
                        if (pr.GetIndexParameters().Length > 0 || pr.Name == "Pointer" || pr.Name == "ObjectClass") continue;
                        object v; try { v = pr.GetValue(val); } catch { continue; }
                        if (v is UnityEngine.Object uo) v = uo != null ? uo.name + "@" + (uo is Component cc ? cc.transform.root.name : "") : "null";
                        sb.Append(' ').Append(pr.Name).Append('=').Append(v);
                        if (pr.Name == "Damage" && v != null)
                            foreach (var p2 in v.GetType().GetProperties())
                            {
                                if (p2.GetIndexParameters().Length > 0 || p2.Name == "Pointer" || p2.Name == "ObjectClass") continue;
                                object v2; try { v2 = p2.GetValue(v); } catch { continue; }
                                if (v2 is UnityEngine.Object u2) v2 = u2 != null ? u2.name + "@" + (u2 is Component c2 ? c2.transform.root.name : "") : "null";
                                sb.Append(" D.").Append(p2.Name).Append('=').Append(v2);
                            }
                    }
            }
            Mod.I.LoggerInstance.Msg($"party: slot {owner.Index} killed: {sb}");
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("party: kill log: " + e.Message); }
    }

    // Every scene load goes through SceneLoadManager.LoadSceneWithTransition(object key, ...).
    // Log each one (so a player's log shows what was loaded) and, while we walk the party through an armory
    // corridor, send its exit to the chosen arena whatever the corridor picked.
    static bool _loadPatched;
    public static void InstallLoadPatch()
    {
        if (_loadPatched) return;
        _loadPatched = true;
        try
        {
            var h = new HarmonyLib.Harmony("gorncoop.sceneload");
            var m = typeof(Il2CppCortopia.Scripts.Core.SceneLoadManager).GetMethod("LoadSceneWithTransition");
            h.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(PartyMode).GetMethod(nameof(LoadPrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)));
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("scene load patch: " + e.Message); }
    }

    static void LoadPrefix(ref Il2CppSystem.Object key)
    {
        try
        {
            var k = key == null ? "null" : key.GetIl2CppType().FullName == "System.String" ? Il2CppInterop.Runtime.IL2CPP.Il2CppStringToManaged(key.Pointer) : key.ToString();
            var from = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if (_partyRequested && _corridorScene != null && from == _corridorScene && _waitScene != null && k != _waitScene && k.Contains("Arena"))
            {
                Mod.I.LoggerInstance.Msg($"scene load: {k} from {from} -> redirected to {_waitScene}");
                key = new Il2CppSystem.Object(Il2CppInterop.Runtime.IL2CPP.ManagedStringToIl2Cpp(_waitScene));
                return;
            }
            Mod.I.LoggerInstance.Msg($"scene load: {k} (from {from})");
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("scene load log: " + e.Message); }
    }

    static bool _allowKill;
    // Life.Kill() without a damage event on a party gladiator that carries a gate KillTimer: skip it.
    static bool KillPrefix(Life __instance)
    {
        if (_allowKill) return true;
        try
        {
            var go = __instance.gameObject;
            if (go.name.StartsWith("Rokibe"))
            {
                var owner = Slots.FirstOrDefault(x => x.Root != null && x.Root.Pointer == go.Pointer);
                if (owner != null) Mod.I.LoggerInstance.Msg($"party: Life.Kill on {go.name} slot={(owner != null ? owner.Index.ToString() : "-")} killTimer={go.GetComponent<TimedKillZone.KillTimer>() != null} pos={go.transform.position}");
            }
            foreach (var s in Slots)
                if (s.Root != null && s.Root.Pointer == go.Pointer && go.GetComponent<TimedKillZone.KillTimer>() != null)
                {
                    s.GateKillsBlocked++;
                    return false;
                }
        }
        catch { }
        return true;
    }

    // With the arena's waves on, player gladiators come out with the arena's gladiators: after the headset player's
    // salute (the custom game sets CustomIsUnderway). With waves off nothing waits for a salute: come out at once.
    static Il2CppCortopia.Scripts.Reactivity.Singletons.Types.BoolGlobalVariable _underwayVar;
    static bool ArenaStarted()
    {
        if (Settings.NoEnemyWaves.Value) return true;
        if (!UnityEngine.SceneManagement.SceneManager.GetActiveScene().name.EndsWith("Custom")) return true;
        try
        {
            if (_underwayVar == null)
                foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.BoolGlobalVariable>())
                    if (v.name == "CustomIsUnderway") { _underwayVar = v; break; }
            return _underwayVar == null || _underwayVar.Variable.Value;
        }
        catch { return true; }
    }

    static Il2CppCortopia.Scripts.Reactivity.Singletons.Types.BoolGlobalVariable _ffaVar;
    public static bool FreeForAll()
    {
        try
        {
            if (_ffaVar == null)
                foreach (var v in Resources.FindObjectsOfTypeAll<Il2CppCortopia.Scripts.Reactivity.Singletons.Types.BoolGlobalVariable>())
                    if (v.name == "FreeForAll") { _ffaVar = v; break; }
            return _ffaVar == null || _ffaVar.Variable.Value;
        }
        catch { return true; }
    }

    static void SetTeam(TeamMember tm, int team)
    {
        try { tm.team.defaultValue = team; tm.team.ResetToDefaultValue(); } catch (Exception e) { Mod.I.LoggerInstance.Warning("party: team set failed: " + e.Message); }
    }

    static bool Possess(Slot s)
    {
        var ai = s.Root.transform.Find(AiPath);
        if (ai == null || ai.childCount == 0) { s.Status = "waiting for AI"; return false; }
        var brain = ai.GetChild(0);
        var vars = brain.Find(VarsPath);
        if (vars == null) { s.Status = "no AI variables"; return false; }
        // Switch the AI's decision making off; its variables stay and the body keeps reading them.
        foreach (var n in new[] { "BehaviorStart", "OverrideTargetFinder" })
        {
            var t = brain.Find(n);
            if (t != null) t.gameObject.SetActive(false);
        }
        s.MoveSpeed = vars.Find("MoveSpeed")?.GetComponent<ReactiveSourceFloat>();
        s.StrafeSpeed = vars.Find("StrafeSpeed")?.GetComponent<ReactiveSourceFloat>();
        s.TurnSpeed = vars.Find("RequestedTurnSpeed")?.GetComponent<ReactiveSourceFloat>();
        s.AttackTrigger = vars.Find("AttackTrigger")?.GetComponent<ReactiveCounter>();
        s.Vars = vars; s.Anim = null; s.AnimSpeedVar = null; s.Target = null;
        s.MaxMove = ReadFloat(vars, "MaxMoveSpeed", 2.5f);
        s.MaxTurn = ReadFloat(vars, "MaxTurnSpeed", 1f);
        // "Controller" carries the gladiator's heading (its Hips bone is rotated 90 degrees).
        s.Facing = s.Root.transform.Find("Controller") ?? s.Root.transform;
        s.HeadBone = null;
        foreach (var t in s.Root.GetComponentsInChildren<Transform>(true)) if (t.name == "Head") { s.HeadBone = t; break; }
        s.Status = s.MoveSpeed != null ? "playing" : "no MoveSpeed";
        Mod.I.LoggerInstance.Msg($"party: slot {s.Index} possessed {s.Root.name} maxMove={s.MaxMove} maxTurn={s.MaxTurn} facing={s.Facing.name}");
        return s.MoveSpeed != null;
    }

    static float ReadFloat(Transform vars, string name, float fallback)
    {
        try
        {
            var c = vars.Find(name)?.GetComponent<ReactiveSourceFloat>();
            if (c == null) return fallback;
            var v = c.Value.Value;
            return v > 0.01f ? v : fallback;
        }
        catch { return fallback; }
    }

    // Lock-on steering through the AI turn request. Turning the root transform directly was tried and
    // dropped: the physics body takes it as an impact and the gladiator dies (2 of 4 test runs).
    public static float SteerAhead = 0.5f, SteerGain = 60f, SteerDead = 6f;

    static void Drive(Slot s, PadInput inp)
    {
        {
            var fy = s.Facing.forward; float y = Mathf.Atan2(fy.x, fy.z) * Mathf.Rad2Deg;
            if (Time.deltaTime > 0f) s.YawRate = Mathf.Lerp(s.YawRate, Mathf.DeltaAngle(s.LastYaw, y) / Time.deltaTime, 0.5f);
            s.LastYaw = y;
        }
        Moves.ApplySpeed(s, s.Vars);
        Moves.LogClip(s);
        var last = s.Last; s.Last = inp;
        if (s.Virtual) { s.VirtualInput.Spin = s.VirtualInput.Jump = s.VirtualInput.Kick = s.VirtualInput.Lock = false; }   // bot one-shots
        // Step out of the gate by itself right after coming out: a gladiator still standing in a gate dies when the
        // game spawns the next one through it.
        if (Time.time - s.SpawnedAt < 2.2f && inp.Move.magnitude < 0.2f)
        {
            s.MoveSpeed.Set(s.MaxMove); s.StrafeSpeed?.Set(0f); s.TurnSpeed?.Set(0f);
            return;
        }
        if (inp.North && !last.North) Screens.NextView(s);
        if (inp.Lock && !last.Lock) Moves.NextTarget(s);
        Moves.CheckTarget(s);
        bool pressed = inp.Attack && !last.Attack;
        if (inp.Spin && !last.Spin) Moves.Special(s, Moves.Kind.Spin);
        if (inp.Jump && !last.Jump) Moves.Special(s, Moves.Kind.Jump);
        if (inp.Kick && !last.Kick) Moves.Special(s, Moves.Kind.Kick);

        var move = inp.Move;
        if (move.magnitude < 0.2f) move = Vector2.zero;
        float boost = Settings.TurnBoost.Value;
        if (s.View == Screens.View.First && Screens.CamOf(s.Index) != null && !s.Virtual && s.Target == null)
        {
            // First person: stick up walks forward, sideways (or the right stick) turns.
            float tx = Mathf.Abs(inp.Look.x) > 0.2f ? inp.Look.x : (Mathf.Abs(move.x) > 0.2f ? move.x : 0f);
            s.MoveSpeed.Set(Mathf.Max(0f, move.y) * s.MaxMove);
            s.StrafeSpeed?.Set(0f);
            s.TurnSpeed?.Set(Mathf.Clamp(tx, -1f, 1f) * s.MaxTurn * boost);
            if (pressed) Moves.Attack(s);
            return;
        }
        if (pressed)
        {
            s.AimTarget = move == Vector2.zero && s.Target == null ? NearestOpponent(s, 4f) : null;
            s.AimUntil = Time.time + 0.6f;
            Moves.Attack(s);
        }
        float fwd = 0, turn = 0, strafe = 0;
        Vector3? want = null;
        if (s.Target != null)
        {
            // Locked on: the gladiator keeps facing the target; stick up/down walks to it or away, sideways circles it.
            var to = s.Target.position - s.Facing.position; to.y = 0;
            if (to.sqrMagnitude > 1e-3f) want = to.normalized;
        }
        else if (move != Vector2.zero) want = s.Virtual ? new Vector3(move.x, 0, move.y).normalized : StickToWorld(s, move);   // bots steer in world X/Z
        else if (s.AimTarget != null && Time.time < s.AimUntil)
        {
            var to = s.AimTarget.position - s.Facing.position; to.y = 0;
            if (to.sqrMagnitude > 1e-3f) want = to.normalized;
        }
        if (want != null)
        {
            var f = s.Facing.forward; f.y = 0;
            if (f.sqrMagnitude < 1e-4f) f = Vector3.forward;
            float angle = Vector3.SignedAngle(f.normalized, want.Value, Vector3.up);
            // Steer with look-ahead: the body keeps turning a moment after the request drops, so aim at where the
            // heading will be in a quarter second (no swinging around the target with a fast turn).
            float ahead = angle - s.YawRate * SteerAhead;
            turn = Mathf.Abs(angle) < SteerDead ? 0f : Mathf.Clamp(ahead / SteerGain, -1f, 1f) * s.MaxTurn * boost;
            if (s.Target != null)
            {
                fwd = move.y * s.MaxMove * (move.y < 0 ? 0.6f : 1f); strafe = move.x * s.MaxMove * 0.6f;
            }
            else if (move != Vector2.zero)
                fwd = Mathf.Clamp01(move.magnitude) * s.MaxMove * Mathf.Max(0f, Mathf.Cos(angle * Mathf.Deg2Rad));
        }
        s.MoveSpeed.Set(fwd);
        s.StrafeSpeed?.Set(strafe);
        s.TurnSpeed?.Set(turn);
    }

    // With the follow camera the stick is camera-relative (up = where the camera looks); otherwise world X/Z.
    static Vector3 StickToWorld(Slot s, Vector2 move)
    {
        var cam = Screens.CamOf(s.Index);
        if (cam != null)
        {
            var f = cam.transform.forward; f.y = 0;
            if (f.sqrMagnitude > 1e-4f)
            {
                f.Normalize();
                var r = new Vector3(f.z, 0, -f.x);
                return (f * move.y + r * move.x).normalized;
            }
        }
        return new Vector3(move.x, 0, move.y).normalized;
    }

    // Aim assist for gamepads: with the stick released, an attack turns toward the closest opponent in reach
    // (another party gladiator, an arena enemy or the VR player).
    static Transform NearestOpponent(Slot s, float range)
    {
        Transform best = null;
        float bestD = range;
        var me = s.Facing.position;
        foreach (var o in Slots)
            if (o != s && o.Root != null && o.Facing != null && o.Life != null && o.Life.IsAliveNonReactive)
                Consider(o.Facing);
        foreach (var tm in UnityEngine.Object.FindObjectsOfType<TeamMember>())
        {
            if (tm.gameObject.Pointer == s.Root.Pointer || Slots.Any(o => o.Root != null && o.Root.Pointer == tm.gameObject.Pointer)) continue;
            var life = tm.GetComponent<Life>();
            if (life != null && !life.IsAliveNonReactive) continue;
            var c = tm.transform.Find("Controller");
            Consider(c != null ? c : tm.transform);
        }
        var head = Camera.main;
        if (head != null) Consider(head.transform);
        return best;

        void Consider(Transform t)
        {
            var d = t.position - me; d.y = 0;
            float m = d.magnitude;
            if (m < bestD) { bestD = m; best = t; }
        }
    }

    // ---------- camera ----------
    static void UpdateCamera()
    {
        if (_cam == null)
        {
            var go = new GameObject("GornCoopPartyCamera");
            _cam = go.AddComponent<Camera>();
            _cam.stereoTargetEye = StereoTargetEyeMask.None;
            _cam.targetDisplay = 0;
            _cam.depth = 100;
            _cam.fieldOfView = 50;
            _cam.nearClipPlane = 0.3f;
            _cam.farClipPlane = 300;
            // The headset-facing copies of the name plates are for the headset only.
            _cam.cullingMask = ~(1 << Markers.HeadsetLayer);
        }
        if (_viewBody && Camera.main != null)
        {
            // Debug: look at the VR player's body from the front-left.
            var hm = Camera.main.transform;
            var f = hm.forward; f.y = 0; f.Normalize();
            var at = hm.position + Vector3.down * 0.6f;
            _cam.transform.position = at + Quaternion.Euler(0, _viewAngle, 0) * f * 2.6f + Vector3.up * 0.3f;
            _cam.transform.rotation = Quaternion.LookRotation(at - _cam.transform.position, Vector3.up);
            _cam.fieldOfView = 60;
            return;
        }
        var playing = Slots.Where(s => s.Root != null && s.Facing != null && s.MoveSpeed != null).ToList();
        _followMode = Settings.FollowCamera.Value && playing.Count == 1;
        if (_followMode)
        {
            // Third person: behind and above the gladiator, turning with it smoothly.
            var t = playing[0].Facing;
            var fwd = t.forward; fwd.y = 0;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            _followYaw = Mathf.LerpAngle(_followYaw, Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg, 1f - Mathf.Exp(-3f * Time.deltaTime));
            var back = Quaternion.Euler(0, _followYaw, 0) * Vector3.back;
            var focus = t.position + Vector3.up * 1.3f;
            var want = focus + back * Settings.FollowDistance.Value + Vector3.up * Settings.FollowHeight.Value;
            // Keep the camera out of walls: pull it in front of the first static wall between gladiator and camera.
            var dir = want - focus;
            float len = dir.magnitude;
            foreach (var hit in Physics.SphereCastAll(focus, 0.25f, dir / len, len, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.rigidbody != null || hit.collider.transform.IsChildOf(playing[0].Root.transform)) continue;
                if (hit.distance < len) { len = hit.distance; }
            }
            want = focus + dir.normalized * Mathf.Max(0.6f, len - 0.1f);
            _cam.transform.position = Vector3.Lerp(_cam.transform.position == Vector3.zero ? want : _cam.transform.position, want, 1f - Mathf.Exp(-8f * Time.deltaTime));
            _cam.transform.rotation = Quaternion.LookRotation(focus - _cam.transform.position, Vector3.up);
            _cam.fieldOfView = 60;
            return;
        }
        _cam.fieldOfView = 50;
        var pts = new List<Vector3>();
        foreach (var s in playing) pts.Add(s.Facing.position);
        var head = Camera.main; // the VR player's head camera
        if (head != null) pts.Add(head.transform.position);
        var c = pts.Count > 0 ? pts.Aggregate(Vector3.zero, (a, b) => a + b) / pts.Count : Vector3.zero;
        float spread = pts.Count > 1 ? pts.Max(p => Vector3.Distance(p, c)) : 0;
        float h = Mathf.Clamp(7f + spread * 1.1f, 7f, 26f);
        var target = c + new Vector3(0, h, -h * 0.55f);
        _cam.transform.position = Vector3.Lerp(_cam.transform.position == Vector3.zero ? target : _cam.transform.position, target, 0.1f);
        _cam.transform.rotation = Quaternion.LookRotation(c - _cam.transform.position, Vector3.up);
    }

    static bool _viewBody;
    static float _viewAngle = 30f;
    static bool _followMode;
    static float _followYaw;

    static void KeepPlayerAlive()
    {
        try
        {
            var slm = Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance;
            int max = slm.playerHealthMax.Reactive.Value;
            if (slm.playerHealth.Reactive.Value < max) slm.playerHealth.SetValue(ref max);
        }
        catch { }
    }

    // ---------- bridge ----------
    public static JsonNode StateJson()
    {
        var arr = new JsonArray();
        foreach (var s in Slots)
        {
            var o = new JsonObject
            {
                ["slot"] = s.Index, ["joined"] = s.Joined, ["virtual"] = s.Virtual, ["status"] = s.Status,
                ["matchOver"] = MatchOver, ["team"] = s.Team, ["spawns"] = s.Spawns, ["deaths"] = s.Deaths, ["attacks"] = s.Attacks, ["gateKillsBlocked"] = s.GateKillsBlocked,
            };
            if (s.Root != null && s.Facing != null)
            {
                var p = s.Facing.position;
                o["pos"] = new JsonArray(p.x, p.y, p.z);
                var f = s.Facing.forward;
                o["yaw"] = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
                o["alive"] = s.Life != null && s.Life.IsAliveNonReactive;
                try
                {
                    var tm = s.Root.GetComponent<TeamMember>();
                    o["gameTeam"] = tm.Team.Value;
                }
                catch { }
            }
            arr.Add(o);
        }
        return arr;
    }

    public static string Command(string rest)
    {
        var a = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (a.Length == 0) return Status();
        switch (a[0])
        {
            case "join": return Join(Slots[int.Parse(a[1])], true);
            case "leave": return Leave(Slots[int.Parse(a[1])]);
            case "pad":
                {
                    // party pad <slot> <x> <y> [attack 0/1]
                    var s = Slots[int.Parse(a[1])];
                    s.VirtualInput.Move = new Vector2(F(a[2]), F(a[3]));
                    s.VirtualInput.Attack = a.Length > 4 && a[4] == "1";
                    return "ok";
                }
            case "start": _partyRequested = true; if (FindSpawner() != null) StartPartyHere(); else { _waitScene = ChosenArena(); Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance.LoadSceneWithTransition(_waitScene, Color.black, 0.2f, 0); } return "party start";
            case "pads": return PadsReport();
            case "snap":
                {
                    Camera camUse = a.Length > 1 && int.TryParse(a[1], out var si) ? Screens.CamOf(si - 1) : Screens.CamOf(0); GameObject tmp = null;
                    if (a.Length > 1 && int.TryParse(a[1], out _)) a = a.Skip(1).ToArray();
                    bool head = a.Length > 1 && a[1] == "head";
                    if (camUse == null || head)
                    {
                        // No party camera yet (or asked for the headset view): a temporary camera at the headset pose.
                        var hm = Camera.main; if (hm == null) return "no camera";
                        tmp = new GameObject("GornCoopSnapCam"); camUse = tmp.AddComponent<Camera>();
                        camUse.stereoTargetEye = StereoTargetEyeMask.None; camUse.fieldOfView = 90; camUse.nearClipPlane = 0.05f;
                        tmp.transform.SetPositionAndRotation(hm.transform.position, hm.transform.rotation);
                        camUse.cullingMask = hm.cullingMask & ~(1 << VrBody.Layer);
                        camUse.enabled = false;
                    }
                    if (head) a = a.Skip(1).ToArray();
                    var path = a.Length > 1 ? string.Join(" ", a.Skip(1)) : System.IO.Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "snap.png");
                    var rt = new RenderTexture(960, 540, 24);
                    var old = camUse.targetTexture;
                    camUse.targetTexture = rt; camUse.Render(); camUse.targetTexture = old;
                    var prev = RenderTexture.active; RenderTexture.active = rt;
                    var tex = new Texture2D(960, 540, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, 960, 540), 0, 0); tex.Apply();
                    RenderTexture.active = prev;
                    System.IO.File.WriteAllBytes(path, (byte[])ImageConversion.EncodeToPNG(tex));
                    UnityEngine.Object.Destroy(tex); rt.Release(); UnityEngine.Object.Destroy(rt);
                    if (tmp != null) UnityEngine.Object.Destroy(tmp);
                    return "saved " + path;
                }
            case "menu": return a.Length > 1 ? Menu.Inject(a[1]) : Menu.Report();
            case "over": return "matchOver=" + MatchOver;
            case "vrhp":
                {
                    var slm = Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance;
                    if (a.Length > 1) { int v = int.Parse(a[1]); slm.playerHealth.SetValue(ref v); }
                    return "vr hp " + slm.playerHealth.Reactive.Value + "/" + slm.playerHealthMax.Reactive.Value;
                }
            case "body":
                if (a.Length > 1 && a[1] == "view") { _viewBody = true; if (a.Length > 2) _viewAngle = float.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture); }
                if (a.Length > 1 && a[1] == "follow") _viewBody = false;
                if (a.Length > 1 && a[1] == "test") return VrBody.Test(a.Length > 2 ? a[2] : "");
                return "vr body: " + VrBody.Status + VrBody.Measure();
            case "tree":
                {
                    // party tree <path>: the whole subtree with components
                    var root = GameObject.Find(a[1]);
                    if (root == null) return "not found";
                    var sb = new StringBuilder();
                    void Walk(Transform t, int d)
                    {
                        sb.Append(new string(' ', d * 2)).Append(t.name).Append(t.gameObject.activeSelf ? "" : " (off)").Append(" :: ")
                          .Append(string.Join(",", t.GetComponents<Component>().Where(c => c.GetIl2CppType().Name != "Transform").Select(c => c.GetIl2CppType().Name))).Append('\n');
                        for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), d + 1);
                    }
                    Walk(root.transform, 0);
                    return sb.ToString();
                }
            case "find":
                {
                    // party find <substring>: every object (also inactive) whose name contains it, with components
                    var sb = new StringBuilder(); int n = 0;
                    foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    {
                        if (t == null || t.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0 || !t.gameObject.scene.IsValid()) continue;
                        var path = t.name; var pp = t.parent; while (pp != null) { path = pp.name + "/" + path; pp = pp.parent; }
                        sb.Append(path).Append(" :: ").Append(string.Join(",", t.GetComponents<Component>().Select(c => c.GetIl2CppType().Name))).Append('\n');
                        if (++n > 60) break;
                    }
                    return sb.ToString();
                }
            case "dyingcount": _dyingCount = int.Parse(a[1]); ApplyDeathTime(); return "dying count " + _dyingCount;
            case "fx": return ScreenFx() + $" | dyingLeft {VrDyingLeft:0.0}";
            case "copies": UseSpawnCopies = a.Length > 1 && a[1] == "on"; return "spawn copies " + UseSpawnCopies;
            case "screens": return Screens.Report();
            case "vars":
                {
                    // party vars <slot> [name value]: list (or set) the gladiator's float variables
                    var sl = Slots[int.Parse(a[1])];
                    var vt = sl.Root?.transform.Find(AiPath)?.GetChild(0)?.Find(VarsPath);
                    if (vt == null) return "no vars";
                    if (a.Length > 3) { vt.Find(a[2])?.GetComponent<ReactiveSourceFloat>()?.Set(F(a[3])); }
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < vt.childCount; i++)
                    {
                        var c = vt.GetChild(i).GetComponent<ReactiveSourceFloat>();
                        if (c != null) { try { sb.Append($"{vt.GetChild(i).name}={c.Value.Value:F2} "); } catch { } }
                    }
                    return sb.ToString();
                }
            case "steer": SteerAhead = F(a[1]); SteerGain = F(a[2]); SteerDead = F(a[3]); return $"steer ahead {SteerAhead} gain {SteerGain} dead {SteerDead}";
            case "speed": Settings.AnimSpeed.Value = F(a[1]); Settings.TurnBoost.Value = F(a[2]); return $"anim {Settings.AnimSpeed.Value} turn {Settings.TurnBoost.Value}";
            case "move":
                {
                    // party move <slot> spin|jump|kick|lock|attack : one press for a bot
                    var vs = Slots[int.Parse(a[1])];
                    switch (a[2]) { case "spin": vs.VirtualInput.Spin = true; break; case "jump": vs.VirtualInput.Jump = true; break; case "kick": vs.VirtualInput.Kick = true; break; case "lock": vs.VirtualInput.Lock = true; break; }
                    var tp = vs.Target != null ? vs.Target.position : Vector3.zero;
                    return $"ok target={(vs.Target != null ? vs.Target.root.name : "-")} tx={tp.x:F2} tz={tp.z:F2} attacking={Moves.Busy(vs)} clip={Moves.FullClips(vs)} attacks={vs.Attacks} specials={vs.Specials}";
                }
            case "animset":
                {
                    // party animset <slot> trig|int|float|bool <name> [value]
                    var an = Slots[int.Parse(a[1])].Root?.transform.Find("Controller")?.GetComponent<Animator>();
                    if (an == null) return "no animator";
                    if (a[2] == "reset" && a.Length == 4) { an.ResetTrigger(a[3]); return "ok"; }
                    switch (a[2])
                    {
                        case "trig": an.SetTrigger(a[3]); break;
                        case "reset": an.ResetTrigger(a[3]); break;
                        case "int": an.SetInteger(a[3], int.Parse(a[4])); break;
                        case "float": an.SetFloat(a[3], F(a[4])); break;
                        case "bool": an.SetBool(a[3], a[4] == "1"); break;
                    }
                    return "ok";
                }
            case "anim":
                {
                    var sl = Slots[int.Parse(a[1])];
                    var an = sl.Root?.transform.Find("Controller")?.GetComponent<Animator>();
                    if (an == null) return "no animator";
                    var sb = new System.Text.StringBuilder();
                    foreach (var pr in an.parameters)
                    {
                        string v = pr.type switch { AnimatorControllerParameterType.Float => an.GetFloat(pr.nameHash).ToString("F2"), AnimatorControllerParameterType.Int => an.GetInteger(pr.nameHash).ToString(), AnimatorControllerParameterType.Bool => an.GetBool(pr.nameHash).ToString(), _ => "trig" };
                        sb.Append($"P {pr.name} {pr.type} = {v}\n");
                    }
                    for (int li = 0; li < an.layerCount; li++)
                    {
                        var st = an.GetCurrentAnimatorStateInfo(li);
                        var clips = an.GetCurrentAnimatorClipInfo(li);
                        sb.Append($"L{li} {an.GetLayerName(li)} w={an.GetLayerWeight(li):F2} t={st.normalizedTime:F2} clips={string.Join(",", clips.Select(c => c.clip != null ? c.clip.name : "?"))}\n");
                    }
                    if (a.Length > 2 && a[2] == "clips" && an.runtimeAnimatorController != null)
                        foreach (var c in an.runtimeAnimatorController.animationClips) sb.Append($"C {c.name} {c.length:F2}s\n");
                    return sb.ToString();
                }
            case "load": Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance.LoadSceneWithTransition(a[1], Color.black, 0.2f, 0); return "loading " + a[1];
            case "pads2": return a.Length > 1 && a[1] == "test" ? Pads.SelfTest() : Pads.Report();
            case "view": { var vs = Slots[int.Parse(a[1])]; if (a.Length > 2) vs.View = (Screens.View)int.Parse(a[2]); else Screens.NextView(vs); return "view " + vs.View; }
            case "layout": Screens.Layout.Value = int.Parse(a[1]); return "layout " + Screens.Layout.Value;
            case "span": Screens.SpanMonitors.Value = a.Length > 1 && a[1] == "on"; return "span " + Screens.SpanMonitors.Value;
            case "gvs": return GlobalVars(a.Length > 1 ? a[1] : "");
            case "gv": return GlobalVar(a.Length > 1 ? a[1] : "", a.Length > 2 ? a[2] : null);
            case "god": GodMode = a.Length < 2 || a[1] != "off"; return "god " + GodMode;
            case "kill":
                {
                    var s = Slots[int.Parse(a[1])];
                    _allowKill = true;
                    try { s.Life?.Kill(); } finally { _allowKill = false; }
                    return "killed " + s.Index;
                }
            default: throw new Exception("party: unknown " + a[0]);
        }
    }

    static float F(string x) => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture);

    static string Status()
    {
        var sb = new StringBuilder();
        foreach (var s in Slots) sb.Append($"slot {s.Index} joined={s.Joined} {s.Status} spawns={s.Spawns} deaths={s.Deaths}\n");
        return sb.ToString();
    }
}
