using System;
using System.Collections.Generic;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed class HostShelfArrangement
    {
        private static readonly Action<Data_Container, int, int, int, int> SendStock = BindStockUpdate();
        private readonly List<RowUpdate> repaint = new List<RowUpdate>();
        private GameData repaintRoom;
        private float repaintAt;

        private sealed class RowUpdate
        {
            public Data_Container Shelf;
            public int Index, PreviousProduct, Product, Units;
        }

        internal static bool IsHost(GameData game) => game && game.isServer && NetworkServer.active &&
            NetworkClient.ready && NetworkServer.localConnection?.identity &&
            NetworkServer.localConnection.identity == NetworkClient.localPlayer;

        internal bool Syncing => repaint.Count != 0;

        internal string BlockReason(GameData game)
        {
            if (!IsHost(game))
                return "一键整理仅对房主开放。";
            if (SendStock == null)
                return "当前游戏版本的货架同步方式已变更。";
            var permissions = NetworkClient.localPlayer.GetComponent<PlayerPermissions>();
            if (!permissions || !permissions.RequestRP())
                return "需要房间的补货权限。";
            var spawner = game.GetComponent<NetworkSpawner>();
            if (!spawner || spawner.isSaving)
                return "店铺正在保存或加载，请稍后整理。";
            if (Syncing)
                return "正在同步货架显示…";
            foreach (var guest in NetworkServer.connections.Values)
            {
                if (!guest.isReady || guest == NetworkServer.localConnection || !guest.identity)
                    continue;
                var player = guest.identity.GetComponent<PlayerNetwork>();
                var guestPermissions = guest.identity.GetComponent<PlayerPermissions>();
                if (player && player.equippedItem == 2)
                    return "请等访客放下调价枪，再整理全店。";
                if (player && (player.equippedItem == 1 || player.equippedItem == 9) && guestPermissions && guestPermissions.RequestRP())
                    return "请等访客放下补货箱或订单托盘，再整理全店。";
            }
            return null;
        }

        internal bool Apply(GameData game, ShelfArrangement.Move[] moves, out string error)
        {
            error = BlockReason(game);
            if (error != null)
                return false;

            var npc = NPC_Manager.Instance;
            var listing = ProductListing.Instance;
            if (!npc || !npc.shelvesOBJ || !listing || listing.productsData == null)
            {
                error = "店铺货架尚未加载完成。";
                return false;
            }

            var staged = new Dictionary<Data_Container, int[]>();
            var ready = new HashSet<ShelfArrangement.Move>();
            foreach (var move in moves)
            {
                int product = move.Item.Id;
                if (product < 0 || product >= listing.productsData.Length || !listing.productsData[product]?.productPrefab ||
                    !move.Ready(ready) ||
                    !StageShelf(npc.shelvesOBJ.transform, move.From, move.FromSlot, staged, out var from) ||
                    !StageShelf(npc.shelvesOBJ.transform, move.To, move.ToSlot, staged, out var to) ||
                    !StageMove(move, staged[from], staged[to], StoreAnalyzer.CurrentCapacity(move, to)))
                {
                    error = $"第 {move.Sequence} 项的货架、商品、数量或容量已变化。请核对后重试。";
                    return false;
                }
                ready.Add(move);
            }

            var updates = new List<RowUpdate>();
            foreach (var pair in staged)
            {
                int[] original = pair.Key.productInfoArray;
                int[] result = pair.Value;
                for (int index = 0; index < result.Length; index += 2)
                {
                    if (original[index] != result[index] || original[index + 1] != result[index + 1])
                        updates.Add(new RowUpdate { Shelf = pair.Key, Index = index, PreviousProduct = original[index],
                            Product = result[index], Units = result[index + 1] });
                }
            }
            if (ChangesEmployeeTarget(npc, updates))
            {
                error = "员工正在补货。请等员工放完受影响货位的商品，再整理全店。";
                return false;
            }

            // Keep the game's array references and commit on the main thread before sending any notifications.
            // Native NPCs and save code use these same arrays. No move can observe a half-completed transfer.
            foreach (var pair in staged)
                Array.Copy(pair.Value, pair.Key.productInfoArray, pair.Value.Length);

            var relabel = updates.FindLast(update => update.PreviousProduct != update.Product);
            bool hasGuests = NetworkServer.connections.Count > 1;
            foreach (var update in updates)
            {
                if (update.PreviousProduct >= 0 && update.PreviousProduct != update.Product)
                {
                    // ItemSpawner compares counts and does not replace models when a slot changes SKU.
                    // The host already has the final array, so detach that slot's old models directly.
                    var row = update.Shelf.transform.Find("ProductContainer").GetChild(update.Index / 2);
                    while (row.childCount != 0)
                    {
                        var model = row.GetChild(row.childCount - 1);
                        model.SetParent(null, false);
                        UnityEngine.Object.Destroy(model.gameObject);
                    }
                    if (hasGuests)
                    {
                        // Use the native empty-row update so unmodded guests also remove the old models.
                        SendStock(update.Shelf, update.Index, update.PreviousProduct, 0, update.PreviousProduct);
                        if (update.Units > 0)
                        {
                            repaint.Add(update);
                            continue;
                        }
                    }
                }
                // Only the last changed label needs to invalidate the game's whole-store price display.
                SendStock(update.Shelf, update.Index, update.Product, update.Units,
                    update == relabel ? update.PreviousProduct : update.Product);
            }

            if (Syncing)
            {
                repaintRoom = game;
                repaintAt = Time.unscaledTime + 0.6f;
            }
            return true;
        }

        private static bool ChangesEmployeeTarget(NPC_Manager npc, List<RowUpdate> updates)
        {
            if (!npc.employeeParentOBJ)
                return false;
            foreach (Transform entry in npc.employeeParentOBJ.transform)
            {
                var employee = entry.GetComponent<NPC_Info>();
                if (!employee || employee.taskPriority != 2 || employee.boxNumberOfProducts <= 0 ||
                    (employee.state != 4 && employee.state != -1) || !(employee.productAvailableArray?.Length >= 5))
                    continue;
                // The native restocker can reuse the row index between placements without checking its SKU again.
                int shelf = employee.productAvailableArray[0], row = employee.productAvailableArray[1];
                if (updates.Exists(update => update.Index == row && update.PreviousProduct != update.Product &&
                    update.Shelf.transform.GetSiblingIndex() == shelf))
                    return true;
            }
            return false;
        }

        internal void Tick(GameData game)
        {
            if (!Syncing)
                return;
            if (repaintRoom == game && IsHost(game))
            {
                if (Time.unscaledTime < repaintAt)
                    return;
                // The guest renderer destroys models at the end of its frame. Send the replacement in a later batch.
                // Use current stock in case the shop has sold or restocked any of these products since the sort.
                foreach (var update in repaint)
                {
                    var shelf = update.Shelf;
                    if (shelf && NetworkServer.spawned.TryGetValue(shelf.netId, out var identity) && identity == shelf.netIdentity &&
                        shelf.productInfoArray != null && update.Index + 1 < shelf.productInfoArray.Length)
                        SendStock(shelf, update.Index, shelf.productInfoArray[update.Index], shelf.productInfoArray[update.Index + 1],
                            update.PreviousProduct);
                }
            }
            repaint.Clear();
            repaintRoom = null;
        }

        private static bool StageShelf(Transform root, StoreSnapshot.MapItem item, int slot,
            Dictionary<Data_Container, int[]> staged, out Data_Container shelf)
        {
            if (!StoreAnalyzer.TryShelfSlot(item, slot, out shelf, out _, out _) || item.Kind != "shelf" ||
                !shelf.isServer || shelf.transform.parent != root || shelf.productInfoArray.Length != item.Slots * 2 ||
                !NetworkServer.spawned.TryGetValue(shelf.netId, out var identity) || identity != shelf.netIdentity)
                return false;
            if (staged.ContainsKey(shelf))
                return true;
            var rows = shelf.transform.Find("ProductContainer");
            if (!rows || rows.childCount * 2 != shelf.productInfoArray.Length)
                return false;
            staged.Add(shelf, (int[])shelf.productInfoArray.Clone());
            return true;
        }

        internal static bool StageMove(ShelfArrangement.Move move, int[] from, int[] to, int? capacity)
        {
            int source = (move.FromSlot - 1) * 2, target = (move.ToSlot - 1) * 2;
            int product = move.Item.Id;
            if (move.Units <= 0 || source < 0 || source + 1 >= from.Length || target < 0 || target + 1 >= to.Length ||
                (ReferenceEquals(from, to) && source == target) || from[source] != product || from[source + 1] != move.Units ||
                to[target] != move.BeforeProduct || to[target + 1] != move.BeforeUnits || move.BeforeUnits < 0 ||
                (move.BeforeUnits > 0 && move.BeforeProduct != product) || !(capacity >= (long)move.BeforeUnits + move.Units))
                return false;

            if (move.ClearSourceLabel)
                from[source] = -1;
            from[source + 1] = 0;
            to[target] = product;
            to[target + 1] += move.Units;
            return true;
        }

        private static Action<Data_Container, int, int, int, int> BindStockUpdate()
        {
            var method = AccessTools.DeclaredMethod(typeof(Data_Container), "RpcUpdateObjectOnClients",
                new[] { typeof(int), typeof(int), typeof(int), typeof(int) });
            var type = typeof(Action<Data_Container, int, int, int, int>);
            return method == null ? null : (Action<Data_Container, int, int, int, int>)Delegate.CreateDelegate(type, method, false);
        }
    }
}
