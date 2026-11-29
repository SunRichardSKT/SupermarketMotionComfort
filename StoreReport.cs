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

        public static string Write(StoreSnapshot snapshot)
        {
            string slug = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture) +
                "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string destination = Path.Combine(Root, slug);
            Directory.CreateDirectory(destination);
            var json = ToJson(snapshot);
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

            string text = BuildGuide(json, snapshot);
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

        private static string BuildGuide(JObject report, StoreSnapshot snapshot)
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
                text.AppendLine("## 访客销售数据").AppendLine();
                if (sales.ProductDays.Length > 0)
                    text.AppendLine($"统计桌已返回 **{sales.ProductDays.Length}** 条「商品 × 营业日」记录。缺失指标留空。详见 `product-sales-history.csv`。");
                else
                    text.AppendLine("当前没有逐商品历史。打开店内原生统计桌，选择已结束的营业日和范围，按 F10 读取，再按 F9 导出。");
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
