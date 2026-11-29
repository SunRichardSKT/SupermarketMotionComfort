using System;
using System.Collections.Generic;
using System.Linq;
using static SupermarketMotionComfort.StoreAnalyzerData;
using static SupermarketMotionComfort.StoreSnapshot;

namespace SupermarketMotionComfort
{
    internal sealed class ShelfDimensions
    {
        public int Class;
        public float Width, Depth, Height, MinimumItemVolume;

        public int? Capacity(float itemWidth, float itemHeight, float itemDepth, bool stackable)
        {
            if (!(itemWidth > 0 && itemDepth > 0 && Width > 0 && Depth > 0) ||
                (stackable && !(itemHeight > 0 && Height > 0)))
                return null;
            return Fit(Width, itemWidth) * Fit(Depth, itemDepth) * (stackable ? Fit(Height, itemHeight) : 1);
        }

        public int? CompatibleCapacity(ProductRow item)
        {
            if (Class != item.Container || (MinimumItemVolume > 0 &&
                (!(item.Height > 0) || item.Width * item.Height * item.Depth < MinimumItemVolume)))
                return null;
            return Capacity(item.Width, item.Height, item.Depth, item.Stackable);
        }

        private static int Fit(float shelf, float item) =>
            (int)Math.Max(1d, Math.Min(100d, Math.Floor(shelf / (item * 1.1f))));
    }

    internal static class ShelfArrangement
    {
        internal enum MoveReason { Merge, Area, Family }

        internal sealed class Move
        {
            public MapItem From, To;
            public ProductRow Item;
            public int FromSlot, ToSlot, Units, BeforeProduct, BeforeUnits, Sequence;
            public string Area, Family;
            public int Trips => BoxTrips(Units, Item.BoxSize);
            public MoveReason Reason;
            public Move NeedsSource, NeedsTarget;
            public bool ClearSourceLabel;
            public bool Ready(ISet<Move> completed) =>
                (NeedsSource == null || completed.Contains(NeedsSource)) &&
                (NeedsTarget == null || completed.Contains(NeedsTarget));
        }

        internal sealed class AreaNeed
        {
            public string Area;
            public int? Container;
            public int MixedProducts, Unassigned;
        }

        internal sealed class Plan
        {
            public Move[] Moves;
            public AreaNeed[] Remaining;
            public int Shelves, UsedRows, EmptyRows, ReservedRows, Areas, UnknownProducts;
        }

        private sealed class Row
        {
            public Rack Rack;
            public int Slot, ProductId = -1, Units;
            public ProductRow Product;
            public ShelfCatalog.Category Section;
            public Move LastChange;
            public bool Kept;
        }

        private sealed class Rack
        {
            public MapItem Shelf;
            public Row[] Rows;
            public string Area;
            public int StockedProducts;
            private Dictionary<string, int> areas, families;
            private readonly Dictionary<int, int> capacities = new Dictionary<int, int>();

            public void Profile()
            {
                var distinct = Rows.Where(row => row.Units > 0).GroupBy(row => row.ProductId).Select(group => group.First()).ToArray();
                StockedProducts = distinct.Length + (Shelf.UnreadableSlots?.Length ?? 0);
                areas = distinct.Where(row => row.Section != null).GroupBy(row => row.Section.Area)
                    .ToDictionary(group => group.Key, group => group.Count());
                families = distinct.Where(row => row.Section != null).GroupBy(row => row.Section.Family)
                    .ToDictionary(group => group.Key, group => group.Count());
                var most = areas.OrderByDescending(pair => pair.Value).FirstOrDefault();
                Area = most.Value > 0 && most.Value * 3 >= StockedProducts * 2 ? most.Key : null;
            }

            public int AreaCount(string name) => areas.TryGetValue(name, out int count) ? count : 0;
            public int FamilyCount(string name) => families.TryGetValue(name, out int count) ? count : 0;

