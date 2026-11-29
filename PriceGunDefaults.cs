using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal static class PriceGunDefaults
    {
        private static ConfigEntry<bool> enabled;
        private static PlayerNetwork localPlayer;
        private static GameObject previewCanvas;
        private static int previousProduct;

        public static void Install(Harmony harmony, ConfigFile config, ManualLogSource log)
        {
            enabled = config.Bind("Pricing", "PriceGunDoubleMinusCent", true,
                "Prefill the pricing gun with twice its displayed market price minus $0.01. Use the original action to apply it.");
            var update = AccessTools.DeclaredMethod(typeof(PlayerNetwork), "Update");
            var beforeUpdate = AccessTools.DeclaredMethod(typeof(PriceGunDefaults), nameof(BeforePlayerUpdate));
            bool updatePatched = false;
            try
            {
                var numpad = AccessTools.DeclaredMethod(typeof(PlayerNetwork), "PriceSetFromNumpad", new[] { typeof(int) });
                if (update == null || numpad == null)
                    throw new MissingMethodException("The current game build has a different pricing gun implementation.");

                harmony.Patch(update, prefix: new HarmonyMethod(beforeUpdate));
                updatePatched = true;
                harmony.Patch(numpad, prefix: new HarmonyMethod(typeof(PriceGunDefaults), nameof(PrefillNewProduct)));
                log.LogInfo("Pricing gun prefill is ready.");
            }
            catch (Exception error)
            {
                if (updatePatched)
                    harmony.Unpatch(update, beforeUpdate);
                log.LogWarning("Could not enable the pricing gun prefill: " + error.Message);
            }
        }

        private static bool BeforePlayerUpdate(PlayerNetwork __instance, GameObject ___pricingCanvas)
        {
            if (!__instance.netIdentity || !__instance.isLocalPlayer)
                return true;
            if (StoreAnalyzer.IsOpen)
                return false;
            if (!enabled.Value || __instance.equippedItem != 2)
                return true;

            if (localPlayer != __instance || previewCanvas != ___pricingCanvas)
            {
                localPlayer = __instance;
                previewCanvas = ___pricingCanvas;
                if (previewCanvas)
                    __instance.oldProductID = -1;
            }
            previousProduct = __instance.oldProductID;
            return true;
        }

        private static void PrefillNewProduct(PlayerNetwork __instance, int productID, ref float ___pPrice,
            TextMeshProUGUI ___yourPriceTMP)
        {
            // The game has initialized the target. Its usual key and scroll handling runs after this.
            if (!enabled.Value || __instance != localPlayer || previousProduct == productID ||
                __instance.oldProductID != productID || !___yourPriceTMP)
                return;

            var products = ProductListing.Instance;
            if (!products || products.productsData == null || productID < 0 || productID >= products.productsData.Length)
                return;

            var item = products.productsData[productID];
            if (item == null || products.tierInflation == null || item.productTier < 0 || item.productTier >= products.tierInflation.Length)
                return;

            float? price = SuggestedPrice(item.basePricePerUnit * products.tierInflation[item.productTier]);
            if (!price.HasValue)
                return;

            ___pPrice = price.Value;
            ___yourPriceTMP.text = products.ConvertFloatToTextPrice(price.Value);
        }

        internal static float? SuggestedPrice(float marketPrice)
        {
            // Match the gun's own rounding before doubling its displayed price.
            float scaled = marketPrice * 100f;
            if (float.IsNaN(scaled) || float.IsInfinity(scaled) || scaled < 0f)
                return null;

            double displayedCents = Math.Round(scaled, MidpointRounding.ToEven);
            return (float)(Math.Max(0d, displayedCents * 2d - 1d) / 100d);
        }
    }
}
