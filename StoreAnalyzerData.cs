using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SupermarketMotionComfort
{
    internal sealed class StoreAnalyzerData
    {
        internal enum PricingMode { Gun, Steady, Near }
        internal sealed class ProductRow
        {
            public int Id, Shelf, Warehouse, InTransit, ShelfRows, Capacity, BoxSize, Expensive, Missing;
            public int? Group, Container, Tier;
            public string Name, Brand;
            public float Width, Height, Depth;
            public bool Stackable;
            public bool ForSale, OnPromotion, ExpensiveYesterday, MissingYesterday;
            public float? RawMarket;
            public long? CurrentCents, UnitCostCents, BoxCostCents, DiscountedCents;
            public float? DiscountPercent;
            public GuestSales.ProductDay[] History;
            public bool Stocked => ShelfRows > 0;
            public long? ThresholdCents => RawMarket.HasValue ? FloorCents(RawMarket.Value * 2.01d) : null;
            public long? UpperThresholdCents => RawMarket.HasValue ? FloorCents(RawMarket.Value * 2.50d) : null;
            public string PriceRisk => CurrentCents > UpperThresholdCents ? " · 超过最高嫌贵线" :
                CurrentCents > ThresholdCents ? " · 可能嫌贵" : "";

            public long? MarginAt(long? price)
            {
                if (OnPromotion)
                    price = DiscountPercent.HasValue && price.HasValue
                        ? (long?)Math.Round(price.Value * (1m - (decimal)DiscountPercent.Value / 100m), MidpointRounding.AwayFromZero)
                        : null;
                return price - UnitCostCents;
            }

            public long? Target(PricingMode mode, int rounding)
            {
                if (!RawMarket.HasValue)
                    return null;
                float raw = RawMarket.Value;
                long? cents;
                switch (mode)
                {
                    case PricingMode.Steady: cents = FloorCents((double)raw * 1.99d); break;
                    case PricingMode.Near: cents = FloorCents((double)raw * 2.01d - 0.01d); break;
                    default: cents = PriceCents(PriceGunDefaults.SuggestedPrice(raw)); break;
                }
                return cents.HasValue ? cents.Value - cents.Value % rounding : (long?)null;
            }

            public GuestSales.ProductDay[] Recent(int day, int period) => History
                .Where(row => row.Day >= day - period && row.Day < day).ToArray();

            public decimal? TypicalSales(int day, int period)
            {
                var observed = Recent(day, period).Where(row => row.SoldUnits.HasValue)
                    .Select(row => row.SoldUnits.Value).OrderBy(units => units).ToArray();
                return observed.Length < 2 ? (decimal?)null :
                    (observed[(observed.Length - 1) / 2] + observed[observed.Length / 2]) / 2m;
            }
        }

        internal sealed class RestockRow
        {
            public ProductRow Item;
            public int Move, Boxes;
            public long CostCents;
            public decimal? DaysLeft;
            public bool NeedsShelf, NeedsPurchase;
        }

        public readonly StoreSnapshot Snapshot;
        public readonly JObject Report;
        public readonly ProductRow[] Products;
        public readonly int Day;
        public readonly long CashCents, UpcomingBillsCents;
        public readonly JObject[] Bills;

        public StoreAnalyzerData(StoreSnapshot snapshot)
        {
            Snapshot = snapshot;
            Report = StoreReport.ToJson(snapshot);
            Day = (int?)Report["store"]?["day"] ?? 0;
            CashCents = PriceCents((float?)Report["store"]?["funds"]) ?? 0;
            Bills = Rows(Report["bills"], "outstanding").OrderBy(x => (int?)x["dueDay"] ?? int.MaxValue).ToArray();
            UpcomingBillsCents = Bills.Where(x => (int?)x["dueDay"] <= Day + 2)
                .Sum(x => PriceCents((float?)x["amount"]) ?? 0);

            var history = (snapshot.GuestSalesHistory?.ProductDays ?? Array.Empty<GuestSales.ProductDay>())
                .ToLookup(x => x.ProductId);
            var feedback = (snapshot.ProductFeedback ?? Array.Empty<GuestSales.ProductFeedback>())
                .Where(x => x.Day == Day).ToLookup(x => x.ProductId);
            Products = Rows(Report, "products").Select(row =>
            {
                int id = (int?)row["id"] ?? -1;
                var stock = row["stock"];
                return new ProductRow
                {
                    Id = id, Name = (string)row["name"] ?? "#" + id, Group = (int?)row["groupId"], Container = (int?)row["productContainerClass"],
                    Tier = (int?)row["tier"], Brand = (string)row["productBrand"], Width = (float?)row["itemWidth"] ?? 0,
                    Height = (float?)row["itemHeight"] ?? 0, Depth = (float?)row["itemDepth"] ?? 0, Stackable = (bool?)row["isStackable"] == true,
                    RawMarket = (float?)row["rawMarketBasis"], CurrentCents = PriceCents((float?)row["salePrice"]),
                    UnitCostCents = PriceCents((float?)row["orderCostPerUnit"]), BoxCostCents = PriceCents((float?)row["orderCostPerBox"]),
                    DiscountedCents = PriceCents((float?)row["promotionUnitPrice"]), DiscountPercent = (float?)row["promotionPercent"],
                    ForSale = (bool?)row["availableToOrder"] == true, OnPromotion = (bool?)row["onPromotion"] == true,
                    Shelf = (int?)stock?["shelf"] ?? 0, ShelfRows = (int?)stock?["shelfRows"] ?? 0,
                    Capacity = (int?)stock?["shelfCapacity"] ?? 0, BoxSize = (int?)row["unitsPerBox"] ?? 0,
                    Warehouse = ((int?)stock?["storageRack"] ?? 0) + ((int?)stock?["looseBoxes"] ?? 0),
                    InTransit = ((int?)stock?["staffCarried"] ?? 0) + ((int?)stock?["playerCarried"] ?? 0),
                    Expensive = feedback[id].Where(x => x.Kind == "expensive").Sum(x => x.Count),
                    Missing = feedback[id].Where(x => x.Kind == "missing").Sum(x => x.Count),
                    ExpensiveYesterday = (bool?)row["tooExpensiveLastDay"] == true, MissingYesterday = (bool?)row["notFoundLastDay"] == true,
                    History = history[id].ToArray()
                };
            }).Where(row => row.Id >= 0).ToArray();
        }

        public RestockRow[] Restocking(long reserve, int period)
        {
            long budget = Math.Max(0, CashCents - UpcomingBillsCents - reserve);
            var result = new List<RestockRow>();
            foreach (var item in Products.OrderByDescending(x => x.Missing).ThenByDescending(x => x.MissingYesterday)
                .ThenBy(x => x.Shelf).ThenByDescending(x => x.TypicalSales(Day, period)))
            {
                if (!item.Stocked && !item.ForSale)
                    continue;
                decimal? typical = item.TypicalSales(Day, period);
                int target = Math.Max(item.Capacity, item.Shelf);
                if (target == 0 && item.Stocked)
                    target = Math.Max(1, item.BoxSize);
                int gap = Math.Max(0, target - item.Shelf);
                int move = Math.Min(gap, item.Warehouse);
                int need = Math.Max(0, gap - move - item.InTransit);
                int boxes = 0;
                long cost = 0;
                bool buy = item.Stocked && item.ForSale && need > 0 && item.BoxSize > 0 && item.BoxCostCents > 0 &&
                    (item.Shelf == 0 || item.Missing > 0 || item.MissingYesterday || (typical > 0 && item.Shelf < typical.Value));
                if (buy)
                {
                    long price = item.BoxCostCents.Value;
                    int required = (int)Math.Ceiling(need / (decimal)item.BoxSize);
                    boxes = (int)Math.Min(required, budget / price);
                    cost = boxes * price;
                    budget -= cost;
                }
                if (!item.Stocked || move > 0 || buy || (item.Stocked && item.Shelf == 0))
                    result.Add(new RestockRow { Item = item, Move = move, Boxes = boxes, CostCents = cost,
                        NeedsShelf = !item.Stocked, NeedsPurchase = buy, DaysLeft = typical > 0 ? item.Shelf / typical : null });
            }
            return result.ToArray();
        }

        public string[] Priorities(RestockRow[] restock)
        {
            var tasks = new List<(int Priority, string Text)>();
            foreach (var bill in Bills.Where(x => (int?)x["dueDay"] <= Day))
                tasks.Add((0, $"处理{(string)bill["type"] ?? "账单"} · {Money(PriceCents((float?)bill["amount"]))}，第 {bill["dueDay"]} 天到期"));
            foreach (var row in restock.Where(x => x.Item.Shelf == 0 && (x.Move > 0 || x.NeedsPurchase)))
                tasks.Add((row.Item.Missing > 0 ? 1 : 2, row.Move > 0
                    ? $"补上 {row.Item.Name} · 仓里可搬 {row.Move} 件"
                    : $"采购 {row.Item.Name} · {(row.Boxes == 0 ? "可用预算不足" : row.Boxes + " 箱，" + Money(row.CostCents))}"));
            foreach (var product in Products.Where(x => x.Stocked && (x.Expensive > 0 || x.ExpensiveYesterday || x.CurrentCents > x.ThresholdCents))
                .OrderByDescending(x => x.Expensive))
                tasks.Add((product.Expensive > 0 ? 1 : 3, $"复核 {product.Name} 售价 · 当前 {Money(product.CurrentCents)}，推荐 {Money(product.Target(PricingMode.Gun, 1))}"));
            foreach (var row in restock.Where(x => x.NeedsShelf && (x.Item.Missing > 0 || x.Item.MissingYesterday)))
                tasks.Add((3, $"给 {row.Item.Name} 分配货位 · 有找不到商品的反馈"));
            return tasks.OrderBy(item => item.Priority).Take(3).Select(item => item.Text).ToArray();
        }

        public static IEnumerable<JObject> Rows(JToken parent, string key) =>
            parent is JObject obj && obj[key] is JArray values ? values.OfType<JObject>() : Enumerable.Empty<JObject>();

        public static long? PriceCents(float? price) => price.HasValue && !float.IsNaN(price.Value) && !float.IsInfinity(price.Value) &&
            Math.Abs((double)price.Value) < 1e10 ? (long?)Math.Round(price.Value * 100d, MidpointRounding.AwayFromZero) : null;
        private static long? FloorCents(double price) => double.IsNaN(price) || double.IsInfinity(price) || price >= 1e10
            ? null : (long?)Math.Max(0d, Math.Floor(price * 100d + 0.000001d));
        public static string Money(long? cents) => cents.HasValue ? "$" + (cents.Value / 100m).ToString("0.00", CultureInfo.InvariantCulture) : "—";
    }
}
