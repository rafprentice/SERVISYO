using System.Data;
using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Helpers;
using Servisyo.Web.Models;
using Servisyo.Web.ViewModels;

namespace Servisyo.Web.Services;

/// Database v2.8: name change requests. An APPROVED provider cannot edit their name (ProviderLockRules), so they ask;
/// an administrator approves (the new name is copied to USERS) or rejects (nothing changes). Every answer is an
/// ADMIN_ACTIONS row saved in the same transaction, and the request points to it.
/// Database v2.14: a PROFILE change request: the name, business name, phone number, address and base fee together.
/// Approving copies every requested value (USERS: names and phone; SERVICE_PROVIDERS: business name, address, base fee);
/// trg_Users_Audit / trg_Providers_Audit write one SYSTEM_LOGS line per changed field (old -> new). A request sent
/// before v2.14 (name only) still works as before.
public interface INameChangeRequestService
{
    /// The "Locked Profile Details" card of My Profile. Null when the signed-in user is not an Active, Approved provider.
    Task<NameChangeSectionViewModel?> GetSectionAsync(int userId, CancellationToken ct = default);

    /// The signed-in provider asks for new profile details. Everything is checked first; nothing is saved when something is wrong.
    Task<NameChangeResult> RequestAsync(int userId, NameChangeForm form, CancellationToken ct = default);

    /// The signed-in provider cancels their own request while it is still Pending.
    Task<NameChangeResult> CancelAsync(int userId, int requestId, CancellationToken ct = default);

    /// Admin > Profile Changes. Null when the signed-in user is not an Active administrator.
    Task<NameChangesPageViewModel?> GetListAsync(int adminUserId, string? status, int page, CancellationToken ct = default);

    /// Approve or reject a Pending request (Active administrators only).
    Task<NameChangeDecisionResult> DecideAsync(int adminUserId, int requestId, bool approve, CancellationToken ct = default);
}

public class NameChangeRequestService : INameChangeRequestService
{
    public const int PageSize = 20;

    private readonly ServisyoDbContext _db;
    private readonly ILogger<NameChangeRequestService> _logger;
    private readonly INameChangeLiveUpdates? _live;

    public NameChangeRequestService(ServisyoDbContext db, ILogger<NameChangeRequestService>? logger = null, INameChangeLiveUpdates? live = null)
    {
        _db = db;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<NameChangeRequestService>.Instance;
        _live = live;
    }

    private Task PushAsync(int providerId, int providerUserId, string what) =>
        _live?.NameChangeChangedAsync(providerId, providerUserId, what) ?? Task.CompletedTask;

    /// The provider of the SIGNED-IN user, only when the account is Active and the application Approved.
    private Task<Provider?> ApprovedProviderAsync(int userId, bool tracking, CancellationToken ct)
    {
        var query = _db.Providers.Include(p => p.User)
            .Where(p => p.UserId == userId
                     && p.User.Role == Roles.ServiceProvider
                     && p.User.AccountStatus == AccountStatuses.Active
                     && p.ApprovalStatus == ApprovalStatuses.Approved);
        return (tracking ? query : query.AsNoTracking()).FirstOrDefaultAsync(ct);
    }

    // ------------------------------------------------------------------ provider: My Profile

    /// What the provider has now (the provider's User must be loaded).
    private static ProfileValues Current(Provider p) =>
        new(p.User.FirstName, p.User.MiddleName, p.User.LastName, p.BusinessName, p.User.PhoneNumber, p.Address, p.BaseFee);

    private static ProfileValues Asked(ProviderNameChangeRequest r) =>
        new(r.FirstName, r.MiddleName, r.LastName, r.BusinessName, r.PhoneNumber, r.Address, r.BaseFee);

