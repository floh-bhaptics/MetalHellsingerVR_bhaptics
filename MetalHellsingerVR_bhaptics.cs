using HarmonyLib;
using MelonLoader;
using MelonLoader.Utils;
using MyBhapticsTactsuit;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

using Il2Cpp;                       // the game's classes have no namespace
using Il2CppOutsiders.Messages;     // PlayerDamagedMessage, PlayerSwitchedWeaponMessage

[assembly: MelonInfo(typeof(MetalHellsingerVR_bhaptics.MetalHellsingerVR_bhaptics), "MetalHellsingerVR_bhaptics", MetalHellsingerVR_bhaptics.MetalHellsingerVR_bhaptics.ModVersion, "Florian Fahrenberger")]
[assembly: AssemblyVersion(MetalHellsingerVR_bhaptics.MetalHellsingerVR_bhaptics.ModVersion)]
[assembly: AssemblyFileVersion(MetalHellsingerVR_bhaptics.MetalHellsingerVR_bhaptics.ModVersion)]
[assembly: MelonGame("TheOutsiders", "MetalVR")]
// Patches are applied one by one in OnInitializeMelon, so a single missing method
// (game update) doesn't take all the other effects down with it.
[assembly: HarmonyDontPatchAll]

// The game sends nearly everything through a message bus (Il2CppOutsiders.Messages). Two rules for hooking its handlers:
// - Only handlers whose message is a real C# struct (public fields). Messages that contain references are wrapped as
//   classes by Il2CppInterop (e.g. RangedWeaponMessage, EnemyDiedMessage), and hooking a "ref" to those crashes the game.
// - No tiny handlers: the compiler merges identical method bodies, so a hook could also fire for unrelated methods.

namespace MetalHellsingerVR_bhaptics
{
    public class MetalHellsingerVR_bhaptics : MelonMod
    {
        public const string ModVersion = "1.0.0";

        public static TactsuitVR tactsuitVr;

        private static MelonPreferences_Category settings;
        private static string settingsFile;
        private static DateTime settingsFileTime;
        private static float nextSettingsCheck = 0f;
        private static MelonPreferences_Entry<float> beatIntensity;
        private static MelonPreferences_Entry<bool> logEvents;

        private static readonly Dictionary<string, float> cooldowns = new Dictionary<string, float>();
        private static readonly HashSet<string> reportedErrors = new HashSet<string>();

        public override void OnInitializeMelon()
        {
            // Own file instead of MelonPreferences.cfg, so it is easy to find
            settingsFile = Path.Combine(MelonEnvironment.UserDataDirectory, "MetalHellsingerVR_bhaptics.ini");
            settings = MelonPreferences.CreateCategory("MetalHellsingerVR_bhaptics");
            settings.SetFilePath(settingsFile, true, false);
            beatIntensity = settings.CreateEntry("BeatIntensity", 0.5f, "Beat intensity", "Strength of the pulse on every beat of the music, from 0.0 (off) to 1.0 (strongest)");
            logEvents = settings.CreateEntry("LogHapticEvents", false, "Log haptic events", "Log every played bHaptics event and what triggered it (for debugging)");
            settings.SaveToFile(false);
            settingsFileTime = File.GetLastWriteTimeUtc(settingsFile);
            TactsuitVR.LogEvents = logEvents.Value;

            // the startup heartbeat is played by TactsuitVR as soon as the bHaptics Player is connected
            tactsuitVr = new TactsuitVR();
            ApplyPatches();
        }

        private void ApplyPatches()
        {
            int ok = 0, failed = 0;
            foreach (Type type in typeof(MetalHellsingerVR_bhaptics).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                try
                {
                    HarmonyInstance.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    LoggerInstance.Warning($"Could not apply {type.Name}: {e.Message}");
                }
            }
            LoggerInstance.Msg($"Applied {ok} patches, {failed} failed.");
        }

        public override void OnUpdate()
        {
            // The level stopped updating (loading, back in the hub): don't leave the heartbeat running
            if (inLevel && Now - lastLevelUpdate > 1f) LeaveLevel();
            Guard("ReloadSettings", ReloadSettings);
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            LogHook($"Scene initialized: {sceneName} ({buildIndex})");
        }

