using MedicalTrading.Api.Security;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Treasury;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Treasury;

/// <summary>Cash box, bank accounts, banks and incoming cheques (plan 10 §2).</summary>
public sealed class TreasuryController(ITreasuryService treasury) : ApiControllerBase
{
    [HasPermission(Permissions.Treasury.View)]
    [HttpGet(ApiRoutes.Treasury.CashBoxes)]
    public Task<IReadOnlyList<CashBoxDto>> CashBoxes(CancellationToken ct) => treasury.GetCashBoxesAsync(ct);

    [HasPermission(Permissions.Treasury.View)]
    [HttpGet(ApiRoutes.Treasury.CashBoxMovements)]
    public Task<PagedResult<TreasuryMovementDto>> CashBoxMovements(long id, [FromQuery] TreasuryMovementQuery query, CancellationToken ct) =>
        treasury.GetCashBoxMovementsAsync(id, query, ct);

    [HasPermission(Permissions.Treasury.View)]
    [HttpGet(ApiRoutes.Treasury.BankAccounts)]
    public Task<IReadOnlyList<BankAccountDto>> BankAccounts([FromQuery] bool includeInactive, CancellationToken ct) =>
        treasury.GetBankAccountsAsync(includeInactive, ct);

    [HasPermission(Permissions.Treasury.Manage)]
    [HttpPost(ApiRoutes.Treasury.BankAccounts)]
    public Task<BankAccountDto> CreateBankAccount(SaveBankAccountRequest request, CancellationToken ct) => treasury.SaveBankAccountAsync(null, request, ct);

    [HasPermission(Permissions.Treasury.Manage)]
    [HttpPut(ApiRoutes.Treasury.BankAccount)]
    public Task<BankAccountDto> UpdateBankAccount(long id, SaveBankAccountRequest request, CancellationToken ct) =>
        treasury.SaveBankAccountAsync(id, request, ct);

    [HasPermission(Permissions.Treasury.View)]
    [HttpGet(ApiRoutes.Treasury.BankAccountMovements)]
    public Task<PagedResult<TreasuryMovementDto>> BankAccountMovements(long id, [FromQuery] TreasuryMovementQuery query, CancellationToken ct) =>
        treasury.GetBankAccountMovementsAsync(id, query, ct);

    /// <summary>The list of banks is needed by every cashier taking a cheque, so reading it only needs sign-in.</summary>
    [HttpGet(ApiRoutes.Treasury.Banks)]
    public Task<IReadOnlyList<BankDto>> Banks([FromQuery] bool includeInactive, CancellationToken ct) => treasury.GetBanksAsync(includeInactive, ct);

    [HasPermission(Permissions.Treasury.BanksManage)]
    [HttpPost(ApiRoutes.Treasury.Banks)]
    public Task<BankDto> CreateBank(SaveBankRequest request, CancellationToken ct) => treasury.SaveBankAsync(null, request, ct);

    [HasPermission(Permissions.Treasury.BanksManage)]
    [HttpPut(ApiRoutes.Treasury.Bank)]
    public Task<BankDto> UpdateBank(long id, SaveBankRequest request, CancellationToken ct) => treasury.SaveBankAsync(id, request, ct);

    [HasPermission(Permissions.Treasury.ChequesView)]
    [HttpGet(ApiRoutes.Treasury.Cheques)]
    public Task<PagedResult<IncomingChequeDto>> Cheques([FromQuery] ChequeQuery query, CancellationToken ct) => treasury.GetChequesAsync(query, ct);
}
