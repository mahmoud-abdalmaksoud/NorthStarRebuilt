namespace NorthStar.Api.Catalog.Http;

/// <summary>Marks responses whose ETag is the product aggregate's version.</summary>
[AttributeUsage(AttributeTargets.Method)]
public class ProductEtagAttribute : Attribute;
