using System;
using System.Collections.Generic;
using System.IO;
using HutongGames.PlayMaker;
using Mirror;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal static class HostSales
    {
        private static int cachedRoom, cachedDay;
        private static string cachedPath;
        private static long cachedLength;
        private static DateTime cachedWriteTime;
        private static GuestSales.ProductDay[] cachedRows;

        internal static GuestSales.SalesData Capture(GameData game, ProductListing listing)
        {
            if (!game || !game.isServer || !NetworkServer.active)
                return null;
            var result = new GuestSales.SalesData { FromHostSave = true };
            if (game.gameDay < 2 || !listing || listing.productsData == null)
                return result;

            string save = FsmVariables.GlobalVariables.FindFsmString("CurrentFilename")?.Value;
            string stem = save?.Split(new[] { '.' }, 2)[0];
            if (string.IsNullOrEmpty(stem) || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return result;

            try
            {
                var file = new FileInfo(Path.Combine(Application.persistentDataPath, stem + "stats.es3"));
                if (!file.Exists)
                    return result;
                int room = game.GetInstanceID();
                if (cachedRows == null || cachedRoom != room || cachedDay != game.gameDay || cachedPath != file.FullName ||
                    cachedWriteTime != file.LastWriteTimeUtc || cachedLength != file.Length)
                {
                    var rows = Read(new ES3File(file.FullName), game.gameDay, listing.productsData.Length - 6);
                    cachedRows = rows;
                    cachedRoom = room;
                    cachedDay = game.gameDay;
                    cachedPath = file.FullName;
                    cachedWriteTime = file.LastWriteTimeUtc;
                    cachedLength = file.Length;
                }
                result.ProductDays = cachedRows;
            }
            catch (Exception error)
            {
                result.HostReadFailed = true;
                Debug.LogWarning("Motion Comfort could not read the current shop's sales history: " + error.Message);
            }
            return result;
        }

        internal static GuestSales.ProductDay[] Read(ES3File file, int currentDay, int retailProducts)
        {
            var rows = new List<GuestSales.ProductDay>();
            for (int day = Math.Max(1, currentDay - StoreAnalyzerData.DefaultSalesWindow); day < currentDay; day++)
            {
                // The native new-day routine increments gameDay before writing the finished day's counters.
                string key = "day" + (day + 1);
                var sold = file.Load<List<int>>(key + GuestSales.UnitsSoldKey, null);
                var revenue = file.Load<List<int>>(key + "statrevenuePerProductSoldList", null);
                var acquired = file.Load<List<int>>(key + "statproductsAcquiredList", null);
                var cost = file.Load<List<int>>(key + "statcostPerProductAcquiredList", null);
                if (sold == null && revenue == null && acquired == null && cost == null)
                    continue;

                for (int id = 0; id < retailProducts; id++)
                    rows.Add(new GuestSales.ProductDay
                    {
                        Day = day, ProductId = id, ProductName = GuestSales.ProductLabel(id),
                        SoldUnits = At(sold, id), SalesRevenue = At(revenue, id),
                        PurchasedUnits = At(acquired, id), PurchaseCost = At(cost, id)
                    });
            }
            return rows.ToArray();
        }

        // The native desk reports zero for a missing index in an existing daily list.
        private static decimal? At(List<int> values, int index) => values == null ? null :
            (decimal?)(index < values.Count ? values[index] : 0);
    }
}
