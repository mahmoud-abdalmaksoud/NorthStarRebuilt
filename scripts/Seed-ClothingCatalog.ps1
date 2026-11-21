[CmdletBinding()]
param(
    [uri]$BaseUri = 'http://localhost:5212',
    [string]$AdminToken = $env:NORTHSTAR_CATALOG_ADMIN_TOKEN,
    [switch]$VerifyImageUrls
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$BaseUri.IsLoopback -or $BaseUri.Scheme -notin @('http', 'https')) {
    throw 'This development seed requires a local HTTP(S) API.'
}
if ([string]::IsNullOrWhiteSpace($AdminToken)) {
    throw 'Set NORTHSTAR_CATALOG_ADMIN_TOKEN to an Admin access token from this API.'
}
$root = $BaseUri.AbsoluteUri.TrimEnd('/')
$script:Mutations = 0

function Invoke-Catalog {
    param([string]$Method, [string]$Path, $Body = $null, [string]$Version = '')
    $request = @{ Method = $Method; Uri = "$root$Path"; TimeoutSec = 60; ErrorAction = 'Stop' }
    $headers = @{}
    if ($Path.StartsWith('/api/catalog/admin', [StringComparison]::Ordinal)) {
        $headers.Authorization = 'Bearer ' + $AdminToken.Trim()
    }
    if ($null -ne $Body) {
        $request.Body = ConvertTo-Json -InputObject $Body -Depth 10 -Compress
        $request.ContentType = 'application/json; charset=utf-8'
    }
    if ($Version) { $headers['If-Match'] = '"' + $Version + '"' }
    if ($headers.Count -gt 0) { $request.Headers = $headers }
    try {
        $response = Invoke-RestMethod @request
        if ($Method -ne 'GET') { $script:Mutations++ }
        return $response
    }
    catch {
        $details = if ($null -ne $_.ErrorDetails) { $_.ErrorDetails.Message } else { '' }
        throw "$Method $Path failed: $($_.Exception.Message) $details"
    }
}

function Get-LookupMap {
    param([string]$Kind, [string[]]$Names)
    $map = @{}
    foreach ($row in @(Invoke-Catalog GET "/api/catalog/$Kind")) {
        if ($row.Name -notin $Names -or $map.ContainsKey($row.Name)) {
            throw "Unexpected or duplicate $Kind in the target database. Use the dedicated seed database."
        }
        $map[$row.Name] = $row.Id
    }
    foreach ($name in $Names) {
        if (!$map.ContainsKey($name)) {
            $row = Invoke-Catalog POST "/api/catalog/admin/$Kind" @{ name = $name }
            $map[$name] = $row.Id
        }
    }
    return $map
}