            public int Capacity(ProductRow item)
            {
                if (!capacities.TryGetValue(item.Id, out int capacity))
                    capacities[item.Id] = capacity = Shelf.ShelfShape.CompatibleCapacity(item) ?? 0;
                return capacity;
            }
        }

        internal static Plan Generate(StoreMap layout, ProductRow[] products, bool useEmptyLabels)
        {
            var byId = products.ToDictionary(item => item.Id);
            var classified = products.ToDictionary(item => item.Id, item => ShelfCatalog.Find(item));
            var racks = layout.Objects.Where(VisibleShelf).OrderBy(item => item.Id).Select(shelf =>
            {
                var rack = new Rack { Shelf = shelf };
                rack.Rows = GetRows(rack, byId, classified);
                rack.Profile();
                return rack;
            }).ToArray();
            var rows = racks.SelectMany(rack => rack.Rows).ToArray();
            var groups = racks.ToLookup(rack => rack.Shelf.ShelfShape.Class);
            var stocking = rows.Where(row => row.Units > 0).ToArray();
            var result = new Plan
            {
                Shelves = racks.Length, UsedRows = stocking.Length,
                EmptyRows = rows.Count(row => row.ProductId < 0), ReservedRows = rows.Count(row => row.ProductId >= 0 && row.Units == 0),
                UnknownProducts = stocking.Where(row => row.Section == null).Select(row => row.ProductId).Distinct().Count()
            };

            var moves = new List<Move>();
            foreach (var sku in stocking.Where(CanMove).GroupBy(row => row.ProductId))
                MergeRows(sku.ToArray(), moves);

            var sources = stocking.Where(row => CanMove(row) && row.Section != null).ToArray();
            while (Relocate(sources, groups, useEmptyLabels, moves)) { }

            foreach (var row in rows.Where(row => row.Units == 0 && row.LastChange != null))
                row.LastChange.ClearSourceLabel = true;

            var mixed = rows.Where(row => row.Units > 0 && row.Section != null && Misplaced(row))
                .GroupBy(row => (Area: row.Section.Area, Container: row.Product.Container))
                .ToDictionary(group => group.Key, group => group.Select(row => row.ProductId).Distinct().Count());
            var unassigned = products.Where(item => item.ForSale && !item.Stocked && Section(classified[item.Id]) != null)
                .GroupBy(item => (Area: classified[item.Id].Area, Container: item.Container))
                .ToDictionary(group => group.Key, group => group.Count());
            result.Remaining = mixed.Keys.Concat(unassigned.Keys).Distinct()
                .Select(key => new AreaNeed
                {
                    Area = key.Area, Container = key.Container,
                    MixedProducts = mixed.TryGetValue(key, out int count) ? count : 0,
                    Unassigned = unassigned.TryGetValue(key, out int absent) ? absent : 0
                }).OrderByDescending(need => need.MixedProducts).ThenByDescending(need => need.Unassigned)
                .ThenBy(need => need.Area, StringComparer.Ordinal).ToArray();
            result.Areas = racks.Select(rack => rack.Area).Where(area => area != null).Distinct().Count();
            result.Moves = moves.ToArray();
            return result;
        }

        private static bool VisibleShelf(MapItem shelf) => shelf.Kind == "shelf" && shelf.NetId > 0 && shelf.Slots > 0 &&
            shelf.ShelfShape != null && shelf.Position?.X != null && shelf.Position.Y != null && shelf.Position.Z != null;

        private static ShelfCatalog.Category Section(ShelfCatalog.Category category) => category?.CheckoutProxy == false ? category : null;

        private static bool CanMove(Row row) => row.Units > 0 && row.Product?.BoxSize > 0 &&
            row.Product.Container == row.Rack.Shelf.ShelfShape.Class && !row.Kept;

