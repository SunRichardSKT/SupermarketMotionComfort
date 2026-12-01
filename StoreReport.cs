using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using static SupermarketMotionComfort.StoreAnalyzerData;

namespace SupermarketMotionComfort
{
    internal static class StoreReport
    {
        public static string Root => Path.Combine(Paths.BepInExRootPath, "SupermarketMotionComfortReports");
        private const string Guide = "AI-Guide.md";
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        private static JsonSerializerSettings Settings => new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            StringEscapeHandling = StringEscapeHandling.EscapeHtml
        };

        internal static JObject ToJson(StoreSnapshot snapshot) => JObject.FromObject(snapshot, JsonSerializer.Create(Settings));

        public static string Write(StoreSnapshot snapshot, int period, long reserve)
        {
            string slug = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture) +
                "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string destination = Path.Combine(Root, slug);
            Directory.CreateDirectory(destination);
            var json = ToJson(snapshot);
            var analysis = new StoreAnalyzerData(snapshot, json);
            var sales = analysis.Sales(period);
            var restock = analysis.Restocking(reserve, period);
            WriteRecommendations(destination, sales, restock);
            json["replenishment"] = RecommendationsJson(analysis, period, reserve, sales, restock);
            File.WriteAllText(Path.Combine(destination, "store-snapshot.json"), json.ToString(Formatting.Indented), Utf8);
            if (snapshot.GuestSalesHistory != null)
                WriteSales(destination, snapshot.GuestSalesHistory);

            var map = new { snapshot.Layout, Products = json["products"]?.Select(p => new { Id = p["id"], Name = p["name"] }).ToArray() };
            using (var stream = typeof(StoreReport).Assembly.GetManifestResourceStream("SupermarketMotionComfort.StoreMap.html"))
            using (var reader = new StreamReader(stream, Utf8))
            {
                string html = reader.ReadToEnd().Replace("__STORE_MAP_DATA__", JsonConvert.SerializeObject(map, Settings));
                File.WriteAllText(Path.Combine(destination, "店铺布局.html"), html, Utf8);
            }