        // Makes changes to the .ini work while the game is running. MelonLoader's own file watcher doesn't fire,
        // and it would overwrite the changes with the old values when the game is closed.
        private static void ReloadSettings()
        {
            if (Now < nextSettingsCheck) return;
            nextSettingsCheck = Now + 2f;
            DateTime time = File.GetLastWriteTimeUtc(settingsFile);
            if (time == settingsFileTime) return;
            settingsFileTime = time;
            settings.LoadFromFile(false);
            TactsuitVR.LogEvents = logEvents.Value;
            MelonLogger.Msg($"Settings reloaded, beat intensity {Mathf.Clamp(beatIntensity.Value, 0f, 1f):0.##}");
        }

        #region Helpers

        // Log what triggered something (hook fired, filtered out, ...), only when logging is enabled
        public static void LogHook(string msg)
        {
            if (TactsuitVR.LogEvents) MelonLogger.Msg("[hook] " + msg);
        }

        // A failing effect must not disturb the game, and must not flood the log every frame
        private static void Guard(string name, Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                if (reportedErrors.Add(name + e.Message)) MelonLogger.Warning($"{name} failed: {e}");
            }
        }

        private static float Now => Time.realtimeSinceStartup;

        private static bool Cooldown(string key, float seconds)
        {
            if (cooldowns.TryGetValue(key, out float last) && Now - last < seconds) return false;
            cooldowns[key] = Now;
            return true;
        }

        // Weapons are held in the dominant hand; only dual weapons (pistols, fists) also attack with the other one ("secondary")
        private static bool IsRightHand(Player player, bool primaryHand)
        {
            var controller = player?.FPController;
            bool rightHanded = controller == null || controller.RightHanded;
            return primaryHand == rightHanded;
        }

        // Distance of both hands to a position in the world, false if the hands aren't available
        private static bool HandDistances(Player player, Vector3 position, out float toLeft, out float toRight)
        {
            toLeft = toRight = 0f;
            var controller = player?.FPController;
            if (controller == null) return false;
            var left = controller.m_leftHandDirSphereCollider;
            var right = controller.m_rightHandDirSphereCollider;
            if (left == null || right == null) return false;
            toLeft = (left.transform.position - position).magnitude;
            toRight = (right.transform.position - position).magnitude;
            return true;
        }

        private static string HandName(bool isRight) => isRight ? "right" : "left";

        private static string Sided(string key, bool isRight) => key + (isRight ? "_R" : "_L");

        // Angle for PlayBackHit: 0 = front, increasing = turning to the left (90 = left, 270 = right)
        private static float AngleOfPosition(Vector3 position)
        {
            var cam = Camera.main;
            if (cam == null) return 0f;
            Vector3 forward = cam.transform.forward;
            Vector3 direction = position - cam.transform.position;
            forward.y = 0f;
            direction.y = 0f;
            if (forward.sqrMagnitude < 0.0001f || direction.sqrMagnitude < 0.0001f) return 0f;
            float signed = Vector3.SignedAngle(forward, direction, Vector3.up); // positive = to the right
            return (360f - signed) % 360f;
        }

        #endregion

        #region Level update: beat and low health

        private static bool inLevel = false;
        private static float lastLevelUpdate = 0f;
        private static bool wasOnBeat = false;
        private static bool firstBeat = true;
        private static bool wasLowHealth = false;
        private static Player levelPlayer = null;

        // Runs every frame while a level is loaded (tutorial included), but not in the hub
        [HarmonyPatch(typeof(InGameState), "IGameState_Update")]
        public class bhaptics_LevelUpdate
        {
            [HarmonyPostfix]
            public static void Postfix(InGameState __instance) => Guard("LevelUpdate", () => LevelUpdate(__instance));
        }

        private static void LevelUpdate(InGameState level)
        {
            if (!inLevel)
            {
                inLevel = true;
                firstBeat = true;
                wasOnBeat = false;
                LogHook("Level started");
            }
            lastLevelUpdate = Now;

            var audio = level.m_audioGameplayController;
            var player = level.m_player;
            levelPlayer = player;
            if (audio == null || player == null) return;

            bool active = !audio.m_isPaused && !player.IsDead;
            UpdateBeat(audio, player, active);
            UpdateLowHealth(player, active);
        }

        private static void LeaveLevel()
        {
            inLevel = false;
            lastHealth = -1f;
            levelPlayer = null;
            bow = null;
            wheelOpen = false;
            SetLowHealth(false);
            LogHook("Level stopped");
        }

