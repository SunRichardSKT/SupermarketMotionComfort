using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
        private const double NeighborRadius = 3.5;
        private const double MinimumImprovement = 0.50;
        private static readonly Regex NameParts = new Regex(@"[\p{IsCJKUnifiedIdeographs}]{2,}|[a-z0-9]{3,}", RegexOptions.CultureInvariant);

        internal sealed class Move
        {
            public MapItem From, To;
            public ProductRow Item;
            public int FromSlot, ToSlot, Units, BeforeProduct, BeforeUnits;
            public bool Merge => BeforeProduct == Item.Id && BeforeUnits > 0;
        }

        internal sealed class Plan
        {
            public Move[] Moves;
            public int Shelves, UsedRows, EmptyRows, ReservedRows;
        }

        private sealed class Row
        {
            public MapItem Shelf;
            public int Slot, ProductId = -1, Units;
            public ProductRow Product;
            public bool Assigned;
        }

        internal static Plan Generate(StoreMap layout, ProductRow[] products, bool useEmptyLabels)
        {
            var byId = products.ToDictionary(item => item.Id);
            var shelves = layout.Objects.Where(item => item.Kind == "shelf" && item.NetId.HasValue && item.Slots > 0 && item.ShelfShape != null &&
                item.Position?.X != null && item.Position.Y != null && item.Position.Z != null).ToArray();
            var rowsByShelf = shelves.ToDictionary(shelf => shelf, shelf => GetRows(shelf, byId));
            var rows = shelves.OrderBy(shelf => shelf.Id).SelectMany(shelf => rowsByShelf[shelf]).ToArray();
            var neighbors = shelves.ToDictionary(shelf => shelf, shelf => shelves.Select(other => (Other: other, Distance: Distance(shelf, other)))
                .Where(pair => pair.Distance <= NeighborRadius)
                .OrderBy(pair => pair.Distance).ThenBy(pair => pair.Other.Id).Take(7)
                .Select(pair => (Rows: rowsByShelf[pair.Other], Weight: pair.Other == shelf ? 1.0 : 0.43 / (1 + pair.Distance * 0.35))).ToArray());
            var tokens = products.ToDictionary(item => item.Id, item => Tokens(item.Name));
            var targetRows = rows.ToLookup(row => row.Shelf.ShelfShape.Class);
            var moves = new List<Move>();
            var result = new Plan
            {
                Shelves = shelves.Length, UsedRows = rows.Count(row => row.Units > 0),
                EmptyRows = rows.Count(row => row.ProductId < 0), ReservedRows = rows.Count(row => row.ProductId >= 0 && row.Units == 0)
            };
            var sources = rows.Where(row => row.Units > 0 && row.Product?.Container != null)
                .OrderBy(row => Score(row.Shelf, row, null, neighbors, tokens))
                .ThenBy(row => row.Units).ThenBy(row => row.Shelf.Id).ThenBy(row => row.Slot).ToArray();

            foreach (var source in sources)
            {
                if (source.Assigned)
                    continue;
                double initial = Score(source.Shelf, source, null, neighbors, tokens);
                double best = MinimumImprovement;
                Row destination = null;
                foreach (var shelfRows in targetRows[source.Product.Container.Value].GroupBy(row => row.Shelf))
                {
                    var shelf = shelfRows.Key;
                    int? capacity = shelf.ShelfShape.CompatibleCapacity(source.Product);
                    if (capacity < source.Units || !capacity.HasValue)
                        continue;
                    // All candidates on one shelf share the same neighborhood, except for the destination's own slot.
                    var empty = shelfRows.Where(row => !row.Assigned && row.Units == 0 &&
                        (row.ProductId < 0 || row.ProductId == source.ProductId || useEmptyLabels))
                        .OrderBy(row => row.ProductId == source.ProductId ? 0 : row.ProductId < 0 ? 1 : 2)
                        .ThenBy(row => row.Slot).FirstOrDefault();
                    var merge = shelfRows.FirstOrDefault(row => row != source && !row.Assigned && row.Units > 0 &&
                        row.ProductId == source.ProductId && row.Units <= capacity.Value - source.Units);
                    double cost = Math.Min(1.2, Distance(source.Shelf, shelf) * 0.075);
                    foreach (var candidate in new[] { merge, empty })
                    {
                        if (candidate == null || (candidate == empty && shelf == source.Shelf))
                            continue;
                        double cohesion = Score(shelf, source, candidate, neighbors, tokens);
                        if (candidate == empty && cohesion <= 0)
                            continue;
                        double gain = candidate == merge && shelf == source.Shelf ? 2.5
                            : cohesion - initial - cost + (candidate == merge ? 2.5 : 0);
                        if (gain > best)
                        {
                            best = gain;
                            destination = candidate;
                        }
                    }
                }
                if (destination == null)
                    continue;

                moves.Add(new Move
                {
                    Item = source.Product, From = source.Shelf, FromSlot = source.Slot, To = destination.Shelf,
                    ToSlot = destination.Slot, Units = source.Units, BeforeProduct = destination.ProductId, BeforeUnits = destination.Units
                });
                source.Assigned = destination.Assigned = true;
                destination.Units += source.Units;
                destination.ProductId = source.ProductId;
                destination.Product = source.Product;
                source.Units = 0;
            }

            result.Moves = moves.ToArray();
            return result;
        }

        internal static bool Transferred(Move move, int fromProduct, int fromUnits, int toProduct, int toUnits,
            out int picked, out int placed)
        {
            picked = move.Units - fromUnits;
            placed = toUnits - move.BeforeUnits;
            bool sourceMatches = fromProduct == move.Item.Id || (fromProduct == -1 && fromUnits == 0);
            bool destinationMatches = toUnits > 0 ? toProduct == move.Item.Id : toProduct == move.BeforeProduct || toProduct == move.Item.Id;
            return sourceMatches && destinationMatches && picked >= 0 && picked <= move.Units && placed >= 0 && placed <= picked;
        }

        private static Row[] GetRows(MapItem shelf, Dictionary<int, ProductRow> products)
        {
            var stocked = (shelf.Stock ?? Array.Empty<StockSlot>()).ToDictionary(item => item.Slot);
            var blocked = new HashSet<int>(shelf.UnreadableSlots ?? Array.Empty<int>());
            return Enumerable.Range(1, shelf.Slots.Value).Where(slot => !blocked.Contains(slot)).Select(slot =>
            {
                var row = new Row { Shelf = shelf, Slot = slot };
                if (stocked.TryGetValue(slot, out var content))
                {
                    row.ProductId = content.ProductId;
                    row.Units = content.Units;
                    products.TryGetValue(content.ProductId, out row.Product);
                }
                return row;
            }).ToArray();
        }

        private static double Score(MapItem shelf, Row source, Row target,
            Dictionary<MapItem, (Row[] Rows, double Weight)[]> nearby, Dictionary<int, HashSet<string>> tokens)
        {
            double sum = 0, weight = 0;
            foreach (var neighbor in nearby[shelf])
                foreach (var row in neighbor.Rows)
                {
                    if (row.Units <= 0 || row == source || row == target || row.Product == null)
                        continue;
                    sum += Affinity(source.Product, row.Product, tokens) * neighbor.Weight;
                    weight += neighbor.Weight;
                }
            return sum / Math.Sqrt(Math.Max(1, weight));
        }

        private static double Affinity(ProductRow first, ProductRow second, Dictionary<int, HashSet<string>> tokens)
        {
            if (first.Id == second.Id)
                return 4;
            if (first.Group == null || first.Group != second.Group)
                return -0.65;
            double score = 1.25;
            if (first.Tier.HasValue && first.Tier == second.Tier)
                score += 0.45;
            if (!string.IsNullOrWhiteSpace(first.Brand) && string.Equals(first.Brand, second.Brand, StringComparison.OrdinalIgnoreCase))
                score += 0.55;
            var left = tokens[first.Id];
            var right = tokens[second.Id];
            if (left.Count > 0 && right.Count > 0)
                score += 2.0 * left.Count(right.Contains) / Math.Min(left.Count, right.Count);
            return score;
        }

        private static HashSet<string> Tokens(string name)
        {
            var tokens = new HashSet<string>();
            foreach (Match match in NameParts.Matches((name ?? "").ToLowerInvariant()))
            {
                string part = match.Value;
                if (part[0] >= '\u4e00' && part[0] <= '\u9fff')
                {
                    for (int i = 0; i < part.Length - 1; i++)
                        tokens.Add(part.Substring(i, 2));
                }
                else
                    tokens.Add(part);
            }
            return tokens;
        }

        private static double Distance(MapItem first, MapItem second)
        {
            double x = first.Position.X.Value - second.Position.X.Value;
            double y = first.Position.Y.Value - second.Position.Y.Value;
            double z = first.Position.Z.Value - second.Position.Z.Value;
            return Math.Sqrt(x * x + z * z + y * y * 4);
        }
    }
}
