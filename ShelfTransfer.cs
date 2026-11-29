using System;
using HarmonyLib;

namespace SupermarketMotionComfort
{
    internal sealed class ShelfTransfer
    {
        private const float ReplyTimeout = 4f;
        private static ShelfTransfer active;
        private uint shelf;
        private int slot, product, count;
        private float deadline, nextAction;
        private bool unconfirmed;

        public bool Ready { get; private set; }
        public bool Waiting { get; private set; }
        public bool Paused { get; private set; }

        public void Install(Harmony harmony)
        {
            var update = AccessTools.DeclaredMethod(typeof(Data_Container),
                "UserCode_RpcUpdateObjectOnClients__Int32__Int32__Int32__Int32");
            if (update == null)
                return;
            harmony.Patch(update, postfix: new HarmonyMethod(typeof(ShelfTransfer), nameof(AfterShelfUpdate)));
            active = this;
            Ready = true;
        }

        private static void AfterShelfUpdate(Data_Container __instance, int __0, int __1, int __2)
        {
            if (active?.unconfirmed == true)
                active.Observe(__instance.netId, __0, __1, __2);
        }

        internal void Observe(uint shelfId, int index, int productId, int units)
        {
            if (!unconfirmed || shelfId != shelf || index != slot)
                return;
            unconfirmed = false;
            if (!Waiting)
                return;
            Waiting = false;
            Paused = productId != product || units != count;
        }

        public bool IsStockConfirmed(uint? shelfId, int slotNumber) =>
            !unconfirmed || shelfId != shelf || (slotNumber - 1) * 2 != slot;

        public bool CanStart(float now) => Ready && !Waiting && !Paused && now >= nextAction;

        internal void Begin(uint shelfId, int index, int productId, int units, float now, bool highLatency)
        {
            shelf = shelfId;
            slot = index;
            product = productId;
            count = units;
            deadline = now + ReplyTimeout;
            nextAction = now + (highLatency ? 0.85f : 0.15f);
            Waiting = unconfirmed = true;
        }

        public void DidNotSend() { Waiting = unconfirmed = false; }
        public void Pause() { Waiting = false; Paused = true; }

        public void Tick(float now)
        {
            if (Waiting && now >= deadline)
                Pause();
        }

        public void Reset()
        {
            Waiting = Paused = unconfirmed = false;
            nextAction = 0;
        }

        internal static int UnitsForAction(bool pickup, bool highLatency, int sourceUnits, int space,
            int boxCount, int boxSize, int expectedInBox, int boxProduct, int wantedProduct)
        {
            if (expectedInBox < 0 || boxCount < expectedInBox || boxSize <= 0 || boxCount > boxSize ||
                (boxCount > 0 && boxProduct != wantedProduct))
                return 0;
            int batchLimit = highLatency ? 5 : 1;
            int nativeBatch = Math.Min(batchLimit, pickup
                ? Math.Min(Math.Max(0, sourceUnits), boxSize - boxCount)
                : Math.Min(boxCount, Math.Max(0, space)));
            // A mixed box can only deliver whole native batches unless the target fills exactly.
            int afterPickup = expectedInBox + nativeBatch;
            if (pickup && boxCount > expectedInBox && space > afterPickup && afterPickup % batchLimit != 0)
                return 0;
            // The native drop takes a whole batch. Leave any pre-existing units in the box.
            return pickup || nativeBatch <= expectedInBox ? nativeBatch : 0;
        }
    }
}
