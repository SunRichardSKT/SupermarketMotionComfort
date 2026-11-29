using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static SupermarketMotionComfort.StoreAnalyzerData;

namespace SupermarketMotionComfort
{
    internal sealed partial class StoreAnalyzer
    {
        private void Stock()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("手动预留资金 $", GUILayout.Width(114));
            reserveText = GUILayout.TextField(reserveText, GUILayout.Width(110));
            if (GUILayout.Button("计算采购草稿", GUILayout.Width(135)))
            {
                if (string.IsNullOrWhiteSpace(reserveText))
                    reserve = 0;
                else if (decimal.TryParse(reserveText, NumberStyles.Number, CultureInfo.InvariantCulture, out var dollars) &&
                    dollars >= 0 && dollars < 1e10m)
                    reserve = (long)Math.Round(dollars * 100m);
                else
                    message = "请输入有效的预留金额。";
                restock = data.Restocking(reserve, period);
            }
            if (GUILayout.Button("复制采购草稿", GUILayout.Width(139)))
            {
                GUIUtility.systemCopyBuffer = string.Join(Environment.NewLine, restock.Where(x => x.Boxes > 0)
                    .Select(x => $"#{x.Item.Id} {x.Item.Name} · {x.Boxes} 箱 · {Money(x.CostCents)}"));
                message = restock.Any(x => x.Boxes > 0) ? "采购草稿已复制。" : "草稿暂无需要采购的商品。";
            }
            GUILayout.EndHorizontal();
            GUILayout.Label($"采购预算 {Money(Math.Max(0, data.CashCents - data.UpcomingBillsCents - reserve))}　草稿总额 {Money(restock.Sum(x => x.CostCents))}", heading);
            GUILayout.Label("优先用现有库存补架，预计缺货时再把整箱采购加入草稿。", note);
            foreach (var row in Page(restock))
            {
                var item = row.Item;
                string action = row.NeedsShelf ? $"分配货位 · 货架类别 {item.Container?.ToString() ?? "未知"}"
                    : ((row.Move > 0 ? $"从现有库存搬 {row.Move} 件　" : "") +
                      (row.Boxes > 0 ? $"采购 {row.Boxes} 箱 {Money(row.CostCents)}" :
                      row.NeedsPurchase ? "预算不足" : item.InTransit > 0 ? $"手持 {item.InTransit} 件" : "等待补货"));
                GUILayout.Label($"#{item.Id} {item.Name} · 架上 {item.Shelf}/{(item.Capacity > 0 ? item.Capacity.ToString() : "—")} · 后备 {item.Warehouse}" +
                    (row.DaysLeft.HasValue ? $" · 架上约可卖 {row.DaysLeft.Value:0.0} 天" : "") + "    " + action, note);
            }
        }

