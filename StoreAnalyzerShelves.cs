using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using HutongGames.PlayMaker;
using Mirror;
using StarterAssets;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed partial class StoreAnalyzer
    {
        private static readonly Color PickupColor = new Color(1f, .72f, .37f);
        private static readonly Color PlaceColor = new Color(.41f, .91f, .75f);
        private readonly HashSet<ShelfArrangement.Move> completedShelfMoves = new HashSet<ShelfArrangement.Move>();
        private readonly ShelfTransfer shelfTransfer = new ShelfTransfer();
        private readonly HostShelfArrangement hostShelfArrangement = new HostShelfArrangement();
        private ShelfArrangement.Plan shelfPlan;
        private ShelfArrangement.Move guidedMove;
        private GameData shelfPlanRoom;
        private NetworkConnection shelfPlanConnection;
        private GameData shelfTransferRoom;
        private NetworkConnection shelfTransferConnection;
        private ConfigEntry<KeyCode> shelfTransferKey;
        private bool reuseEmptyLabels, showCompletedMoves, applyShelfPlanRequested;
        private static readonly string[] ShelfTabs = { "整理方案", "商品目录" };
        private int shelfTab;
        private bool shelfGuideReady;
        private float nextShelfCheck;
        private string shelfStatus;
        private GUIStyle guideLabel;

        public void InstallShelfTransfer(Harmony harmony, ConfigEntry<KeyCode> key)
        {
            shelfTransferKey = key;
            try { shelfTransfer.Install(harmony); }
            catch (Exception error) { log.LogWarning("Shelf transfer could not observe stock updates: " + error.Message); }
        }

        private void Shelves()
        {
            int requested = GUILayout.Toolbar(shelfTab, ShelfTabs, GUILayout.Width(246), GUILayout.Height(29));
            if (requested != shelfTab)
            {
                shelfTab = requested;
                filter = "";
                page = 0;
                scroll = Vector2.zero;
            }
            GUILayout.Space(7);
            if (shelfTab == 1)
            {
                ShelfDirectory();
                return;
            }

            var remaining = shelfPlan?.Moves.Where(move => !completedShelfMoves.Contains(move)).ToArray()
                ?? Array.Empty<ShelfArrangement.Move>();
            var next = remaining.FirstOrDefault(move => move.Ready(completedShelfMoves));
            GUILayout.BeginHorizontal();
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && !shelfTransfer.Waiting;
            if (GUILayout.Button(shelfPlan == null ? "生成全店方案" : "重新规划", primary, GUILayout.Width(150), GUILayout.Height(34)))
                GenerateShelfPlan(GameData.Instance);
            GUI.enabled = enabled && next != null && !shelfTransfer.Waiting;
            if (GUILayout.Button(guidedMove == null ? "开始指引" : "继续当前", GUILayout.Width(116), GUILayout.Height(34)))
                StartShelfGuide(guidedMove ?? next);
            GUI.enabled = enabled && guidedMove != null;
            if (GUILayout.Button("暂停指引", GUILayout.Width(110), GUILayout.Height(34)))
            {
                guidedMove = null;
                message = "已暂停指引。";
            }
            GUI.enabled = enabled && !shelfTransfer.Waiting;
            GUILayout.FlexibleSpace();
            bool option = GUILayout.Toggle(reuseEmptyLabels, "可使用已有标签的空货位");
            if (option != reuseEmptyLabels)
            {
                reuseEmptyLabels = option;
                ClearShelfPlan();
            }
            GUI.enabled = enabled;
            GUILayout.EndHorizontal();

            var game = GameData.Instance;
            if (HostShelfArrangement.IsHost(game))
            {
                string unavailable = hostShelfArrangement.BlockReason(game);
                GUILayout.BeginHorizontal();
                GUI.enabled = enabled && unavailable == null && !shelfTransfer.Waiting && !applyShelfPlanRequested;
                if (GUILayout.Button("一键整理全店", primary, GUILayout.Width(150), GUILayout.Height(34)))
                    applyShelfPlanRequested = true;
                GUI.enabled = enabled;
                GUILayout.Label(unavailable ?? "按当前库存计算并应用方案，自动归位和合并同款。", caption);
                GUILayout.EndHorizontal();
            }

            var local = FirstPersonController.Instance;
            var permission = local ? local.GetComponent<PlayerPermissions>() : null;
            GUILayout.Label(!permission || !permission.RequestRP() ? "当前房间的补货权限未开放，可以浏览和规划。"
                : shelfTransfer.Paused ? "快捷搬运已暂停。可继续用原键取放，并核对货位库存。"
                : shelfTransfer.Ready ? $"拿空箱或装有同款的未满箱，对准货位后按住 {shelfTransferKey.Value}。橙色取货，绿色上架。"
                : "拿空箱，按游戏原键从橙色货位搬到绿色货位。", caption);

            if (shelfPlan == null)
            {
                GUILayout.Space(8);
                GUILayout.Label("根据店里的现有陈列划分区域，再找同款可合并和需要归位的商品。", note);
                return;
            }

            int total = shelfPlan.Moves.Length;
            GUILayout.Space(7);
            GUILayout.BeginHorizontal();
            Metric("货架 / 已识别分区", $"{shelfPlan.Shelves} 架 / {shelfPlan.Areas} 区");
            Metric("空白 / 空标签货位", $"{shelfPlan.EmptyRows} / {shelfPlan.ReservedRows}");
            Metric("已完成", $"{completedShelfMoves.Count} / {total} 项");
            Metric("待搬数量 / 估算箱次", $"{remaining.Sum(move => move.Units)} 件 / {remaining.Sum(move => move.Trips)} 箱次");
            GUILayout.EndHorizontal();
            if (shelfPlan.Remaining.Length > 0)
            {
                var hints = shelfPlan.Remaining.Select(need => $"{need.Area}（{ShelfCatalog.Fixture(need.Container)}" +
                    (need.MixedProducts > 0 ? $"，待归位 {need.MixedProducts} 种" : "") +
                    (need.Unassigned > 0 ? $"，未分配 {need.Unassigned} 种" : "") + "）");
                GUILayout.Label(string.Join(" · ", hints), caption);
            }
            if (shelfPlan.UnknownProducts > 0)
                GUILayout.Label($"有 {shelfPlan.UnknownProducts} 种商品待归类。可查看目录中的架型。", caption);
            if (total == 0)
            {
                GUILayout.Label(shelfPlan.Remaining.Length > 0 ? "需要为上面的品类腾出匹配货位。" : "当前方案没有建议搬运的货位。", note);
                return;
            }

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label("商品 / 分区 / 货架号", caption, GUILayout.Width(150));
            Search(205);
            bool show = GUILayout.Toggle(showCompletedMoves, "显示已完成");
            if (show != showCompletedMoves)
                page = 0;
            showCompletedMoves = show;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            string search = filter.Trim();
            var rows = shelfPlan.Moves.Where(move => (showCompletedMoves || !completedShelfMoves.Contains(move)) &&
                (search.Length == 0 || Match(move.Item) || ShelfMatches(move.From, search) || ShelfMatches(move.To, search) ||
                    MatchesShelfText(move.Area, search) || MatchesShelfText(move.Family, search))).ToArray();
            var visibleRows = Page(rows);
            if (rows.Length == 0)
                GUILayout.Label(remaining.Length == 0 ? "这份方案的任务已全部完成。" : "没有符合筛选条件的任务。", note);
            foreach (var move in visibleRows)
            {
                string description = move.Reason == ShelfArrangement.MoveReason.Merge ? "合并同款"
                    : move.Reason == ShelfArrangement.MoveReason.Family ? "同类集中" : "按分区归位";
                bool ready = move.Ready(completedShelfMoves);
                GUILayout.BeginHorizontal(card);
                GUILayout.BeginVertical(GUILayout.Width(265));
                GUILayout.Label($"{move.Sequence}. {move.Item.Name}", note);
                GUILayout.Label($"{move.Area ?? "待归类"} · {move.Units} 件 · {move.Trips} 箱次 · {description}", caption);
                GUILayout.EndVertical();
                GUILayout.Label($"取货\n{Address(move.From, move.FromSlot)}" + (move.ClearSourceLabel ? "\n空位可清旧标签" : ""), note, GUILayout.Width(158));
                GUILayout.Label($"上架\n{Address(move.To, move.ToSlot)}", note, GUILayout.Width(158));
                GUILayout.FlexibleSpace();
                GUI.enabled = enabled && !shelfTransfer.Waiting;
                if (completedShelfMoves.Contains(move))
                    GUILayout.Label("已完成", caption, GUILayout.Width(100));
                else if (!ready)
                    GUILayout.Label("等待前置步骤", caption, GUILayout.Width(100));
                else if (GUILayout.Button(move == guidedMove ? "继续" : "安排这项", GUILayout.Width(100), GUILayout.Height(33)))
                    StartShelfGuide(move);
                GUI.enabled = enabled;
                GUILayout.EndHorizontal();
            }
        }

        private static bool ShelfMatches(StoreSnapshot.MapItem shelf, string search) =>
            (shelf.InGameIndex ?? shelf.Id).ToString() == search.TrimStart('#');

        private static bool MatchesShelfText(string value, string search) =>
            value?.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0;

        private static string Address(StoreSnapshot.MapItem shelf, int slot) =>
            $"货架 #{shelf.InGameIndex ?? shelf.Id} · {slot} 号位";

        private bool GenerateShelfPlan(GameData game)
        {
            if (!SafeRefresh())
                return false;
            var plan = ShelfArrangement.Generate(data.Snapshot.Layout, data.Products, reuseEmptyLabels);
            ClearShelfPlan();
            shelfPlan = plan;
            shelfPlanRoom = game;
            shelfPlanConnection = NetworkClient.connection;
            page = 0;
            scroll = Vector2.zero;
            message = "";
            return true;
        }

        private void ApplyHostShelfPlan(GameData game)
        {
            string unavailable = hostShelfArrangement.BlockReason(game);
            if (unavailable != null || shelfTransfer.Waiting)
            {
                message = unavailable ?? "正在等游戏确认上一步搬运。";
                return;
            }
            if (!GenerateShelfPlan(game))
                return;
            var moves = shelfPlan.Moves;
            if (moves.Length == 0)
            {
                message = "当前库存没有可执行的整理项。";
                return;
            }
            if (!hostShelfArrangement.Apply(game, moves, out string error))
            {
                message = error;
                return;
            }
            completedShelfMoves.UnionWith(moves);
            SafeRefresh();
            int racks = moves.SelectMany(move => new[] { move.From.NetId, move.To.NetId }).Distinct().Count();
            message = $"已整理 {racks} 架 · 完成 {moves.Length} 项 · 移动 {moves.Sum(move => move.Units)} 件。";
        }

        private void StartShelfGuide(ShelfArrangement.Move move)
        {
            if (move == null || !move.Ready(completedShelfMoves))
                return;
            guidedMove = move;
            nextShelfCheck = 0;
            shelfGuideReady = false;
            shelfStatus = "";
            Close();
        }

        private void ClearShelfPlan()
        {
            shelfPlan = null;
            guidedMove = null;
            shelfPlanRoom = null;
            shelfPlanConnection = null;
            completedShelfMoves.Clear();
            applyShelfPlanRequested = false;
            shelfStatus = "";
        }

        private void TickShelfGuide()
        {
            var game = GameData.Instance;
            var connection = NetworkClient.connection;
            if (!ReferenceEquals(shelfTransferRoom, game) || !ReferenceEquals(shelfTransferConnection, connection))
            {
                shelfTransfer.Reset();
                shelfTransferRoom = game;
                shelfTransferConnection = connection;
            }
            float now = Time.unscaledTime;
            shelfTransfer.Tick(now);
            hostShelfArrangement.Tick(game);
            if (applyShelfPlanRequested)
            {
                applyShelfPlanRequested = false;
                if (visible == this && room == game)
                {
                    try { ApplyHostShelfPlan(game); }
                    catch (Exception error)
                    {
                        message = "一键整理遇到错误，请刷新库存并查看 Mod 日志。";
                        log.LogWarning(error);
                    }
                }
            }
            if (shelfPlan == null)
                return;
            if (!NetworkClient.ready || shelfPlanRoom != game || !ReferenceEquals(shelfPlanConnection, connection))
            {
                ClearShelfPlan();
                return;
            }
            if (guidedMove == null || now < nextShelfCheck)
                return;

            nextShelfCheck = now + 0.12f;
            if (shelfTransfer.Waiting)
            {
                shelfStatus = "等待游戏确认库存…";
                return;
            }
            shelfGuideReady = false;
            var move = guidedMove;
            if (!TryShelfSlot(move.From, move.FromSlot, out var from, out int fromProduct, out int fromUnits) ||
                !TryShelfSlot(move.To, move.ToSlot, out var to, out int toProduct, out int toUnits))
            {
                shelfStatus = "有货位暂时不可见。可在 F7 里重新规划。";
                return;
            }
            int? capacity = CurrentCapacity(move, to);
            if (!(capacity >= move.BeforeUnits + move.Units) || !ShelfArrangement.Transferred(move, fromProduct, fromUnits, toProduct, toUnits,
                out int picked, out int placed))
            {
                shelfStatus = "货位、商品或数量已变化。在 F7 里刷新并重新规划。";
                return;
            }
            var player = FirstPersonController.Instance;
            var permission = player ? player.GetComponent<PlayerPermissions>() : null;
            if (placed == move.Units && shelfTransfer.IsStockConfirmed(move.From.NetId, move.FromSlot) &&
                shelfTransfer.IsStockConfirmed(move.To.NetId, move.ToSlot))
            {
                completedShelfMoves.Add(move);
                guidedMove = shelfPlan.Moves.FirstOrDefault(candidate => !completedShelfMoves.Contains(candidate) && candidate.Ready(completedShelfMoves));
                shelfStatus = guidedMove != null ? "已核对上一项数量，进入下一项。" : "货架整理已完成。";
                message = shelfStatus;
                return;
            }
            shelfStatus = shelfTransfer.Paused ? "游戏回传超时或库存变化，快捷搬运已暂停。"
                : !permission || !permission.RequestRP() ? "需要房间补货权限。"
                : picked > placed ? $"待放 {picked - placed} 件 · 已搬 {placed}/{move.Units}"
                : $"到橙色货位取货 · 已搬 {placed}/{move.Units}";
            shelfGuideReady = true;
            if (permission && permission.RequestRP() && shelfTransfer.CanStart(now) && !IsOpen && Application.isFocused &&
                !Cursor.visible && Cursor.lockState == CursorLockMode.Locked && Time.timeScale > 0 && inOptions?.Value != true &&
                Input.GetKey(shelfTransferKey.Value))
                TransferAtCrosshair(player.GetComponent<PlayerNetwork>(), move, from, to, picked - placed,
                    fromUnits, toUnits, capacity.Value, now);
        }

        private void TransferAtCrosshair(PlayerNetwork equipment, ShelfArrangement.Move move, Data_Container from, Data_Container to,
            int expectedInBox, int fromUnits, int toUnits, int capacity, float now)
        {
            var camera = Camera.main;
            if (!equipment || !equipment.netIdentity || !equipment.isLocalPlayer || equipment.equippedItem != 1 || !equipment.instantiatedOBJ)
            {
                shelfStatus = "先拿一个普通箱子，再按住快捷键。";
                return;
            }
            if (!camera || !Physics.Raycast(camera.transform.position, camera.transform.forward, out var hit, 4f, equipment.interactableMask) ||
                !hit.transform.TryGetComponent<InteractableContainer>(out var interaction) || interaction.isManufacturing || interaction.isStorageShelf)
                return;
            var aimed = hit.transform.parent?.parent;
            int index = hit.transform.GetSiblingIndex();
            bool pickup = aimed == from.transform && index == move.FromSlot - 1;
            if (!pickup && (aimed != to.transform || index != move.ToSlot - 1))
                return;
            var shelf = pickup ? from : to;
            bool highLatency = !shelf.isServer && FsmVariables.GlobalVariables.FindFsmBool("HighLatencyMode")?.Value == true;
            int beforeBox = equipment.extraParameter2;
            int units = ShelfTransfer.UnitsForAction(pickup, highLatency, fromUnits, capacity - toUnits,
                beforeBox, move.Item.BoxSize, expectedInBox, equipment.extraParameter1, move.Item.Id);
            if (units == 0)
            {
                if (beforeBox > 0 && equipment.extraParameter1 != move.Item.Id)
                    shelfStatus = $"这次搬的是{move.Item.Name}，请换空箱或同款箱。";
                else if (beforeBox < expectedInBox)
                    shelfStatus = $"本项还有 {expectedInBox} 件待上架，手里只有 {beforeBox} 件。请核对箱子。";
                else if (pickup)
                {
                    int canPlace = ShelfTransfer.UnitsForAction(false, highLatency, fromUnits, capacity - toUnits,
                        beforeBox, move.Item.BoxSize, expectedInBox, equipment.extraParameter1, move.Item.Id);
                    shelfStatus = canPlace > 0 ? "先前往绿色货位放货。"
                        : highLatency && beforeBox > expectedInBox && (expectedInBox > 0 || beforeBox < move.Item.BoxSize)
                            ? "本箱放不出完整批次。可换空箱或关闭高延迟模式。"
                            : "箱子已满，请换一个未装满的箱子。";
                }
                else if (expectedInBox == 0)
                    shelfStatus = "先从橙色货位取本项货物。";
                else
                    shelfStatus = "这批会放出箱中原有同款。关闭高延迟模式后可逐件放。";
                return;
            }
            if (shelf.netId != 0 && GameCanvas.Instance && AchievementsManager.Instance && StatisticsManager.Instance)
            {
                shelfTransfer.Begin(shelf.netId, index * 2, move.Item.Id, pickup ? fromUnits - units : toUnits + units, now, highLatency);
                if (pickup) interaction.ContainerRemoveItem();
                else interaction.ContainerAddItem();
                int delta = equipment.extraParameter2 - beforeBox;
                if (delta == 0) shelfTransfer.DidNotSend();
                else if (delta != (pickup ? units : -units)) shelfTransfer.Pause();
            }
        }

        internal static bool TryShelfSlot(StoreSnapshot.MapItem item, int slot, out Data_Container shelf, out int product, out int units)
        {
            shelf = item.NetId.HasValue && NetworkClient.spawned.TryGetValue(item.NetId.Value, out var identity) && identity
                ? identity.GetComponent<Data_Container>() : null;
            product = -1;
            units = 0;
            int index = (slot - 1) * 2;
            if (!shelf || !shelf.gameObject.activeInHierarchy || shelf.productInfoArray == null ||
                index < 0 || index + 1 >= shelf.productInfoArray.Length || shelf.containerID != item.TypeId)
                return false;

            Vector3 position = shelf.transform.position;
            var snapshot = item.Position;
            if (Mathf.Abs(position.x - snapshot.X.Value) > 0.12f || Mathf.Abs(position.y - snapshot.Y.Value) > 0.12f ||
                Mathf.Abs(position.z - snapshot.Z.Value) > 0.12f || Mathf.Abs(Mathf.DeltaAngle(shelf.transform.eulerAngles.y, item.Yaw ?? 0)) > 3f)
                return false;

            product = shelf.productInfoArray[index];
            units = shelf.productInfoArray[index + 1];
            return true;
        }

        internal static int? CurrentCapacity(ShelfArrangement.Move move, Data_Container destination)
        {
            var shape = new ShelfDimensions
            {
                Class = destination.containerClass, Width = destination.shelfLength, Depth = destination.shelfWidth,
                Height = destination.shelfHeight, MinimumItemVolume = destination.isVolumeRestricted ? destination.productVolumeLimit : 0
            };
            return shape.CompatibleCapacity(move.Item);
        }

        public void DrawShelfGuide()
        {
            if (guidedMove == null || IsOpen || Cursor.visible || !Application.isFocused || Event.current.type != EventType.Repaint)
                return;
            var camera = Camera.main;
            if (camera && skin)
                RenderShelfGuide(camera);
        }

        private void RenderShelfGuide(Camera camera)
        {
            // The guide is drawn outside the analyzer's skin, so its label needs its own font.
            if (guideLabel == null)
            {
                guideLabel = Label(16, Foreground, false);
                guideLabel.alignment = TextAnchor.MiddleCenter;
            }
            var move = guidedMove;
            var color = GUI.color;
            int depth = GUI.depth;
            GUI.depth = -140;
            try
            {
                float width = Mathf.Min(508, Screen.width - 32);
                var header = new Rect((Screen.width - width) / 2f, 16, width, 64);
                Paint(header, Background);
                Paint(new Rect(header.x, header.y, header.width, 2), shelfTransfer.Paused ? PickupColor : PlaceColor);
                GUI.color = Color.white;
                string shortcut = shelfTransfer.Ready && !shelfTransfer.Paused ? $"  ·  按住 {shelfTransferKey.Value} 快速取放" : "";
                GUI.Label(header, $"{move.Item.Name} · {move.Units} 件{shortcut}\n{shelfStatus}", guideLabel);
                if (shelfGuideReady)
                {
                    Marker(camera, move.From, move.FromSlot, "取", PickupColor, 0);
                    Marker(camera, move.To, move.ToSlot, "放", PlaceColor, 29);
                }
            }
            finally
            {
                GUI.depth = depth;
                GUI.color = color;
            }
        }

        private void Marker(Camera camera, StoreSnapshot.MapItem item, int slot, string verb, Color color, float offset)
        {
            if (!TryShelfSlot(item, slot, out var shelf, out _, out _))
                return;
            Vector3 screen = camera.WorldToScreenPoint(SlotCenter(shelf.transform, slot));
            bool behind = screen.z <= 0;
            if (behind)
            {
                screen.x = Screen.width - screen.x;
                screen.y = 0;
            }
            else if (screen.x >= 0 && screen.x <= Screen.width && screen.y >= 0 && screen.y <= Screen.height - 80)
                Paint(new Rect(screen.x - 3, Screen.height - screen.y - 3, 6, 6), color);
            string label = behind ? $"回头 · {verb} · {slot} 号位" : $"{verb} · {Address(item, slot)}";
            float width = Mathf.Min(Screen.width - 12, Mathf.Max(168, guideLabel.CalcSize(new GUIContent(label)).x + 12));
            float y = Mathf.Clamp(Screen.height - screen.y + 8, 83, Screen.height - 65);
            float x = Mathf.Clamp(screen.x - width / 2f, 6, Screen.width - width - 6);
            var rect = new Rect(x, y + offset, width, 27);
            Paint(rect, new Color(.03f, .05f, .07f, .94f));
            GUI.color = color;
            GUI.Label(rect, label, guideLabel);
            GUI.color = Color.white;
        }

        private static Vector3 SlotCenter(Transform root, int slot)
        {
            for (int i = 0; i < root.childCount; i++)
            {
                var group = root.GetChild(i);
                if (group.childCount < slot)
                    continue;
                var control = group.GetChild(slot - 1);
                if (control.TryGetComponent<InteractableContainer>(out var interaction) &&
                    !interaction.isStorageShelf && !interaction.isManufacturing)
                    return control.TryGetComponent<Collider>(out var collider) ? collider.bounds.center : control.position;
            }
            var rows = root.Find("ProductContainer");
            return rows && slot <= rows.childCount ? rows.GetChild(slot - 1).position : root.position + Vector3.up;
        }
    }
}
