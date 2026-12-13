using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Servisyo.Web.Models;

namespace Servisyo.Web.ViewModels;

/// Database v2.15: the rules of Admin > Users > "+ Register Admin". The same patterns run in the browser (jQuery
/// unobtrusive validation, red while wrong and back to normal once right, like the customer and provider sign-up pages)
/// and on the server (AdminAccountService), so a request that skips the browser is still refused.
public static class AdminAccountRules
{
    private const string L = "A-Za-zÀ-ÖØ-öø-ÿ";             // letters, accented ones too (José, Peñaranda)

    /// Letters and spaces only, at least two words: "Juan dela Cruz" (no numbers, apostrophes or hyphens). v2.16: one
    /// middle initial with a dot between the first and the last name is allowed too: "Ricardo M. Balsanilya".
    public const string FullName = "^\\s*[" + L + "]+(\\s+[" + L + "]+)*(\\s+[" + L + "]\\.)?(\\s+[" + L + "]+)+\\s*$";
    public const int MaxFullNameLength = 201;                // FIRST_NAME (100) + a space + LAST_NAME (100)

    public const string FullNameMissing = "Please enter the full name.";
    public const string FullNameMessage = "Please enter the first and last name using letters and spaces only (a middle initial like \"M.\" is fine).";
    public const string EmailMissing = "Please enter an email address.";
    public const string EmailTaken = "This email address is already registered.";
    public const string PasswordMissing = "Please enter a password.";
    public const string PasswordTooShort = "Password must be at least 8 characters.";
    public const string ConfirmMissing = "Please confirm the password.";
    public const string ConfirmMismatch = "The passwords do not match.";
    public const string SelfLock = "You cannot suspend or deactivate your own administrator account.";
    public const string NotAnAdmin = "That administrator account was not found.";
    public const string Registered = "{0} ({1}) is now an administrator and can sign in.";

    public static bool IsFullName(string? value) => value is not null && Regex.IsMatch(value, FullName);

    /// The name as it is saved (spaces already cleaned): a middle initial ("M." or "M") between the first and the last name
    /// goes to MIDDLE_NAME as "M." and the words before it are the first name ("Juan Carlos M. Dela Cruz" -> "Juan Carlos",
    /// "M.", "Dela Cruz"); without one, the first word is the first name and the rest the last name ("Nina Santos Cruz").
    public static (string First, string? Middle, string Last) SplitFullName(string normalizedName)
    {
        var words = normalizedName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2) return (normalizedName, null, string.Empty);
        static bool IsInitial(string w) => char.IsLetter(w[0]) && (w.Length == 1 || (w.Length == 2 && w[1] == '.'));
        var at = Array.FindIndex(words, 1, IsInitial);
        if (at > 0 && at < words.Length - 1)
            return (string.Join(' ', words[..at]), char.ToUpperInvariant(words[at][0]) + ".", string.Join(' ', words[(at + 1)..]));
        return (words[0], null, string.Join(' ', words[1..]));
    }
}

/// The "Register New Administrator" form. Nothing here says WHO is registering: that is the signed-in administrator.
public class AdminRegistrationViewModel
{
    [Required(ErrorMessage = AdminAccountRules.FullNameMissing), StringLength(AdminAccountRules.MaxFullNameLength)]
    [RegularExpression(AdminAccountRules.FullName, ErrorMessage = AdminAccountRules.FullNameMessage)]
    [Display(Name = "Full Name")]
    public string FullName { get; set; } = string.Empty;

    /// Checked while typing (GET admin/users/email-available) and again on the server when the form is sent.
    [Required(ErrorMessage = AdminAccountRules.EmailMissing), StringLength(InputRules.MaxEmailLength)]
    [RegularExpression(InputRules.Email, ErrorMessage = InputRules.EmailMessage)]
    [Remote("EmailAvailable", "AdminUsers", ErrorMessage = AdminAccountRules.EmailTaken)]
    [Display(Name = "Email Address")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = AdminAccountRules.PasswordMissing), DataType(DataType.Password)]
    [StringLength(PasswordRules.MaxLength, MinimumLength = PasswordRules.MinLength, ErrorMessage = AdminAccountRules.PasswordTooShort)]
    [RegularExpression(InputRules.Password, ErrorMessage = InputRules.PasswordMessage)]
    public string Password { get; set; } = string.Empty;

    [Required(ErrorMessage = AdminAccountRules.ConfirmMissing), DataType(DataType.Password)]
    [Compare(nameof(Password), ErrorMessage = AdminAccountRules.ConfirmMismatch)]
    [Display(Name = "Confirm Password")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

/// The Register New Administrator page.
public class AdminRegistrationPageViewModel
{
    public PortalShellViewModel Shell { get; set; } = new() { Role = "Admin" };
    public AdminRegistrationViewModel Form { get; set; } = new();
}

public enum AdminRegistrationOutcome { Success, Invalid, NotAllowed }

/// FieldErrors: one message per form field ("FullName", "Email", "Password", "ConfirmPassword").
public sealed record AdminRegistrationResult(AdminRegistrationOutcome Outcome, string Message,
    IReadOnlyDictionary<string, string> FieldErrors, int? NewUserId = null);

/// One administrator on the Admins tab. On the signed-in administrator's own row the buttons are LockedActions (shown
/// disabled), so nobody can suspend or deactivate themselves.
public class AdminRowViewModel : UserRowViewModel
{
    public bool IsSelf { get; set; }
    public string RegisteredText { get; set; } = string.Empty;    // "Jan 5, 2026 9:00 AM" (Cebu time)
    public string LastActiveText { get; set; } = string.Empty;
    public IReadOnlyList<UserActionInfo> LockedActions { get; set; } = Array.Empty<UserActionInfo>();
}

/// Admin > Users > Admins.
public class AdminsPageViewModel
{
    public PortalShellViewModel Shell { get; set; } = new() { Role = "Admin" };
    public IReadOnlyList<AdminRowViewModel> Rows { get; set; } = Array.Empty<AdminRowViewModel>();
    public int CountCustomers { get; set; }
    public int CountAdmins => Rows.Count;
    public int CountActiveAdmins => Rows.Count(r => r.Status == AccountStatuses.Active);

    // one-time message after an action (set by the controller)
    public string? FlashMessage { get; set; }
    public bool FlashIsError { get; set; }
}
