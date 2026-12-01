using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mirror;
using TMPro;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed partial class StoreSnapshot
    {
        private static readonly string[] Roles = { "闲置", "收银", "补货", "仓库", "安保", "维修", "打包", "生产" };
        private static readonly int[] ExperienceSteps = { 5000, 1000, 1000, 1000, 1000, 1000, 1000 };

        public int SchemaVersion { get; } = 2;
        public string Game { get; } = "Supermarket Together";
        public string ModVersion { get; } = Product.Version;
        public string CapturedAt { get; } = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
        public string Source { get; private set; }
        public object Store { get; private set; }
        public object Skills { get; private set; }
        public object Staff { get; private set; }
        public object Today { get; private set; }
        public object Bills { get; private set; }
        public object OnlineOrders { get; private set; }
        public object Manufacturing { get; private set; }
        public GuestSales.SalesData GuestSalesHistory { get; private set; }
        public object GuestVisibleDetails { get; private set; }
        public GuestSales.ProductFeedback[] ProductFeedback { get; private set; }
        public object[] Products { get; private set; }
        public StoreMap Layout { get; private set; }
        public List<string> Limits { get; } = new List<string>();

        public static StoreSnapshot Capture()
        {
            var game = GameData.Instance;
            var layout = LayoutReferences.Instance;
            var listing = ProductListing.Instance;
            var npc = NPC_Manager.Instance;
            if (!NetworkClient.ready || !game || !game.netIdentity || !game.isClient || !layout || !listing || !npc ||
                !layout.entryDoorsParent || !npc.shelvesOBJ || !npc.storageOBJ || !listing.skillTreeOBJ ||
                !StarterAssets.FirstPersonController.Instance)
                return null;

            return CaptureStore(game, layout, listing, npc, NetworkClient.spawned.Values.Where(identity => identity)
                .OrderBy(identity => identity.netId).ToArray());
        }

        private static StoreSnapshot CaptureStore(GameData game, LayoutReferences layout, ProductListing listing, NPC_Manager npc,
            NetworkIdentity[] visibleObjects)
        {
            var upgrades = game.GetComponent<UpgradesManager>();
            var snapshot = new StoreSnapshot { Source = game.isServer ? "房主或单人" : "联机访客" };
            if (!game.isServer)
                snapshot.Limits.Add("访客当天的完整逐商品销量与付款流水仍在房主端。历史来自原生统计桌已返回的日汇总。装袋事件反映访客本机见到的收银动作，未确认付款或覆盖完整营业日。");
            snapshot.Limits.Add("缺失或 null 表示不可用，已返回数据中的零是游戏提供的数值。普通商品库存按位置分列，生产配方商品和打包托盘单独列出。");
            snapshot.Limits.Add("地图是设备和设施的位置示意。可建造范围来自游戏，未采集墙体、实际通道宽度或寻路数据。");

            long level = game.gameFranchiseLevel;
            snapshot.Store = new
            {
                Day = game.gameDay,
                GameHour = Number(game.timeOfDay),
                Open = game.isSupermarketOpen,
                Funds = Number(game.gameFunds),
                FranchiseLevel = level,
                TotalFranchiseXp = game.gameFranchiseExperience,
                XpToNextLevel = level > 0 ? (long?)Math.Max(0, 50 * level * (level + 1) - game.gameFranchiseExperience) : null,
                FranchisePoints = game.gameFranchisePoints,
                Difficulty = game.isServer ? (int?)game.difficulty : null,
                CustomersInStore = npc.customersnpcParentOBJ ? (int?)npc.customersnpcParentOBJ.transform.childCount : null,
                CustomerLimit = game.isServer ? (int?)game.maxCustomersNPCs : null,
                Temperature = game.isServer ? (int?)game.currentTemperature : null,
                WeatherId = game.weatherIndex,
                HourlyTemperature = game.todayTemperatureData?.Split('|')
                    .Select((reading, index) => new { Hour = 8 + index, Celsius = int.TryParse(reading, out int value) ? (int?)value : null })
                    .Where(reading => reading.Celsius.HasValue).ToArray(),
                AcceleratedTime = upgrades ? (bool?)upgrades.acceleratedTime : null,
                StoreLightingLimitDisabled = game.removeLightsLimit,
                Expansions = upgrades ? new
                {
                    SalesFloor = SpaceLevels(upgrades.storeSpaceUpgrades, upgrades.spacePrice),
                    Storage = SpaceLevels(upgrades.storageSpaceUpgrades, upgrades.storagePrice),
                    Departments = Departments(upgrades)
                } : null
            };

            snapshot.Skills = new
            {
                ProductTiers = SkillNodes(listing.skillTreeOBJ, listing.unlockedProductTiers, game.gameFranchisePoints, true),
                Perks = upgrades ? SkillNodes(upgrades.UIPerksParent, upgrades.extraUpgrades, game.gameFranchisePoints, false) : null
            };

            var inventory = new Dictionary<int, InventoryCount>();
            snapshot.Layout = CaptureLayout(game, layout, npc, visibleObjects, inventory);
            snapshot.Staff = CaptureStaff(game.isServer, npc, visibleObjects, inventory);
            snapshot.GuestVisibleDetails = CaptureVisibleDetails(visibleObjects, inventory);
            snapshot.GuestSalesHistory = game.isServer ? HostSales.Capture(game, listing) : GuestSales.Snapshot();
            snapshot.ProductFeedback = GuestSales.CaptureFeedback();
            snapshot.Products = CaptureProducts(game, listing, inventory, snapshot.GuestSalesHistory);
            if (game.isServer)
                snapshot.Today = new
                {
                    Customers = game.dailyCustomers,
                    SalesRevenue = Number(game.dayBenefits),
                    PurchaseSpend = Number(game.moneySpentOnProducts),
                    OtherSpend = Number(game.otherCosts),
                    Robberies = game.timesRobbed,
                    TheftLoss = Number(game.moneyLostBecauseRobbing),
                    CleanlinessComplaints = game.complainedAboutFilth
                };

            var debt = game.GetComponent<DebtManager>();
            if (debt)
                snapshot.Bills = new
                {
                    RemainingLoan = debt.loanAmount,
                    LoanPaymentPerDay = debt.loanPaymentPerDay,
                    Consequences = debt.consequencesValues?.ToArray(),
                    AutoPay = game.isServer ? (bool?)debt.autopayInvoices : null,
                    Outstanding = debt.currentInvoicesData?.Where(Present).Select(Invoice).Where(x => x != null).ToArray()
                };

            var orders = OrderPackaging.Instance;
            if (orders)
                snapshot.OnlineOrders = new
                {
                    Open = orders.isOrderDepartmentActivated,
                    Waiting = orders.ordersData?.Count(Present),
                    InProgress = orders.currentOrderIn?.Count(Present),
                    WaitingOrders = Orders(orders.ordersData, false),
                    TableOrders = Orders(orders.currentOrderIn, true),
                    ProductsOnPackingTrays = new[] { orders.itemsData0, orders.itemsData1, orders.itemsData2, orders.itemsData3 }
                        .Select((items, i) => new { Table = i + 1, Contents = Quantities(items, '|') }).ToArray(),
                    FulfilledToday = game.isServer && StatisticsManager.Instance
                        ? (int?)StatisticsManager.Instance.onlineOrdersMade : null,
                    RevenueToday = game.isServer && StatisticsManager.Instance
                        ? (int?)StatisticsManager.Instance.moneyMadeByOnlineOrders : null
                };

            var factory = ManufacturingBase.Instance;
            if (factory)
                snapshot.Manufacturing = new
                {
                    UnlockedRecipes = factory.unlockedBaseProducts?.Select((unlocked, id) => new { unlocked, id })
                        .Where(recipe => recipe.unlocked).Select(recipe => recipe.id).ToArray(),
                    SavedRecipeCount = game.isServer ? factory.playerSavedRecipes?.Count : null,
                    ActiveProductionStations = CountActive(npc.manufacturingProducersList),
                    Recipes = RecipeCosts(factory, listing)
                };
            return snapshot;
        }

        private static object[] SkillNodes(GameObject root, bool[] unlocked, int points, bool verifyPrerequisites)
        {
            if (!root || unlocked == null)
                return null;
            var rows = new object[unlocked.Length];
            for (int id = 0; id < unlocked.Length; id++)
            {
                var node = Child(root.transform, id);
                var data = node ? node.GetComponent<InteractableData>() : null;
                int[] required = data ? data.previousSkillRequirements?.ToArray() : null;
                int? cost = data ? (int?)data.franchisePointsCost : null;
                bool? canUnlock = unlocked[id] ? false : (bool?)null;
                if (!unlocked[id] && verifyPrerequisites && data && required != null)
                    canUnlock = cost <= points && required.All(i => i >= 0 && i < unlocked.Length && unlocked[i]);
                rows[id] = new
                {
                    Id = id, Name = data ? Local(data.mainTitleString) ?? CleanName(node.name) : null,
                    Unlocked = unlocked[id], PointCost = cost, CanUnlockByPointsAndPrerequisites = canUnlock,
                    RequiresNodeIds = verifyPrerequisites ? required : null,
                    Requirements = data ? data.requireStrings?.Select(Local).Where(Present).ToArray() : null,
                    Effects = data ? data.unlockStrings?.Select(Local).Where(Present).ToArray() : null
                };
            }
            return rows;
        }

        private static object SpaceLevels(bool[] spaces, int price)
        {
            return spaces == null ? null : new
            {
                UnlockedCount = spaces.Count(x => x),
                Total = spaces.Length,
                NextPrice = spaces.All(x => x) ? (int?)null : price,
                UnlockedIndices = spaces.Select((bought, id) => new { bought, id })
                    .Where(x => x.bought).Select(x => x.id).ToArray()
            };
        }

        private static object[] Departments(UpgradesManager upgrades)
        {
            if (upgrades.addonsBought == null)
                return null;
            int[] costs = upgrades.spaceAcquisitionComponent ? upgrades.spaceAcquisitionComponent.departmentsCosts : null;
            return upgrades.addonsBought.Select((bought, id) => (object)new
            {
                Id = id, Name = Local("deprtmnt" + id), Unlocked = bought, Price = At(costs, id)
            }).ToArray();
        }

        private static object ParseEmployee(string[] fields, NPC_Info actor, int slot, int? role, bool host, bool onStrike)
        {
            bool modern = fields.Length >= 18;
            bool legacy = fields.Length == 12;
            var scores = new int?[7];
            var xp = new int?[7];
            if (host && actor)
            {
                scores = new int?[] { actor.cashierValue, actor.restockerValue, actor.storageValue, actor.securityValue,
                    actor.technicianValue, actor.orderingValue, actor.manufacturingValue };
                xp = new int?[] { actor.cashierExperience, actor.restockerExperience, actor.storageExperience,
                    actor.securityExperience, actor.technicianExperience, actor.orderingExperience, actor.manufacturingExperience };
            }
            else
            {
                for (int index = 0; index < (modern ? 7 : legacy ? 4 : 0); index++)
                {
                    scores[index] = IntAt(fields, 2 + index);
                    xp[index] = IntAt(fields, (modern ? 11 : 8) + index);
                }
            }

            return new
            {
                Slot = slot,
                AssignedRole = role >= 0 && role < Roles.Length ? Roles[role.Value] : null,
                Salary = IntAt(fields, 1),
                OnSite = host ? (bool?)actor : actor ? (bool?)true : null,
                Status = host ? (!actor ? "未在场" : onStrike ? "停工" : role == 0 ? "未分配工作" :
                    actor.employeeDismissed ? "离职中" : "已分配工作") : null,
                LiveTaskStateCode = host && actor ? (int?)actor.state : null,
                AssignedRegister = host && actor && actor.employeeAssignedCheckoutIndex >= 0
                    ? (int?)actor.employeeAssignedCheckoutIndex + 1 : null,
                CarryingProductId = actor && actor.boxNumberOfProducts > 0 ? (int?)actor.boxProductID : null,
                CarryingUnits = actor && actor.boxNumberOfProducts > 0 ? (int?)actor.boxNumberOfProducts : null,
                Location = actor ? MapPoint.From(actor.transform.position) : null,
                RoleSkills = ExperienceSteps.Select((step, index) => new
                {
                    Role = Roles[index + 1], Aptitude = scores[index], Experience = xp[index], Level = xp[index] / step
                }).ToArray()
            };
        }

        private static object CaptureStaff(bool host, NPC_Manager npc, NetworkIdentity[] visibleObjects,
            Dictionary<int, InventoryCount> inventory)
        {
            var liveEmployees = ChildrenWith<NPC_Info>(npc.employeeParentOBJ)
                .Concat(Visible<NPC_Info>(visibleObjects)).Where(info => info.isEmployee).Distinct().ToArray();
            foreach (var actor in liveEmployees)
                if (actor.boxProductID >= 0 && actor.boxNumberOfProducts > 0)
                    Count(inventory, actor.boxProductID).StaffCarried += actor.boxNumberOfProducts;

            var identities = liveEmployees.ToLookup(actor => (actor.NPCID, actor.NPCName));
            var matched = new HashSet<NPC_Info>();
            var workers = new List<object>();
            string[] roster = npc.hiredEmployeesData;
            var usedKeys = roster?.Where(Present).Select(value => EmployeeKey(value.Split('|'))).ToLookup(key => key);
            for (int i = 0; roster != null && i < roster.Length; i++)
            {
                if (!Present(roster[i]))
                    continue;
                var fields = roster[i].Split('|');
                var obj = At(npc.employeesArray, i);
                var actor = host && obj && obj.activeInHierarchy ? obj.GetComponent<NPC_Info>() : null;
                if (!host)
                {
                    var key = EmployeeKey(fields);
                    var candidates = identities[key];
                    if (key.Item1 >= 0 && Present(key.Item2) && usedKeys[key].Count() == 1 && candidates.Count() == 1)
                        actor = candidates.First();
                }
                if (actor)
                    matched.Add(actor);
                workers.Add(ParseEmployee(fields, actor, i + 1, At(npc.priorityArray, i), host, npc.employeesOnRiot));
            }
            return new
            {
                Hired = npc.numberOfHiredEmployees,
                Slots = host ? (int?)npc.maxEmployees : null,
                StaffroomHappinessCapacity = Number(npc.currentHappinessLevel),
                VisibleEmployees = liveEmployees.Length,
                UnmatchedVisibleEmployees = liveEmployees.Length - liveEmployees.Count(actor => matched.Contains(actor)),
                OnStrike = host ? (bool?)npc.employeesOnRiot : null,
                Roster = roster != null ? workers : null
            };
        }

        private static (int, string) EmployeeKey(string[] entries)
        {
            return (IntAt(entries, 0) ?? -1, At(entries, entries.Length >= 18 ? 9 : 6));
        }

        private static object[] CaptureProducts(GameData game, ProductListing listing, Dictionary<int, InventoryCount> inventory,
            GuestSales.SalesData history)
        {
            var orderable = new HashSet<int>(listing.availableProducts ?? new List<int>());
            var previouslySold = new HashSet<int>((history?.ProductDays ?? Array.Empty<GuestSales.ProductDay>())
                .Where(row => row.SoldUnits > 0).Select(row => row.ProductId));
            bool hasDemand = game.isServer || GuestSales.DemandKnown;
            var lastMissing = hasDemand || game.lastDaysNotFoundList?.Count > 0
                ? new HashSet<int>(game.lastDaysNotFoundList ?? new List<int>()) : null;
            var lastExpensive = hasDemand || game.lastDayTooExpensiveList?.Count > 0
                ? new HashSet<int>(game.lastDayTooExpensiveList ?? new List<int>()) : null;
            var stats = game.isServer ? StatisticsManager.Instance : null;
            var result = new List<object>();
            foreach (var product in listing.productsData ?? Array.Empty<ProductListing.ProductData>())
            {
                if (product == null)
                    continue;
                int id = product.productID;
                var units = Count(inventory, id);
                int? sold = stats ? At(stats.productsSold, id) : null;
                bool missed = lastMissing?.Contains(id) == true;
                bool tooExpensive = lastExpensive?.Contains(id) == true;
                if (!orderable.Contains(id) && !units.HasStock && sold.GetValueOrDefault() == 0 &&
                    !previouslySold.Contains(id) && !missed && !tooExpensive)
                    continue;

                float? multiplier = At(listing.tierInflation, product.productTier);
                float? unitCost = multiplier.HasValue ? Number(product.basePricePerUnit * multiplier.Value) : null;
                int saleIndex = listing.productsIDOnSale?.IndexOf(id) ?? -1;
                int? discount = At(listing.productsSaleDiscount, saleIndex);
                float? salePrice = At(listing.productPlayerPricing, id);
                result.Add(new
                {
                    Id = id, Name = Local("product" + id), Tier = product.productTier,
                    product.productBrand, product.productContainerClass, product.isStackable,
                    ItemWidth = Number(product.colliderSize.x), ItemHeight = Number(product.colliderSize.y),
                    ItemDepth = Number(product.colliderSize.z),
                    GroupId = At(listing.productGroups, product.productTier),
                    AvailableToOrder = orderable.Contains(id),
                    UnitsPerBox = product.maxItemsPerBox,
                    OrderCostPerUnit = unitCost,
                    RawMarketBasis = multiplier.HasValue ? product.basePricePerUnit * multiplier.Value : (float?)null,
                    OrderCostPerBox = Number(unitCost * product.maxItemsPerBox),
                    SalePrice = Number(salePrice),
                    OnPromotion = saleIndex >= 0,
                    PromotionPercent = discount,
                    PromotionUnitPrice = discount.HasValue ? Number(salePrice * (1f - discount.Value / 100f)) : null,
                    Stock = units,
                    SoldToday = sold,
                    RevenueToday = stats ? At(stats.revenuePerProductSold, id) : null,
                    PurchasedToday = stats ? At(stats.productsAcquired, id) : null,
                    PurchaseCostToday = stats ? At(stats.costPerProductAcquired, id) : null,
                    NotFoundLastDay = lastMissing?.Contains(id),
                    TooExpensiveLastDay = lastExpensive?.Contains(id)
                });
            }
            return result.ToArray();
        }

        private static object Invoice(string entry)
        {
            var fields = entry.Split('|');
            int? id = IntAt(fields, 0);
            if (!id.HasValue || fields.Length < 4)
                return null;
            bool parsed = float.TryParse(fields[1], NumberStyles.Float, CultureInfo.CurrentCulture, out float amount) ||
                float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out amount);
            return new { Type = Local("invoicetype" + id), TypeId = id, Amount = parsed ? Number(amount) : null,
                IssuedDay = IntAt(fields, 2), DueDay = IntAt(fields, 3) };
        }

        private static StoreMap CaptureLayout(GameData game, LayoutReferences layout, NPC_Manager npc,
            NetworkIdentity[] visibleObjects, Dictionary<int, InventoryCount> inventory)
        {
            var result = new StoreMap
            {
                LayoutId = layout.layoutIndex,
                BuildX = new[] { layout.buildXLimit.x, layout.buildXLimit.y },
                BuildZ = new[] { layout.buildZLimit.x, layout.buildZLimit.y }
            };

            var sceneContainers = Visible<Data_Container>(visibleObjects).ToLookup(data => data.parentIndex);
            var spawner = game.GetComponent<NetworkSpawner>();
            Transform organizer = spawner && spawner.levelPropsOBJ ? spawner.levelPropsOBJ.transform : null;
            CaptureContainerGroup(result, npc.shelvesOBJ, organizer, sceneContainers, "shelf", game.isServer, inventory);
            CaptureContainerGroup(result, npc.storageOBJ, organizer, sceneContainers, "storage", game.isServer, inventory);
            CaptureContainerGroup(result, npc.checkoutOBJ, organizer, sceneContainers, "checkout", game.isServer, inventory);
            CaptureContainerGroup(result, npc.selfCheckoutOBJ, organizer, sceneContainers, "selfCheckout", game.isServer, inventory);
            AddFacilityChildren(result, npc.manufacturingShelvesOBJ, "factoryShelf");
            AddFacilityChildren(result, npc.manufacturingStorageShelvesOBJ, "factoryStorage");
            AddFacility(result, layout.merchandiseSpawnpoint, "delivery");
            AddFacility(result, layout.employeeRestspot, "staffRoom");
            AddFacility(result, layout.recycleSpot1, "recycling");
            AddFacility(result, layout.recycleSpot2, "recycling");
            AddFacilityChildren(result, layout.entryDoorsParent.gameObject, "entrance");
            AddFacilities(result, npc.manufacturingProducersList, "factoryStation");
            AddFacilities(result, npc.manufacturingDesksList, "factoryDesk");
            var orders = OrderPackaging.Instance;
            if (orders && orders.isOrderDepartmentActivated)
                AddFacilityChildren(result, orders.boxContainersParentOBJ, "packing");

            foreach (var box in ChildrenWith<BoxData>(npc.boxesOBJ).Concat(Visible<BoxData>(visibleObjects)).Distinct())
            {
                if (box.productID < 0 || box.numberOfProducts <= 0)
                    continue;
                Count(inventory, box.productID).LooseBoxes += box.numberOfProducts;
                var item = result.Add(box.transform, "box");
                item.Stock = new[] { new StockSlot { Slot = 1, ProductId = box.productID, Units = box.numberOfProducts } };
            }
            return result;
        }

        private static void CaptureContainerGroup(StoreMap map, GameObject root, Transform organizer,
            ILookup<int, Data_Container> spawned, string kind, bool host, Dictionary<int, InventoryCount> inventory)
        {
            if (!root)
                return;

            var containers = ChildrenWith<Data_Container>(root);
            if (organizer && root.transform.parent == organizer)
                containers = containers.Concat(spawned[root.transform.GetSiblingIndex()]).Distinct();
            bool shelf = kind == "shelf";
            bool storesProducts = shelf || kind == "storage";
            var listing = ProductListing.Instance;
            foreach (var data in containers)
            {
                var item = map.Add(data.transform, kind);
                if (data.transform.parent == root.transform)
                    item.InGameIndex = data.transform.GetSiblingIndex() + 1;
                item.TypeId = data.containerID;
                item.Broken = host ? (bool?)data.isBroken : null;
                if (!storesProducts)
                {
                    if (kind == "checkout")
                        item.Open = host ? !data.isCheckoutClosed : CheckoutDisplayOpen(data);
                    item.EmployeeCashier = host ? (bool?)data.isOccupiedByNPCCashier : null;
                    item.Queue = host ? data.checkoutQueue?.Count(waiting => waiting) : null;
                    item.ItemsRemainingToScan = kind == "checkout" ? (int?)data.productsLeft : null;
                    item.BasketCurrentlyScannedValue = kind == "checkout" && (host || data.checkoutProductValue > 0)
                        ? Number(data.checkoutProductValue) : null;
                    continue;
                }
                int[] rows = data.productInfoArray;
                if (rows == null)
                    continue;
                item.Slots = rows.Length / 2;
                if (shelf)
                {
                    item.NetId = data.netId == 0 ? (uint?)null : data.netId;
                    item.ShelfShape = new ShelfDimensions
                    {
                        Class = data.containerClass, Width = data.shelfLength, Depth = data.shelfWidth,
                        Height = data.shelfHeight, MinimumItemVolume = data.isVolumeRestricted ? data.productVolumeLimit : 0
                    };
                }
                var contents = new List<StockSlot>();
                var unreadable = new List<int>();
                for (int row = 0; row + 1 < rows.Length; row += 2)
                {
                    int product = rows[row];
                    int quantity = rows[row + 1];
                    if (shelf && (product < -1 || quantity < 0 || (product == -1 && quantity > 0)))
                        unreadable.Add(row / 2 + 1);
                    if (product < 0 || quantity < 0)
                        continue;
                    var spec = shelf && listing ? At(listing.productsData, product) : null;
                    int? capacity = spec == null ? null : item.ShelfShape.Capacity(
                        spec.colliderSize.x, spec.colliderSize.y, spec.colliderSize.z, spec.isStackable);
                    contents.Add(new StockSlot { Slot = row / 2 + 1, ProductId = product, Units = quantity, Capacity = capacity });
                    var count = Count(inventory, product);
                    if (shelf)
                    {
                        count.Shelf += quantity;
                        count.ShelfRows++;
                        if (capacity.HasValue)
                            count.ShelfCapacity += capacity.Value;
                    }
                    else
                        count.StorageRack += quantity;
                }
                item.Stock = contents.ToArray();
                if (unreadable.Count > 0)
                    item.UnreadableSlots = unreadable.ToArray();
            }
        }

        private static bool? CheckoutDisplayOpen(Data_Container checkout)
        {
            var sign = checkout.transform.Find("CheckoutLaneSign/Canvas/Text1");
            var label = sign ? sign.GetComponent<TextMeshProUGUI>() : null;
            if (label && label.text == Local("checkoutlane1"))
                return true;
            if (label && label.text == Local("checkoutlane"))
                return false;
            return null;
        }

        private static IEnumerable<T> Visible<T>(NetworkIdentity[] objects) where T : Component =>
            objects.Where(identity => identity.gameObject.activeInHierarchy).Select(identity => identity.GetComponent<T>()).Where(x => x);

        private static IEnumerable<T> ChildrenWith<T>(GameObject root) where T : Component
        {
            if (root)
                foreach (Transform child in root.transform)
                    if (child.gameObject.activeInHierarchy && child.TryGetComponent<T>(out var item))
                        yield return item;
        }

        private static void AddFacilityChildren(StoreMap map, GameObject parent, string kind)
        {
            if (parent)
                foreach (Transform child in parent.transform)
                    AddFacility(map, child.gameObject, kind);
        }

        private static void AddFacilities(StoreMap map, List<GameObject> objects, string kind)
        {
            if (objects != null)
                foreach (var obj in objects)
                    AddFacility(map, obj, kind);
        }

        private static void AddFacility(StoreMap map, GameObject obj, string kind)
        {
            if (obj && obj.activeInHierarchy)
                map.Add(obj.transform, kind);
        }

        private static int? CountActive(List<GameObject> objects) => objects?.Count(item => item && item.activeInHierarchy);
        private static Transform Child(Transform parent, int id) => id >= 0 && id < parent.childCount ? parent.GetChild(id) : null;
        private static T At<T>(T[] values, int i) where T : class => values != null && i >= 0 && i < values.Length ? values[i] : null;
        private static int? At(IList<int> values, int i) => values != null && i >= 0 && i < values.Count ? (int?)values[i] : null;
        private static float? At(float[] values, int i) => values != null && i >= 0 && i < values.Length ? (float?)values[i] : null;
        private static int? IntAt(string[] values, int i) => int.TryParse(At(values, i), out int value) ? (int?)value : null;
        private static float? Number(float? value) => value.HasValue && !float.IsNaN(value.Value) && !float.IsInfinity(value.Value)
            ? (float?)Math.Round(value.Value, 2) : null;
        private static bool Present(string text) => !string.IsNullOrWhiteSpace(text);
        private static string CleanName(string name) => name.Replace("(Clone)", "").Trim();
        internal static string Local(string key)
        {
            var language = LocalizationManager.instance;
            if (!Present(key))
                return null;
            return language && language.LocalizationDictionary.TryGetValue(key, out var text) ? text : key;
        }

        private static InventoryCount Count(Dictionary<int, InventoryCount> counts, int id)
        {
            if (!counts.TryGetValue(id, out var entry))
                counts[id] = entry = new InventoryCount();
            return entry;
        }

        private sealed class InventoryCount
        {
            public int Shelf;
            public int ShelfRows;
            public int ShelfCapacity;
            public int StorageRack;
            public int LooseBoxes;
            public int StaffCarried;
            public int PlayerCarried;
            [Newtonsoft.Json.JsonIgnore]
            public bool HasStock => ShelfRows > 0 || StorageRack > 0 || LooseBoxes > 0 || StaffCarried > 0 || PlayerCarried > 0;
        }

        internal sealed class StoreMap
        {
            public int LayoutId;
            public float[] BuildX;
            public float[] BuildZ;
            public List<MapItem> Objects { get; } = new List<MapItem>();

            public MapItem Add(Transform value, string kind)
            {
                var item = new MapItem { Id = Objects.Count + 1, Kind = kind, Name = CleanName(value.name),
                    Position = MapPoint.From(value.position), Yaw = Number(value.eulerAngles.y) };
                Objects.Add(item);
                return item;
            }
        }

        internal sealed class MapPoint
        {
            public float? X, Y, Z;
            public static MapPoint From(Vector3 value) => new MapPoint { X = Number(value.x), Y = Number(value.y), Z = Number(value.z) };
        }

        internal sealed class MapItem
        {
            public int Id;
            public string Kind, Name;
            public MapPoint Position;
            public float? Yaw;
            public int? InGameIndex, TypeId, Slots, Queue;
            public bool? Open, Broken, EmployeeCashier;
            public int? ItemsRemainingToScan;
            public float? BasketCurrentlyScannedValue;
            public uint? NetId;
            public ShelfDimensions ShelfShape;
            public StockSlot[] Stock;
            public int[] UnreadableSlots;
        }

        internal sealed class StockSlot
        {
            public int Slot, ProductId, Units;
            public int? Capacity;
        }
    }
}