        // The game sets this flag for the frame in which the beat falls, it also drives the game's own beat vibration
        private static void UpdateBeat(AudioGameplayController audio, Player player, bool active)
        {
            bool onBeat = audio.IsOnBeatThisFrame();
            bool newBeat = onBeat && !wasOnBeat;
            wasOnBeat = onBeat;
            if (!newBeat || !active) return;

            float intensity = Mathf.Clamp(beatIntensity.Value, 0f, 1f);
            if (intensity <= 0f || player.GetCurrentMovementStateType() == MovementStateType.Cutscene) return;
            if (!Cooldown("Beat", 0.1f)) return;
            if (firstBeat)
            {
                firstBeat = false;
                LogHook($"First beat ({audio.BPM:0} BPM, intensity {intensity:0.##}), further beats are not logged");
            }
            tactsuitVr.PlaybackHaptics("Beat", intensity, 1f, false);
        }

        private static void UpdateLowHealth(Player player, bool active)
        {
            SetLowHealth(active && player.IsAtLowHealth());
        }

        private static void SetLowHealth(bool lowHealth)
        {
            if (lowHealth == wasLowHealth) return;
            wasLowHealth = lowHealth;
            if (lowHealth) tactsuitVr.StartHeartBeat();
            else tactsuitVr.StopHeartBeat();
        }

        #endregion

        #region Weapons

        // Called once per attack by the attack states of all weapons. Types: RhythmWeapon = skull (Paz), Falx = sword (Terminus),
        // Bow = Telos, Pistols = The Hounds, Shotgun = Persephone, Boomerang = Hellcrow, Fist = no weapon
        [HarmonyPatch(typeof(WeaponAbilityController), "AttackTriggered")]
        public class bhaptics_AttackTriggered
        {
            [HarmonyPostfix]
            public static void Postfix(WeaponAbilityController __instance, bool onBeat, bool primaryAttack)
                => Guard("AttackTriggered", () => Attack(__instance, onBeat, primaryAttack));
        }

        private static void Attack(WeaponAbilityController weapons, bool onBeat, bool primaryAttack)
        {
            var weapon = weapons.m_activeWeaponType;
            if (InFinisher(weapons.m_player))
            {
                LogHook($"Attack with {weapon} ignored, part of the finisher");
                return;
            }
            // For the fists, the game always reports the primary hand here
            if (weapon == PlayerWeaponType.Fist) primaryAttack = punchPrimaryHand;
            bool isRight = IsRightHand(weapons.m_player, primaryAttack);
            LogHook($"Attack with {weapon} ({(primaryAttack ? "primary" : "secondary")} = {HandName(isRight)} hand, on beat {onBeat})");
            switch (weapon)
            {
                case PlayerWeaponType.None:
                case PlayerWeaponType.Falx:
                case PlayerWeaponType.Fist:
                    break; // felt when they hit something, see MeleeHit
                case PlayerWeaponType.Bow:
                    tactsuitVr.PlaybackHaptics(Sided("BowRelease", IsBowInRightHand(weapons.m_player)));
                    break;
                default:
                    tactsuitVr.PlaybackHaptics(Sided("Recoil", isRight));
                    break;
            }
        }

        // For a finisher, the game puts the sword into the hand and strikes with it, but reports that as attacks with the previous weapon
        private static bool InFinisher(Player player)
            => Now - finisherTime < FinisherSeconds || player?.GetCurrentMovementStateType() == MovementStateType.Overkill;

        private static VRTelos bow = null;

        // The hand holding the bow, not the one pulling the string: whichever hand is closer to the bow when the arrow is released
        private static bool IsBowInRightHand(Player player)
        {
            // Normally the bow is held in the non-dominant hand
            bool isRight = IsRightHand(player, false);
            if (bow == null) bow = UnityEngine.Object.FindObjectOfType<VRTelos>();
            float toLeft = 0f, toRight = 0f;
            if (bow == null || !HandDistances(player, bow.transform.position, out toLeft, out toRight))
            {
                LogHook($"Bow or hands not found, assuming the {HandName(isRight)} hand holds the bow");
                return isRight;
            }
            isRight = toRight < toLeft;
            LogHook($"Bow in {HandName(isRight)} hand (distance left {toLeft:0.00} m, right {toRight:0.00} m)");
            return isRight;
        }