        private void Trends()
        {
            GUILayout.BeginHorizontal();
            int nextWindow = GUILayout.Toolbar(period == 3 ? 0 : 1, new[] { "近 3 个游戏日", "近 7 个游戏日" }, GUILayout.Width(300));
            int days = nextWindow == 0 ? 3 : 7;
            if (days != period)
            {
                period = days;
                restock = data.Restocking(reserve, period);
                page = 0;
            }
            Search(240);
            GUILayout.EndHorizontal();
            var selected = data.Products.FirstOrDefault(x => x.Id == trendId);
            if (selected != null)
                DrawSeries(selected);
            var history = data.Snapshot.GuestSalesHistory;
            if (history == null || history.ProductDays.Length == 0)
                GUILayout.Label("近几天的逐商品历史尚未采到。访客可在统计桌按 F10 读取。", note);
            GUILayout.Label("只汇总已返回的营业日。装袋和顾客反馈是当前会话观察值。", note);
            var entries = data.Products.Where(Match).OrderByDescending(p => p.Recent(data.Day, period).Sum(day => day.SoldUnits ?? 0))
                .ThenByDescending(p => p.Expensive + p.Missing).ToArray();
            var observations = Rows(data.Report["guestSalesHistory"], "checkoutPackingCounts")
                .Where(x => (int?)x["day"] == data.Day).ToLookup(x => (int?)x["productId"]);
            foreach (var item in Page(entries))
            {
                var recent = item.Recent(data.Day, period);
                int known = recent.Count(x => x.SoldUnits.HasValue);
                var shopScans = observations[item.Id].Sum(x => (int?)x["observed"] ?? 0);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button($"#{item.Id} {item.Name}", GUILayout.Width(224)))
                    trendId = item.Id;
                GUILayout.Label($"销量 {Sum(recent.Select(x => x.SoldUnits))} / {known} 天", GUILayout.Width(120));
                GUILayout.Label("销售额 " + Sum(recent.Select(x => x.SalesRevenue)), GUILayout.Width(100));
                GUILayout.Label("进货 " + Sum(recent.Select(x => x.PurchasedUnits)) + " 件", GUILayout.Width(94));
                GUILayout.Label("成本 " + Sum(recent.Select(x => x.PurchaseCost)), GUILayout.Width(92));
                string flag = known == period && item.Shelf > 0 && item.Warehouse > 0 &&
                    item.Expensive == 0 && item.Missing == 0 && recent.Sum(x => x.SoldUnits ?? 0) == 0 ? " · 低动销候选" : "";
                GUILayout.Label($"装袋 {shopScans} · 嫌贵 {item.Expensive} · 找不到 {item.Missing}" + flag, note);
                GUILayout.EndHorizontal();
            }
        }

        private void DrawSeries(ProductRow product)
        {
            GUILayout.Label(product.Name + " · 日销量", heading);
            var series = product.Recent(data.Day, period);
            decimal max = Math.Max(1m, series.Select(x => x.SoldUnits ?? 0m).DefaultIfEmpty().Max());
            for (int day = data.Day - period; day < data.Day; day++)
            {
                if (day < 1)
                    continue;
                var row = series.FirstOrDefault(x => x.Day == day);
                GUILayout.BeginHorizontal();
                GUILayout.Label($"第 {day} 天    {row?.SoldUnits?.ToString() ?? "—"} 件", GUILayout.Width(138));
                Rect bar = GUILayoutUtility.GetRect(310f, 17f, GUILayout.Width(310));
                if (row?.SoldUnits > 0)
                    Paint(new Rect(bar.x, bar.y + 2, (float)(row.SoldUnits.Value / max) * bar.width, bar.height - 4),
                        new Color(0.34f, 0.73f, 0.93f));
                GUILayout.EndHorizontal();
            }
        }

        private void Staffing()
        {
            var staff = data.Report["staff"] as JObject;
            var people = Rows(staff, "roster").ToArray();
            var registers = data.Snapshot.Layout.Objects.Where(x => x.Kind == "checkout" || x.Kind == "selfCheckout").ToArray();
            int salaries = people.Sum(p => (int?)p["salary"] ?? 0);
            GUILayout.Label($"员工 {staff?["hired"]} 人 · 工资合计 {Money(salaries * 100L)} · 可见收银设备 {registers.Length} 台", heading);
            foreach (var person in people)
            {
                var roles = Rows(person, "roleSkills").Where(skill => (int?)skill["level"] > 0)
                    .OrderByDescending(skill => (int?)skill["level"]).Take(2).Select(skill => $"{skill["role"]} Lv.{skill["level"]}");
                string salary = Money(PriceCents((float?)person["salary"]));
                string status = (string)person["status"] ?? ((bool?)person["onSite"] == true ? "现场可见" : "");
                int carried = (int?)person["carryingUnits"] ?? 0;
                GUILayout.Label($"#{person["slot"]} · {person["assignedRole"]} · 工资 {salary} · {string.Join("、", roles)}" +
                    (status.Length > 0 ? " · " + status : "") + (carried > 0 ? $" · 正搬运 {carried} 件" : ""), note);
            }
            var pending = registers.Where(x => x.ItemsRemainingToScan > 0).ToArray();
            if (pending.Length > 0 && !people.Any(p => (string)p["assignedRole"] == "收银"))
                GUILayout.Label("有收银台等待扫货，当前排班里无收银员工。", note);
            if (restock.Any(row => row.Move > 0 && row.Item.Shelf == 0) && !people.Any(p => (string)p["assignedRole"] == "补货"))
                GUILayout.Label("有空货架可从仓库补货，当前排班里无补货员工。", note);
            GUILayout.Label($"待扫码的普通收银台 {pending.Length} 台 · 已知排队合计 " +
                (registers.Any(x => x.Queue.HasValue) ? registers.Sum(x => x.Queue ?? 0).ToString() : "—"), note);
            if (registers.Any(x => x.Queue > 1) && registers.Any(x => x.Open == false))
                GUILayout.Label("有收银台在排队且另有设备关闭，可先试着开台分流。", note);
            Map();
        }

        private void Map()
        {
            var signals = new HashSet<int>(restock.Where(row => row.Item.Shelf == 0).Select(row => row.Item.Id));
            var mapped = data.Snapshot.Layout.Objects.Where(p => p.Position?.X != null && p.Position.Z != null).ToArray();
            if (mapped.Length == 0)
                return;
            var delivery = mapped.FirstOrDefault(point => point.Kind == "delivery");
            var storage = mapped.Where(point => point.Kind == "storage").ToArray();
            if (delivery != null && storage.Length > 0)
            {
                float distance = storage.Min(point => Vector2.Distance(new Vector2(point.Position.X.Value, point.Position.Z.Value),
                    new Vector2(delivery.Position.X.Value, delivery.Position.Z.Value)));
                GUILayout.Label($"送货点距最近仓储架的平面直线距离 {distance:0.0} 米", note);
            }
            GUILayout.Label("位置示意 · 红色缺货位 · 蓝色货架 · 紫色仓库 · 黄色收银台 · 绿色入口和送货点", note);
            Rect rect = GUILayoutUtility.GetRect(740f, 224f, GUILayout.Width(740));
            Paint(rect, new Color(0.09f, 0.14f, 0.21f));
            var minX = mapped.Min(p => p.Position.X.Value);
            var minZ = mapped.Min(p => p.Position.Z.Value);
            float scale = Mathf.Min((rect.width - 32) / Mathf.Max(1, mapped.Max(p => p.Position.X.Value) - minX),
                (rect.height - 32) / Mathf.Max(1, mapped.Max(p => p.Position.Z.Value) - minZ));
            string hovered = null;
            foreach (var point in mapped)
            {
                bool risk = point.Kind == "shelf" && point.Stock != null && point.Stock.Any(slot => signals.Contains(slot.ProductId));
                Color color = risk ? new Color(0.98f, 0.36f, 0.34f) : point.Kind == "shelf" ? new Color(0.34f, 0.73f, 0.93f)
                    : point.Kind == "storage" ? new Color(0.7f, 0.55f, 0.93f)
                    : point.Kind == "checkout" || point.Kind == "selfCheckout" ? new Color(0.92f, 0.71f, 0.37f)
                    : point.Kind == "entrance" || point.Kind == "delivery" ? new Color(0.42f, 0.85f, 0.59f) : Color.gray;
                float x = rect.x + 16 + (point.Position.X.Value - minX) * scale;
                float y = rect.yMax - 16 - (point.Position.Z.Value - minZ) * scale;
                Rect marker = new Rect(x - 5, y - 5, 10, 10);
                Paint(marker, color);
                if (marker.Contains(Event.current.mousePosition))
                    hovered = $"#{point.Id} {point.Name} · X {point.Position.X:0.0} / Z {point.Position.Z:0.0}";
            }
            GUILayout.Label(hovered ?? "鼠标移到设备标记上可查看编号和坐标。", note);
        }

        private void Expansion()
        {
            var store = data.Report["store"] as JObject;
            var expansions = store?["expansions"] as JObject;
            GUILayout.Label($"加盟等级 {store?["franchiseLevel"]}　未用加盟点 {store?["franchisePoints"]}　距升级经验 {store?["xpToNextLevel"]}", heading);
            Amount("营业区扩张", expansions?["salesFloor"]);
            Amount("仓储扩张", expansions?["storage"]);
            foreach (var department in Rows(expansions, "departments"))
                GUILayout.Label($"{department["name"]} · {((bool?)department["unlocked"] == true ? "已开放" : "价格 " + Money(PriceCents((float?)department["price"])))}", note);
            if (restock.Any(x => x.NeedsShelf && x.Item.Missing > 0))
                GUILayout.Label("有顾客找不到尚未分配货位的商品。先核对空货位，再决定是否扩营业区。", note);
            else if (restock.Any(x => x.Item.Shelf == 0 && x.Move > 0))
                GUILayout.Label("已有后备库存能补空架，可以先补货再评估扩张。", note);
            if (data.Snapshot.Layout.Objects.Any(x => x.Queue > 1))
                GUILayout.Label("有收银台出现排队，可优先核对收银排班与设备容量。", note);
            GUILayout.Label($"扣除两天内账单及自设预留后可用 {Money(Math.Max(0, data.CashCents - data.UpcomingBillsCents - reserve))}", note);
            var manufacturing = data.Report["manufacturing"] as JObject;
            var orders = data.Report["onlineOrders"] as JObject;
            var today = data.Report["today"] as JObject;
            if (manufacturing != null || orders != null)
            {
                var boxes = Rows(data.Report["guestVisibleDetails"], "manufacturedBoxes").ToArray();
                string orderMoney = Money(PriceCents((float?)orders?["revenueToday"]));
                GUILayout.Label($"生产 · 解锁配方 {manufacturing?["unlockedRecipes"]?.Count() ?? 0} 项 · 可见产品箱 {boxes.Length} 个 · " +
                    $"线上订单等待 {orders?["waiting"]} / 打包中 {orders?["inProgress"]} · 今日订单收入 {orderMoney}", note);
                foreach (var group in boxes.GroupBy(x => (int?)x["recipeId"]).Take(8))
                    GUILayout.Label($"配方 #{group.Key} · 已装箱 {group.Sum(x => (int?)x["units"] ?? 0)} 件", note);
                foreach (var recipe in Rows(manufacturing, "recipes"))
                    GUILayout.Label($"{recipe["name"]} · 每批出品 {recipe["unitsPerBatch"]} 件 · 基础原料 " +
                        Money(PriceCents((float?)recipe["minimumIngredientCost"])) + "～" +
                        Money(PriceCents((float?)recipe["maximumIngredientCost"])), note);
                if (Rows(manufacturing, "recipes").Any())
                    GUILayout.Label("基础原料估算按游戏配方中的替代品计算，容器和可选配料单独计费。", note);
            }
            if (today != null)
                GUILayout.Label($"本日营业收入 {Money(PriceCents((float?)today["salesRevenue"]))} · 采购支出 {Money(PriceCents((float?)today["purchaseSpend"]))}", note);
            GUILayout.Space(8);
            GUILayout.Label("技能与商品解锁", heading);
            var skills = data.Report["skills"];
            var nodes = Rows(skills, "productTiers").Concat(Rows(skills, "perks")).Where(x => (bool?)x["unlocked"] != true)
                .OrderByDescending(x => (bool?)x["canUnlockByPointsAndPrerequisites"] == true)
                .ThenBy(x => (int?)x["pointCost"] ?? int.MaxValue).ToArray();
            foreach (var node in Page(nodes))
            {
                string needs = string.Join("、", (node["requirements"] as JArray)?.Values<string>() ?? Enumerable.Empty<string>());
                string effects = string.Join("、", (node["effects"] as JArray)?.Values<string>() ?? Enumerable.Empty<string>());
                GUILayout.Label($"{node["name"]} · {node["pointCost"]} 点" +
                    ((bool?)node["canUnlockByPointsAndPrerequisites"] == true ? " · 点数和前置已满足" : "") +
                    (needs.Length > 0 ? " · 需 " + needs : "") + (effects.Length > 0 ? " · 解锁 " + effects : ""), note);
            }
        }

        private void Amount(string label, JToken value)
        {
            if (value is JObject)
                GUILayout.Label($"{label} {value["unlockedCount"]}/{value["total"]} · 下一格 {Money(PriceCents((float?)value["nextPrice"]))}", note);
        }

        private static string Sum(IEnumerable<decimal?> values)
        {
            var known = values.Where(x => x.HasValue).ToArray();
            return known.Length == 0 ? "—" : known.Sum(x => x.Value).ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
