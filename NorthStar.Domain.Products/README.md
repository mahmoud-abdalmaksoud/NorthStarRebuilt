# Product domain

The entities follow the existing `Product` style: sealed classes, private constructors,
static `Create` factories, private setters, validated value objects, and named methods
for state changes. The domain has no persistence or web framework dependencies.
CQRS use cases live in the [catalog application project](../NorthStar.Application.Catalog/README.md).

## Shared identity and auditing

All six entities inherit from `Common.Entity<TId>`, preserving their existing typed
IDs. The base class owns `Id`, `CreatedAt`, `UpdatedAt`, `CreatedBy`, and `UpdatedBy`,
each with a private setter. Its constructor rejects default IDs and initializes
`CreatedAt` in UTC. Domain mutations call the protected `Touch()` method to update
`UpdatedAt`. User-audit fields start null and remain unchanged by domain operations.
Activation remains part of the entities that already support it, and entity equality
continues to use object references.

`Common.IAuditableEntity` exposes audit getters and `SetCreatedBy` / `SetUpdatedBy`.
These methods are implemented explicitly, so persistence code uses the interface to
stamp user metadata. Both require nonblank user IDs and trim surrounding whitespace.
Creator assignment is immutable after its first assignment; repeating the same
case-sensitive ID is allowed. Modifier assignment records the latest supplied ID.
Neither operation changes identity, timestamps, or business state.

```csharp
// On inserting an entity, using the authenticated actor supplied by the application:
IAuditableEntity audit = product;
audit.SetCreatedBy(currentUserId);

// On saving an entity modified through its domain operations:
audit.SetUpdatedBy(currentUserId);
```

The saving application should stamp every inserted or modified entity, including
aggregate children, according to its tracked state. User-audit fields remain null until
the application supplies an actor. A review's `UserId` identifies its author and is
independent of the authenticated actor performing a save. Audit values are not inferred
from domain fields or cascaded from the aggregate root to its children.

Private parameterless entity constructors and a protected parameterless base constructor
support persistence materialization. The materializer restores inherited
identity and audit properties from storage; that constructor does not generate metadata.
This project provides the audit contract only; save interception and authentication
integration belong in a future application or infrastructure layer.

## Aggregate boundaries

- `Product` is the aggregate root for variants, images, and reviews. Create children
  with its `ProductId`, then attach them through `AddVariant`, `AddImage`, or `AddReview`.
- Child details can only be changed through `Product`. Their mutation methods are
  internal so callers outside the domain cannot bypass aggregate rules.
- `Brand` and `Category` are independent catalog entities with their own identity,
  validated names, and activation behavior. Products can assign or clear them through
  `AssignBrand` and `AssignCategory`. These references do not transfer ownership.
- Collections expose read-only wrappers. Their identities, ownership, and membership
  cannot be changed through the public collection API.

## Category hierarchy

Categories form a tree through nullable `ParentCategoryId` and `ParentCategory`
properties. A category without a parent is a root. Pass an optional parent to
`Category.Create`, or use `SetParentCategory` to move a category. Passing null makes
it a root. Descendants continue to reference the moved category through their parent.

Self-parenting and descendant-parenting are rejected before any state changes.
Assigning the same parent again is a no-op. Changing a parent updates only the moved
category's UTC timestamp; a newly created category keeps `UpdatedAt` null.

```csharp
var clothing = Category.Create(CategoryId.New(), CategoryName.From("Clothing"));
var menswear = Category.Create(CategoryId.New(), CategoryName.From("Men"), clothing);
var jackets = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), menswear);

jackets.SetParentCategory(clothing); // Move Jackets directly under Clothing.
jackets.SetParentCategory(null); // Jackets becomes a root category.
```

The catalog persistence mappings configure `ParentCategoryId` as an optional
self-referencing foreign key with `ParentCategory` as its navigation and no inverse
collection. Query categories by `ParentCategoryId` to find their children. Load the
proposed parent's complete ancestor chain before changing relationships. Identity
uniqueness, concurrent hierarchy changes, and deletion rules belong at the application
or database boundary. See the [persistence documentation](../NorthStar.Persistence.Catalog/README.md).

## Rules implemented

These rules preserve the catalog fields while keeping their validation in the domain:

- IDs must be nonempty GUIDs. Each entity has its own ID type, with `New` and `From`
  factories. Required names are trimmed, nonblank, and at most 200 characters.