        private static void MeleeHit(Player player, string weapon, bool primaryHand, bool hitEnemy, AttackResult result)
        {
            // hitEnemy is only true for enemies and bosses, the attack result should also know destructible objects
            bool hitAnything = hitEnemy || (result != null && result.m_didHitAnyone);
            if (!hitAnything) return;
            bool isRight = IsRightHand(player, primaryHand);
            // one swing through a group of enemies can report several hits
            if (!Cooldown("Melee" + HandName(isRight), 0.1f)) return;
            LogHook($"{weapon} hit with {HandName(isRight)} hand (enemy {hitEnemy})");
            tactsuitVr.PlaybackHaptics(Sided("Melee", isRight));
        }

        // The blade touches something. (HitEnemyOrBoss is only called for hits on the beat.)
        [HarmonyPatch(typeof(VRMeleeWeaponAttackMovementState), "HandleCollision")]
        public class bhaptics_SwordCollision
        {
            [HarmonyPostfix]
            public static void Postfix(VRMeleeWeaponAttackMovementState __instance, CombatTarget combatTarget, AttackResult __result)
                => Guard("SwordCollision", () =>
                {
                    LogHook($"Sword collision: combat target {combatTarget != null}, anyone {__result != null && __result.m_didHitAnyone}");
                    MeleeHit(__instance.m_player, "Sword", true, combatTarget != null, __result);
                });
        }

        private static bool punchPrimaryHand = true;

        // Which hand is punching, for the hit below
        [HarmonyPatch(typeof(NoWeaponAttackMovementState), "DoAttack")]
        public class bhaptics_Punch
        {
            [HarmonyPrefix]
            public static void Prefix(bool primaryHand) => punchPrimaryHand = primaryHand;
        }

        // Every attack of the player that is resolved directly (not by bullets or the blade) goes through here, with the result.
        // (The punch code only looks at HitEnemyOrBoss for hits on the beat, so that one misses all the others.)
        [HarmonyPatch(typeof(Player), "Attack")]
        public class bhaptics_PunchHit
        {
            [HarmonyPostfix]
            public static void Postfix(Player __instance, PlayerWeaponType weaponType, AttackID attackID, Vector3 position, AttackResult __result)
            {
                if (weaponType != PlayerWeaponType.Fist && attackID != AttackID.PlayerPunchAttack) return;
                Guard("PunchHit", () => PunchHit(__instance, attackID, position, __result));
            }
        }

        private static void PunchHit(Player player, AttackID attackID, Vector3 position, AttackResult result)
        {
            bool hit = result != null && result.m_didHitAnyone;
            // Dash attacks and finishers have their own effects
            bool isPunch = attackID != AttackID.PlayerDodgeAttack && attackID != AttackID.PlayerDodgeAttackOffBeat && !InFinisher(player);
            string hands = "";
            if (HandDistances(player, position, out float toLeft, out float toRight))
            {
                hands = $", distance left {toLeft:0.00} m, right {toRight:0.00} m";
                // Trust the position of the punch if it is clearly at one of the hands, otherwise what the game says
                if (Math.Min(toLeft, toRight) < 0.4f && Math.Abs(toLeft - toRight) > 0.1f)
                    punchPrimaryHand = IsRightHand(player, true) == (toRight < toLeft);
            }
            LogHook($"Punch {attackID}: hit {hit}{hands} -> {HandName(IsRightHand(player, punchPrimaryHand))} hand{(isPunch ? "" : ", ignored")}");
            if (hit && isPunch) MeleeHit(player, "Fist", punchPrimaryHand, true, result);
        }

        #endregion

        #region Switching weapons

        private static bool wheelOpen = false;

        [HarmonyPatch(typeof(WeaponWheelController), "SetWheelActive")]
        public class bhaptics_WeaponWheel
        {
            [HarmonyPostfix]
            public static void Postfix(WeaponWheelController __instance, bool value) => Guard("WeaponWheel", () => WheelActive(__instance, value));
        }

        private static void WheelActive(WeaponWheelController wheel, bool active)
        {
            if (active == wheelOpen) return;
            wheelOpen = active;
            var controller = wheel.m_firstPersonController;
            bool isRight = controller == null ? IsRightHand(levelPlayer, true) : controller.RightHanded;
            LogHook($"Weapon wheel {(active ? "opened" : "closed")} ({HandName(isRight)} hand)");
            if (active) tactsuitVr.PlaybackHaptics(Sided("WeaponWheel", isRight));
        }

