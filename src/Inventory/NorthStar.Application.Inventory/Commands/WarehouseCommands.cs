using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Application.Inventory.Commands;

public sealed record CreateWarehouseCommand(
    string Code,
    string Name,
    string AddressLine,
    string City,
    string Country,
    string? StateOrProvince = null,
    string? PostalCode = null) : InventoryRequest<WarehouseDto>;

public sealed class CreateWarehouseCommandValidator : AbstractValidator<CreateWarehouseCommand>
{
    public CreateWarehouseCommandValidator()
    {
        RuleFor(c => c.Code).NotEmpty().MinimumLength(WarehouseCode.MinLength).MaximumLength(WarehouseCode.MaxLength)
            .Matches("^[A-Za-z0-9_-]+$").WithMessage("Warehouse code may contain only ASCII letters, digits, hyphens, and underscores.");
        RuleFor(c => c.Name).NotEmpty().MaximumLength(WarehouseName.MaxLength);
        RuleFor(c => c.AddressLine).NotEmpty().MaximumLength(WarehouseLocation.AddressLineMaxLength);
        RuleFor(c => c.City).NotEmpty().MaximumLength(WarehouseLocation.CityMaxLength);
        RuleFor(c => c.Country).NotEmpty().MaximumLength(WarehouseLocation.CountryMaxLength);
        RuleFor(c => c.StateOrProvince).MaximumLength(WarehouseLocation.StateOrProvinceMaxLength);
        RuleFor(c => c.PostalCode).MaximumLength(WarehouseLocation.PostalCodeMaxLength);
    }
}

public sealed class CreateWarehouseCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    TimeProvider timeProvider,
    ILogger<CreateWarehouseCommandHandler>? logger = null) : IRequestHandler<CreateWarehouseCommand, Result<WarehouseDto>>
{
    private readonly ILogger<CreateWarehouseCommandHandler> _logger = logger ?? NullLogger<CreateWarehouseCommandHandler>.Instance;

    public async Task<Result<WarehouseDto>> Handle(CreateWarehouseCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var code = WarehouseCode.From(request.Code);
            if (await warehouses.ExistsByCodeAsync(code, excludeId: null, ct))
                return Result<WarehouseDto>.Failure(InventoryErrors.WarehouseCodeConflict);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var location = WarehouseLocation.Create(request.AddressLine, request.City, request.Country,
                request.StateOrProvince, request.PostalCode);
            var warehouse = Warehouse.Create(WarehouseId.New(), code, WarehouseName.From(request.Name), location, now);
            warehouses.Add(warehouse);

            return Result<WarehouseDto>.Success(MapDto(warehouse));
        }, cancellationToken, retryOnConcurrency: false);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Warehouse created. WarehouseId={WarehouseId}, WarehouseCode={WarehouseCode}",
                result.Value.Id, result.Value.Code);
        }
        else
        {
            _logger.LogWarning("Warehouse creation failed. WarehouseCode={WarehouseCode}, ErrorCodes={ErrorCodes}",
                request.Code, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }

    internal static WarehouseDto MapDto(Warehouse w) => new(
        w.Id.Value,
        w.Code.Value,
        w.Name.Value,
        new WarehouseLocationDto(w.Location.AddressLine, w.Location.City, w.Location.StateOrProvince,
            w.Location.PostalCode, w.Location.Country),
        w.IsActive,
        w.CreatedAt,
        w.UpdatedAt);
}

public sealed record UpdateWarehouseCommand(
    Guid WarehouseId,
    string Code,
    string Name,
    string AddressLine,
    string City,
    string Country,
    string? StateOrProvince = null,
    string? PostalCode = null) : InventoryRequest<WarehouseDto>;

public sealed class UpdateWarehouseCommandValidator : AbstractValidator<UpdateWarehouseCommand>
{
    public UpdateWarehouseCommandValidator()
    {
        RuleFor(c => c.WarehouseId).NotEmpty();
        RuleFor(c => c.Code).NotEmpty().MinimumLength(WarehouseCode.MinLength).MaximumLength(WarehouseCode.MaxLength)
            .Matches("^[A-Za-z0-9_-]+$").WithMessage("Warehouse code may contain only ASCII letters, digits, hyphens, and underscores.");
        RuleFor(c => c.Name).NotEmpty().MaximumLength(WarehouseName.MaxLength);
        RuleFor(c => c.AddressLine).NotEmpty().MaximumLength(WarehouseLocation.AddressLineMaxLength);
        RuleFor(c => c.City).NotEmpty().MaximumLength(WarehouseLocation.CityMaxLength);
        RuleFor(c => c.Country).NotEmpty().MaximumLength(WarehouseLocation.CountryMaxLength);
        RuleFor(c => c.StateOrProvince).MaximumLength(WarehouseLocation.StateOrProvinceMaxLength);
        RuleFor(c => c.PostalCode).MaximumLength(WarehouseLocation.PostalCodeMaxLength);
    }
}

public sealed class UpdateWarehouseCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    TimeProvider timeProvider) : IRequestHandler<UpdateWarehouseCommand, Result<WarehouseDto>>
{
    public Task<Result<WarehouseDto>> Handle(UpdateWarehouseCommand request, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(async ct =>
        {
            var id = WarehouseId.From(request.WarehouseId);
            var warehouse = await warehouses.GetForUpdateAsync(id, ct);
            if (warehouse is null)
                return Result<WarehouseDto>.Failure(InventoryErrors.WarehouseNotFound);

            var code = WarehouseCode.From(request.Code);
            if (await warehouses.ExistsByCodeAsync(code, excludeId: id, ct))
                return Result<WarehouseDto>.Failure(InventoryErrors.WarehouseCodeConflict);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var location = WarehouseLocation.Create(request.AddressLine, request.City, request.Country,
                request.StateOrProvince, request.PostalCode);
            warehouse.Update(code, WarehouseName.From(request.Name), location, now);

            return Result<WarehouseDto>.Success(CreateWarehouseCommandHandler.MapDto(warehouse));
        }, cancellationToken);
}

public sealed record SetWarehouseActiveCommand(Guid WarehouseId, bool IsActive) : InventoryRequest<WarehouseDto>;

public sealed class SetWarehouseActiveCommandValidator : AbstractValidator<SetWarehouseActiveCommand>
{
    public SetWarehouseActiveCommandValidator() => RuleFor(c => c.WarehouseId).NotEmpty();
}

public sealed class SetWarehouseActiveCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    TimeProvider timeProvider,
    ILogger<SetWarehouseActiveCommandHandler>? logger = null) : IRequestHandler<SetWarehouseActiveCommand, Result<WarehouseDto>>
{
    private readonly ILogger<SetWarehouseActiveCommandHandler> _logger = logger ?? NullLogger<SetWarehouseActiveCommandHandler>.Instance;

    public async Task<Result<WarehouseDto>> Handle(SetWarehouseActiveCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var warehouse = await warehouses.GetForUpdateAsync(WarehouseId.From(request.WarehouseId), ct);
            if (warehouse is null)
                return Result<WarehouseDto>.Failure(InventoryErrors.WarehouseNotFound);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            if (request.IsActive) warehouse.Activate(now);
            else warehouse.Deactivate(now);

            return Result<WarehouseDto>.Success(CreateWarehouseCommandHandler.MapDto(warehouse));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Warehouse active status updated. WarehouseId={WarehouseId}, IsActive={IsActive}",
                request.WarehouseId, request.IsActive);
        }
        else
        {
            _logger.LogWarning("Set warehouse active status failed. WarehouseId={WarehouseId}, ErrorCodes={ErrorCodes}",
                request.WarehouseId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
