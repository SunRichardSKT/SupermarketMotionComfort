using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed partial class StoreAnalyzer
    {
        private sealed class DirectoryItem
        {
            public int Id, BoxSize;
            public string Name, Fixture, Area, Family;
            public bool Recipe, Proxy, Available, HasRow;
        }

        private static readonly string[] CatalogTabs = { "全部零售", "本店可订", "已分货位", "自制配方" };
        private StoreAnalyzerData directoryData;
        private DirectoryItem[] directory;
        private int catalogTab;

        private void ShelfDirectory()
        {
            var listing = ProductListing.Instance;
            if (!listing || listing.productsData == null)
            {
                GUILayout.Label("商品目录正在从游戏加载。", note);
                return;
            }
            if (directoryData != data)
            {
                directory = ReadShelfDirectory(listing);
                directoryData = data;
            }

            GUILayout.BeginHorizontal();
            int filterTab = GUILayout.Toolbar(catalogTab, CatalogTabs, GUILayout.Width(385), GUILayout.Height(31));
            if (filterTab != catalogTab)
            {
                catalogTab = filterTab;
                page = 0;
                scroll = Vector2.zero;
            }
            Search(245);
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            GUILayout.Label(catalogTab == 3 ? "自制配方按所需的专用货架显示。" :
                "按店铺陈列用途和游戏要求的架型查询。", caption);

            string query = filter.Trim();
            bool lookupById = int.TryParse(query.TrimStart('#'), out int productId);
            var visibleRows = directory.Where(row => catalogTab == 3 ? row.Recipe :
                !row.Recipe && !row.Proxy && (catalogTab == 0 || catalogTab == 1 && row.Available || catalogTab == 2 && row.HasRow))
                .Where(row => query.Length == 0 || lookupById && row.Id == productId ||
                    MatchesShelfText(row.Name, query) || MatchesShelfText(row.Area, query) ||
                    MatchesShelfText(row.Family, query) || MatchesShelfText(row.Fixture, query)).ToArray();

            CatalogLine("编号", "商品", "陈列分区 / 细类", "所需货架", "每箱", "本店", caption);
            foreach (var row in Page(visibleRows))
            {
                string status = row.Recipe ? (row.Available ? "已解锁" : "待解锁")
                    : row.HasRow ? "已有货位" : row.Available ? "可订货" : "—";
                CatalogLine($"#{row.Id:D3}", row.Name, row.Area + " / " + row.Family, row.Fixture, $"{row.BoxSize} 件", status, note);
            }
            if (visibleRows.Length == 0)
                GUILayout.Label("当前筛选没有匹配的商品。", note);
        }

        private static void CatalogLine(string id, string name, string section, string fixture, string box, string state, GUIStyle style)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(id, style, GUILayout.Width(69));
            GUILayout.Label(name, style, GUILayout.Width(232));
            GUILayout.Label(section, style, GUILayout.Width(252));
            GUILayout.Label(fixture, style, GUILayout.Width(133));
            GUILayout.Label(box, style, GUILayout.Width(78));
            GUILayout.Label(state, style, GUILayout.Width(100));
            GUILayout.EndHorizontal();
        }

        private DirectoryItem[] ReadShelfDirectory(ProductListing listing)
        {
            var snapshot = data.Products.ToDictionary(row => row.Id);
            var entries = new List<DirectoryItem>();
            for (int id = 0; id < listing.productsData.Length; id++)
            {
                var item = listing.productsData[id];
                if (item == null)
                    continue;
                int? group = listing.productGroups != null && item.productTier >= 0 && item.productTier < listing.productGroups.Length
                    ? (int?)listing.productGroups[item.productTier] : null;
                var section = ShelfCatalog.Find(id, item.productContainerClass, item.productTier, group, item.productBrand, item.maxItemsPerBox);
                snapshot.TryGetValue(id, out var inStore);
                entries.Add(new DirectoryItem
                {
                    Id = id, Name = StoreSnapshot.Local("product" + id) ?? "#" + id,
                    BoxSize = item.maxItemsPerBox, Fixture = ShelfCatalog.Fixture(item.productContainerClass), Proxy = section?.CheckoutProxy == true,
                    Area = section?.Area ?? "待归类", Family = section?.Family ?? "—",
                    Available = inStore?.ForSale == true, HasRow = inStore?.Stocked == true
                });
            }

            var factory = ManufacturingBase.Instance;
            if (factory && factory.productsData != null)
            {
                for (int id = 0; id < factory.productsData.Length; id++)
                {
                    var recipe = factory.productsData[id];
                    if (recipe == null)
                        continue;
                    var section = ShelfCatalog.FindRecipe(id, recipe.productContainerClass, recipe.linkedProductID, recipe.itemsPerBox);
                    entries.Add(new DirectoryItem
                    {
                        Id = id, Name = StoreSnapshot.Local("mfactureproduct" + id) ?? "#" + id, Recipe = true,
                        BoxSize = recipe.itemsPerBox, Fixture = ShelfCatalog.Fixture(recipe.productContainerClass, true),
                        Area = section?.Area ?? "待归类", Family = section?.Family ?? "—",
                        Available = factory.unlockedBaseProducts != null && id < factory.unlockedBaseProducts.Length && factory.unlockedBaseProducts[id]
                    });
                }
            }
            return entries.OrderBy(row => row.Area, StringComparer.CurrentCulture)
                .ThenBy(row => row.Family, StringComparer.CurrentCulture).ThenBy(row => row.Id).ToArray();
        }
    }
}
