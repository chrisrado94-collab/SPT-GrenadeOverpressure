using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using EFT.RocketLauncher.Explosion;
using HarmonyLib;
using UnityEngine;

namespace GrenadeOverpressure
{
    [BepInPlugin("local.grenadeoverpressure", "Grenade Overpressure", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin Instance;
        internal static ManualLogSource Log;

        // ---- общие настройки ----
        internal static ConfigEntry<float> BaseRadius, BasePropagationSpeed, UnitSize;
        internal static ConfigEntry<float> DamageMin, DamageMax, MaxDamagePerVictim, ContusionScale;
        internal static ConfigEntry<bool> DebugLog, LogRocketSettings, LogExplosions;

        // ---- по гранатам ----
        internal class GrenadeCfg
        {
            public string Name;
            public ConfigEntry<bool> Enabled;
            public ConfigEntry<string> TemplateId;
            public ConfigEntry<float> RadiusMul, DamageMul;
        }
        internal static readonly List<GrenadeCfg> Grenades = new List<GrenadeCfg>();

        void Awake()
        {
            Instance = this;
            Log = Logger;

            const string g = "1. General";
            BaseRadius = Config.Bind(g, "Radius", 4f, "Радиус распространения давления, м (множится на RadiusMul гранаты)");
            BasePropagationSpeed = Config.Bind(g, "PropagationSpeed", 20f, "Скорость распространения (в тех же единицах, что у РШГ-2; см. лог при выстреле из РШГ-2)");
            UnitSize = Config.Bind(g, "UnitSize", 0.5f, "Размер ячейки (юнита) давления, м");
            DamageMin = Config.Bind(g, "DamageMin", 1f, "Урон одного юнита при минимальном весе");
            DamageMax = Config.Bind(g, "DamageMax", 6f, "Урон одного юнита при максимальном весе (множится на DamageMul гранаты)");
            MaxDamagePerVictim = Config.Bind(g, "MaxDamagePerVictim", 50f, "Потолок суммарного урона давлением на одну цель за один взрыв (0 = без потолка)");
            ContusionScale = Config.Bind(g, "ContusionScale", 10f, "Контузия = ContusionScale * вес юнита (0 = выкл.)");
            DebugLog = Config.Bind(g, "DebugLog", false, "Логировать диапазон весов юнитов и итоговый урон");
            LogExplosions = Config.Bind(g, "LogExplosions", true, "Писать в лог ID шаблона каждого взрыва гранаты/выстрела (чтобы найти ID для TemplateId)");
            LogRocketSettings = Config.Bind(g, "LogRocketSettings", true, "Писать в лог параметры взрыва РШГ-2 при выстреле (для калибровки)");

            // ID сверены с en.json (SPT 4.1.6)
            AddGrenade("RGD-5", "5448be9a4bdc2dfd2f8b456a", 1.6f, 0.8f);
            AddGrenade("F-1", "5710c24ad2720bc3458b45a3", 2.0f, 1.0f);
            AddGrenade("M67", "58d3db5386f77426186285a0", 2.0f, 0.9f);
            AddGrenade("VOG-17", "5e32f56fcb6d5863cc5e5ee4", 1.3f, 0.7f);
            AddGrenade("VOG-25", "5e340dcdcb6d5863cc5e5efb", 1.1f, 0.9f);

            // новые
            AddGrenade("V-40 Mini", "66dae7cbeb28f0f96809f325", 1.0f, 0.6f);
            AddGrenade("RGO", "618a431df1eb8e24b8741deb", 1.4f, 0.9f);
            AddGrenade("RGN", "617fd91e5539a84ec44ce155", 1.2f, 0.8f);
            AddGrenade("F-1 short fuse", "67b49e7335dec48e3e05e057", 1.6f, 1.0f);
            AddGrenade("VOG-25 shot (GP-25)", "5656eb674bdc2d35148b457c", 2.0f, 0.7f);
            AddGrenade("40x46 M381 HE", "5ede474b0c226a66f5402622", 2.0f, 0.7f);
            AddGrenade("40x46 M386 HE", "5ede475b549eed7c6d5c18fb", 2.0f, 0.7f);
            AddGrenade("40x46 M406 HE", "5ede4739e0350d05467f73e8", 2.0f, 0.8f);
            AddGrenade("40x46 M433 HEDP", "5f0c892565703e5c461894e9", 2.0f, 0.8f);
            AddGrenade("40x46 M441 HE", "5ede47405b097655935d7d16", 2.0f, 0.7f);
            AddGrenade("40x46 M576 MP-APERS", "5ede475339ee016e8c534742", 2.0f, 0.5f);

            new Harmony("local.grenadeoverpressure").PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo("Grenade Overpressure loaded");
        }

        void AddGrenade(string name, string tpl, float radiusMul, float damageMul)
        {
            string s = "2. Grenade " + name;
            Grenades.Add(new GrenadeCfg
            {
                Name = name,
                Enabled = Config.Bind(s, "Enabled", true, "Включить давление для этой гранаты"),
                TemplateId = Config.Bind(s, "TemplateId", tpl, "ID шаблона (сверь с items.json)"),
                RadiusMul = Config.Bind(s, "RadiusMul", radiusMul, "Множитель радиуса"),
                DamageMul = Config.Bind(s, "DamageMul", damageMul, "Множитель урона юнита")
            });
        }

        internal static GrenadeCfg Find(string templateId)
        {
            foreach (var c in Grenades)
                if (c.Enabled.Value && !string.IsNullOrEmpty(c.TemplateId.Value) && string.Equals(c.TemplateId.Value, templateId, StringComparison.OrdinalIgnoreCase))
                    return c;
            return null;
        }
    }

    // ------------------------------------------------------------------
    // Один взрыв: своя модель распространения + свой обработчик урона
    // ------------------------------------------------------------------
    internal class Blast
    {
        internal static readonly Dictionary<CollisionsHandlerModel, Blast> Active =
            new Dictionary<CollisionsHandlerModel, Blast>();

        readonly Item _item;
        readonly string _ownerId;
        readonly float _dmgMul;
        readonly float _unitSize;
        readonly Collider[] _buf = new Collider[8];
        readonly Dictionary<string, float> _dealt = new Dictionary<string, float>();
        float _minW = float.MaxValue, _maxW = float.MinValue, _total;

        CollisionsHandlerModel _handler;

        Blast(Item item, string ownerId, float dmgMul, float unitSize)
        {
            _item = item; _ownerId = ownerId; _dmgMul = dmgMul; _unitSize = unitSize;
        }

        internal static void Start(Vector3 epicenter, Item item, string ownerId, Plugin.GrenadeCfg cfg)
        {
            float radius = Plugin.BaseRadius.Value * cfg.RadiusMul.Value;
            float speed = Plugin.BasePropagationSpeed.Value;
            float size = Plugin.UnitSize.Value;

            var blast = new Blast(item, ownerId, cfg.DamageMul.Value, size);

            var unitSettings = new EFT.RocketLauncher.Explosion.ComputableUnitSettings
            {
                Size = size,
                Type = ComputableUnitType.Cube,
                UnitDamage = new Vector2(Plugin.DamageMin.Value, Plugin.DamageMax.Value)
            };

            var prop = new ExplosionPropagationModel();
            var handler = new CollisionsHandlerModel();
            blast._handler = handler;

            prop.Initialize(() => radius, () => speed, () => size, () => ComputableUnitType.Cube);
            // weapon/player = null: оригинальный HandleCollider их не использует,
            // а TryPlayerCollision мы подменяем своим кодом (см. патч ниже)
            handler.Initialize(null, null, unitSettings, null);

            prop.OnColliderDetectedEvent += handler.HandleCollider;
            // подписчики-заглушки на случай, если события вызываются без проверки на null
            prop.CollectionUpdated += _ => { };
            prop.OnNewCalcalateIterationEvent += _ => { };

            Active[handler] = blast;
            Plugin.Instance.StartCoroutine(blast.Run(prop, epicenter));
        }

        IEnumerator Run(ExplosionPropagationModel prop, Vector3 epicenter)
        {
            yield return prop.StartPropagation(epicenter);
            if (Plugin.DebugLog.Value)
                Plugin.Log.LogInfo(string.Format("[overpressure] done: weight {0:F3}..{1:F3}, total damage {2:F1}", _minW, _maxW, _total));
            Active.Remove(_handler);
        }

        // копия TryPlayerCollision из РШГ-2, но с нашим уроном
        internal void Handle(Collider collision, ComputableUnit unit)
        {
            var world = Singleton<GameWorld>.Instance;
            Player player = world.GetPlayerByCollider(collision);
            if (player == null || player.ActiveHealthController == null || !player.ActiveHealthController.IsAlive)
                return;

            if (unit.Weight < _minW) _minW = unit.Weight;
            if (unit.Weight > _maxW) _maxW = unit.Weight;

            float contusion = Plugin.ContusionScale.Value * unit.Weight;
            if (contusion > 0f)
                player.ActiveHealthController.DoContusion(contusion, 1f);
            if (player.BtrState == EPlayerBtrState.Inside)
                return;

            string victimId = player.ProfileId;
            float cap = Plugin.MaxDamagePerVictim.Value;
            float already;
            _dealt.TryGetValue(victimId, out already);
            if (cap > 0f && already >= cap)
                return;

            if (Physics.OverlapBoxNonAlloc(unit.WorldPosition, _unitSize * 0.5f * Vector3.one, _buf,
                    Quaternion.identity, LayersMaskController.HitColliderMask, QueryTriggerInteraction.Ignore) == 0)
                return;
            BodyPartCollider part;
            if (!_buf[0].TryGetComponent<BodyPartCollider>(out part))
                return;

            float damage = Mathf.Lerp(Plugin.DamageMin.Value, Plugin.DamageMax.Value, Mathf.Clamp01(unit.Weight)) * _dmgMul;
            if (cap > 0f) damage = Mathf.Min(damage, cap - already);
            if (damage <= 0f) return;

            IObserverToPlayerBridge owner = world.GetEverExistedBridgeByProfileID(_ownerId);
            IObserverToPlayerBridge victim = world.GetAlivePlayerBridgeByCollider(collision);
            if (victim == null) return;

            var plate = part as ArmorPlateCollider;
            EArmorPlateCollider plateType = plate == null ? (EArmorPlateCollider)0 : plate.ArmorPlateColliderType;

            var info = new DamageInfo
            {
                DamageType = EDamageType.ThermobaricExplosion,
                Damage = damage,
                HitCollider = part.Collider,
                Player = owner,
                BodyPartColliderType = part.BodyPartColliderType,
                Weapon = _item
            };
            victim.ApplyShot(info, part.BodyPartType, part.BodyPartColliderType, plateType, ShotId.EMPTY_SHOT_ID);
            player.ActiveHealthController.ApplyDamage(part.BodyPartType, info.Damage, info);

            _dealt[victimId] = already + damage;
            _total += damage;
        }
    }

    // ------------------------------------------------------------------
    // Патчи
    // ------------------------------------------------------------------

    // 1) Запуск давления после обычного взрыва нужных гранат
    [HarmonyPatch]
    static class GrenadeExplosionPatch
    {
        static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(Grenade), "Explosion", new[]
            {
                typeof(Grenade), typeof(IExplosiveItem), typeof(Vector3), typeof(string),
                typeof(IBallisticsCalculator), typeof(Item), typeof(Vector3), typeof(bool)
            });
        }

