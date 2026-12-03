using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace ERP.Modules.Accounting.Dtos;

public sealed record SaveCostCenterRequest
{
    [SetsRequiredMembers]
    public SaveCostCenterRequest(string code, string name) { Code = code; Name = name; }

    [JsonRequired] public required string Code { get; init; }
    [JsonRequired] public required string Name { get; init; }
}
public sealed record ChangeCostCenterStatusRequest(bool? IsActive);
public sealed record CostCenterResponse(Guid Id, string Code, string Name, bool IsActive,
    DateTimeOffset CreatedAtUtc, Guid? CreatedBy, DateTimeOffset? UpdatedAtUtc, Guid? UpdatedBy);
public sealed record SaveBudgetRequest
{
    [SetsRequiredMembers]
    public SaveBudgetRequest(int year, int month, Guid accountId, Guid? costCenterId, decimal amount)
    {
        Year = year; Month = month; AccountId = accountId; CostCenterId = costCenterId; Amount = amount;
    }

    [JsonRequired] public required int Year { get; init; }
    [JsonRequired] public required int Month { get; init; }
    [JsonRequired] public required Guid AccountId { get; init; }
    public Guid? CostCenterId { get; init; }
    [JsonRequired] public required decimal Amount { get; init; }
}
public sealed record BudgetLineResponse(Guid Id, int Year, int Month, Guid AccountId, Guid? CostCenterId,
    decimal Amount, DateTimeOffset CreatedAtUtc, Guid? CreatedBy, DateTimeOffset? UpdatedAtUtc, Guid? UpdatedBy);
public sealed record BudgetAccountOption(Guid Id, string Code, string Name, string Kind, string NormalBalance);
public sealed record BudgetOptionsResponse(IReadOnlyList<BudgetAccountOption> Accounts, IReadOnlyList<CostCenterResponse> Centers);