        [HarmonyPatch(typeof(PlayerSoundPlayer), "OnPlayerWeaponTypeChanged")]
        public class bhaptics_WeaponSwitched
        {
            [HarmonyPostfix]
            public static void Postfix(ref PlayerSwitchedWeaponMessage message)
            {
                var weapon = message.NewWeapon;
                bool byPlayer = message.ExplicitlyTriggered;
                Guard("WeaponSwitched", () => WeaponSwitched(weapon, byPlayer));
            }
        }

        private static void WeaponSwitched(PlayerWeaponType weapon, bool byPlayer)
        {
            // A selection from the wheel switches the weapon first, then the wheel closes
            bool fromWheel = wheelOpen;
            LogHook($"Switched to {weapon} (by player {byPlayer}, from wheel {fromWheel}, in level {inLevel})");
            // The game also switches by itself: at level start, after a finisher, after the pause menu, ...
            if (!byPlayer || !inLevel) return;
            tactsuitVr.PlaybackHaptics(Sided(fromWheel ? "WeaponSelect" : "WeaponSwitch", IsRightHand(levelPlayer, true)));
        }

        #endregion

        #region Ultimates

        // Every weapon has one (hold both grips). The sword's version calls this one as well.
        [HarmonyPatch(typeof(WeaponAbilityBase), "TriggerUltimate")]
        public class bhaptics_Ultimate
        {
            [HarmonyPostfix]
            public static void Postfix(WeaponAbilityBase __instance) => Guard("Ultimate", () =>
            {
                LogHook($"Ultimate with {__instance.GetWeaponType()}");
                if (Cooldown("Ultimate", 1f)) tactsuitVr.PlaybackHaptics("Ultimate");
            });
        }

        // The ultimate of a weapon is fully charged
        [HarmonyPatch(typeof(PlayerSoundPlayer), "OnUltimateReady")]
        public class bhaptics_UltimateReady
        {
            [HarmonyPostfix]
            public static void Postfix(ref UltimateReadyMessage message)
            {
                var weapon = message.WeaponType;
                Guard("UltimateReady", () =>
                {
                    LogHook($"Ultimate ready for {weapon} (in level {inLevel})");
                    if (inLevel && Cooldown("UltimateReady", 0.5f)) tactsuitVr.PlaybackHaptics("UltimateReady");
                });
            }
        }

        #endregion

        #region Player: damage, movement, finisher, power-ups

        [HarmonyPatch(typeof(PlayerSoundPlayer), "OnPlayerDamaged")]
        public class bhaptics_PlayerDamaged
        {
            [HarmonyPostfix]
            public static void Postfix(ref PlayerDamagedMessage msg)
            {
                float damage = msg.Damage;
                Vector3 position = msg.AttackPosition;
                AttackID attack = msg.AttackID;
                Guard("PlayerDamaged", () => PlayerDamaged(damage, position, attack));
            }
        }

        private static void PlayerDamaged(float damage, Vector3 position, AttackID attack)
        {
            // Beams and damage over time can hit every frame
            if (!Cooldown("Impact", 0.1f)) return;
            // No position: damage without an attacker (falling, lava, ...)
            float angle = position.sqrMagnitude < 0.0001f ? 0f : AngleOfPosition(position);
            LogHook($"Player damaged by {attack}: {damage:0.#}, position {position.x:0.0}/{position.y:0.0}/{position.z:0.0} -> angle {angle:0}");
            tactsuitVr.PlayBackHit("Impact", angle, 0f);
        }

        // Unknown until the first health message of a level
        private static float lastHealth = -1f;

        // Healing: the health goes up, whether from crystals, a finisher or anything else
        [HarmonyPatch(typeof(PlayerSoundPlayer), "OnPlayerHealthChanged")]
        public class bhaptics_HealthChanged
        {
            [HarmonyPostfix]
            public static void Postfix(ref PlayerHealthChangedMessage message)
            {
                float health = message.NewHealth;
                float max = message.MaxHealth;
                Guard("HealthChanged", () => HealthChanged(health, max));
            }
        }

        private static void HealthChanged(float health, float max)
        {
            float before = lastHealth;
            lastHealth = health;
            // before <= 0: level start or resurrection, not healing
            if (!inLevel || before <= 0f || health <= before + 0.01f) return;
            LogHook($"Healed: {before:0.#} -> {health:0.#} of {max:0.#}");
            // several crystals can arrive at once
            if (Cooldown("Healing", 0.3f)) tactsuitVr.PlaybackHaptics("Healing");
        }

