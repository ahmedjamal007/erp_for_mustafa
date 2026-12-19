using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Treasury;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>Cash box, bank accounts, banks and incoming cheques (plan 10 §2).</summary>
public sealed class TreasuryApi(ApiConnection api)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public Task<IReadOnlyList<CashBoxDto>> GetCashBoxesAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<CashBoxDto>>(ApiRoutes.Treasury.CashBoxes, ct);

    public Task<PagedResult<TreasuryMovementDto>> GetCashBoxMovementsAsync(long id, TreasuryMovementQuery query, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<TreasuryMovementDto>>(ApiRoutes.WithId(ApiRoutes.Treasury.CashBoxMovements, id) + Query(query, query.From, query.To), ct);

    public Task<IReadOnlyList<BankAccountDto>> GetBankAccountsAsync(bool includeInactive, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<BankAccountDto>>(ApiRoutes.Treasury.BankAccounts + "?includeInactive=" + (includeInactive ? "true" : "false"), ct);

    public Task<BankAccountDto> SaveBankAccountAsync(long? id, SaveBankAccountRequest request, CancellationToken ct = default) => id is { } existing
        ? api.PutAsync<SaveBankAccountRequest, BankAccountDto>(ApiRoutes.WithId(ApiRoutes.Treasury.BankAccount, existing), request, ct)
        : api.PostAsync<SaveBankAccountRequest, BankAccountDto>(ApiRoutes.Treasury.BankAccounts, request, ct);

    public Task<PagedResult<TreasuryMovementDto>> GetBankAccountMovementsAsync(long id, TreasuryMovementQuery query, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<TreasuryMovementDto>>(ApiRoutes.WithId(ApiRoutes.Treasury.BankAccountMovements, id) + Query(query, query.From, query.To), ct);

    public Task<IReadOnlyList<BankDto>> GetBanksAsync(bool includeInactive, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<BankDto>>(ApiRoutes.Treasury.Banks + "?includeInactive=" + (includeInactive ? "true" : "false"), ct);

    public Task<BankDto> SaveBankAsync(long? id, SaveBankRequest request, CancellationToken ct = default) => id is { } existing
        ? api.PutAsync<SaveBankRequest, BankDto>(ApiRoutes.WithId(ApiRoutes.Treasury.Bank, existing), request, ct)
        : api.PostAsync<SaveBankRequest, BankDto>(ApiRoutes.Treasury.Banks, request, ct);

    public Task<PagedResult<IncomingChequeDto>> GetChequesAsync(ChequeQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = Query(query, query.From, query.To);
        if (query.Status is { } s) q += "&status=" + ((int)s).ToString(Inv);
        if (query.BankId is { } b) q += "&bankId=" + b.ToString(Inv);
        return api.GetAsync<PagedResult<IncomingChequeDto>>(ApiRoutes.Treasury.Cheques + q, ct);
    }

    /// <summary>The customer's cheque cleared into <see cref="ClearChequeRequest.DepositBankAccountId"/> (plan 11 P13).</summary>
    public Task<IncomingChequeDto> ClearChequeAsync(long id, ClearChequeRequest request, CancellationToken ct = default) =>
        api.PostAsync<ClearChequeRequest, IncomingChequeDto>(ApiRoutes.WithId(ApiRoutes.Treasury.ChequeClear, id), request, ct);

    public Task<IncomingChequeDto> BounceChequeAsync(long id, BounceChequeRequest request, CancellationToken ct = default) =>
        api.PostAsync<BounceChequeRequest, IncomingChequeDto>(ApiRoutes.WithId(ApiRoutes.Treasury.ChequeBounce, id), request, ct);

    private static string Query(PagedRequest query, DateOnly? from, DateOnly? to)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = new List<string> { "page=" + query.Page.ToString(Inv), "pageSize=" + query.PageSize.ToString(Inv) };
        if (!string.IsNullOrWhiteSpace(query.Search)) parts.Add("search=" + Uri.EscapeDataString(query.Search.Trim()));
        if (from is { } f) parts.Add("from=" + f.ToString("yyyy-MM-dd", Inv));
        if (to is { } t) parts.Add("to=" + t.ToString("yyyy-MM-dd", Inv));
        return "?" + string.Join('&', parts);
    }
}
