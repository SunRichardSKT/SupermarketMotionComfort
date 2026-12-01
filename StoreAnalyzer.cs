using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Logging;
using HutongGames.PlayMaker;
using Mirror;
using StarterAssets;
using UnityEngine;
using UnityEngine.EventSystems;
using static SupermarketMotionComfort.StoreAnalyzerData;

namespace SupermarketMotionComfort
{
    internal sealed partial class StoreAnalyzer
    {
        private const int PageSize = 20;
        private static readonly string[] Tabs = { "经营总览", "定价", "补货采购", "销售趋势", "员工动线", "扩张技能", "货架整理" };
        private static readonly string[] Modes = { "调价枪同价", "稳健 199%", "贴线" };
        private static readonly string[] Rounding = { "按分", "向下取一角", "向下取五角" };
        private static readonly int[] Steps = { 1, 10, 50 };
        private static StoreAnalyzer visible;
        private readonly AnalyzerPricing prices = new AnalyzerPricing();
        private readonly HashSet<int> selection = new HashSet<int>();
        private readonly ManualLogSource log;
        private StoreAnalyzerData data;
        private RestockRow[] restock;
        private PricingMachine sourceMachine;
        private GameData room;
        private FsmBool inOptions;
        private EventSystem underlayEvents;
        private bool previousEventState;
        private bool previousOptions, previousCursor, undoPrompt;
        private CursorLockMode previousLock;
        private Font font;
        private GUISkin skin;
        private GUIStyle heading, note;
        private Vector2 scroll;
        private int tab, page, mode, rounding, priceFilter, period = DefaultSalesWindow, aimedId = -1, trendId = -1;
        private string filter = "", reserveText = "", message = "";
        private long reserve;
        private int? group;
        private AnalyzerPricing.Change[] preview;

        public StoreAnalyzer(ManualLogSource log) { this.log = log; }
        public static bool IsOpen => visible != null;
        public int SalesWindow => period;
        public long RestockReserve => reserve;

        public void Tick()
        {
            try { TickShelfGuide(); }
            catch (Exception error)
            {
                shelfTransfer.Pause();
                guidedMove = null;
                message = "快捷搬运已停止，详细信息见 Mod 日志。";
                log.LogWarning(error);
            }
            if (visible != this)
                return;
            if (!NetworkClient.ready || room != GameData.Instance)
            {
                Close();
                return;
            }
            try
            {
                bool wasBusy = prices.Busy;
                prices.Tick();
                if (wasBusy && !prices.Busy)
                    Refresh();
            }
            catch (Exception error)
            {
                prices.Stop();
                log.LogWarning(error);
                message = "该次改价未能完成。";
            }
        }

