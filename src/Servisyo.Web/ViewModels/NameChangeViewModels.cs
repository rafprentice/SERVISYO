using System.Globalization;
using Servisyo.Web.Models;

namespace Servisyo.Web.ViewModels;

/// Database v2.8: an approved provider's name is locked (ProviderLockRules), so they ASK an administrator to change it.
/// Database v2.14: the request covers the whole locked profile (a PROFILE change request): first, middle and last name,
/// business name, phone number, address and base fee, with a reason. The form starts from the saved values; the
/// administrator sees each changed field as old -> new, and approving saves them all (the audit triggers log each one).
/// The rules are the registration rules: names letters only (the middle name optional, 2+ characters when given),
/// a Philippine mobile number, a Cebu City address from the list, a base fee from 1 to 100,000 PHP.
public static class NameChangeRules
{
    public const int MaxNameLength = InputRules.MaxNameLength;      // USERS.FIRST_NAME / MIDDLE_NAME / LAST_NAME (100)
    public const int MaxReasonLength = 255;                         // PROVIDER_NAME_CHANGE_REQUESTS.REASON
    public const int MaxBusinessNameLength = ProfileRules.MaxBusinessNameLength;   // 155

    public const string PendingLabel = "Pending Admin Approval";
    public const string ApprovedLabel = "Approved";
    public const string RejectedLabel = "Not approved";

    public const string FirstMissing = "Enter your first name.";
    public const string LastMissing = "Enter your last name.";
    public const string TooLong = "A name can be at most 100 characters.";
    public const string BusinessMissing = "Enter your business name.";
    public const string BusinessTooLong = "The business name can be at most 155 characters.";
    public const string PhoneMissing = "Enter your phone number.";
    public const string AddressMissing = "Choose your business address.";
    public const string NothingChanged = "Nothing was changed. Change at least one of the details before sending the request.";
    public const string ReasonMissing = "Tell the administrator why these details should change (for example: married, a new phone number or a new address).";
    public const string ReasonTooLong = "The reason can be at most 255 characters.";
    public const string OnePending = "You already have a profile change request waiting for an administrator. Cancel it first if you want to send a different one.";
    public const string Sent = "Your profile change request was sent. An administrator will review it; your profile stays the same until it is approved.";
    public const string Cancelled = "Your profile change request was cancelled.";
    public const string NotFound = "That profile change request was not found. It may have been answered already.";