            string text = BuildGuide(json, snapshot, analysis, period, reserve, sales, restock);
            string draft = Path.Combine(destination, Guide + ".tmp");
            File.WriteAllText(draft, text, Utf8);
            File.Move(draft, Path.Combine(destination, Guide));
            return destination;
        }

        public static string Latest()
        {
            return Directory.Exists(Root) ? Directory.EnumerateDirectories(Root)
                .Where(path => File.Exists(Path.Combine(path, Guide)))
                .OrderByDescending(path => path, StringComparer.Ordinal).FirstOrDefault() : null;
        }

        private static void WriteSales(string destination, GuestSales.SalesData sales)
        {
            if (sales.ProductDays.Length != 0)
            {
                using (var writer = new StreamWriter(Path.Combine(destination, "product-sales-history.csv"), false, new UTF8Encoding(true)))
                {
                    writer.WriteLine("day,productId,productName,soldUnits,salesRevenue,purchasedUnits,purchaseCost");
                    foreach (var row in sales.ProductDays)
                        writer.WriteLine(string.Join(",", CsvNumber(row.Day), CsvNumber(row.ProductId), CsvText(row.ProductName),
                            CsvNumber(row.SoldUnits), CsvNumber(row.SalesRevenue), CsvNumber(row.PurchasedUnits), CsvNumber(row.PurchaseCost)));
                }
            }
            if (sales.CheckoutObservations.Length != 0)
            {
                using (var writer = new StreamWriter(Path.Combine(destination, "checkout-observations.csv"), false, new UTF8Encoding(true)))
                {
                    writer.WriteLine("day,gameHour,productId,unitPriceIfKnown,bagX,bagZ,seenAt");
                    foreach (var row in sales.CheckoutObservations)
                        writer.WriteLine(string.Join(",", CsvNumber(row.Day), CsvNumber(row.GameHour), CsvNumber(row.ProductId),
                            CsvNumber(row.UnitPrice), CsvNumber(row.BagX), CsvNumber(row.BagZ), CsvText(row.SeenAt)));
                }
            }
        }

        private static string CsvNumber(IFormattable number) => number?.ToString(null, CultureInfo.InvariantCulture) ?? "";
        private static string CsvText(string text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";

        private static void WriteRecommendations(string destination, SalesRow[] sales, RestockRow[] restock)
        {
            using (var writer = new StreamWriter(Path.Combine(destination, "best-sellers.csv"), false, new UTF8Encoding(true)))
            {
                writer.WriteLine("rank,productId,productName,soldUnits,daysObserved,daysInWindow,unitsPerDay,unitsOnShelf,unitsInReserve,unitsCarried");
                int position = 0, rank = 0;
                decimal previousUnits = -1m;
                foreach (var row in sales.Where(row => row.ObservedDays > 0))
                {
                    var item = row.Item;
                    position++;
                    if (row.Units != previousUnits)
                        rank = position;
                    previousUnits = row.Units;
                    writer.WriteLine(string.Join(",", row.Units > 0 ? CsvNumber(rank) : "", CsvNumber(item.Id), CsvText(item.Name),
                        CsvNumber(row.Units), CsvNumber(row.ObservedDays), CsvNumber(row.WindowDays), CsvNumber(DecimalRate(row.DailyRate)),
                        CsvNumber(item.Shelf), CsvNumber(item.Warehouse), CsvNumber(item.InTransit)));
                }
            }
            using (var writer = new StreamWriter(Path.Combine(destination, "restock-plan.csv"), false, new UTF8Encoding(true)))
            {
                writer.WriteLine("priority,productId,productName,soldUnits,daysObserved,daysInWindow,unitsPerDay,targetStock,unitsOnShelf,shelfCapacity,unitsInReserve,unitsCarried,unitsToShelve,unitsPerBox,boxesNeeded,boxesBudgeted,estimatedCost,basis,action");
                int priority = 0;
                foreach (var row in restock)
                {
                    var item = row.Item;
                    var sample = row.Sales;
                    writer.WriteLine(string.Join(",", CsvNumber(++priority), CsvNumber(item.Id), CsvText(item.Name),
                        sample.ObservedDays > 0 ? CsvNumber(sample.Units) : "", CsvNumber(sample.ObservedDays), CsvNumber(sample.WindowDays),
                        CsvNumber(DecimalRate(sample.DailyRate)), CsvNumber(row.TargetStock), CsvNumber(item.Shelf), CsvNumber(item.Capacity),
                        CsvNumber(item.Warehouse), CsvNumber(item.InTransit), CsvNumber(row.Move), CsvNumber(item.BoxSize), CsvNumber(row.RequiredBoxes),
                        CsvNumber(row.Boxes), CsvNumber(row.CostCents / 100m), CsvText(row.Basis), CsvText(RestockAction(row))));
                }
            }
        }

        private static decimal? DecimalRate(decimal? rate) => rate.HasValue ? Math.Round(rate.Value, 2) : (decimal?)null;

        private static JToken RecommendationsJson(StoreAnalyzerData analysis, int period, long reserve, SalesRow[] sales, RestockRow[] restock) =>
            JObject.FromObject(new
            {
                WindowDays = Math.Max(0, Math.Min(period, analysis.Day - 1)),
                ProductsWithSalesRecords = sales.Count(row => row.ObservedDays > 0),
                ProductsConsidered = sales.Length,
                StockMultiplier,
                CashReserve = reserve / 100m,
                PurchaseBudget = analysis.PurchaseBudget(reserve) / 100m,
                EstimatedPurchaseCost = restock.Sum(row => row.CostCents) / 100m,
                BestSellers = sales.Where(row => row.Units > 0).Take(10).Select(row => new
                {
                    ProductId = row.Item.Id, row.Item.Name, SoldUnits = row.Units, DaysObserved = row.ObservedDays,
                    UnitsPerDay = DecimalRate(row.DailyRate)
                }).ToArray(),
                Actions = restock.Select(row => new
                {
                    ProductId = row.Item.Id, row.Item.Name, row.TargetStock, UnitsToShelve = row.Move,
                    BoxesNeeded = row.RequiredBoxes, BoxesBudgeted = row.Boxes, EstimatedCost = row.CostCents / 100m, row.Basis,
                    Action = RestockAction(row)
                }).ToArray()
            }, JsonSerializer.Create(Settings));

        private static string BuildGuide(JObject report, StoreSnapshot snapshot, StoreAnalyzerData analysis, int period, long reserve,
            SalesRow[] ranked, RestockRow[] restock)
        {
            var store = report["store"];
            var staff = report["staff"];
            var objects = snapshot.Layout.Objects;
            var text = new StringBuilder();
            text.AppendLine("# Supermarket Together · 店铺快照").AppendLine();
            text.AppendLine($"第 {store["day"]} 天，游戏时间 {Clock(store["gameHour"])}，{(store["open"]?.Value<bool>() == true ? "营业中" : "未营业")}。")
                .AppendLine($"可用资金 **${store["funds"]}**，加盟等级 **{store["franchiseLevel"]}**，未花加盟点 **{store["franchisePoints"]}**。")
                .AppendLine($"员工 **{staff["hired"]}** 人。货架 **{objects.Count(x => x.Kind == "shelf")}** 个，仓储货架 **{objects.Count(x => x.Kind == "storage")}** 个，" +
                    $"普通收银台 **{objects.Count(x => x.Kind == "checkout")}** 个，自助收银台 **{objects.Count(x => x.Kind == "selfCheckout")}** 个。")
                .AppendLine($"来源 **{snapshot.Source}**，采集时间 {snapshot.CapturedAt}。").AppendLine();

            var products = report["products"]?.OfType<JObject>() ?? Enumerable.Empty<JObject>();
            var soldOut = products.Where(p => (int?)p["stock"]?["shelfRows"] > 0 && (int?)p["stock"]?["shelf"] == 0)
                .OrderByDescending(p => (int?)p["soldToday"] ?? 0).ToArray();
            if (soldOut.Length > 0)
            {
                text.AppendLine($"已摆上货架但售卖区库存为零的商品有 **{soldOut.Length}** 种。");
                foreach (var product in soldOut.Take(10))
                {
                    var stock = product["stock"];
                    text.AppendLine($"- {OneLine(product["name"]?.ToString())}（#{product["id"]}），仓储货架 {stock["storageRack"]} 件，地面箱 {stock["looseBoxes"]} 件");
                }
                text.AppendLine();
            }

            var sales = snapshot.GuestSalesHistory;
            if (sales != null)
            {
                text.AppendLine("## 逐商品销售数据").AppendLine();
                if (sales.ProductDays.Length > 0)
                    text.AppendLine($"{(sales.FromHostSave ? "本机结算记录" : "原版统计桌")}提供 **{sales.ProductDays.Length}** 条「商品 × 营业日」记录。缺失指标留空。详见 `product-sales-history.csv`。");
                else if (sales.FromHostSave)
                    text.AppendLine(sales.HostReadFailed ? "本机结算记录暂时无法读取。" : "本机尚无可用的近期结算记录。");
                else
                    text.AppendLine("当前没有逐商品历史。访客在原生统计桌按 F10 可快读销量，按 Shift + F10 可读取完整指标。");
                if (sales.CheckoutObservations.Length > 0)
                    text.AppendLine($"本次联机收到 **{sales.CheckoutObservations.Length}** 条装袋事件。详见 `checkout-observations.csv`，单个事件未确认实际付款。");
                if (sales.OmittedOlderObservations > 0)
                    text.AppendLine($"逐条事件保留最近 50,000 条，较早的 {sales.OmittedOlderObservations} 条已从列表滚出。");
                if (sales.ReadingInProgress)
                    text.AppendLine("按 F9 时读取还在进行，当前文件只含已收到的记录。");
                if (sales.HistoryRequestsTimedOut > 0)
                    text.AppendLine($"统计桌有 {sales.HistoryRequestsTimedOut} 次请求未在等待时间内返回，历史覆盖可能不完整。");
                text.AppendLine();
            }

            AppendRestockGuide(text, analysis, period, reserve, ranked, restock);

            text.AppendLine("## 交给 AI").AppendLine()
                .AppendLine("上传 `store-snapshot.json`，并复制下面这段话。如果要讨论动线，可以把 `店铺布局.html` 在浏览器里打开并截图。")
                .AppendLine()
                .AppendLine("> 请根据这份《Supermarket Together》快照，按优先级告诉我接下来一个游戏日最值得做的三件事。结合资金、到期账单、缺货与价格、历史销量、员工分工、技能前置条件和布局，给出具体操作和费用。引用商品 ID、员工槽位或设备编号。装袋事件只作参考，数据缺失时请说明。")
                .AppendLine()
                .AppendLine("## 数据范围").AppendLine();
            foreach (string note in snapshot.Limits)
                text.AppendLine("- " + note);
            return text.ToString();
        }

        private static void AppendRestockGuide(StringBuilder text, StoreAnalyzerData analysis, int period, long reserve,
            SalesRow[] ranked, RestockRow[] restock)
        {
            int known = ranked.Count(row => row.ObservedDays > 0);
            int days = Math.Max(0, Math.Min(period, analysis.Day - 1));
            var top = ranked.Where(row => row.Units > 0).Take(8).ToArray();
            text.AppendLine("## 畅销与补货").AppendLine();
            text.AppendLine($"近 {days} 个营业日的结算销量覆盖 **{known}/{ranked.Length}** 种商品。排名按已记录的成交件数，同一商品缺少的天数保留为空。完整排序见 `best-sellers.csv`。");
            foreach (var row in top)
                text.AppendLine($"- {OneLine(row.Item.Name)}（#{row.Item.Id}）已售 {row.Units:0} 件 · 覆盖 {row.ObservedDays}/{row.WindowDays} 日 · 日均 {row.DailyRate:0.0} 件");
            if (top.Length == 0)
            {
                bool host = analysis.Snapshot.GuestSalesHistory?.FromHostSave == true;
                var live = ranked.Select(row => new { row.Item, Units = host ? row.Item.SoldToday.GetValueOrDefault() : row.Item.PackedToday })
                    .Where(row => row.Units > 0).OrderByDescending(row => row.Units).Take(5).ToArray();
                if (live.Length > 0)
                {
                    text.AppendLine(host ? "今日成交参考" : "当前会话的装袋参考，付款状态未知");
                    foreach (var row in live)
                        text.AppendLine($"- {OneLine(row.Item.Name)}（#{row.Item.Id}）{row.Units} 件");
                }
            }
            text.AppendLine();
            text.AppendLine($"采购预算 **{Money(analysis.PurchaseBudget(reserve))}**，草稿 **{restock.Sum(row => row.Boxes)} 箱**、估计 **{Money(restock.Sum(row => row.CostCents))}**。有足够销量样本时按近期日均销量加 25% 备货，扣除架上、后备和手持库存。详见 `restock-plan.csv`。");
            foreach (var row in restock.Where(row => row.Move > 0 || row.Boxes > 0 || row.NeedsShelf).Take(8))
                text.AppendLine($"- {OneLine(row.Item.Name)}（#{row.Item.Id}）{RestockAction(row)} · {row.Basis}");
            text.AppendLine();
        }

        private static string Clock(JToken token)
        {
            var hour = (double?)token;
            if (!hour.HasValue || hour.Value < 0 || hour.Value >= 48)
                return "未知";
            var time = TimeSpan.FromHours(hour.Value);
            return time.Hours.ToString("00") + "时" + time.Minutes.ToString("00") + "分";
        }

        private static string OneLine(string value) => (value ?? "").Replace('\r', ' ').Replace('\n', ' ');
    }
}