        private static void MergeRows(Row[] rows, List<Move> moves)
        {
            for (;;)
            {
                Row source = null, target = null;
                double best = 0;
                foreach (var from in rows.Where(CanMove).OrderBy(row => row.Units))
                {
                    foreach (var to in rows)
                    {
                        if (from == to || to.Units <= 0 || to.Rack.Capacity(from.Product) - to.Units < from.Units)
                            continue;
                        double score;
                        if (from.Rack == to.Rack)
                            score = 24 - HandlingCost(from, to);
                        else
                        {
                            if (from.Section == null || to.Rack.Area != from.Section.Area)
                                continue;
                            score = 9 + 2 * (Fit(from, to.Rack) - Fit(from, from.Rack)) - HandlingCost(from, to);
                        }
                        if (score <= best)
                            continue;
                        best = score;
                        source = from;
                        target = to;
                    }
                }
                if (source == null)
                    return;
                AddMove(moves, source, target, MoveReason.Merge);
            }
        }

        private static bool Relocate(Row[] sources, ILookup<int, Rack> groups, bool reuse, List<Move> moves)
        {
            bool changed = false;
            foreach (var source in sources.Where(CanMove).OrderByDescending(Misplaced).ThenBy(row => BoxTrips(row.Units, row.Product.BoxSize)))
            {
                if (!CanMove(source))
                    continue;
                bool wrong = Misplaced(source);
                var section = source.Section;
                Row target = null;
                MoveReason reason = MoveReason.Area;
                double best = 0;
                foreach (var rack in groups[source.Product.Container.Value])
                {
                    if (rack == source.Rack || rack.Capacity(source.Product) < source.Units)
                        continue;
                    bool dedicated = rack.Area == section.Area;
                    if (!dedicated && !(wrong && rack.StockedProducts == 0))
                        continue;
                    double extension = dedicated ? 0 : AdjacentArea(source, rack, groups);
                    if (!dedicated && extension <= 0)
                        continue;

                    // A correct display only moves within its department and to a clear family cluster.
                    int family = rack.FamilyCount(section.Family);
                    if (!wrong && (!dedicated || family < 2 || source.Rack.FamilyCount(section.Family) > 1 ||
                        Distance(source.Rack, rack) > 4.0))
                        continue;
                    var to = rack.Rows.Where(row => CanUse(row, source.ProductId, reuse))
                        .OrderBy(row => row.ProductId == source.ProductId ? 0 : row.ProductId < 0 ? 1 : 2)
                        .ThenBy(row => row.Slot).FirstOrDefault();
                    if (to == null)
                        continue;
                    double score = wrong ? 10 + (dedicated ? 5 + Fit(source, rack) : extension) : 4 + family;
                    score -= HandlingCost(source, to);
                    if (score <= best)
                        continue;
                    best = score;
                    target = to;
                    reason = wrong ? MoveReason.Area : MoveReason.Family;
                }
                if (target == null)
                    continue;
                AddMove(moves, source, target, reason);
                changed = true;
            }
            return changed;
        }

        private static bool CanUse(Row row, int product, bool reuse) =>
            row.Units == 0 && (row.ProductId < 0 || row.ProductId == product || row.LastChange != null || reuse);

        private static bool Misplaced(Row row) =>
            row.Rack.Area == null ? row.Rack.StockedProducts > 1 && row.Rack.AreaCount(row.Section.Area) == 1
                : row.Rack.Area != row.Section.Area;

        private static double Fit(Row item, Rack rack)
        {
            int area = rack.AreaCount(item.Section.Area);
            int family = rack.FamilyCount(item.Section.Family);
            return area == 0 ? 0 : 2.5 * area / rack.StockedProducts + .5 * Math.Min(3, area) + .25 * Math.Min(3, family);
        }