        [HarmonyPatch(typeof(DodgeMovementState), "Enter")]
        public class bhaptics_Dash
        {
            [HarmonyPostfix]
            public static void Postfix(MovementStateType previousStateType)
            {
                LogHook($"Dash (from {previousStateType})");
                tactsuitVr.PlaybackHaptics("Dash");
            }
        }

        // Called for the first jump and for the double jump
        [HarmonyPatch(typeof(JumpMovementState), "TriggerJump")]
        public class bhaptics_Jump
        {
            [HarmonyPostfix]
            public static void Postfix(bool isAirJump, bool isDoubleJump) => Guard("Jump", () =>
            {
                LogHook($"Jump (air jump {isAirJump}, double jump {isDoubleJump})");
                tactsuitVr.PlaybackHaptics("Jump");
            });
        }

        private const float MinLandingVelocity = 0.5f;

        [HarmonyPatch(typeof(PlayerSoundPlayer), "OnPlayerLanded")]
        public class bhaptics_Landing
        {
            [HarmonyPostfix]
            public static void Postfix(ref PlayerLandedSoundMessage msg)
            {
                float velocity = msg.Velocity;
                Guard("Landing", () =>
                {
                    LogHook($"Landed (velocity {velocity:0.0})");
                    // Dashing along the ground can briefly lift the player off, which counts as a landing with (nearly) no velocity
                    if (Math.Abs(velocity) < MinLandingVelocity) return;
                    if (inLevel && Cooldown("Landing", 0.3f)) tactsuitVr.PlaybackHaptics("Landing");
                });
            }
        }

        private const float FinisherSeconds = 0.5f;
        private static float finisherTime = -10f;

        // "Slaughter": the game calls it Overkill internally
        [HarmonyPatch(typeof(OverkillMovementState), "Enter")]
        public class bhaptics_Finisher
        {
            [HarmonyPostfix]
            public static void Postfix(MovementStateType previousStateType)
            {
                finisherTime = Now;
                LogHook($"Finisher (from {previousStateType})");
                tactsuitVr.PlaybackHaptics("Finisher");
            }
        }

        // Fury multiplier boosts (next tier / 16x)
        [HarmonyPatch(typeof(PlayerSoundPlayer), "OnMultiplierPickup")]
        public class bhaptics_PowerUp
        {
            [HarmonyPostfix]
            public static void Postfix(ref MultiplierBoostPickedUpMessage msg)
            {
                LogHook($"Power-up {msg.Type}");
                tactsuitVr.PlaybackHaptics("PowerUp");
            }
        }

        #endregion

        #region Portals

        private static void EnterPortal(string source)
        {
            LogHook("Portal: " + source);
            if (Cooldown("Portal", 3f)) tactsuitVr.PlaybackHaptics("Portal");
        }

        // Portal in the hub
        [HarmonyPatch(typeof(LevelSelectionPortal), "StartLevel")]
        public class bhaptics_StartLevel
        {
            [HarmonyPrefix]
            public static void Prefix() => Guard("StartLevel", () => EnterPortal("start level"));
        }

        // End of a level. Dying, quitting and restarting also end up here, with a different cause.
        [HarmonyPatch(typeof(GameManager), "BeginEndOfLevelFlow")]
        public class bhaptics_EndLevel
        {
            [HarmonyPrefix]
            public static void Prefix(GameManager.EEndCause cause) => Guard("EndLevel", () => EndLevel(cause));
        }

        private static void EndLevel(GameManager.EEndCause cause)
        {
            LogHook($"Level ended: {cause}");
            if (cause == GameManager.EEndCause.StageCompleted || cause == GameManager.EEndCause.TutorialCompleted) EnterPortal("level completed");
        }

        // Portals between the arenas of the endless mode
        [HarmonyPatch(typeof(ArenaPortal), "OnTriggerEnter")]
        public class bhaptics_ArenaPortal
        {
            [HarmonyPostfix]
            public static void Postfix(Collider collidee)
                => Guard("ArenaPortal", () => { if (collidee != null && collidee.CompareTag(Player.PlayerTag)) EnterPortal("next arena"); });
        }

        #endregion
    }
}