    public async Task<NameChangeSectionViewModel?> GetSectionAsync(int userId, CancellationToken ct = default)
    {
        var provider = await ApprovedProviderAsync(userId, tracking: false, ct);
        if (provider is null) return null;
        var now = Current(provider);

        var latest = await _db.NameChangeRequests.AsNoTracking()
            .Where(r => r.ProviderId == provider.ProviderId)
            .OrderByDescending(r => r.Status == NameChangeStatuses.Pending)          // a waiting request first
            .ThenByDescending(r => r.RequestedAt).ThenByDescending(r => r.RequestId)
            .Select(r => new
            {
                Request = r,
                DecidedAt = r.DecidedBy != null ? (DateTime?)r.DecidedBy.CreatedAt : null
            })
            .FirstOrDefaultAsync(ct);

        NameChangeLine? line = null;
        if (latest is not null)
        {
            var r = latest.Request;
            var (label, tone) = NameChangeRules.Badge(r.Status);
            var when = r.Status == NameChangeStatuses.Pending || latest.DecidedAt is null
                ? "Sent " + NameChangeRules.When(r.RequestedAt)
                : (r.Status == NameChangeStatuses.Approved ? "Approved " : "Answered ") + NameChangeRules.Date(latest.DecidedAt.Value);
            var changes = r.Status == NameChangeStatuses.Pending ? ProfileChanges.Between(now, Asked(r)) : ProfileChanges.Requested(Asked(r));
            line = new NameChangeLine(r.RequestId, NameChangeRules.FullName(r.FirstName, r.MiddleName, r.LastName),
                r.Reason, r.Status, label, tone, when, r.IsProfileRequest, changes);
        }

        var user = provider.User;
        var addresses = CebuLocations.All.Select(l => l.Full).ToList();
        if (!string.IsNullOrWhiteSpace(provider.Address) && !addresses.Contains(provider.Address.Trim()))
            addresses.Insert(0, provider.Address.Trim());                    // an older address may be kept as it is

        return new NameChangeSectionViewModel
        {
            CurrentName = now.FullName,
            CurrentFirst = user.FirstName,
            CurrentMiddle = user.MiddleName,
            CurrentLast = user.LastName,
            CurrentBusinessName = provider.BusinessName,
            CurrentPhone = user.PhoneNumber,
            CurrentAddress = provider.Address,
            CurrentBaseFee = provider.BaseFee,
            Pending = line is { Status: NameChangeStatuses.Pending } ? line : null,
            LastAnswer = line is { Status: not NameChangeStatuses.Pending } ? line : null,
            AddressOptions = addresses,
            // the pop-up starts from the saved values
            Form = new NameChangeForm
            {
                FirstName = user.FirstName, MiddleName = user.MiddleName, LastName = user.LastName,
                BusinessName = provider.BusinessName, PhoneNumber = user.PhoneNumber, Address = provider.Address?.Trim(),
                BaseFee = provider.BaseFee
            }
        };
    }

