using System;
using System.Collections.Generic;
using System.Text;
using Xunit;
using NorthStar.Persistence.Catalog.ReadModel.Search;
using NorthStar.Persistence.Catalog.ReadModel;
using FluentAssertions;
namespace NorthStar.Persistence.Catalog.Tests
{
    public class ProductSearchRankingTests
    {
        private readonly Func<ProductRow, int> _score;

        public ProductSearchRankingTests()
        {
            _score = ProductSearchRanking
                .BuildScore("iPhone 17 Pro")
                .Compile();
        }

        [Theory]
        [InlineData("Samsung", "IPHONE 17 PRO", "", 1200)]
        [InlineData("iPhone 17 Pro", "OTHER-1", "", 1000)]
        [InlineData("iPhone 17 Pro Max", "OTHER-2", "", 700)]
        [InlineData("Apple iPhone 17 Pro Case", "OTHER-3", "", 500)]
        [InlineData("Samsung", "OTHER-4", "iPhone 17 Pro", 100)]
        [InlineData("Samsung", "OTHER-5", "Android phone", 0)]
        public void BuildScore_ShouldReturnExpectedScore(
            string name,
            string sku,
            string description,
            int expectedScore)
        {
            // Arrange
            var product = CreateProduct(name, sku, description);

            // Act
            var actualScore = _score(product);

            // Assert
            actualScore.Should().Be(expectedScore);
        }

        private static ProductRow CreateProduct(
            string name,
            string sku,
            string description)
        {
            return new ProductRow
            {
                Id = Guid.NewGuid(),
                Name = name,
                SKU = sku,
                Description = description

                // Initialize other required properties.
            };
        }
    }
}
