using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using static SupermarketMotionComfort.StoreAnalyzerData;

namespace SupermarketMotionComfort
{
    internal static class ShelfCatalog
    {
        private static readonly char[] Columns = { '\t' };
        internal sealed class Category
        {
            public readonly string Area, Family;
            public readonly bool CheckoutProxy;

            public Category(string area, string family, bool checkoutProxy = false)
            {
                Area = area;
                Family = family;
                CheckoutProxy = checkoutProxy;
            }
        }

        private sealed class Definition
        {
            public int Container, Tier, Group, BoxSize, Linked;
            public uint Brand;
            public Category Section;
        }

        private sealed class Definitions
        {
            public readonly Dictionary<int, Definition> Products = new Dictionary<int, Definition>();
            public readonly Dictionary<int, Definition> Recipes = new Dictionary<int, Definition>();
        }

        private static readonly Lazy<Definitions> Indexed = new Lazy<Definitions>(Read);

        internal static Category Find(ProductRow item) =>
            Find(item.Id, item.Container, item.Tier, item.Group, item.Brand, item.BoxSize);

        internal static Category Find(int id, int? container, int? tier, int? group, string brand, int boxSize)
        {
            if (!Indexed.Value.Products.TryGetValue(id, out var record) ||
                record.Container != container || record.Tier != tier || record.Group != group ||
                record.BoxSize != boxSize || record.Brand != BrandKey(brand))
                return null;
            return record.Section;
        }

        internal static Category FindRecipe(int id, int container, int linked, int boxSize)
        {
            if (!Indexed.Value.Recipes.TryGetValue(id, out var record) ||
                record.Container != container || record.Linked != linked || record.BoxSize != boxSize)
                return null;
            return record.Section;
        }

        internal static string Fixture(int? container, bool recipe = false)
        {
            if (recipe)
                return container == 0 ? "自制品货架" : container == 1 ? "自制品冰箱" : "未知架型";
            switch (container)
            {
                case 0: return "常温货架";
                case 1: return "冷藏柜";
                case 2: return "冷冻柜";
                case 3: return "蔬果架";
                case 4: return "钉板架";
                default: return "未知架型";
            }
        }

        private static uint BrandKey(string brand)
        {
            uint key = 2166136261;
            foreach (char symbol in brand ?? string.Empty)
                key = unchecked((key ^ symbol) * 16777619);
            return key;
        }

        private static Definitions Read()
        {
            const string resource = "SupermarketMotionComfort.ProductSections.tsv";
            var catalog = new Definitions();
            using (var stream = typeof(ShelfCatalog).Assembly.GetManifestResourceStream(resource))
            using (var reader = new StreamReader(stream ?? throw new InvalidDataException(resource)))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0 || line[0] == '#')
                        continue;
                    var fields = line.Split(Columns, StringSplitOptions.None);
                    int id = Integer(fields[1]);
                    if (fields[0] == "F")
                    {
                        catalog.Recipes.Add(id, new Definition
                        {
                            Container = Integer(fields[2]), Linked = Integer(fields[3]), BoxSize = Integer(fields[4]),
                            Section = new Category(fields[5], fields[6])
                        });
                    }
                    else
                    {
                        catalog.Products.Add(id, new Definition
                        {
                            Container = Integer(fields[2]), Tier = Integer(fields[3]), Group = Integer(fields[4]),
                            Brand = uint.Parse(fields[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                            BoxSize = Integer(fields[6]), Section = new Category(fields[7], fields[8], fields[0] == "P")
                        });
                    }
                }
            }
            return catalog;
        }

        private static int Integer(string text) => int.Parse(text, CultureInfo.InvariantCulture);
    }
}