        // __1 взрывающийся предмет (граната или патрон подствольника), __2 grenadePosition,
        // __3 playerProfileIDWhoThrew, __5 originalWeaponItem (у выстрела это оружие), __6 shift
        static void Postfix(IExplosiveItem __1, Vector3 __2, string __3, Item __5, Vector3 __6)
        {
            try
            {
                Item exploding = (__1 as Item) ?? __5;
                if (exploding == null) return;
                string tpl = exploding.TemplateId.ToString();
                var cfg = Plugin.Find(tpl);

                if (Plugin.LogExplosions.Value)
                    Plugin.Log.LogInfo(string.Format("[overpressure] explosion: tpl={0} type={1} matched={2}",
                        tpl, exploding.GetType().Name, cfg != null));

                if (cfg == null) return;
                if (!(Singleton<GameWorld>.Instance is ClientLocalGameWorld)) return;
                Blast.Start(__2 + __6, __5 ?? exploding, __3, cfg);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[overpressure] " + e);
            }
        }
    }

    // 2) Для наших взрывов подменяем урон, для РШГ-2 оставляем оригинал
    [HarmonyPatch(typeof(CollisionsHandlerModel), nameof(CollisionsHandlerModel.TryPlayerCollision))]
    static class TryPlayerCollisionPatch
    {
        static bool Prefix(CollisionsHandlerModel __instance, Collider collision, ComputableUnit unit)
        {
            Blast blast;
            if (!Blast.Active.TryGetValue(__instance, out blast))
                return true;
            try { blast.Handle(collision, unit); }
            catch (Exception e) { Plugin.Log.LogError("[overpressure] " + e); }
            return false;
        }
    }

    // 3) Калибровка: пишем в лог настройки РШГ-2, когда она взрывается
    [HarmonyPatch(typeof(ExplosionModel), nameof(ExplosionModel.Initialize))]
    static class RocketSettingsLogPatch
    {
        static void Postfix(ExplosionModel __instance)
        {
            if (!Plugin.LogRocketSettings.Value) return;
            try
            {
                var s = __instance._explosionSettings;
                Plugin.Log.LogInfo(string.Format(
                    "[overpressure] RSHG-2: radius={0} speed={1} unitSize={2} unitType={3} unitDamage={4}",
                    s.PhysicalSettings.ExplosionRadius, s.PhysicalSettings.PropagationSpeed,
                    s.ComputableUnitSettings.Size, s.ComputableUnitSettings.Type, s.ComputableUnitSettings.UnitDamage));
            }
            catch (Exception e) { Plugin.Log.LogWarning("[overpressure] " + e.Message); }
        }
    }
}