    /// Checks the form with the registration rules. Problems go to `errors` (one per box); returns what would be saved.
    private static ProfileValues Check(NameChangeForm form, ProfileValues now, Dictionary<string, string> errors)
    {
        var first = ProfileRules.NormalizeName(form.FirstName);
        var middle = ProfileRules.NormalizeName(form.MiddleName);
        var last = ProfileRules.NormalizeName(form.LastName);

        void CheckName(string field, string value, string missing)
        {
            if (value.Length == 0) errors[field] = missing;
            else if (value.Length > NameChangeRules.MaxNameLength) errors[field] = NameChangeRules.TooLong;
            else if (!InputRules.IsName(value)) errors[field] = InputRules.NameMessage;
        }
        CheckName("FirstName", first, NameChangeRules.FirstMissing);
        // database v2.14: the middle name is optional; when one is typed, letters only and at least 2 characters
        if (middle.Length > 0)
        {
            if (middle.Length > NameChangeRules.MaxNameLength) errors["MiddleName"] = NameChangeRules.TooLong;
            else if (!InputRules.IsName(middle)) errors["MiddleName"] = InputRules.NameMessage;
            else if (middle.Length < InputRules.MinMiddleNameLength) errors["MiddleName"] = InputRules.MiddleNameTooShortMessage;
        }
        CheckName("LastName", last, NameChangeRules.LastMissing);

        // business name: required, at most 155 characters, with letters (the registration rule)
        var business = ProfileRules.NormalizeName(form.BusinessName);
        if (business.Length == 0) errors["BusinessName"] = NameChangeRules.BusinessMissing;
        else if (business.Length > NameChangeRules.MaxBusinessNameLength) errors["BusinessName"] = NameChangeRules.BusinessTooLong;
        else if (!InputRules.HasALetter(business)) errors["BusinessName"] = InputRules.BusinessNameMessage;

        // phone: a Philippine mobile number, 09XXXXXXXXX or +639XXXXXXXXX, saved as 09XXXXXXXXX
        var phone = ProfileRules.NormalizePhone(form.PhoneNumber);
        if (phone is null) errors["PhoneNumber"] = NameChangeRules.PhoneMissing;
        else if (!ProfileRules.IsValidPhone(phone)) errors["PhoneNumber"] = InputRules.PhoneMessage;

        // address: one of the Cebu City addresses of the registration form, or the saved one kept as it is
        var address = ProfileRules.NormalizeText(form.Address);
        if (address is null) errors["Address"] = NameChangeRules.AddressMissing;
        else if (CebuLocations.Find(address) is null && !string.Equals(address, now.Address?.Trim(), StringComparison.Ordinal))
            errors["Address"] = CebuLocations.NotInListMessage;

        // base fee: 1 to 100,000 PHP, centavos only (BaseFeeRules, the same rule as registration)
        var feeProblem = BaseFeeRules.Check(form.BaseFee);
        if (feeProblem is not null) errors["BaseFee"] = feeProblem;
        var fee = form.BaseFee is decimal typed ? BaseFeeRules.Round(typed) : (decimal?)null;

        return new ProfileValues(first, middle.Length == 0 ? null : middle, last, business, phone, address, fee);
    }

    public async Task<NameChangeResult> RequestAsync(int userId, NameChangeForm form, CancellationToken ct = default)
    {
        // 1. Only an Active, Approved provider (found from the SIGNED-IN user id, never from the browser).
        var provider = await ApprovedProviderAsync(userId, tracking: false, ct);
        if (provider is null)
        {
            _logger.LogWarning("Profile change request refused: user {UserId} is not an active, approved provider.", userId);
            return NameChangeResult.Refused(NameChangeOutcome.NotAllowed, "Only approved service providers can request a profile change.");
        }

        // 2. The new values: the same rules as at provider registration.
        var now = Current(provider);
        var errors = new Dictionary<string, string>();
        var asked = Check(form, now, errors);

        var reason = ProfileRules.NormalizeText(form.Reason);
        if (reason is null) errors["Reason"] = NameChangeRules.ReasonMissing;
        else if (reason.Length > NameChangeRules.MaxReasonLength) errors["Reason"] = NameChangeRules.ReasonTooLong;

        if (errors.Count > 0)
            return new NameChangeResult(NameChangeOutcome.Invalid, "Please fix the highlighted fields.", errors);

        // 3. It must really change something (a different spelling or capital letter counts).
        //    The saved values are compared the way the form's values were cleaned ("Mary  Ann" = "Mary Ann", +639... = 09...).
        var saved = new ProfileValues(ProfileRules.NormalizeName(now.First), ProfileRules.NormalizeName(now.Middle),
            ProfileRules.NormalizeName(now.Last), ProfileRules.NormalizeName(now.BusinessName), ProfileRules.NormalizePhone(now.Phone),
            ProfileRules.NormalizeText(now.Address), now.BaseFee);
        var changes = ProfileChanges.Between(saved, asked);
        if (changes.Count == 0)
            return NameChangeResult.Refused(NameChangeOutcome.Invalid, NameChangeRules.NothingChanged);

        // 4. One waiting request at a time: checked and saved as ONE step (serializable); the filtered UNIQUE index
        //    UX_PROVIDER_NAME_CHANGE_REQUESTS_ONE_PENDING refuses a second one even from two clicks at the same moment.
        var relational = _db.Database.IsRelational();
        await using var tx = relational ? await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;

        if (await _db.NameChangeRequests.AnyAsync(r => r.ProviderId == provider.ProviderId && r.Status == NameChangeStatuses.Pending, ct))
            return NameChangeResult.Refused(NameChangeOutcome.Invalid, NameChangeRules.OnePending);

        // the whole requested profile is kept (only the NEW values; the current ones stay in USERS / SERVICE_PROVIDERS)
        _db.NameChangeRequests.Add(new ProviderNameChangeRequest
        {
            ProviderId = provider.ProviderId,
            FirstName = asked.First,
            MiddleName = asked.Middle,
            LastName = asked.Last,
            BusinessName = asked.BusinessName,
            PhoneNumber = asked.Phone,
            Address = asked.Address,
            BaseFee = asked.BaseFee,
            Reason = reason!,
            Status = NameChangeStatuses.Pending,
            RequestedAt = DateTime.UtcNow
        });

        try
        {
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex, "Profile change request of provider {ProviderId} was not saved.", provider.ProviderId);
            return NameChangeResult.Refused(NameChangeOutcome.Invalid, NameChangeRules.OnePending);
        }

