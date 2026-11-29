using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed partial class StoreSnapshot
    {
        private static readonly System.Reflection.FieldInfo BaseRecipes = AccessTools.Field(typeof(ManufacturingBase), "baseRecipes");

        private static object CaptureVisibleDetails(NetworkIdentity[] visible, Dictionary<int, InventoryCount> inventory)
        {
            var players = Visible<PlayerSyncCharacter>(visible).ToArray();
            foreach (var player in players)
                if (player.syncedProductID >= 0 && player.syncedNumberOfProducts > 0)
                    Count(inventory, player.syncedProductID).PlayerCarried += player.syncedNumberOfProducts;

            return new
            {
                VisiblePlayerCount = players.Length,
                PlayersInVehicles = players.Count(player => player.inVehicle),
                PendingCheckoutProducts = Visible<ProductCheckoutSpawn>(visible).Where(item => item.productID >= 0).Select(item => new
                {
                    item.productID, UnitPrice = Number(item.productCarryingPrice),
                    RegisterLocation = item.NetworkcheckoutOBJ ? MapPoint.From(item.NetworkcheckoutOBJ.transform.position) : null,
                    Position = MapPoint.From(item.transform.position)
                }).ToArray(),
                PackagingTrays = Visible<TrayData>(visible).Select(tray => new
                {
                    Position = MapPoint.From(tray.transform.position), Contents = Quantities(tray.itemsData, '|')
                }).ToArray(),
                ManufacturedBoxes = Visible<ManufacturingBoxData>(visible).Where(box => box.numberOfProducts > 0)
                    .Select(box => new
                    {
                        RecipeId = box.manufacturedProductIndex, Units = box.numberOfProducts,
                        IngredientKey = box.combinablesData, Position = MapPoint.From(box.transform.position)
                    }).ToArray(),
                ManufacturedShelves = Visible<ManufacturingContainer>(visible)
                    .Where(container => container.productInfoArray != null).Select(container => new
                    {
                        container.containerID, container.containerClass, container.parentIndex,
                        Position = MapPoint.From(container.transform.position),
                        Contents = Enumerable.Range(0, container.productInfoArray.Length / 2)
                            .Where(i => container.productInfoArray[i * 2] >= 0).Select(i => new
                            {
                                Slot = i + 1, RecipeId = container.productInfoArray[i * 2], Units = container.productInfoArray[i * 2 + 1],
                                IngredientKey = At(container.combinableInfoArray, i)
                            }).ToArray()
                    }).ToArray()
            };
        }

        private static object[] Orders(string[] entries, bool tables)
        {
            return entries?.Select((entry, i) =>
            {
                string[] fields = entry?.Split('|');
                int? id = IntAt(fields, 0);
                return !id.HasValue || fields.Length < 4 ? null : (object)new
                {
                    OrderNumber = id, Table = tables ? (int?)i + 1 : null, RequiredProducts = Quantities(fields[3], '_')
                };
            }).Where(entry => entry != null).ToArray();
        }

        private static object[] RecipeCosts(ManufacturingBase factory, ProductListing listing)
        {
            var recipes = BaseRecipes?.GetValue(factory) as string[];
            if (recipes == null || factory.unlockedBaseProducts == null || factory.productsData == null)
                return null;
            var results = new List<object>();
            for (int id = 0; id < recipes.Length && id < factory.unlockedBaseProducts.Length && id < factory.productsData.Length; id++)
            {
                if (!factory.unlockedBaseProducts[id] || factory.productsData[id] == null)
                    continue;
                string formula = recipes[id];
                if (string.IsNullOrEmpty(formula))
                    continue;
                float cheap = 0, dear = 0;
                bool valid = true;
                foreach (string group in formula.Split('|'))
                {
                    var costs = new List<float>();
                    foreach (string token in group.Split('-'))
                    {
                        if (!int.TryParse(token, out int index))
                            continue;
                        var ingredient = At(listing.productsData, index);
                        float? inflation = ingredient == null ? null : At(listing.tierInflation, ingredient.productTier);
                        float? cost = inflation.HasValue ? Number(ingredient.basePricePerUnit * inflation.Value) : null;
                        if (cost > 0)
                            costs.Add(cost.Value);
                    }
                    if (costs.Count == 0)
                    {
                        valid = false;
                        break;
                    }
                    cheap += costs.Min();
                    dear += costs.Max();
                }
                results.Add(new
                {
                    Id = id, Name = Local("mfactureproduct" + id), UnitsPerBatch = factory.productsData[id].itemsPerBox,
                    MinimumIngredientCost = valid ? Number(cheap) : null,
                    MaximumIngredientCost = valid ? Number(dear) : null
                });
            }
            return results.ToArray();
        }

        private static object[] Quantities(string list, char separator)
        {
            return list?.Split(separator).Select(value => int.TryParse(value, out int id) ? id : -1)
                .Where(id => id >= 0).GroupBy(id => id).OrderBy(group => group.Key)
                .Select(group => (object)new { ProductId = group.Key, Units = group.Count() }).ToArray();
        }
    }
}
