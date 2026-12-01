using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Mirror;
using StarterAssets;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed class GuestSales
    {
        internal const string UnitsSoldKey = "statproductsSoldList";
        private static readonly string[] ProductMetrics =
        {
            UnitsSoldKey, "statrevenuePerProductSoldList",
            "statproductsAcquiredList", "statcostPerProductAcquiredList"
        };
        private const int EventLimit = 50000;
        private static GuestSales current;
        private readonly ManualLogSource log;
        private readonly Dictionary<(int Day, int Product), ProductDay> history = new Dictionary<(int, int), ProductDay>();
        private readonly Dictionary<(int Day, string Key), decimal> storeHistory = new Dictionary<(int, string), decimal>();
        private readonly Dictionary<int, object> endDays = new Dictionary<int, object>();
        private readonly Dictionary<(int Day, int Product, string Kind), ProductFeedback> feedback =
            new Dictionary<(int, int, string), ProductFeedback>();
        private readonly Queue<Scan> scans = new Queue<Scan>();
        private readonly Dictionary<int, List<ProductCheckoutSpawn>> registerItems = new Dictionary<int, List<ProductCheckoutSpawn>>();
        private readonly HashSet<(Query, int, int)> gathered = new HashSet<(Query, int, int)>();
        private readonly Dictionary<(int, string), Pending> requests = new Dictionary<(int, string), Pending>();
        private GameData store;
        private NetworkConnection connection;
        private string from;
        private int omittedScans;
        private bool demandKnown;
        private bool deskHooksReady;
        private bool scanHookReady;
        private static readonly FieldInfo PanelEnabled = AccessTools.Field(typeof(StatisticsDesk), "statisticsPanelEnabled");
        private StatisticsDesk batchDesk;
        private Queue<Query> batch;
        private Pending awaiting;
        private int batchDay, batchRange, batchTotal, batchReceived, consecutiveTimeouts;
        private int noReplyCount;
        private float nextRequestTime;
        private bool batchSalesOnly;
        private bool issuing;
        private Action<string> notify;

        public GuestSales(Harmony harmony, ManualLogSource log)
        {
            this.log = log;
            current = this;
            bool request = Hook(harmony, typeof(StatisticsDesk), nameof(StatisticsDesk.RequestStatisticsData), nameof(ObserveRequest));
            bool response = Hook(harmony, typeof(StatisticsDesk), "UserCode_TargetClientReceiveStatisticsData__NetworkConnectionToClient__String__Boolean__String",
                nameof(ObserveReply));
            deskHooksReady = request && response;
            scanHookReady = Hook(harmony, typeof(NetworkSpawner), "UserCode_RpcProductAnimation__Int32__Vector3__Vector3", nameof(ObserveScan));
            Hook(harmony, typeof(ProductCheckoutSpawn), nameof(ProductCheckoutSpawn.OnStartClient), nameof(ObserveRegisterItem));
            Hook(harmony, typeof(GameData), "UserCode_RpcEndDay__Int32__Single__Int32__Single__Int32__Int32__Single__Single__Single__Single__Single__Int32__Int32",
                nameof(ObserveEndDay));
            Hook(harmony, typeof(GameData), "UserCode_RpcUpdateListsOnClients__String", nameof(ObserveDemand), postfix: true);
            Hook(harmony, typeof(NPC_Info), "UserCode_RPCNotificationAboveHead__String__String", nameof(ObserveFeedback));
        }

        private bool Hook(Harmony harmony, Type type, string method, string callback, bool postfix = false)
        {
            try
            {
                MethodInfo target = AccessTools.DeclaredMethod(type, method);
                if (target == null)
                    throw new MissingMethodException(type.Name, method);
                var observer = new HarmonyMethod(typeof(GuestSales), callback);
                harmony.Patch(target, prefix: postfix ? null : observer, postfix: postfix ? observer : null);
                return true;
            }
            catch (Exception error)
            {
                log.LogWarning($"Guest export could not observe {type.Name}.{method}: {error.Message}");
                return false;
            }
        }

        public void Tick(Action<string> onStatus)
        {
            notify = onStatus;
            if (!EnsureSession() || batch == null)
                return;
            if (!DeskIsOpen(batchDesk) || batchDesk.whichInitialDayRequested != batchDay ||
                batchDesk.amountOfDaysRequested != batchRange)
            {
                Stop("统计桌已关闭或日期已变更，已保留导出进度");
                return;
            }
            if (awaiting != null)
            {
                if (Time.unscaledTime - awaiting.SentAt > 8f)
                {
                    awaiting = null;
                    noReplyCount++;
                    if (++consecutiveTimeouts >= 3)
                        Stop("统计桌连续未返回数据，已保留收到的记录");
                }
                return;
            }
            if (Time.unscaledTime < nextRequestTime)
                return;
            while (batch.Count > 0 && (HasRange(batch.Peek(), batchDay, batchRange) ||
                requests.ContainsKey((batchDesk.GetInstanceID(), batch.Peek().ResponseKey))))
                batch.Dequeue();
            if (batch.Count == 0)
            {
                Stop($"统计桌已返回 {batchReceived}/{batchTotal} 项，按 F9 导出");
                return;
            }
            var player = FirstPersonController.Instance;
            var identity = player ? player.GetComponent<NetworkIdentity>() : null;
            if (!identity || (!identity.isOwned && !identity.isLocalPlayer))
            {
                Stop("等待访客角色加载完成后再读取");
                return;
            }
            var query = batch.Dequeue();
            // Use the open statistics desk, the local player and its existing date controls.
            issuing = true;
            try
            {
                batchDesk.RequestStatisticsData(player.gameObject, query.Key, Math.Max(0, query.Product));
                // Keep a single request in flight. The unmodded host reads its save for each query.
                nextRequestTime = Time.unscaledTime + (batchSalesOnly ? 0.35f : 0.85f);
                if (awaiting == null)
                    Stop("统计桌无法发起读取");
            }
            catch (Exception error)
            {
                log.LogWarning(error);
                Stop("读取中断，已保留收到的记录");
            }
            finally { issuing = false; }
        }

        public void ToggleRead(bool full, Action<string> onStatus)
        {
            notify = onStatus;
            if (batch != null)
            {
                Stop("已暂停统计桌读取，按 F9 导出目前的数据");
                return;
            }
            if (!EnsureSession(false))
            {
                notify("请进入店铺并等待加载完成");
                return;
            }
            if (store.isServer)
            {
                notify("房主可直接按 F7 看销量，按 F9 导出");
                return;
            }
            if (!deskHooksReady)
            {
                notify("此版本无法读取原生统计桌");
                return;
            }
            var desk = NetworkClient.spawned.Values.Where(identity => identity)
                .Select(identity => identity.GetComponent<StatisticsDesk>()).FirstOrDefault(DeskIsOpen);
            if (!desk)
            {
                notify("请先打开店里的原生统计桌");
                return;
            }
            if (desk.whichInitialDayRequested < 1 || desk.whichInitialDayRequested >= store.gameDay ||
                desk.amountOfDaysRequested < 10 || desk.amountOfDaysRequested > 50)
            {
                notify("请选择已经结束的营业日");
                return;
            }
            var listing = ProductListing.Instance;
            if (!listing || listing.productsData == null || listing.availableProducts == null)
            {
                notify("商品数据还在加载");
                return;
            }

            batchDay = desk.whichInitialDayRequested;
            batchRange = desk.amountOfDaysRequested;
            batchSalesOnly = !full;
            var observedToday = scans.Where(scan => scan.Day == store.gameDay).GroupBy(scan => scan.ProductId)
                .ToDictionary(group => group.Key, group => group.Count());
            var productIds = listing.availableProducts.Distinct().Where(id => id >= 0 && id < listing.productsData.Length - 6)
                .OrderByDescending(id => observedToday.TryGetValue(id, out int count) ? count : 0)
                .ThenBy(id => id).ToArray();
            int deskId = desk.GetInstanceID();
            var remaining = Queries(productIds, desk.statKeyReferences, full)
                .Where(query => !HasRange(query, batchDay, batchRange)).ToArray();
            batch = new Queue<Query>(remaining.Where(query => !requests.ContainsKey((deskId, query.ResponseKey))));
            batchTotal = batch.Count;
            batchReceived = consecutiveTimeouts = 0;
            if (batchTotal == 0)
            {
                Stop(remaining.Length == 0 ? "当前统计范围已读取，按 F9 导出" : "剩余记录仍在等待游戏返回");
                return;
            }
            batchDesk = desk;
            nextRequestTime = Time.unscaledTime;
            notify($"{(full ? "读取完整统计" : "快速读取销量")} · 共 {batchTotal} 项 · F10 暂停");
        }

        private static IEnumerable<Query> Queries(int[] productIds, string[] storeKeys, bool full)
        {
            if (!full)
                return productIds.Select(id => new Query(UnitsSoldKey, id));
            var productQueries = ProductMetrics.SelectMany(metric => productIds.Select(id => new Query(metric, id)));
            var storeQueries = (storeKeys ?? Array.Empty<string>()).Where(key => !string.IsNullOrEmpty(key) &&
                !key.Contains("List")).Distinct().Select(key => new Query(key, -1));
            return productQueries.Concat(storeQueries);
        }

        private bool HasRange(Query query, int end, int range)
        {
            if (gathered.Contains((query, end, range)))
                return true;
            if (query.Key != UnitsSoldKey)
                return false;
            int start = Math.Min(999, Math.Max(1, end - range));
            for (int day = start; day <= end; day++)
                if (!history.TryGetValue((day, query.Product), out var row) || !row.SoldUnits.HasValue)
                    return false;
            return true;
        }

        private void Stop(string reason)
        {
            batch = null;
            batchDesk = null;
            awaiting = null;
            notify?.Invoke(reason);
        }

        private bool EnsureSession(bool guestOnly = true)
        {
            var game = GameData.Instance;
            var connected = NetworkClient.connection;
            if (!ReferenceEquals(game, store) || !ReferenceEquals(connected, connection))
            {
                store = game;
                connection = connected;
                from = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
                omittedScans = 0;
                noReplyCount = 0;
                demandKnown = false;
                scans.Clear();
                registerItems.Clear();
                history.Clear();
                storeHistory.Clear();
                endDays.Clear();
                feedback.Clear();
                gathered.Clear();
                requests.Clear();
                batch = null;
                batchDesk = null;
                awaiting = null;
            }
            return NetworkClient.ready && connected != null && game && game.netIdentity && game.isClient && (!guestOnly || !game.isServer);
        }

        private static bool DeskIsOpen(StatisticsDesk desk) => desk && desk.canvasOBJ && desk.canvasOBJ.activeInHierarchy &&
            PanelEnabled?.GetValue(desk) is bool enabled && enabled;

        private static void ObserveRequest(StatisticsDesk __instance, GameObject requesterOBJ, string statisticsKey, int auxiliarIndex)
        {
            var tracker = current;
            if (tracker == null || !tracker.deskHooksReady || !tracker.EnsureSession() || !DeskIsOpen(__instance))
                return;
            var player = FirstPersonController.Instance;
            var requester = requesterOBJ ? requesterOBJ.GetComponent<NetworkIdentity>() : null;
            if ((!player || requesterOBJ != player.gameObject) && (!requester || !requester.isLocalPlayer))
                return;
            bool product = Array.IndexOf(ProductMetrics, statisticsKey) >= 0;
            if (!product && (__instance.statKeyReferences == null || string.IsNullOrEmpty(statisticsKey) ||
                statisticsKey.Contains("List") || !__instance.statKeyReferences.Contains(statisticsKey)))
                return;
            if (product && auxiliarIndex < 0)
                return;
            var query = new Query(statisticsKey, product ? auxiliarIndex : -1);
            var id = (__instance.GetInstanceID(), query.ResponseKey);
            if (!tracker.issuing && tracker.batch != null)
                tracker.Stop("已暂停自动读取，正在使用统计桌原生图表");
            if (tracker.requests.TryGetValue(id, out var existing))
            {
                existing.Ambiguous = true;
                existing.Remaining++;
                return;
            }
            var pending = new Pending
            {
                Query = query, Day = __instance.whichInitialDayRequested, Range = __instance.amountOfDaysRequested,
                SentAt = Time.unscaledTime, ForBatch = tracker.issuing, Remaining = 1
            };
            tracker.requests[id] = pending;
            if (tracker.issuing)
                tracker.awaiting = pending;
        }

        private static bool ObserveReply(StatisticsDesk __instance, string statisticsData, bool isAProductList, string localizationKey)
        {
            var tracker = current;
            if (tracker == null || !tracker.EnsureSession() || string.IsNullOrEmpty(localizationKey))
                return true;
            var key = (__instance.GetInstanceID(), localizationKey);
            if (!tracker.requests.TryGetValue(key, out var pending))
                return true;
            if (--pending.Remaining <= 0)
                tracker.requests.Remove(key);
            if (pending.Ambiguous || isAProductList != (pending.Query.Product >= 0))
                return true;
            bool accepted = false;
            try
            {
                accepted = tracker.ReadSeries(pending, statisticsData,
                    pending.Query.Product >= 0 ? ProductLabel(pending.Query.Product) : null);
                if (accepted)
                    tracker.gathered.Add((pending.Query, pending.Day, pending.Range));
            }
            catch (Exception error) { tracker.log.LogWarning(error); }
            if (tracker.awaiting == pending)
            {
                tracker.awaiting = null;
                if (!accepted)
                {
                    tracker.Stop("统计桌返回的记录不可用，已保留原进度");
                    return !pending.ForBatch;
                }
                tracker.consecutiveTimeouts = 0;
                int received = ++tracker.batchReceived;
                if (received % 25 == 0)
                    tracker.notify?.Invoke($"统计桌已读取 {received}/{tracker.batchTotal} 项");
            }
            return !pending.ForBatch;
        }

        internal static string ProductLabel(int id)
        {
            string key = "product" + id;
            var locale = LocalizationManager.instance;
            return locale && locale.LocalizationDictionary.TryGetValue(key, out var name) ? name : key;
        }

        private bool ReadSeries(Pending pending, string data, string productName)
        {
            bool accepted = false;
            int start = Math.Min(999, Math.Max(1, pending.Day - pending.Range));
            if (string.IsNullOrEmpty(data))
                return false;
            foreach (string row in data.Split(new[] { '|' }))
            {
                int split = row.IndexOf('*');
                if (split <= 0 || !int.TryParse(row.Substring(0, split), out int day) || day < start || day > pending.Day)
                    continue;
                string value = row.Substring(split + 1);
                if (!decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal amount) &&
                    !decimal.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out amount))
                    continue;
                var query = pending.Query;
                if (query.Key == UnitsSoldKey && (amount < 0 || amount > int.MaxValue || amount != decimal.Truncate(amount)))
                    continue;
                if (query.Product < 0)
                    storeHistory[(day, query.Key)] = amount;
                else
                {
                    if (!history.TryGetValue((day, query.Product), out var item))
                        history[(day, query.Product)] = item = new ProductDay { Day = day, ProductId = query.Product, ProductName = productName };
                    item.Set(query.Key, amount);
                }
                accepted = true;
            }
            return accepted;
        }

        private static void ObserveRegisterItem(ProductCheckoutSpawn __instance)
        {
            var tracker = current;
            if (tracker == null || __instance.productID < 0 || !tracker.EnsureSession())
                return;
            if (!tracker.registerItems.TryGetValue(__instance.productID, out var items))
                tracker.registerItems[__instance.productID] = items = new List<ProductCheckoutSpawn>();
            items.RemoveAll(item => !item);
            items.Add(__instance);
        }

        private static void ObserveScan(int productID, Vector3 startPosition, Vector3 destination)
        {
            var tracker = current;
            if (tracker == null || productID < 0 || !tracker.EnsureSession())
                return;
            if (tracker.scans.Count == EventLimit)
            {
                tracker.scans.Dequeue();
                tracker.omittedScans++;
            }
            float? price = null;
            if (tracker.registerItems.TryGetValue(productID, out var candidates))
            {
                candidates.RemoveAll(item => !item);
                var matches = candidates.Where(item => (item.transform.position - startPosition).sqrMagnitude < 0.0009f).Take(2).ToArray();
                if (matches.Length == 1)
                {
                    float raw = matches[0].productCarryingPrice;
                    if (!float.IsNaN(raw) && !float.IsInfinity(raw))
                        price = (float)Math.Round(raw, 2);
                    candidates.Remove(matches[0]);
                }
            }
            var game = tracker.store;
            tracker.scans.Enqueue(new Scan
            {
                Day = game.gameDay, GameHour = Math.Round(game.timeOfDay, 4), ProductId = productID, UnitPrice = price,
                BagX = Math.Round(destination.x, 2), BagZ = Math.Round(destination.z, 2),
                SeenAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture)
            });
        }

        private static void ObserveEndDay(GameData __instance, int dCustomers, float dBenefits, int tRobbed,
            float mLostBecauseRobbing, int nFoundProducts, int tExpensiveProducts, float lCost,
            float rCost, float emploCost, float mSpentOnProducts, float oCosts,
            int complaintsAboutFilth, int tFranchiseExperience)
        {
            var tracker = current;
            if (tracker == null || !tracker.EnsureSession() || !ReferenceEquals(tracker.store, __instance))
                return;
            tracker.endDays[__instance.gameDay] = new
            {
                Day = __instance.gameDay, Customers = dCustomers, Revenue = dBenefits, Robberies = tRobbed,
                TheftLoss = mLostBecauseRobbing, NotFoundCount = nFoundProducts, TooExpensiveCount = tExpensiveProducts,
                LightCost = lCost, Rent = rCost, Payroll = emploCost, Purchases = mSpentOnProducts,
                OtherCosts = oCosts, CleanlinessComplaints = complaintsAboutFilth, FranchiseExperience = tFranchiseExperience
            };
        }

        private static void ObserveDemand(GameData __instance)
        {
            if (current != null && current.EnsureSession() && ReferenceEquals(current.store, __instance))
                current.demandKnown = true;
        }

        private static void ObserveFeedback(string message1, string messageAddon)
        {
            string kind = message1 == "NPCmessage1" ? "expensive" : message1 == "NPCmessage0" ? "missing" : null;
            if (kind == null || string.IsNullOrEmpty(messageAddon) || !messageAddon.StartsWith("product", StringComparison.Ordinal) ||
                !int.TryParse(messageAddon.Substring(7), out int id) || id < 0 ||
                current == null || !current.EnsureSession(false))
                return;

            var game = current.store;
            var key = (game.gameDay, id, kind);
            if (!current.feedback.TryGetValue(key, out var item))
                current.feedback[key] = item = new ProductFeedback { Day = game.gameDay, ProductId = id, Kind = kind };
            item.Count++;
            item.LastGameHour = game.timeOfDay;
        }

        public static ProductFeedback[] CaptureFeedback()
        {
            return current != null && current.EnsureSession(false)
                ? current.feedback.Values.OrderBy(x => x.Day).ThenBy(x => x.ProductId).Select(x => x.Copy()).ToArray()
                : Array.Empty<ProductFeedback>();
        }

        internal sealed class ProductFeedback
        {
            public int Day, ProductId, Count;
            public string Kind;
            public float LastGameHour;
            public ProductFeedback Copy() => (ProductFeedback)MemberwiseClone();
        }

        public static bool DemandKnown => current != null && current.EnsureSession() && current.demandKnown;

        public static SalesData Snapshot()
        {
            var tracker = current;
            if (tracker == null || !tracker.EnsureSession())
                return null;
            var observed = tracker.scans.ToArray();
            return new SalesData
            {
                SessionFrom = tracker.from,
                StatisticsDeskAvailable = NetworkClient.spawned.Values.Any(identity => identity && identity.GetComponent<StatisticsDesk>()),
                CanReadStatisticsDesk = tracker.deskHooksReady,
                ObservesCheckoutPacking = tracker.scanHookReady,
                HistoryQueriesReceived = tracker.gathered.Count,
                HistoryRequestsTimedOut = tracker.noReplyCount,
                ReadingInProgress = tracker.batch != null,
                ProductDays = tracker.history.Values.OrderBy(row => row.Day).ThenBy(row => row.ProductId)
                    .Select(row => row.Copy()).ToArray(),
                StoreDays = tracker.storeHistory.OrderBy(pair => pair.Key.Day).ThenBy(pair => pair.Key.Key)
                    .Select(pair => (object)new { pair.Key.Day, Metric = pair.Key.Key, Value = pair.Value }).ToArray(),
                EndOfDaySummaries = tracker.endDays.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray(),
                OmittedOlderObservations = tracker.omittedScans,
                CheckoutPackingCounts = observed.GroupBy(item => (item.Day, item.ProductId))
                    .Select(items => (object)new { items.Key.Day, items.Key.ProductId, Observed = items.Count() }).ToArray(),
                CheckoutObservations = observed
            };
        }

        private readonly struct Query : IEquatable<Query>
        {
            public readonly string Key;
            public readonly int Product;
            public string ResponseKey => Product < 0 ? Key : "product" + Product;
            public Query(string key, int product) { Key = key; Product = product; }
            public bool Equals(Query other) => Key == other.Key && Product == other.Product;
            public override bool Equals(object obj) => obj is Query query && Equals(query);
            public override int GetHashCode() => (Key.GetHashCode() * 397) ^ Product;
        }

        private sealed class Pending
        {
            public Query Query;
            public int Day, Range, Remaining;
            public float SentAt;
            public bool ForBatch, Ambiguous;
        }

        internal sealed class ProductDay
        {
            public int Day, ProductId;
            public string ProductName;
            public decimal? SoldUnits, SalesRevenue, PurchasedUnits, PurchaseCost;

            public void Set(string key, decimal value)
            {
                switch (key)
                {
                    case UnitsSoldKey: SoldUnits = value; break;
                    case "statrevenuePerProductSoldList": SalesRevenue = value; break;
                    case "statproductsAcquiredList": PurchasedUnits = value; break;
                    case "statcostPerProductAcquiredList": PurchaseCost = value; break;
                }
            }

            public ProductDay Copy() => (ProductDay)MemberwiseClone();
        }

        internal sealed class Scan
        {
            public int Day, ProductId;
            public double GameHour, BagX, BagZ;
            public float? UnitPrice;
            public string SeenAt;
        }

        internal sealed class SalesData
        {
            public string SessionFrom;
            public bool FromHostSave, HostReadFailed, StatisticsDeskAvailable, CanReadStatisticsDesk, ObservesCheckoutPacking, ReadingInProgress;
            public int HistoryQueriesReceived, HistoryRequestsTimedOut, OmittedOlderObservations;
            public ProductDay[] ProductDays = Array.Empty<ProductDay>();
            public object[] StoreDays = Array.Empty<object>(), EndOfDaySummaries = Array.Empty<object>(),
                CheckoutPackingCounts = Array.Empty<object>();
            [Newtonsoft.Json.JsonIgnore]
            public Scan[] CheckoutObservations = Array.Empty<Scan>();
        }
    }
}