        public void Toggle(Action<string> notify)
        {
            if (visible == this)
            {
                Close();
                return;
            }
            try
            {
                var machine = AnalyzerPricing.OpenMachine();
                if ((!machine && (Cursor.visible || Cursor.lockState != CursorLockMode.Locked)) || !Refresh())
                {
                    notify("请进店后在普通视角或原生定价机里打开面板。");
                    return;
                }
                inOptions = FsmVariables.GlobalVariables.FindFsmBool("InOptions");
                if (inOptions == null)
                {
                    notify("游戏尚未初始化输入状态。");
                    return;
                }
                previousOptions = inOptions.Value;
                previousLock = Cursor.lockState;
                previousCursor = Cursor.visible;
                var player = FirstPersonController.Instance;
                var equipment = player ? player.GetComponent<PlayerNetwork>() : null;
                aimedId = equipment && equipment.equippedItem == 2 ? equipment.oldProductID : -1;
                sourceMachine = machine;
                if (room != GameData.Instance)
                {
                    Array.Clear(tabScroll, 0, tabScroll.Length);
                    Array.Clear(tabPages, 0, tabPages.Length);
                    Array.Clear(tabFilters, 0, tabFilters.Length);
                    tab = page = 0;
                    filter = "";
                    scroll = Vector2.zero;
                }
                room = GameData.Instance;
                message = "";
                selection.Clear();
                preview = null;
                undoPrompt = false;
                GoTo(guidedMove != null ? 6 : machine || aimedId >= 0 ? 1 : tab);
                visible = this;
                inOptions.Value = true;
                underlayEvents = EventSystem.current;
                if (underlayEvents)
                {
                    previousEventState = underlayEvents.enabled;
                    underlayEvents.enabled = false;
                }
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            catch (Exception error)
            {
                Close();
                log.LogWarning(error);
                notify("经营面板未能读取店铺数据。");
            }
        }

        public void Close()
        {
            if (visible != this)
                return;
            prices.Stop();
            visible = null;
            if (inOptions != null)
                inOptions.Value = previousOptions;
            if (underlayEvents)
                underlayEvents.enabled = previousEventState;
            underlayEvents = null;
            if (room == GameData.Instance)
            {
                Cursor.lockState = previousLock;
                Cursor.visible = previousCursor;
            }
            sourceMachine = null;
        }

        public void Dispose()
        {
            Close();
            ClearShelfPlan();
            if (skin)
                UnityEngine.Object.Destroy(skin);
            if (font)
                UnityEngine.Object.Destroy(font);
            foreach (var texture in themeTextures)
                UnityEngine.Object.Destroy(texture);
        }

        private bool Refresh()
        {
            var snapshot = StoreSnapshot.Capture();
            if (snapshot == null)
                return false;
            data = new StoreAnalyzerData(snapshot);
            restock = data.Restocking(reserve, period);
            return true;
        }

        public void Draw()
        {
            if (visible != this)
                return;
            var previousSkin = GUI.skin;
            var previousMatrix = GUI.matrix;
            var previousColor = GUI.color;
            var previousContent = GUI.contentColor;
            bool previousEnabled = GUI.enabled;
            int previousDepth = GUI.depth;
            try
            {
                if (!skin)
                    BuildTheme(previousSkin);
                GUI.skin = skin;
                GUI.depth = -150;
                float scale = Mathf.Min(1.4f, Mathf.Min(Screen.width / (PanelWidth + 32), Screen.height / (PanelHeight + 32)));
                GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width - PanelWidth * scale) / 2f, (Screen.height - PanelHeight * scale) / 2f),
                    Quaternion.identity, new Vector3(scale, scale, 1));
                Paint(new Rect(-1, -1, PanelWidth + 2, PanelHeight + 2), Border);
                Paint(new Rect(0, 0, PanelWidth, PanelHeight), Background);
                Paint(new Rect(0, 82, 187, PanelHeight - 82), Sidebar);
                Paint(new Rect(187, 82, 1, PanelHeight - 82), Border);
                Paint(new Rect(0, 81, PanelWidth, 1), Border);
                GUI.Label(new Rect(20, 13, 360, 36), "店铺经营", title);
                GUI.Label(new Rect(20, 48, 380, 24), $"第 {data.Day} 天 · {data.Snapshot.Source}", caption);
                bool buttonsEnabled = GUI.enabled;
                GUI.enabled = buttonsEnabled && !prices.Busy;
                if (GUI.Button(new Rect(950, 25, 100, 34), "刷新数据"))
                {
                    preview = null;
                    undoPrompt = false;
                    SafeRefresh();
                }
                GUI.enabled = buttonsEnabled;
                if (GUI.Button(new Rect(1060, 25, 99, 34), "关闭  F7"))
                    Close();
                DrawNavigation();
                GUI.Label(new Rect(209, 96, 860, 34), Tabs[tab], tabTitle);
                GUILayout.BeginArea(new Rect(208, 139, 951, 533));
                scroll = GUILayout.BeginScrollView(scroll, false, false, GUILayout.ExpandHeight(true));
                switch (tab)
                {
                    case 0: Overview(); break;
                    case 1: Pricing(); break;
                    case 2: Stock(); break;
                    case 3: Trends(); break;
                    case 4: Staffing(); break;
                    case 5: Expansion(); break;
                    case 6: Shelves(); break;
                }
                GUILayout.EndScrollView();
                GUILayout.EndArea();
                Paint(new Rect(207, 682, 952, 1), Border);
                string status = !string.IsNullOrEmpty(message) ? message : prices.Status;
                GUI.Label(new Rect(208, 691, 948, 27), string.IsNullOrEmpty(status)
                    ? $"数据更新时间 {data.Snapshot.CapturedAt.Substring(11, 8)}" : status, caption);
            }
            catch (ExitGUIException) { throw; }
            catch (Exception error)
            {
                Close();
                log.LogWarning(error);
                GUIUtility.ExitGUI();
            }
            finally
            {
                GUI.skin = previousSkin;
                GUI.matrix = previousMatrix;
                GUI.color = previousColor;
                GUI.contentColor = previousContent;
                GUI.enabled = previousEnabled;
                GUI.depth = previousDepth;
            }
        }

        private bool SafeRefresh()
        {
            try
            {
                bool refreshed = Refresh();
                message = refreshed ? "已刷新经营数据。" : "店铺数据尚未准备好。";
                return refreshed;
            }
            catch (Exception error)
            {
                log.LogWarning(error);
                message = "刷新失败，已保留上次快照。";
                return false;
            }
        }

        private void Overview()
        {
            int missing = data.Products.Count(x => x.Stocked && x.Shelf == 0);
            GUILayout.BeginHorizontal();
            Metric("店铺资金", Money(data.CashCents));
            Metric("两天内到期及逾期", Money(data.UpcomingBillsCents), data.UpcomingBillsCents > data.CashCents);
            Metric("营业区断货", missing + " 种", missing > 0);
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            GUILayout.Label("今天优先做", heading);
            var items = data.Priorities(restock);
            if (items.Length == 0)
                GUILayout.Label("当前快照没有发现急需处理的事项。", note);
            for (int i = 0; i < items.Length; i++)
                GUILayout.Label($"{i + 1}. {items[i]}", note);
            GUILayout.Space(12);
            GUILayout.Label("账单", heading);
            foreach (var bill in data.Bills)
                GUILayout.Label($"{bill["type"]}  {Money(PriceCents((float?)bill["amount"]))} · 第 {bill["dueDay"]} 天到期", note);
            if (data.Bills.Length == 0)
                GUILayout.Label("本次快照未读取到未结账单。", note);
            GUILayout.Space(12);
            GUILayout.Label($"当日已观察到 · 嫌贵 {data.Products.Sum(x => x.Expensive)} 次 · 找不到 {data.Products.Sum(x => x.Missing)} 次", note);
            var history = data.Snapshot.GuestSalesHistory;
            GUILayout.Label(history == null || history.ProductDays.Length == 0
                ? SalesHelp(history)
                : $"已读取 {history.ProductDays.Select(x => x.Day).Distinct().Count()} 个营业日的逐商品数据，覆盖范围见销售趋势。", note);
        }

        private void Pricing()
        {
            if (preview != null || undoPrompt) { PricePreview(); return; }
            GUILayout.BeginHorizontal();
            mode = GUILayout.Toolbar(mode, Modes, GUILayout.Width(310));
            rounding = GUILayout.Toolbar(rounding, Rounding, GUILayout.Width(250));
            if (GUILayout.Button("勾选准星商品", GUILayout.Width(120)) && aimedId >= 0)
            {
                selection.Add(aimedId);
                filter = "#" + aimedId;
                group = null;
                priceFilter = 0;
                page = 0;
            }
            if (GUILayout.Button("清空勾选", GUILayout.Width(100)))
                selection.Clear();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            Search(175);
            int nextFilter = GUILayout.Toolbar(priceFilter, new[] { "已上架", "已解锁", "价格风险", "促销" }, GUILayout.Width(340));
            if (nextFilter != priceFilter) page = 0;
            priceFilter = nextFilter;
            if (GUILayout.Button(group.HasValue ? $"类别 {group.Value} · 下一个" : "全部类别 · 筛选", GUILayout.Width(137)))
            {
                var groups = data.Products.Where(x => x.Group.HasValue).Select(x => x.Group.Value).Distinct().OrderBy(x => x).ToArray();
                int index = group.HasValue ? Array.IndexOf(groups, group.Value) + 1 : 0;
                group = index >= 0 && index < groups.Length ? (int?)groups[index] : null;
                page = 0;
            }
            if (GUILayout.Button("预览勾选 " + selection.Count, GUILayout.Width(127)) && !prices.Busy)
            {
                preview = data.Products.Where(item => selection.Contains(item.Id)).Select(Plan).Where(item => item != null).ToArray();
                message = "";
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (prices.CanUndo && GUILayout.Button("撤销最近已确认的改价", GUILayout.Width(200)) && !prices.Busy)
                undoPrompt = true;
            if (prices.Busy && GUILayout.Button("停止后续改价", GUILayout.Width(165)))
                prices.Stop();
            GUILayout.EndHorizontal();
            var entries = data.Products.Where(x => Match(x) && (!group.HasValue || x.Group == group)).Where(x =>
                priceFilter == 0 ? x.Stocked : priceFilter == 1 ? x.ForSale : priceFilter == 3 ? x.OnPromotion :
                x.CurrentCents > x.ThresholdCents || x.Expensive > 0 || x.ExpensiveYesterday)
                .OrderByDescending(x => x.Expensive).ThenBy(x => x.Id).ToArray();
            var rows = Page(entries);
            if (GUILayout.Button("勾选本页有差价的非促销商品", GUILayout.Width(240)) && !prices.Busy)
                foreach (var row in rows)
                    if (!row.OnPromotion && Plan(row) != null)
                        selection.Add(row.Id);
            PriceColumns("商品", "市场价", "标价 / 折后", "最低嫌贵线", "建议价", "建议单件毛利");
            foreach (var item in rows)
            {
                long? target = item.Target((PricingMode)mode, Steps[rounding]);
                string label = $"#{item.Id} {item.Name}" + (item.Expensive > 0 ? $"（嫌贵 {item.Expensive}）" : item.PriceRisk);
                GUILayout.BeginHorizontal();
                if (GUILayout.Toggle(selection.Contains(item.Id), label, GUILayout.Width(250))) selection.Add(item.Id);
                else selection.Remove(item.Id);
                PriceValues(Money(PriceCents(item.RawMarket)), Money(item.CurrentCents) + (item.OnPromotion ? " / " + Money(item.DiscountedCents) : ""),
                    Money(item.ThresholdCents), Money(target), Money(item.MarginAt(target)));
                GUILayout.EndHorizontal();
            }
        }

        private static void PriceColumns(string name, string market, string current, string threshold, string proposed, string margin)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(name, GUILayout.Width(250));
            PriceValues(market, current, threshold, proposed, margin);
            GUILayout.EndHorizontal();
        }

        private static void PriceValues(string market, string current, string threshold, string proposed, string margin)
        {
            GUILayout.Label(market, GUILayout.Width(88));
            GUILayout.Label(current, GUILayout.Width(156));
            GUILayout.Label(threshold, GUILayout.Width(108));
            GUILayout.Label(proposed, GUILayout.Width(92));
            GUILayout.Label(margin, GUILayout.Width(150));
        }

        private AnalyzerPricing.Change Plan(ProductRow item)
        {
            var target = item.Target((PricingMode)mode, Steps[rounding]);
            return item.ForSale && item.RawMarket.HasValue && item.CurrentCents.HasValue && target.HasValue && item.CurrentCents != target
                ? new AnalyzerPricing.Change { Id = item.Id, Name = item.Name, Market = item.RawMarket.Value,
                    Old = item.CurrentCents.Value, New = target.Value } : null;
        }

        private void PricePreview()
        {
            bool restoring = undoPrompt;
            var plan = restoring ? prices.UndoPreview : preview;
            GUILayout.Label((restoring ? "撤销预览" : "改价预览") + $" · {plan.Length} 项", heading);
            var products = data.Products.ToDictionary(item => item.Id);
            foreach (var row in plan)
            {
                products.TryGetValue(row.Id, out var item);
                GUILayout.Label($"#{row.Id} {row.Name} · {Money(row.Old)} → {Money(row.New)} · 差额 {Money(row.New - row.Old)}" +
                    (item == null ? "" : (item.OnPromotion ? " · 促销中" : "") + $" · 预计单件毛利 {Money(item.MarginAt(row.New))}"), note);
            }
            string blocker = AnalyzerPricing.BlockReason(sourceMachine, plan.Length > 1);
            if (blocker != null)
                GUILayout.Label(blocker, note);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("返回定价", GUILayout.Width(120)))
            {
                preview = null;
                undoPrompt = false;
            }
            else
            {
                bool previous = GUI.enabled;
                GUI.enabled = previous && blocker == null && !prices.Busy && plan.Length > 0;
                if (GUILayout.Button(restoring ? "确认撤销" : "确认应用", GUILayout.Width(140)))
                {
                    prices.Start(plan, restoring, sourceMachine);
                    message = "";
                    preview = null;
                    undoPrompt = false;
                }
                GUI.enabled = previous;
            }
            GUILayout.EndHorizontal();
        }

        private void Search(float width)
        {
            string control = "StoreAnalyzerSearch" + tab;
            GUI.SetNextControlName(control);
            string searched = GUILayout.TextField(filter, GUILayout.Width(width));
            if (searched != filter) page = 0;
            filter = searched;
            if (Event.current.type == EventType.Repaint && filter.Length == 0 && GUI.GetNameOfFocusedControl() != control)
            {
                Rect rect = GUILayoutUtility.GetLastRect();
                GUI.Label(new Rect(rect.x + 8, rect.y + 4, rect.width - 16, rect.height - 4),
                    tab == 6 ? (shelfTab == 1 ? "名称、商品 ID 或分区" : "名称、分区或货架号") : "搜索商品", caption);
            }
        }

        private bool Match(ProductRow row) => string.IsNullOrWhiteSpace(filter) ||
            row.Name.IndexOf(filter.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0 || row.Id.ToString() == filter.Trim().TrimStart('#');

        private T[] Page<T>(T[] entries)
        {
            int last = Math.Max(0, (entries.Length - 1) / PageSize);
            page = Mathf.Clamp(page, 0, last);
            if (last == 0)
            {
                GUILayout.Label($"{entries.Length} 项", caption);
                return entries;
            }
            GUILayout.BeginHorizontal();
            bool before = GUI.enabled;
            GUI.enabled = before && page > 0;
            if (GUILayout.Button("上一页", GUILayout.Width(75))) page--;
            GUI.enabled = before;
            GUILayout.Label($"{page + 1}/{last + 1} · {entries.Length} 项", caption, GUILayout.Width(126));
            GUI.enabled = before && page < last;
            if (GUILayout.Button("下一页", GUILayout.Width(75))) page++;
            GUI.enabled = before;
            GUILayout.EndHorizontal();
            return entries.Skip(page * PageSize).Take(PageSize).ToArray();
        }

        private static void Paint(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
