using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using HutongGames.PlayMaker;
using Mirror;
using StarterAssets;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed class AnalyzerPricing
    {
        internal sealed class Change
        {
            public int Id;
            public long Old, New;
            public float Market;
            public string Name;
        }

        private static readonly System.Reflection.FieldInfo Input = AccessTools.Field(typeof(PricingMachine), "basefloatString");
        private static readonly System.Reflection.FieldInfo Generating = AccessTools.Field(typeof(PricingMachine), "generating");
        private static bool modalInputPatched;
        private readonly List<Change> last = new List<Change>();
        private readonly List<Change> applied = new List<Change>();
        private Queue<Change> remaining;
        private Change waiting;
        private PricingMachine machine;
        private GameData room, historyRoom;
        private bool undo, requiresBatch;
        private int skipped;
        private float sentAt, nextAt;
        public string Status { get; private set; } = "";
        public bool Busy => remaining != null;
        public bool CanUndo => last.Count > 0 && historyRoom && historyRoom == GameData.Instance;
        public Change[] UndoPreview => !CanUndo ? Array.Empty<Change>() : last.Select(item => new Change
        {
            Id = item.Id, Old = item.New, New = item.Old, Market = item.Market, Name = item.Name
        }).ToArray();

        public static void Install(Harmony harmony)
        {
            var nativeInput = AccessTools.DeclaredMethod(typeof(PricingMachine), "NumpadSetPricing");
            if (nativeInput == null)
                return;
            harmony.Patch(nativeInput, prefix: new HarmonyMethod(typeof(AnalyzerPricing), nameof(AllowNativeInput)));
            modalInputPatched = true;
        }

        private static bool AllowNativeInput() => !StoreAnalyzer.IsOpen;

        public static PricingMachine OpenMachine()
        {
            return UnityEngine.Object.FindObjectsByType<PricingMachine>(FindObjectsSortMode.None)
                .FirstOrDefault(tool => tool.isActiveAndEnabled && tool.canvasOBJ && tool.canvasOBJ.activeInHierarchy);
        }

        public static string BlockReason(PricingMachine tool, bool moreThanOne)
        {
            var store = GameData.Instance;
            var player = FirstPersonController.Instance;
            if (!NetworkClient.ready || !store || !store.netIdentity || !player)
                return "请先进入店铺。";
            var permission = player.GetComponent<PlayerPermissions>();
            if (!store.isServer && (!permission || !permission.RequestMP()))
                return "当前房间未授予管理权限，建议价仍可查看。";
            if (!tool || !tool.isActiveAndEnabled || !tool.canvasOBJ || !tool.canvasOBJ.activeInHierarchy)
                return "请在游戏里打开中央定价机，再按 F7 进入面板。";
            if (!modalInputPatched || Input == null || Generating == null || (bool)Generating.GetValue(tool))
                return "定价机尚未准备好。";
            if (moreThanOne && (!tool.setAllPricesButtonOBJ || !tool.setAllPricesButtonOBJ.activeInHierarchy))
                return "批量改价需要原生定价机升级。可以先勾选一个商品。";
            return null;
        }

        public void Start(IEnumerable<Change> changes, bool isUndo, PricingMachine tool)
        {
            if (Busy)
                return;
            if (isUndo && !CanUndo)
                return;
            var plan = isUndo ? UndoPreview : changes.ToArray();
            if (plan.Length == 0)
                return;

            requiresBatch = plan.Length > 1;
            string reason = BlockReason(tool, requiresBatch);
            if (reason != null)
            {
                Status = reason;
                return;
            }
            room = GameData.Instance;
            machine = tool;
            undo = isUndo;
            skipped = 0;
            applied.Clear();
            remaining = new Queue<Change>(plan);
            nextAt = Time.unscaledTime;
            Status = "正在执行，等待游戏确认。";
        }

        public void Tick()
        {
            if (!Busy)
                return;
            string blocker = BlockReason(machine, requiresBatch);
            if (room != GameData.Instance || blocker != null)
            {
                Finish("连接或权限已变化，操作停止。");
                return;
            }
            var listing = ProductListing.Instance;
            if (!listing)
            {
                Finish("商品资料不可用，操作停止。");
                return;
            }
            if (waiting != null)
            {
                if (Price(listing, waiting.Id) == waiting.New)
                {
                    applied.Add(waiting);
                    waiting = null;
                    nextAt = Time.unscaledTime + 0.25f;
                }
                else if (Time.unscaledTime - sentAt > 4f)
                    Finish("有一项未收到确认，已停止后续改价。");
                return;
            }
            if (remaining.Count == 0)
            {
                Finish("操作完成。");
                return;
            }
            if (Time.unscaledTime < nextAt)
                return;

            var change = remaining.Dequeue();
            float? basis = Market(listing, change.Id);
            if (Price(listing, change.Id) != change.Old || !basis.HasValue || (!undo && basis.Value != change.Market) ||
                listing.availableProducts == null || !listing.availableProducts.Contains(change.Id) || change.New < 0)
            {
                skipped++;
                return;
            }
            var row = FindProductRow(machine, change.Id);
            if (!row)
            {
                skipped++;
                return;
            }
            try
            {
                machine.ShowPriceInfo(change.Id, row.gameObject);
                Input.SetValue(machine, (change.New / 100m).ToString("0.00", CultureInfo.CurrentCulture));
                try { machine.NumberAccept(); }
                finally { Input.SetValue(machine, ""); }
                waiting = change;
                sentAt = Time.unscaledTime;
                Status = "正在等待 " + change.Name + " 的游戏回传。";
            }
            catch (Exception)
            {
                Finish("定价机未完成操作，已停止。");
                throw;
            }
        }

        public void Stop()
        {
            if (Busy)
            {
                var listing = ProductListing.Instance;
                if (waiting != null && listing && Price(listing, waiting.Id) == waiting.New)
                    applied.Add(waiting);
                Finish("已停止。进行中的一项可能仍会收到游戏回传。");
            }
        }

        private void Finish(string reason)
        {
            if (undo)
            {
                var restored = new HashSet<int>(applied.Select(item => item.Id));
                last.RemoveAll(item => restored.Contains(item.Id));
            }
            else if (applied.Count > 0)
            {
                last.Clear();
                last.AddRange(applied);
                historyRoom = room;
            }
            remaining = null;
            waiting = null;
            machine = null;
            Status = $"{reason} 已确认 {applied.Count} 项，跳过 {skipped} 项。";
        }

        private static Transform FindProductRow(PricingMachine tool, int id)
        {
            if (!tool.UIproductsContainer)
                return null;
            foreach (Transform item in tool.UIproductsContainer.transform)
            {
                var button = item.Find("SelectionButton");
                var flow = button ? button.GetComponent<PlayMakerFSM>() : null;
                if (flow && flow.FsmVariables.FindFsmInt("ProductID")?.Value == id)
                    return item;
            }
            return null;
        }

        private static long? Price(ProductListing listing, int id) =>
            listing.productPlayerPricing != null && id >= 0 && id < listing.productPlayerPricing.Length
                ? StoreAnalyzerData.PriceCents(listing.productPlayerPricing[id]) : null;

        private static float? Market(ProductListing listing, int id)
        {
            if (listing.productsData == null || id < 0 || id >= listing.productsData.Length || listing.tierInflation == null)
                return null;
            var data = listing.productsData[id];
            return data != null && data.productTier >= 0 && data.productTier < listing.tierInflation.Length
                ? (float?)(data.basePricePerUnit * listing.tierInflation[data.productTier]) : null;
        }
    }
}
