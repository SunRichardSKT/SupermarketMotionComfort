using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SupermarketMotionComfort
{
    internal sealed class StoreAnalyzerData
    {
        internal const int DefaultSalesWindow = 7;
        internal const decimal StockMultiplier = 1.25m;
        internal enum PricingMode { Gun, Steady, Near }
        internal sealed class ProductRow
        {
            public int Id, Shelf, Warehouse, InTransit, ShelfRows, Capacity, BoxSize, Expensive, Missing;
            public int? Group, Container, Tier, SoldToday;
            public int PackedToday;
            public string Name, Brand;
            public float Width, Height, Depth;
            public bool Stackable;
            public bool ForSale, OnPromotion, ExpensiveYesterday, MissingYesterday;
            public float? RawMarket;
            public long? CurrentCents, UnitCostCents, BoxCostCents, DiscountedCents;
            public float? DiscountPercent;
            public GuestSales.ProductDay[] History = Array.Empty<GuestSales.ProductDay>();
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
        }

        internal sealed class SalesRow
        {
            public ProductRow Item;
            public decimal Units;
            public int ObservedDays, WindowDays;
            public decimal? DailyRate => ObservedDays > 0 ? Units / ObservedDays : (decimal?)null;
            public decimal? ForecastRate => ObservedDays >= Math.Max(1, (WindowDays + 1) / 2) ? DailyRate : null;
        }

        internal sealed class RestockRow
        {
            public SalesRow Sales;
            public ProductRow Item => Sales.Item;
            public int Move, TargetStock, RequiredBoxes, Boxes, MissingUnits;
            public long CostCents;
            public decimal? DaysLeft;
            public bool NeedsShelf => !Item.Stocked;
            public bool NeedsPurchase => RequiredBoxes > 0;
            public bool NeedsCapacity => Item.Stocked && Item.Capacity > 0 && Sales.ForecastRate > Item.Capacity;
            public string Basis => Item.Missing > 0 || Item.MissingYesterday ? "缺货反馈" :
                Sales.ForecastRate > 0 ? "近期销量" : Item.SoldToday > 0 ? "今日成交" : "现有库存";
        }

        public readonly StoreSnapshot Snapshot;
        public readonly JObject Report;
        public readonly ProductRow[] Products;
        public readonly int Day;
        public readonly long CashCents, UpcomingBillsCents;
        public readonly JObject[] Bills;
        private readonly Dictionary<int, SalesRow[]> salesWindows = new Dictionary<int, SalesRow[]>();

        public StoreAnalyzerData(StoreSnapshot snapshot) : this(snapshot, StoreReport.ToJson(snapshot)) { }

        public StoreAnalyzerData(StoreSnapshot snapshot, JObject report)
        {
            Snapshot = snapshot;
            Report = report;
            Day = (int?)Report["store"]?["day"] ?? 0;
            CashCents = PriceCents((float?)Report["store"]?["funds"]) ?? 0;
            Bills = Rows(Report["bills"], "outstanding").OrderBy(x => (int?)x["dueDay"] ?? int.MaxValue).ToArray();
            UpcomingBillsCents = Bills.Where(x => (int?)x["dueDay"] <= Day + 2)
                .Sum(x => PriceCents((float?)x["amount"]) ?? 0);

            var history = (snapshot.GuestSalesHistory?.ProductDays ?? Array.Empty<GuestSales.ProductDay>())
                .ToLookup(x => x.ProductId);
            var packing = Rows(Report["guestSalesHistory"], "checkoutPackingCounts")
                .Where(x => (int?)x["day"] == Day).ToLookup(x => (int?)x["productId"]);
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
                    SoldToday = (int?)row["soldToday"], PackedToday = packing[id].Sum(x => (int?)x["observed"] ?? 0),
                    History = history[id].ToArray()
                };
            }).Where(row => row.Id >= 0).ToArray();
        }

        public SalesRow[] Sales(int period)
        {
            if (salesWindows.TryGetValue(period, out var cached))
                return cached;
            int days = Math.Max(0, Math.Min(period, Day - 1));
            var rows = Products.Select(item =>
            {
                var observed = item.Recent(Day, days).Where(row => row.SoldUnits >= 0).ToArray();
                return new SalesRow { Item = item, Units = observed.Sum(row => row.SoldUnits.Value),
                    ObservedDays = observed.Length, WindowDays = days };
            }).OrderByDescending(row => row.Units).ThenByDescending(row => row.ObservedDays)
                .ThenByDescending(row => row.Item.SoldToday ?? row.Item.PackedToday).ThenBy(row => row.Item.Id).ToArray();
            salesWindows[period] = rows;
            return rows;
        }

        public long PurchaseBudget(long reserve) => Math.Max(0, CashCents - UpcomingBillsCents - reserve);

        public RestockRow[] Restocking(long reserve, int period)
        {
            long budget = PurchaseBudget(reserve);
            var result = new List<RestockRow>();
            foreach (var sales in Sales(period).OrderByDescending(row => row.Item.Stocked && row.Item.Shelf == 0 &&
                (row.Units > 0 || row.Item.Missing > 0 || row.Item.MissingYesterday || row.Item.SoldToday > 0))
                .ThenByDescending(row => row.Item.Missing).ThenByDescending(row => row.Item.MissingYesterday)
                .ThenByDescending(row => row.ForecastRate).ThenBy(row => row.Item.Shelf))
            {
                var item = sales.Item;
                bool shortage = item.Missing > 0 || item.MissingYesterday;
                if (!item.Stocked)
                {
                    if (item.Warehouse > 0 || item.InTransit > 0 || (item.ForSale && (sales.Units > 0 || shortage)))
                        result.Add(new RestockRow { Sales = sales });
                    continue;
                }

                decimal? daily = sales.ForecastRate;
                int target = (int)Math.Min(int.MaxValue, Math.Ceiling((daily ?? 0) * StockMultiplier));
                int oneBox = item.BoxSize > 0 ? item.BoxSize : item.Capacity;
                if (item.Capacity > 0)
                    oneBox = Math.Min(oneBox, item.Capacity);
                if (shortage || (item.Shelf == 0 && item.SoldToday > 0))
                    target = Math.Max(target, oneBox);
                else if (item.Shelf == 0)
                    target = Math.Max(target, (int)Math.Min(oneBox, (long)item.Warehouse + item.InTransit));

                int shelfTarget = item.Capacity > 0 ? Math.Min(target, item.Capacity) : Math.Min(target, oneBox);
                int move = Math.Min(Math.Max(0, shelfTarget - item.Shelf), item.Warehouse);
                int need = (int)Math.Max(0L, (long)target - item.Shelf - item.Warehouse - item.InTransit);
                int required = item.ForSale && item.BoxSize > 0 ? (int)Math.Ceiling(need / (decimal)item.BoxSize) : 0;
                long price = item.BoxCostCents.GetValueOrDefault();
                int boxes = price > 0 ? (int)Math.Min(required, budget / price) : 0;
                long cost = boxes * price;
                budget -= cost;
                if (move > 0 || need > 0 || (target > 0 && item.Shelf == 0) || (item.Capacity > 0 && daily > item.Capacity))
                    result.Add(new RestockRow { Sales = sales, Move = move, Boxes = boxes, RequiredBoxes = required,
                        TargetStock = target, MissingUnits = need, CostCents = cost, DaysLeft = daily > 0 ? item.Shelf / daily : null });
            }
            return result.ToArray();
        }

        public static string RestockAction(RestockRow row)
        {
            if (row.NeedsShelf)
                return "分配货位 · " + ShelfCatalog.Fixture(row.Item.Container);

            var actions = new List<string>();
            if (row.Move > 0)
                actions.Add($"从现货上架 {row.Move} 件");
            if (row.Boxes > 0)
                actions.Add($"采购 {row.Boxes} 箱 · {Money(row.CostCents)}" +
                    (row.Boxes < row.RequiredBoxes ? $"（余 {row.RequiredBoxes - row.Boxes} 箱超预算）" : ""));
            else if (row.NeedsPurchase)
                actions.Add(row.Item.BoxCostCents > 0 ? $"需 {row.RequiredBoxes} 箱 · 预算不足" : $"需 {row.RequiredBoxes} 箱 · 采购价未知");
            else if (row.MissingUnits > 0)
                actions.Add($"缺 {row.MissingUnits} 件 · 暂不可订");
            if (row.NeedsCapacity)
                actions.Add("增设货位或增加补架频率");
            if (actions.Count == 0)
                actions.Add(row.Item.InTransit > 0 ? $"等手持库存上架 · {row.Item.InTransit} 件" : "等待补货");
            return string.Join("　·　", actions);
        }

        public string[] Priorities(RestockRow[] restock)
        {
            var tasks = new List<(int Priority, string Text)>();
            foreach (var bill in Bills.Where(x => (int?)x["dueDay"] <= Day))
                tasks.Add((0, $"处理{(string)bill["type"] ?? "账单"} · {Money(PriceCents((float?)bill["amount"]))}，第 {bill["dueDay"]} 天到期"));
            foreach (var row in restock.Where(x => (x.Item.Shelf == 0 || x.DaysLeft < 1) && (x.Move > 0 || x.Boxes > 0)))
                tasks.Add((row.Item.Shelf == 0 || row.Item.Missing > 0 ? 1 : 2, $"补货 {row.Item.Name} · {RestockAction(row)}"));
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
