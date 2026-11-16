using System.Linq.Expressions;

namespace NorthStar.Persistence.Catalog.ReadModel.Search;

internal static class ProductSearchRanking
{
    public static Expression<Func<ProductRow, int>> BuildScore(string term)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(term);

        var searchTerm = term.Trim();
        var skuTerm = searchTerm.ToUpperInvariant();

        return product =>
            product.SKU == skuTerm ? 1200 :
            product.Name == searchTerm ? 1000 :
            product.Name.StartsWith(searchTerm) ? 700 :
            product.Name.Contains(searchTerm) ? 500 :
            product.SKU.Contains(skuTerm) ? 300 :
            (product.Description != null && product.Description.Contains(searchTerm)) ? 100 : 0;
    }
}