        private static double AdjacentArea(Row item, Rack candidate, ILookup<int, Rack> groups)
        {
            double bonus = 0;
            var related = new HashSet<int>();
            foreach (var rack in groups[candidate.Shelf.ShelfShape.Class])
            {
                double distance = Distance(rack, candidate);
                if (distance >= 5)
                    continue;
                if (rack.Area == item.Section.Area)
                    bonus = Math.Max(bonus, Fit(item, rack) * (1 - distance / 5));
                else if (rack.AreaCount(item.Section.Area) > 0)
                    foreach (var row in rack.Rows)
                        if (row.Units > 0 && row.ProductId != item.ProductId && row.Section?.Area == item.Section.Area)
                            related.Add(row.ProductId);
            }
            return bonus > 0 || related.Count < 2 ? bonus : 0.5;
        }

        private static void AddMove(List<Move> moves, Row from, Row to, MoveReason reason)
        {
            var move = new Move
            {
                From = from.Rack.Shelf, To = to.Rack.Shelf, FromSlot = from.Slot, ToSlot = to.Slot,
                Item = from.Product, Units = from.Units, BeforeProduct = to.ProductId, BeforeUnits = to.Units,
                NeedsSource = from.LastChange, NeedsTarget = to.LastChange, Sequence = moves.Count + 1,
                Area = from.Section?.Area, Family = from.Section?.Family, Reason = reason
            };
            moves.Add(move);
            to.Units += from.Units;
            to.ProductId = from.ProductId;
            to.Product = from.Product;
            to.Section = from.Section;
            to.Kept = true;
            to.LastChange = from.LastChange = move;
            from.Units = 0;
            from.Rack.Profile();
            if (from.Rack != to.Rack)
                to.Rack.Profile();
        }

        internal static bool Transferred(Move move, int fromProduct, int fromUnits, int toProduct, int toUnits,
            out int picked, out int placed)
        {
            picked = move.Units - fromUnits;
            placed = toUnits - move.BeforeUnits;
            bool sourceMatches = fromProduct == move.Item.Id || (fromProduct == -1 && fromUnits == 0);
            bool destinationMatches = toUnits > 0 ? toProduct == move.Item.Id :
                toProduct == -1 || toProduct == move.BeforeProduct || toProduct == move.Item.Id;
            return sourceMatches && destinationMatches && picked >= 0 && picked <= move.Units && placed >= 0 && placed <= picked;
        }

        private static Row[] GetRows(Rack rack, Dictionary<int, ProductRow> products, Dictionary<int, ShelfCatalog.Category> classified)
        {
            var stocked = (rack.Shelf.Stock ?? Array.Empty<StockSlot>()).ToDictionary(item => item.Slot);
            var blocked = new HashSet<int>(rack.Shelf.UnreadableSlots ?? Array.Empty<int>());
            return Enumerable.Range(1, rack.Shelf.Slots.Value).Where(slot => !blocked.Contains(slot)).Select(slot =>
            {
                var row = new Row { Rack = rack, Slot = slot };
                if (stocked.TryGetValue(slot, out var content))
                {
                    row.ProductId = content.ProductId;
                    row.Units = content.Units;
                    products.TryGetValue(content.ProductId, out row.Product);
                    if (classified.TryGetValue(content.ProductId, out var category))
                        row.Section = Section(category);
                }
                return row;
            }).ToArray();
        }

        private static int BoxTrips(int units, int boxSize) => units > 0 ? 1 + (units - 1) / Math.Max(1, boxSize) : 0;

        private static double HandlingCost(Row source, Row target) =>
            BoxTrips(source.Units, source.Product.BoxSize) * (1 + Distance(source.Rack, target.Rack) * .45) + source.Units * .01;

        private static double Distance(Rack first, Rack second)
        {
            var a = first.Shelf.Position;
            var b = second.Shelf.Position;
            double x = a.X.Value - b.X.Value;
            double y = a.Y.Value - b.Y.Value;
            double z = a.Z.Value - b.Z.Value;
            return Math.Sqrt(x * x + z * z + y * y * 4);
        }
    }
}
