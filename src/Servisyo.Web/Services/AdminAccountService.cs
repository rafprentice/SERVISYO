using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Helpers;
using Servisyo.Web.Models;
using Servisyo.Web.ViewModels;

namespace Servisyo.Web.Services;

/// Database v2.15: administrator accounts (Admin > Users > Admins and "+ Register Admin").
///  - Only an Active administrator can register another administrator (public sign-up stays Customer / Service Provider).
///  - The new account: ROLE Administrator, Active, CREATED_AT and LAST_ACTIVITY_AT now (UTC), the password HASH only.
///    trg_Users_Audit v2.15 writes "Admin {name} registered a new Admin account: {name} ({email})." (the trigger is the
///    one place that writes System Logs lines; the app sets SESSION_CONTEXT through AuditSessionInterceptor).
///  - An administrator can suspend / reactivate / deactivate / restore ANOTHER administrator, never their own account;
///    each change is saved with an ADMIN_ACTIONS row (TARGET_TYPE ADMIN, TARGET_ADMIN_ID).
public interface IAdminAccountService
{
    /// The Admins tab; null when the user is not an active administrator.
    Task<AdminsPageViewModel?> GetAdminsAsync(int adminUserId, CancellationToken ct = default);

    /// The Register New Administrator page (again with what was typed, never the passwords); null when not allowed.
    Task<AdminRegistrationPageViewModel?> GetRegistrationPageAsync(int adminUserId, AdminRegistrationViewModel? posted = null, CancellationToken ct = default);

    /// The live check of the email box: false when the email is already in USERS.
    Task<bool> IsEmailAvailableAsync(string? email, CancellationToken ct = default);

    Task<AdminRegistrationResult> RegisterAsync(int adminUserId, AdminRegistrationViewModel form, CancellationToken ct = default);

    Task<ChangeStatusResult> ChangeStatusAsync(int adminUserId, int targetUserId, AccountAction action, string? reason, CancellationToken ct = default);
}

public class AdminAccountService : IAdminAccountService
{
    private const int MaxReasonLength = 255;                  // ADMIN_ACTIONS.REASON
    private static readonly TimeSpan Manila = TimeSpan.FromHours(8);

    private readonly ServisyoDbContext _db;
    private readonly IPasswordHasher<User> _hasher;
    private readonly ILogger<AdminAccountService> _logger;

    public AdminAccountService(ServisyoDbContext db, IPasswordHasher<User>? hasher = null, ILogger<AdminAccountService>? logger = null)
    {
        _db = db;
        _hasher = hasher ?? new PasswordHasher<User>();
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AdminAccountService>.Instance;
    }

    private Task<User?> ActiveAdminAsync(int userId, CancellationToken ct) =>
        _db.Users.FirstOrDefaultAsync(u => u.UserId == userId && u.Role == Roles.Administrator && u.AccountStatus == AccountStatuses.Active, ct);