- Factory and mutation boundaries revalidate value objects because a default C# struct
  can bypass its factory. Zero prices and empty optional descriptions/comments are valid.
- Prices are nonnegative and rounded to two decimal places using midpoint-to-even
  rounding. A discount cannot exceed the base price. Changing the base price cannot
  invalidate an existing discount.
- Child IDs are unique within their product. Children belonging to another product
  are rejected. Removal identifies a child by its ID, rather than its object reference.
- Variant SKUs are unique within a product and differ from the product SKU. SKU changes
  enforce the same rule. Persistence also enforces globally unique product SKUs and
  globally unique variant SKUs in separate table-level namespaces.
- Variants retain `Size`, `Color`, `VariantSKU`, `StockQuantity`, `PriceOverride`, and
  `VariantImages`. Size and color are required, trimmed, and limited to 50 and 100
  characters respectively. `ProductVariantStockQuantity` corrects the previous type-name
  typo. Stock cannot be negative; restocking and depletion require positive quantities,
  and depletion cannot exceed available stock. A null price override means no override;
  zero is a valid explicit override.
- Assign variant images with `AddVariantImage` after adding the image to the product.
  Duplicate image links are rejected. Removing an image from a product clears its links
  from all attached variants. A detached variant with images absent from the product
  cannot be reattached until it has consistent image membership.
- Image URLs must be absolute HTTP or HTTPS URLs, with a maximum length of 2048.
  Sort order cannot be negative. A product with images has exactly one primary image;
  the first image is primary by default. Removing it promotes the remaining image with
  the lowest sort order, using insertion order to break ties.
- Images retain `ImageUrl` and `IsMain`; primary selection goes through `SetPrimaryImage`.
- Reviews retain a nonblank string `UserId` and an integer `RatingValue` from 1 to 5. Comments
  are optional and limited to 500 characters. `AverageRating` is recalculated after
  adding, changing, or removing a review, rounded to two decimal places, and is zero
  when there are no reviews.
- Creation and mutation timestamps use UTC. Validation occurs before mutation so a
  rejected operation leaves state and timestamps unchanged.

## Example

```csharp
var product = Product.Create(
    ProductId.New(),
    ProductName.From("North Star jacket"),
    ProductDescription.From("Water-resistant jacket"),
    ProductPrice.From(100m),
    ProductSku.From("JACKET"));

var variant = ProductVariant.Create(
    ProductVariantId.New(), product.Id,
    ProductVariantSize.From("Large"),
    ProductVariantColor.From("Blue"),
    ProductVariantSku.From("JACKET-BLUE-L"),
    ProductVariantStockQuantity.From(10),
    ProductPrice.From(105m));

product.AddVariant(variant);
product.ChangeVariantDetails(variant.Id, variant.Size, variant.Color, variant.VariantSKU, ProductPrice.From(110m));
product.RestockVariant(variant.Id, 5);
product.ReduceVariantStock(variant.Id, 2);

var review = ProductReview.Create(
    ProductReviewId.New(), product.Id, "customer-123",
    ProductReviewRating.From(5), ProductReviewComment.From("Great fit"));

product.AddReview(review); // AverageRating is now 5.00.
product.ChangeReviewContent(review.Id, ProductReviewRating.From(4), review.Comment);
```

## API and persistence notes

`UpdateAverageRating` has been removed because a caller-supplied average could disagree
with the reviews. Use review operations instead. Existing product creation and detail
methods remain available; child removal also supports typed IDs.

EF Core mappings live in the sibling `NorthStar.Persistence.Catalog` project, with value
conversions and explicit collection backing fields. Load the aggregate state needed to
enforce its rules before invoking aggregate operations. The context preserves audit
metadata but does not stamp it automatically. Authorization for review edits belongs
in a future consuming API; the current application delivery defers authentication and authorization.

Products support `SoftDelete` and `Restore`. Deletion records UTC `DeletedAt`, sets
`IsDeleted`, deactivates the product, and retains children and SKUs. `DeletedBy` remains
nullable while user auditing is deferred. Normal product mutations reject deleted
products. Restoration clears deletion metadata and leaves the product inactive until
explicit activation. Other domain entities do not gain deletion flags.

Run the domain regression tests with `dotnet test NorthStarRebuilt.slnx`.
