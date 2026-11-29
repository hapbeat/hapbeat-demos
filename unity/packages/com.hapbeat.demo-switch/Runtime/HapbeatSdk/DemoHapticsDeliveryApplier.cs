using System;
using System.Reflection;
using UnityEngine;

namespace Hapbeat.DemoSwitch
{
    /// <summary>
    /// Applies <see cref="DemoSession.HapticsDelivery"/> (contracts demo-session.md 触覚の送り方) to the Hapbeat SDK's
    /// `Hapbeat.HapbeatDelivery.Mode`, whenever the session gets a value. Found by reflection, so this compiles against an SDK
    /// without it (a demo pinned to an older SDK then streams, with one warning). Compiled only when `com.hapbeat.sdk` is installed.
    /// </summary>
    internal static class DemoHapticsDeliveryApplier
    {
        internal const string DeliveryTypeName = "Hapbeat.HapbeatDelivery";
        internal const string ModeTypeName = "Hapbeat.HapbeatDeliveryMode";

        // Whichever of this and the Demo Switch bootstrap (DemoSession.Initialize) runs first, the value ends up applied.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            DemoSession.HapticsDeliveryChanged -= OnChanged;
            DemoSession.HapticsDeliveryChanged += OnChanged;
            if (DemoSession.HapticsDelivery.HasValue) OnChanged(DemoSession.HapticsDelivery.Value);
        }

        private static void OnChanged(DemoHapticsDelivery delivery)
        {
            if (TryApply(typeof(HapbeatManager).Assembly, delivery, out var error))
                Debug.Log("[Demo Session] HAPBEAT_HAPTICS_DELIVERY " + DemoHapticsDeliveries.ToValue(delivery));
            else
                Debug.LogWarning("[Demo Session] haptics_delivery " + DemoHapticsDeliveries.ToValue(delivery) + " not applied: " + error);
        }

        /// <summary>
        /// Sets the static `Mode` of <see cref="DeliveryTypeName"/> in <paramref name="sdk"/> to the member of
        /// <see cref="ModeTypeName"/> named like <paramref name="delivery"/>. False with <paramref name="error"/> when the SDK has none.
        /// </summary>
        internal static bool TryApply(Assembly sdk, DemoHapticsDelivery delivery, out string error)
        {
            var property = sdk?.GetType(DeliveryTypeName)?.GetProperty("Mode", BindingFlags.Public | BindingFlags.Static);
            var modeType = sdk?.GetType(ModeTypeName);
            if (property == null || !property.CanWrite || modeType == null || property.PropertyType != modeType)
            {
                error = "this Hapbeat SDK has no " + DeliveryTypeName + ".Mode (it streams every clip).";
                return false;
            }
            var name = delivery == DemoHapticsDelivery.Fire ? "Fire" : "Stream";
            if (!Enum.IsDefined(modeType, name))
            {
                error = ModeTypeName + " has no " + name + ".";
                return false;
            }
            property.SetValue(null, Enum.Parse(modeType, name));
            error = null;
            return true;
        }
    }
}