    private static string When(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(Manila).ToString("MMM d, yyyy h:mm tt", CultureInfo.InvariantCulture);

    /// The email as it is saved: trimmed, lower case (the same as at sign-up).
    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    // ------------------------------------------------------------------ the Admins tab

    public async Task<AdminsPageViewModel?> GetAdminsAsync(int adminUserId, CancellationToken ct = default)
    {
        var shell = await AdminShell.BuildAsync(_db, adminUserId, ct);
        if (shell is null) return null;

        var rows = await _db.Users.AsNoTracking()
            .Where(u => u.Role == Roles.Administrator)
            .OrderBy(u => u.FirstName).ThenBy(u => u.LastName).ThenBy(u => u.UserId)
            .Select(u => new { u.UserId, u.FirstName, u.MiddleName, u.LastName, u.Email, u.AccountStatus, u.CreatedAt, u.LastActivityAt })
            .ToListAsync(ct);

        return new AdminsPageViewModel
        {
            Shell = shell,
            CountCustomers = await _db.Users.CountAsync(u => u.Role == Roles.Customer, ct),
            Rows = rows.Select(r =>
            {
                var name = NameChangeRules.FullName(r.FirstName, r.MiddleName, r.LastName);
                var self = r.UserId == adminUserId;
                var actions = AccountTransitions.AvailableFor(r.AccountStatus).Select(UserActionInfo.For).ToList();
                return new AdminRowViewModel
                {
                    UserId = r.UserId,
                    Name = name,
                    Initials = NameFormat.Initials(name),
                    Email = r.Email,
                    Status = r.AccountStatus,
                    IsSelf = self,
                    // the own row: the buttons are shown disabled (and the server refuses them anyway)
                    Actions = self ? Array.Empty<UserActionInfo>() : actions,
                    LockedActions = self ? actions : Array.Empty<UserActionInfo>(),
                    RegisteredText = When(r.CreatedAt),
                    LastActiveText = When(r.LastActivityAt)
                };
            }).ToList()
        };
    }

    // ------------------------------------------------------------------ register

    public async Task<AdminRegistrationPageViewModel?> GetRegistrationPageAsync(int adminUserId, AdminRegistrationViewModel? posted = null, CancellationToken ct = default)
    {
        var shell = await AdminShell.BuildAsync(_db, adminUserId, ct);
        if (shell is null) return null;
        // the passwords are never sent back to the page
        var form = posted is null ? new AdminRegistrationViewModel() : new AdminRegistrationViewModel { FullName = posted.FullName, Email = posted.Email };
        return new AdminRegistrationPageViewModel { Shell = shell, Form = form };
    }

    public async Task<bool> IsEmailAvailableAsync(string? email, CancellationToken ct = default)
    {
        var normalized = NormalizeEmail(email);
        if (normalized.Length == 0) return true;               // "required" is another rule's message
        return !await _db.Users.AnyAsync(u => u.Email == normalized, ct);
    }

    public async Task<AdminRegistrationResult> RegisterAsync(int adminUserId, AdminRegistrationViewModel form, CancellationToken ct = default)
    {
        var none = new Dictionary<string, string>();
        // 1. Only an Active administrator (from the sign-in cookie, checked in the database).
        var actor = await ActiveAdminAsync(adminUserId, ct);
        if (actor is null)
        {
            _logger.LogWarning("Admin registration refused: user {UserId} is not an active administrator.", adminUserId);
            return new(AdminRegistrationOutcome.NotAllowed, "You don't have permission to do that.", none);
        }

        // 2. The same rules as the page (a request can skip the browser): every attribute, then the extra checks.
        //    Spaces around the name and the email are ignored (the browser drops them from an email box too).
        form = new AdminRegistrationViewModel
        {
            FullName = (form.FullName ?? string.Empty).Trim(),
            Email = (form.Email ?? string.Empty).Trim(),
            Password = form.Password ?? string.Empty,
            ConfirmPassword = form.ConfirmPassword ?? string.Empty
        };
        var errors = new Dictionary<string, string>();
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(form, new ValidationContext(form), results, validateAllProperties: true);
        foreach (var r in results)
            foreach (var member in r.MemberNames)
                errors.TryAdd(member, r.ErrorMessage ?? "Please check this field.");

        var fullName = ProfileRules.NormalizeName(form.FullName);
        var (firstName, middleName, lastName) = AdminAccountRules.SplitFullName(fullName);     // v2.16: a middle initial is MIDDLE_NAME
        if (!errors.ContainsKey(nameof(form.FullName)))
        {
            var (first, last) = (firstName, lastName);
            if (!AdminAccountRules.IsFullName(fullName)) errors[nameof(form.FullName)] = AdminAccountRules.FullNameMessage;
            // each part must fit its USERS column (FIRST_NAME / LAST_NAME are 100 characters)
            else if (first.Length > InputRules.MaxNameLength || last.Length > InputRules.MaxNameLength)
                errors[nameof(form.FullName)] = "A first or last name can be at most 100 characters.";
        }
        var email = NormalizeEmail(form.Email);
        if (!errors.ContainsKey(nameof(form.Email)) && await _db.Users.AnyAsync(u => u.Email == email, ct))
            errors[nameof(form.Email)] = AdminAccountRules.EmailTaken;
        if (!errors.ContainsKey(nameof(form.Password)) && PasswordRules.Check(form.Password) is { } problem)
            errors[nameof(form.Password)] = problem;

        if (errors.Count > 0)
            return new(AdminRegistrationOutcome.Invalid, "Please fix the highlighted fields.", errors);

        // 3. Save. ROLE Administrator, Active, created and "last active" now; only the password HASH is stored.
        var now = DateTime.UtcNow;
        var user = new User
        {
            FirstName = firstName,
            MiddleName = middleName,
            LastName = lastName,
            Email = email,
            Role = Roles.Administrator,
            AccountStatus = AccountStatuses.Active,
            CreatedAt = now,
            LastActivityAt = now,
            EmailVerificationPending = false
        };
        user.PasswordHash = _hasher.HashPassword(user, form.Password);
        _db.Users.Add(user);

        try
        {
            // trg_Users_Audit v2.15 writes: "Admin {actor} registered a new Admin account: {name} ({email})."
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex, "A new administrator account for {Email} was not saved.", email);
            // the UNIQUE index on EMAIL: someone registered this email a moment ago
            return new(AdminRegistrationOutcome.Invalid, "Please fix the highlighted fields.",
                new Dictionary<string, string> { [nameof(form.Email)] = AdminAccountRules.EmailTaken });
        }

        _logger.LogInformation("Admin {AdminUserId} registered administrator {NewUserId}.", adminUserId, user.UserId);
        var savedName = NameChangeRules.FullName(firstName, middleName, lastName);
        return new(AdminRegistrationOutcome.Success, string.Format(CultureInfo.InvariantCulture, AdminAccountRules.Registered, savedName, email), none, user.UserId);
    }