        _logger.LogInformation("Provider {ProviderId} requested a profile change ({Fields}).", provider.ProviderId,
            string.Join(", ", changes.Select(c => c.Label)));
        await PushAsync(provider.ProviderId, userId, "requested");
        return NameChangeResult.Ok(NameChangeRules.Sent);
    }

    public async Task<NameChangeResult> CancelAsync(int userId, int requestId, CancellationToken ct = default)
    {
        var provider = await ApprovedProviderAsync(userId, tracking: false, ct);
        if (provider is null)
            return NameChangeResult.Refused(NameChangeOutcome.NotAllowed, "Only approved service providers can do that.");

        // only their OWN request, and only while nobody answered it yet
        var request = await _db.NameChangeRequests
            .FirstOrDefaultAsync(r => r.RequestId == requestId && r.ProviderId == provider.ProviderId, ct);
        if (request is null || request.Status != NameChangeStatuses.Pending)
            return NameChangeResult.Refused(NameChangeOutcome.NotFound, NameChangeRules.NotFound);

        _db.NameChangeRequests.Remove(request);       // nothing was decided, so there is nothing to keep
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex, "Profile change request {RequestId} was not cancelled.", requestId);
            return NameChangeResult.Refused(NameChangeOutcome.NotFound, NameChangeRules.NotFound);
        }

        _logger.LogInformation("Provider {ProviderId} cancelled profile change request {RequestId}.", provider.ProviderId, requestId);
        await PushAsync(provider.ProviderId, userId, "cancelled");
        return NameChangeResult.Ok(NameChangeRules.Cancelled);
    }

    // ------------------------------------------------------------------ administrator

    public async Task<NameChangesPageViewModel?> GetListAsync(int adminUserId, string? status, int page, CancellationToken ct = default)
    {
        var shell = await AdminShell.BuildAsync(_db, adminUserId, ct);
        if (shell is null) return null;

        var counts = await _db.NameChangeRequests.AsNoTracking()
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        int CountOf(string s) => counts.Where(c => c.Status == s).Select(c => c.Count).FirstOrDefault();

        var tab = NameChangeTabs.Normalize(status);
        var filtered = _db.NameChangeRequests.AsNoTracking();
        if (tab != NameChangeTabs.All) filtered = filtered.Where(r => r.Status == tab);

        // waiting requests: oldest first (a fair queue); answered ones: newest first
        filtered = tab == NameChangeStatuses.Pending
            ? filtered.OrderBy(r => r.RequestedAt).ThenBy(r => r.RequestId)
            : filtered.OrderByDescending(r => r.Status == NameChangeStatuses.Pending).ThenByDescending(r => r.RequestedAt).ThenByDescending(r => r.RequestId);

        var matching = await filtered.CountAsync(ct);
        var pageCount = Math.Max(1, (int)Math.Ceiling(matching / (double)PageSize));
        var current = Math.Clamp(page, 1, pageCount);

        var rows = await filtered
            .Skip((current - 1) * PageSize).Take(PageSize)
            .Select(r => new
            {
                Request = r,
                CurFirst = r.Provider.User.FirstName, CurMiddle = r.Provider.User.MiddleName, CurLast = r.Provider.User.LastName,
                CurPhone = r.Provider.User.PhoneNumber, CurAddress = r.Provider.Address, CurFee = r.Provider.BaseFee,
                r.Provider.BusinessName, Account = r.Provider.User.AccountStatus,
                DecidedAt = r.DecidedBy != null ? (DateTime?)r.DecidedBy.CreatedAt : null,
                DecidedBy = r.DecidedBy != null ? r.DecidedBy.Admin.FirstName : null
            })
            .ToListAsync(ct);

        // database v2.14: a waiting request that RAISES the base fee: how many active services are priced below the new fee
        var raises = rows.Where(x => x.Request.Status == NameChangeStatuses.Pending && x.Request.BaseFee is decimal f && f > (x.CurFee ?? 0))
            .Select(x => new { x.Request.ProviderId, Fee = x.Request.BaseFee!.Value })
            .ToList();
        var below = new Dictionary<int, int>();
        foreach (var raise in raises)
            below[raise.ProviderId] = await _db.Services.CountAsync(s => s.ProviderId == raise.ProviderId && s.IsActive && s.Price < raise.Fee, ct);

        return new NameChangesPageViewModel
        {
            Shell = shell,
            Status = tab,
            CountPending = CountOf(NameChangeStatuses.Pending),
            CountApproved = CountOf(NameChangeStatuses.Approved),
            CountRejected = CountOf(NameChangeStatuses.Rejected),
            Page = current,
            PageCount = pageCount,
            Rows = rows.Select(x =>
            {
                var r = x.Request;
                var now = new ProfileValues(x.CurFirst, x.CurMiddle, x.CurLast, x.BusinessName, x.CurPhone, x.CurAddress, x.CurFee);
                var currentName = now.FullName;
                var (label, tone) = NameChangeRules.Badge(r.Status);
                var pending = r.Status == NameChangeStatuses.Pending;
                var lowCount = pending && below.TryGetValue(r.ProviderId, out var n) ? n : 0;
                return new NameChangeRowViewModel
                {
                    RequestId = r.RequestId,
                    ProviderId = r.ProviderId,
                    CurrentName = currentName,
                    Initials = NameFormat.Initials(currentName),
                    BusinessName = x.BusinessName,
                    AccountNote = x.Account == AccountStatuses.Active ? null : x.Account,
                    NewName = NameChangeRules.FullName(r.FirstName, r.MiddleName, r.LastName),
                    IsProfileRequest = r.IsProfileRequest,
                    // waiting: old -> new against the saved profile; answered: what it asked (the old values are gone)
                    Changes = pending ? ProfileChanges.Between(now, Asked(r)) : ProfileChanges.Requested(Asked(r)),
                    Warning = lowCount == 0 ? null
                        : $"{Plural.Of(lowCount, "active service")} {(lowCount == 1 ? "is" : "are")} priced below the new base fee of {NameChangeRules.Fee(r.BaseFee)}. "
                          + "They keep their prices; a new or changed price must reach the new fee.",
                    Reason = r.Reason,
                    RequestedText = NameChangeRules.When(r.RequestedAt),
                    Status = r.Status,
                    StatusLabel = pending ? NameChangeRules.PendingLabel : label,
                    StatusTone = tone,
                    DecidedText = x.DecidedAt is null ? null
                        : $"{(r.Status == NameChangeStatuses.Approved ? "Approved" : "Rejected")} by {x.DecidedBy} on {NameChangeRules.Date(x.DecidedAt.Value)}"
                };
            }).ToList()
        };
    }

    public async Task<NameChangeDecisionResult> DecideAsync(int adminUserId, int requestId, bool approve, CancellationToken ct = default)
    {
        // 1. The actor must be an Active administrator (checked in the database, not trusted from the browser).
        var isAdmin = await _db.Users.AsNoTracking().AnyAsync(u => u.UserId == adminUserId
            && u.Role == Roles.Administrator && u.AccountStatus == AccountStatuses.Active, ct);
        if (!isAdmin)
        {
            _logger.LogWarning("Profile change decision refused: user {UserId} is not an active administrator.", adminUserId);
            return new(NameChangeDecisionOutcome.NotAllowed, "You don't have permission to do that.");
        }

        // Serializable: two administrators answering the same request at the same moment cannot both win.
        var relational = _db.Database.IsRelational();
        await using var tx = relational ? await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;

        var request = await _db.NameChangeRequests
            .Include(r => r.Provider).ThenInclude(p => p.User)
            .FirstOrDefaultAsync(r => r.RequestId == requestId, ct);
        if (request is null)
            return new(NameChangeDecisionOutcome.NotFound, "That profile change request was not found. The provider may have cancelled it.");

        var provider = request.Provider;
        var user = provider.User;
        var now = Current(provider);
        var asked = Asked(request);
        var oldName = now.FullName;
        var newName = asked.FullName;
        var what = request.IsProfileRequest ? "profile change request" : "name change request";
        if (request.Status != NameChangeStatuses.Pending)
            return new(NameChangeDecisionOutcome.Invalid, $"The {what} of {oldName} was already {request.Status.ToLowerInvariant()}. The list shows the latest.");

        // 2. The admin log entry and the answer that points to it: one SaveChanges.
        //    REASON: "old name to new name" (a name-only request), or every changed field, old to new (v2.14).
        var changes = ProfileChanges.Between(now, asked);
        var logReason = request.IsProfileRequest
            ? (changes.Count == 0 ? $"{oldName}: no change left" : $"{oldName}: {ProfileChanges.Summary(changes)}")
            : $"{oldName} to {newName}";
        var adminLog = AdminAction.ForProvider(adminUserId,
            approve ? NameChangeRequestsSql.ApprovedActionType : NameChangeRequestsSql.RejectedActionType,
            request.ProviderId, NameFormat.Truncate(logReason, 255));
        adminLog.CreatedAt = DateTime.UtcNow;
        _db.AdminActions.Add(adminLog);
        request.Status = approve ? NameChangeStatuses.Approved : NameChangeStatuses.Rejected;
        request.DecidedBy = adminLog;
        if (approve)
        {
            // each value lives in ONE place (USERS / SERVICE_PROVIDERS); the audit triggers keep the old ones in SYSTEM_LOGS
            user.FirstName = request.FirstName;
            user.MiddleName = request.MiddleName;
            user.LastName = request.LastName;
            if (request.IsProfileRequest)
            {
                provider.BusinessName = request.BusinessName!;
                user.PhoneNumber = request.PhoneNumber;
                provider.Address = request.Address;
                provider.BaseFee = request.BaseFee;
            }
        }

        try
        {
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex, "The decision on profile change request {RequestId} was not saved.", requestId);
            return new(NameChangeDecisionOutcome.Invalid, $"The answer to {oldName}'s request could not be saved. Another administrator may have just answered it; the list shows the latest.");
        }

        _logger.LogInformation("Admin {AdminUserId} {Decision} {What} {RequestId} of provider {ProviderId}.",
            adminUserId, approve ? "approved" : "rejected", what, requestId, request.ProviderId);
        await PushAsync(request.ProviderId, user.UserId, approve ? "approved" : "rejected");
        if (!request.IsProfileRequest)
            return new(NameChangeDecisionOutcome.Success, approve
                ? $"Name changed: {oldName} is now {newName}."
                : $"The name change request of {oldName} (to {newName}) was rejected. Their name stays the same.");
        var fields = changes.Count == 0 ? "nothing was different any more" : string.Join(", ", changes.Select(c => c.Label.ToLowerInvariant()));
        return new(NameChangeDecisionOutcome.Success, approve
            ? $"Profile updated for {oldName}: {fields}."
            : $"The profile change request of {oldName} was rejected. Their profile stays the same.");
    }
}