    /// "Juan Reyes Santos" (the middle name only when there is one).
    public static string FullName(string? first, string? middle, string? last) =>
        string.Join(" ", new[] { first, middle, last }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));

    /// "₱1,500.00"; "(none)" when there is no base fee.
    public static string Fee(decimal? fee) => fee is decimal f ? "₱" + f.ToString("N2", CultureInfo.InvariantCulture) : "(none)";

    private static readonly TimeSpan Manila = TimeSpan.FromHours(8);    // the Philippines has no daylight saving

    /// A UTC time shown in Cebu time: "Nov 12, 2026, 9:05 AM".
    public static string When(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(Manila).ToString("MMM d, yyyy, h:mm tt", CultureInfo.InvariantCulture);

    /// A UTC time shown as a Cebu date: "Nov 12, 2026".
    public static string Date(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(Manila).ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

    /// The badge of a request: (text, colour).
    public static (string Label, string Tone) Badge(string status) => status switch
    {
        NameChangeStatuses.Pending => (PendingLabel, "pending"),
        NameChangeStatuses.Approved => (ApprovedLabel, "completed"),
        _ => (RejectedLabel, "danger")
    };
}

/// The locked profile values of a provider: what is saved now, or what a request asks for. A request sent before v2.14
/// only has the name (BusinessName etc. null).
public sealed record ProfileValues(string First, string? Middle, string Last, string? BusinessName, string? Phone, string? Address, decimal? BaseFee)
{
    public string FullName => NameChangeRules.FullName(First, Middle, Last);
    public bool HasBusinessDetails => BusinessName is not null;
}

/// One changed field: "Phone number  09171234567 -> 09181234567". Old is null when it is not known (an answered request).
public sealed record ProfileChangeLine(string Label, string? Old, string New);

public static class ProfileChanges
{
    public const string Name = "Name";
    public const string BusinessName = "Business name";
    public const string Phone = "Phone number";
    public const string Address = "Address";
    public const string BaseFee = "Base fee";

    private static string Show(string? value) => string.IsNullOrWhiteSpace(value) ? "(none)" : value.Trim();

    /// The fields the request changes, old -> new, in form order. Text is compared exactly (a capital letter is a change),
    /// like the audit triggers do. A name-only request (before v2.14) only compares the name.
    public static IReadOnlyList<ProfileChangeLine> Between(ProfileValues now, ProfileValues asked)
    {
        var lines = new List<ProfileChangeLine>();
        static bool Same(string? a, string? b) => string.Equals(a?.Trim() ?? "", b?.Trim() ?? "", StringComparison.Ordinal);
        if (!Same(now.First, asked.First) || !Same(now.Middle, asked.Middle) || !Same(now.Last, asked.Last))
            lines.Add(new(Name, Show(now.FullName), Show(asked.FullName)));
        if (!asked.HasBusinessDetails) return lines;

        void Text(string label, string? old, string? @new)
        {
            if (!string.Equals(old?.Trim() ?? "", @new?.Trim() ?? "", StringComparison.Ordinal)) lines.Add(new(label, Show(old), Show(@new)));
        }
        Text(BusinessName, now.BusinessName, asked.BusinessName);
        Text(Phone, now.Phone, asked.Phone);
        Text(Address, now.Address, asked.Address);
        if (now.BaseFee != asked.BaseFee) lines.Add(new(BaseFee, NameChangeRules.Fee(now.BaseFee), NameChangeRules.Fee(asked.BaseFee)));
        return lines;
    }

    /// Everything a request asks for (an answered request: the old values are not known any more).
    public static IReadOnlyList<ProfileChangeLine> Requested(ProfileValues asked)
    {
        var lines = new List<ProfileChangeLine> { new(Name, null, Show(asked.FullName)) };
        if (!asked.HasBusinessDetails) return lines;
        lines.Add(new(BusinessName, null, Show(asked.BusinessName)));
        lines.Add(new(Phone, null, Show(asked.Phone)));
        lines.Add(new(Address, null, Show(asked.Address)));
        lines.Add(new(BaseFee, null, NameChangeRules.Fee(asked.BaseFee)));
        return lines;
    }

    /// The ADMIN_ACTIONS reason: "name 'Mary Cruz Reyes' to 'Mary Cruz Santos'; phone number '0917...' to '0918...'".
    public static string Summary(IReadOnlyList<ProfileChangeLine> changes) =>
        string.Join("; ", changes.Select(c => $"{c.Label.ToLowerInvariant()} '{c.Old}' to '{c.New}'"));
}

/// The "Request Profile Change" form. Nothing here says WHO the provider is: that always comes from the sign-in cookie.
public class NameChangeForm
{
    public string? FirstName { get; set; }
    public string? MiddleName { get; set; }
    public string? LastName { get; set; }

    // database v2.14
    public string? BusinessName { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Address { get; set; }
    public decimal? BaseFee { get; set; }

    public string? Reason { get; set; }
}

/// One request as the provider sees it on My Profile. Changes: old -> new while it waits; for an answered one, what it asked.
public sealed record NameChangeLine(int RequestId, string NewName, string Reason, string Status, string Label, string Tone, string WhenText,
    bool IsProfileRequest, IReadOnlyList<ProfileChangeLine> Changes);

/// The "Locked Profile Details" card of My Profile (approved providers only).
public class NameChangeSectionViewModel
{
    public string CurrentName { get; set; } = string.Empty;

    /// The saved values, one box each (the page warns before sending a request that changes nothing).
    public string CurrentFirst { get; set; } = string.Empty;
    public string? CurrentMiddle { get; set; }
    public string CurrentLast { get; set; } = string.Empty;
    public string CurrentBusinessName { get; set; } = string.Empty;
    public string? CurrentPhone { get; set; }
    public string? CurrentAddress { get; set; }
    public decimal? CurrentBaseFee { get; set; }
    public string CurrentBaseFeeText => NameChangeRules.Fee(CurrentBaseFee);

    /// The request that waits for an administrator (only one at a time).
    public NameChangeLine? Pending { get; set; }

    /// The answer to the latest request, when none is waiting.
    public NameChangeLine? LastAnswer { get; set; }

    public bool CanRequest => Pending is null;

    /// The Cebu City addresses of the registration form, plus the saved address when it is not one of them (it may be kept).
    public IReadOnlyList<string> AddressOptions { get; set; } = Array.Empty<string>();

    // the pop-up: the saved values to start from, or what was typed when the server refused it
    public NameChangeForm Form { get; set; } = new();
    public IReadOnlyDictionary<string, string> FieldErrors { get; set; } = new Dictionary<string, string>();
    public string? FormError { get; set; }
    public bool OpenDialog { get; set; }

    public string? ErrorFor(string field) => FieldErrors.TryGetValue(field, out var message) ? message : null;
}

public enum NameChangeOutcome { Success, NotAllowed, Invalid, NotFound }

public sealed record NameChangeResult(NameChangeOutcome Outcome, string Message, IReadOnlyDictionary<string, string> FieldErrors)
{
    public bool Done => Outcome == NameChangeOutcome.Success;
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();
    public static NameChangeResult Ok(string message) => new(NameChangeOutcome.Success, message, None);
    public static NameChangeResult Refused(NameChangeOutcome outcome, string message) => new(outcome, message, None);
}

// ---------------------------------------------------------------------------------------------- administrator

/// The tabs of Admin > Name Changes.
public static class NameChangeTabs
{
    public const string All = "All";

    /// Unknown or empty = Pending (the requests that need an answer come first).
    public static string Normalize(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "approved" => NameChangeStatuses.Approved,
        "rejected" => NameChangeStatuses.Rejected,
        "all" => All,
        _ => NameChangeStatuses.Pending
    };
}

public class NameChangeRowViewModel
{
    public int RequestId { get; set; }
    public int ProviderId { get; set; }
    public string CurrentName { get; set; } = string.Empty;
    public string Initials { get; set; } = string.Empty;
    public string BusinessName { get; set; } = string.Empty;
    public string? AccountNote { get; set; }               // "Suspended" / "Deactivated"
    public string NewName { get; set; } = string.Empty;

    /// Database v2.14: what the request changes (Pending: old -> new against the saved profile; answered: what it asked).
    public bool IsProfileRequest { get; set; }
    public IReadOnlyList<ProfileChangeLine> Changes { get; set; } = Array.Empty<ProfileChangeLine>();

    /// A higher base fee leaves some active services below it (they stay as they are until their price is changed).
    public string? Warning { get; set; }

    public string Reason { get; set; } = string.Empty;
    public string RequestedText { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string StatusLabel { get; set; } = string.Empty;
    public string StatusTone { get; set; } = string.Empty;
    public string? DecidedText { get; set; }               // "Approved by Maria on Nov 12, 2026"
    public bool CanDecide => Status == NameChangeStatuses.Pending;
}

public class NameChangesPageViewModel
{
    public PortalShellViewModel Shell { get; set; } = new() { Role = "Admin" };
    public string Status { get; set; } = NameChangeStatuses.Pending;
    public int CountPending { get; set; }
    public int CountApproved { get; set; }
    public int CountRejected { get; set; }
    public int CountAll => CountPending + CountApproved + CountRejected;
    public int Page { get; set; } = 1;
    public int PageCount { get; set; } = 1;
    public IReadOnlyList<NameChangeRowViewModel> Rows { get; set; } = Array.Empty<NameChangeRowViewModel>();
}

/// "Approve" / "Reject" on Admin > Profile Changes. The administrator comes from the sign-in cookie; the request is in the address.
public class NameChangeDecisionForm
{
    public string? Decision { get; set; }
    public string? ReturnStatus { get; set; }
    public int ReturnPage { get; set; } = 1;
}

public enum NameChangeDecisionOutcome { Success, NotAllowed, NotFound, Invalid }

public sealed record NameChangeDecisionResult(NameChangeDecisionOutcome Outcome, string Message);