    // ------------------------------------------------------------------ suspend / deactivate / reactivate / restore

    public async Task<ChangeStatusResult> ChangeStatusAsync(int adminUserId, int targetUserId, AccountAction action, string? reason, CancellationToken ct = default)
    {
        var cleanReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (cleanReason is { Length: > MaxReasonLength })
            return new(ChangeStatusOutcome.ReasonTooLong, $"The reason can be at most {MaxReasonLength} characters.");

        // Serializable: two administrators who suspend each other at the same moment cannot both win (one of the two
        // transactions is stopped), so there is always an active administrator left.
        var relational = _db.Database.IsRelational();
        await using var tx = relational ? await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;

        // 1. The actor must be an Active administrator (checked in the database, not trusted from the browser).
        var actor = await ActiveAdminAsync(adminUserId, ct);
        if (actor is null)
        {
            _logger.LogWarning("Admin status change refused: user {UserId} is not an active administrator.", adminUserId);
            return new(ChangeStatusOutcome.NotAllowed, "You don't have permission to do that.");
        }

        // 2. Never the own account: an administrator cannot lock themselves out.
        if (targetUserId == adminUserId)
        {
            _logger.LogWarning("Admin {UserId} tried to change their own account status: refused.", adminUserId);
            return new(ChangeStatusOutcome.InvalidTransition, AdminAccountRules.SelfLock);
        }

        // 3. The target must be an ADMINISTRATOR account (customers and providers have their own pages).
        var target = await _db.Users.FirstOrDefaultAsync(u => u.UserId == targetUserId && u.Role == Roles.Administrator, ct);
        if (target is null) return new(ChangeStatusOutcome.NotFound, AdminAccountRules.NotAnAdmin);

        var name = NameChangeRules.FullName(target.FirstName, target.MiddleName, target.LastName);
        var newStatus = AccountTransitions.TargetStatus(target.AccountStatus, action);
        if (newStatus is null)
            return new(ChangeStatusOutcome.InvalidTransition,
                $"{name}'s account is currently {target.AccountStatus.ToLowerInvariant()}, so that action isn't available. The list shows the latest status.");

        // 4. The new status and the admin log entry together (one SaveChanges = one transaction). trg_Users_Audit also
        //    writes "... updated User #N: account status 'Active' -> 'Suspended'." to SYSTEM_LOGS.
        target.AccountStatus = newStatus;
        _db.AdminActions.Add(AdminAction.ForAdmin(adminUserId, "Account " + newStatus, target.UserId, cleanReason));
        try
        {
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex, "Admin {AdminUserId} could not change administrator {TargetUserId}.", adminUserId, targetUserId);
            return new(ChangeStatusOutcome.InvalidTransition, $"{name}'s account could not be changed. Another administrator may have just changed it; the list shows the latest.");
        }

        _logger.LogInformation("Admin {AdminUserId} changed administrator {TargetUserId} to {NewStatus}.", adminUserId, target.UserId, newStatus);
        var done = action switch
        {
            AccountAction.Suspend => "suspended",
            AccountAction.Deactivate => "deactivated",
            AccountAction.Reactivate => "reactivated",
            _ => "restored"
        };
        return new(ChangeStatusOutcome.Success, $"{name} was {done}.");
    }
}