# These are representative demo photographs, not photos of the fictional brands.
# Sources: https://github.com/keikaavousi/fake-store-api/tree/master/public/img
# and https://dummyjson.com/products
$photo = 'https://cdn.dummyjson.com/product-images'
$fake = 'https://raw.githubusercontent.com/keikaavousi/fake-store-api/master/public/img'
$catalog = @(
    @{ Category = 'T-Shirts'; Item = 'Cotton Crew T-Shirt'; Audience = 'Unisex'; Material = 'breathable cotton jersey'; Price = 349; Images = @("$fake/61pHAEJ4NML._AC_UX679_.jpg", "$fake/51eg55uWmdL._AC_UX679_.jpg") },
    @{ Category = 'Casual Shirts'; Item = 'Short Sleeve Shirt'; Audience = 'Men'; Material = 'lightweight cotton poplin'; Price = 699; Images = @("$photo/mens-shirts/man-short-sleeve-shirt/1.webp", "$photo/mens-shirts/man-short-sleeve-shirt/2.webp") },
    @{ Category = 'Check Shirts'; Item = 'Check Overshirt'; Audience = 'Unisex'; Material = 'soft woven cotton'; Price = 849; Images = @("$photo/mens-shirts/blue-&-black-check-shirt/1.webp", "$photo/mens-shirts/blue-&-black-check-shirt/2.webp") },
    @{ Category = 'Henleys'; Item = 'Long Sleeve Henley'; Audience = 'Men'; Material = 'soft cotton blend jersey'; Price = 549; Images = @("$fake/71-3HjGNDUL._AC_SY879._SX._UX._SY._UY_.jpg", "$fake/71YXzeOuslL._AC_UY879_.jpg") },
    @{ Category = 'Day Dresses'; Item = 'Printed Midi Dress'; Audience = 'Women'; Material = 'lightweight woven viscose'; Price = 1099; Images = @("$photo/womens-dresses/dress-pea/1.webp", "$photo/womens-dresses/dress-pea/2.webp") },
    @{ Category = 'Eveningwear'; Item = 'Evening Maxi Gown'; Audience = 'Women'; Material = 'smooth satin blend'; Price = 2299; Images = @("$photo/womens-dresses/black-women's-gown/1.webp", "$photo/womens-dresses/black-women's-gown/2.webp") },
    @{ Category = 'Skirt Sets'; Item = 'Coordinated Skirt Set'; Audience = 'Women'; Material = 'structured stretch blend'; Price = 1399; Images = @("$photo/womens-dresses/corset-with-black-skirt/1.webp", "$photo/womens-dresses/corset-with-black-skirt/2.webp") },
    @{ Category = 'Tunic Dresses'; Item = 'Relaxed Tunic Dress'; Audience = 'Women'; Material = 'soft woven cotton blend'; Price = 949; Images = @("$photo/tops/gray-dress/1.webp", "$photo/tops/gray-dress/2.webp") },
    @{ Category = 'Jackets'; Item = 'Everyday Layering Jacket'; Audience = 'Unisex'; Material = 'durable lined cotton twill'; Price = 1799; Images = @("$fake/71li-ujtlUL._AC_UX679_.jpg", "$fake/81XH0e8fefL._AC_UY879_.jpg") },
    @{ Category = 'Rainwear'; Item = 'Hooded Rain Jacket'; Audience = 'Unisex'; Material = 'lightweight weather resistant polyester'; Price = 1999; Images = @("$fake/71HblAHs5xL._AC_UY879_-2.jpg", "$fake/51Y5NI-I5jL._AC_UX679_.jpg") }
)
$brands = @('Nile Thread', 'Cairo Loom', 'Delta Studio', 'Sandstone Wear', 'Palm Avenue',
    'Atlas Stitch', 'Dune Collective', 'Cotton Harbour', 'Olive Lane', 'Linen District')
$styles = @('Essential', 'Heritage', 'Weekend', 'City', 'Signature', 'Everyday', 'Coastal', 'Modern', 'Classic', 'Studio')
$colors = @('Black', 'Navy', 'Cream', 'Olive', 'Burgundy', 'Stone')
$sizes = @('S', 'M', 'L')
$ratings = @(5, 4, 5, 3, 4, 5, 2, 5, 4, 1)
$comments = @{
    1 = @('The fit was uncomfortable and the finish fell short of my expectations.', 'The fabric felt rougher than expected. I would choose another style next time.')
    2 = @('The sizing runs small, and the seams could be neater.', 'The colour is nice, but the material was thinner than I wanted.')
    3 = @('A reasonable everyday option, although the fit could be better.', 'The style looks good, but the fabric creases quite easily.')
    4 = @('Comfortable to wear with tidy stitching. The fit is slightly relaxed.', 'Good quality for the price in EGP. The colour goes well with my wardrobe.')
    5 = @('The fabric feels lovely and the fit is just right. Very happy with it.', 'Neat finishing and a comfortable fit. It has become a favourite in my wardrobe.')
}

# Serialize local seed runs. HTTP writes still enforce each product's current ETag.
$mutex = New-Object System.Threading.Mutex($false, 'Local\NorthStarClothingCatalogSeed')
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) }
    catch [System.Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Another clothing catalog seed is running.' }

    $products = Invoke-Catalog GET '/api/catalog/admin/products?pageSize=100'
    $deleted = Invoke-Catalog GET '/api/catalog/admin/products/deleted?pageSize=1'
    $expectedSkus = @(1..100 | ForEach-Object { 'NS-CLOTH-{0:D3}' -f $_ })
    if ($products.TotalCount -gt 100 -or $deleted.TotalCount -gt 0) {
        throw 'The target contains unrelated or deleted products. Use the dedicated seed database.'
    }
    $productMap = @{}
    foreach ($product in $products.Items) {
        if ($product.SKU -notin $expectedSkus) { throw "Unexpected product SKU $($product.SKU). No products will be deleted." }
        $productMap[$product.SKU] = $product.Id
    }

    if ($VerifyImageUrls) {
        foreach ($url in @($catalog | ForEach-Object { $_.Images } | Sort-Object -Unique)) {
            $head = Invoke-WebRequest -Uri $url -Method Head -UseBasicParsing -TimeoutSec 30
            if ($head.Headers['Content-Type'] -notlike 'image/*') { throw "Not an image: $url" }
        }
        Write-Host 'Public image URLs verified.'
    }

    $brandMap = Get-LookupMap 'brands' $brands
    $categoryMap = Get-LookupMap 'categories' @($catalog | ForEach-Object { $_.Category })

    for ($i = 0; $i -lt 100; $i++) {
        $group = $catalog[[int][math]::Floor($i / 10)]
        $styleIndex = $i % 10
        $brand = $brands[$styleIndex]
        $name = "$brand $($styles[$styleIndex]) $($group.Item)"
        $sku = $expectedSkus[$i]
        $price = [decimal]($group.Price + $styleIndex * 35)
        if (!$productMap.ContainsKey($sku)) {
            $body = @{
                name = $name; sku = $sku; basePrice = $price
                description = "$($group.Audience) clothing in $($group.Material). $($styles[$styleIndex]) styling with an easy everyday fit. Available in three sizes and two colours. All prices are in EGP. Fictional demonstration product; photos are representative."
                discountPrice = $(if ($i % 4 -eq 0) { [math]::Round($price * [decimal]0.85, 2) } else { $null })
                isFeatured = ($i % 7 -eq 0); brandId = $brandMap[$brand]; categoryId = $categoryMap[$group.Category]
            }
            $created = Invoke-Catalog POST '/api/catalog/admin/products' $body
            $productMap[$sku] = $created.ProductId
        }
        $path = '/api/catalog/admin/products/' + $productMap[$sku]
        $detail = Invoke-Catalog GET $path
        $version = $detail.Version
        if (!$detail.IsActive) { throw "$sku is inactive. Resolve the edited seed data before resuming." }

        $imageMap = @{}
        foreach ($image in $detail.Images) {
            if ($image.ImageUrl -notin $group.Images -or $imageMap.ContainsKey($image.ImageUrl)) { throw "Unexpected image on $sku." }
            $imageMap[$image.ImageUrl] = $image.Id
        }
        for ($p = 0; $p -lt 2; $p++) {
            $url = $group.Images[$p]
            if (!$imageMap.ContainsKey($url)) {
                $receipt = Invoke-Catalog POST "$path/images" @{ imageUrl = $url; sortOrder = $p; makePrimary = ($p -eq 0) } $version
                $version = $receipt.Version
                $imageMap[$url] = $receipt.ResourceId
            }
        }

        $variantMap = @{}
        $expectedVariants = @(0..5 | ForEach-Object { "$sku-V$_" })
        foreach ($variant in $detail.Variants) {
            if ($variant.VariantSKU -notin $expectedVariants) { throw "Unexpected variant on $sku." }
            $variantMap[$variant.VariantSKU] = $variant
        }
        for ($v = 0; $v -lt 6; $v++) {
            $variantSku = $expectedVariants[$v]
            $photoIndex = [int][math]::Floor($v / 3)
            if (!$variantMap.ContainsKey($variantSku)) {
                $receipt = Invoke-Catalog POST "$path/variants" @{
                    size = $sizes[$v % 3]; color = $colors[($styleIndex + $photoIndex) % $colors.Count]
                    variantSKU = $variantSku; stockQuantity = $(if (($i + $v) % 13 -eq 0) { 0 } else { 3 + (($i * 7 + $v * 11) % 48) })
                    priceOverride = $(if ($v -eq 5 -and $i % 5 -eq 0) { $price + 50 } else { $null })
                } $version
                $version = $receipt.Version
                $variantMap[$variantSku] = [pscustomobject]@{ Id = $receipt.ResourceId; ImageIds = @() }
            }
            $variant = $variantMap[$variantSku]
            $imageId = $imageMap[$group.Images[$photoIndex]]
            if ($imageId -notin $variant.ImageIds) {
                $receipt = Invoke-Catalog PUT "$path/variants/$($variant.Id)/images/$imageId" $null $version
                $version = $receipt.Version
            }
        }

        $reviewPage = Invoke-Catalog GET "$path/reviews?pageSize=100"
        $reviewMap = @{}
        $reviewCount = 1 + ($i % 5) # Twenty cycles of 1+2+3+4+5 = exactly 300 reviews.
        $expectedAuthors = @(0..($reviewCount - 1) | ForEach-Object { 'seed-clothing-reviewer-{0:D4}-{1}' -f ($i + 1), $_ })
        if ($reviewPage.Reviews.TotalCount -gt $reviewCount) { throw "Unexpected extra reviews on $sku." }
        foreach ($review in $reviewPage.Reviews.Items) {
            if ($review.UserId -notin $expectedAuthors -or $reviewMap.ContainsKey($review.UserId)) { throw "Unexpected or duplicate reviewer on $sku." }
            $reviewMap[$review.UserId] = $review
        }
        for ($r = 0; $r -lt $reviewCount; $r++) {
            $author = $expectedAuthors[$r]
            $rating = $ratings[($i * 3 + $r * 7) % $ratings.Count]
            $comment = "$($comments[$rating][($i + $r) % 2]) Tried the $($styles[$styleIndex].ToLowerInvariant()) $($group.Item.ToLowerInvariant())."
            if (!$reviewMap.ContainsKey($author)) {
                $receipt = Invoke-Catalog POST "$path/reviews" @{ userId = $author; rating = $rating; comment = $comment } $version
                $version = $receipt.Version
            }
            elseif ($reviewMap[$author].Rating -ne $rating -or $reviewMap[$author].Comment -ne $comment) {
                throw "An existing synthetic review on $sku was edited. No review will be overwritten."
            }
        }
        if (($i + 1) % 10 -eq 0) { Write-Host "Seeded/checked $($i + 1)/100 products." }
    }

    $totals = [ordered]@{ Products = 0; ProductReviews = 0; Brands = 0; Categories = 0; ProductVariants = 0; ProductImages = 0; ProductVariantImages = 0 }
    $final = Invoke-Catalog GET '/api/catalog/products?pageSize=100'
    $totals.Products = $final.TotalCount
    $totals.Brands = @(Invoke-Catalog GET '/api/catalog/brands').Count
    $totals.Categories = @(Invoke-Catalog GET '/api/catalog/categories').Count
    foreach ($product in $final.Items) {
        $detail = Invoke-Catalog GET "/api/catalog/admin/products/$($product.Id)"
        $reviews = Invoke-Catalog GET "/api/catalog/admin/products/$($product.Id)/reviews?pageSize=100"
        $totals.ProductReviews += $reviews.Reviews.TotalCount
        $totals.ProductVariants += @($detail.Variants).Count
        $totals.ProductImages += @($detail.Images).Count
        if (@($detail.Images | Where-Object { $_.IsMain }).Count -ne 1) { throw "Primary image missing on $($product.SKU)." }
        foreach ($variant in $detail.Variants) { $totals.ProductVariantImages += @($variant.ImageIds).Count }
        $average = [math]::Round([decimal](($reviews.Reviews.Items | Measure-Object -Property Rating -Average).Average), 2)
        if ($detail.ReviewCount -ne $reviews.Reviews.TotalCount -or $detail.AverageRating -ne $average) { throw "Review aggregate mismatch on $($product.SKU)." }
    }
    $expected = @{ Products = 100; ProductReviews = 300; Brands = 10; Categories = 10; ProductVariants = 600; ProductImages = 200; ProductVariantImages = 600 }
    foreach ($table in $expected.Keys) {
        if ($totals[$table] -ne $expected[$table]) { throw "$table count is $($totals[$table]); expected $($expected[$table])." }
    }
    [pscustomobject]@{ Currency = 'EGP'; Counts = [pscustomobject]$totals; HttpMutations = $script:Mutations }
}
finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
