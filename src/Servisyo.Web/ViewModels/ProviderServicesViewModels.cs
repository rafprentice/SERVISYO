using System.Globalization;
using System.Text.RegularExpressions;

namespace Servisyo.Web.ViewModels;

/// How prices and durations are written on the My Services page.
public static class ServiceFormat
{
    /// 800 -> "₱800",  1500 -> "₱1,500",  850.5 -> "₱850.50"
    public static string Peso(decimal price) =>
        "₱" + (price == decimal.Truncate(price)
            ? price.ToString("N0", CultureInfo.InvariantCulture)
            : price.ToString("N2", CultureInfo.InvariantCulture));

    /// 30 -> "30 min",  60 -> "1 hr",  90 -> "1 hr 30 min",  120 -> "2 hrs"
    public static string Duration(int minutes)
    {
        if (minutes < 60) return $"{minutes} min";
        var hours = minutes / 60;
        var rest = minutes % 60;
        var h = hours == 1 ? "1 hr" : $"{hours} hrs";
        return rest == 0 ? h : $"{h} {rest} min";
    }
}

/// The choices offered in the "How long does it take?" list.
/// The booking rules (Stage 9) use this length to stop two jobs from overlapping.
public static class ServiceDurations
{
    public const int Default = 60;
    public static readonly int[] Choices = { 30, 60, 90, 120, 180, 240, 300, 360, 480 };
}

/// The values posted by the "Add New Service" dialog.
public class AddServiceForm
{
    public string? ServiceName { get; set; }
    public string? Description { get; set; }
    public int? CategoryId { get; set; }
    public decimal? Price { get; set; }
    public int? DurationMinutes { get; set; } = ServiceDurations.Default;
}

/// The values posted by the "Edit Service" dialog. The duration is not edited here (it is kept as it is).
/// Nothing here says WHICH provider: that is the signed-in user; the service id is in the address.
public class EditServiceForm
{
    public string? ServiceName { get; set; }
    public string? Description { get; set; }
    public int? CategoryId { get; set; }
    public decimal? Price { get; set; }
}

/// Database v2.14: the name and price rules of Add New Service and Edit Service (usp_AddService checks the same).
///   - one provider cannot have two services with the same name in the SAME category ("Aircon Cleaning" under Cleaning
///     twice); the same name in another category is fine. Capital letters and extra spaces do not make a new name.
///   - a price is more than 0 and at least the provider's base fee (BASE_FEE, e.g. 500 -> 500 or more). A price saved
///     before v2.14 that is lower stays as it is until the provider changes that price.
public static class ServiceRules
{
    public const string DuplicateMessage = "You already have a service with this name under this category.";
    public const string PriceMissing = "Enter a price, for example 800.";
    public const string PriceNotPositive = "The price must be more than ₱0.";

    /// v2.16: a service costs at most 100,000 PHP, the same as the highest base fee (BaseFeeRules.Max); usp_AddService too.
    public const decimal MaxPrice = 100_000m;
    public const string PriceTooHigh = "The price can be at most ₱100,000.00.";

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// "The price must be at least your base fee (₱500.00)."
    public static string BelowBaseFee(decimal baseFee) =>
        $"The price must be at least your base fee (₱{baseFee.ToString("N2", CultureInfo.InvariantCulture)}).";

    /// "  Aircon   Cleaning " -> "Aircon Cleaning" (what is saved).
    public static string NormalizeName(string? name) => Spaces.Replace((name ?? string.Empty).Trim(), " ");

    /// Two names are the same when they only differ in capital letters or spaces.
    public static bool SameName(string? a, string? b) =>
        string.Equals(NormalizeName(a), NormalizeName(b), StringComparison.OrdinalIgnoreCase);

    /// The lowest price a provider may set: the base fee (a provider without one: anything more than 0).
    public static decimal? MinPrice(decimal? baseFee) => baseFee is > 0 ? baseFee : null;
}

/// A service that is part of an active booking (Pending, Accepted or In Progress: ActiveBookingRules) cannot be edited,
/// so its price cannot change while a customer is waiting for, or getting, the job.
public static class ServiceEditRules
{
    public const string LockedMessage = "Editing is locked while there are active bookings for this service to prevent price tampering.";
}

/// The value posted by the Activate / Deactivate button. "Activate" is the state the provider WANTS,
/// so pressing a button twice (or in two tabs) cannot flip the service back and forth.
public class ServiceStatusForm
{
    public bool Activate { get; set; }
}

public class ServiceCardViewModel
{
    public int ServiceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int DurationMinutes { get; set; }
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public bool IsActive { get; set; }

    /// True while the service has an active booking: the Edit button is locked (ServiceEditRules).
    public bool EditLocked { get; set; }

    public string StatusText => IsActive ? "Active" : "Inactive";
    public string StatusTone => IsActive ? "completed" : "muted";        // green / grey
    public string PriceText => ServiceFormat.Peso(Price);
    public string MetaText => string.IsNullOrWhiteSpace(CategoryName)
        ? ServiceFormat.Duration(DurationMinutes)
        : $"{ServiceFormat.Duration(DurationMinutes)} · {CategoryName}";
}

public sealed record CategoryChoice(int CategoryId, string Name);

public class ServicesPageViewModel
{
    public PortalShellViewModel Shell { get; set; } = new() { Role = "Provider" };
    public IReadOnlyList<ServiceCardViewModel> Cards { get; set; } = Array.Empty<ServiceCardViewModel>();

    /// Active categories the provider can pick from in the Add dialog.
    public IReadOnlyList<CategoryChoice> Categories { get; set; } = Array.Empty<CategoryChoice>();
    public IReadOnlyList<(int Minutes, string Label)> DurationOptions { get; set; } = Array.Empty<(int, string)>();

    /// Database v2.14: the provider's base fee, the lowest price a new or changed price may have (null: none saved).
    public decimal? BaseFee { get; set; }
    public decimal? MinPrice => ServiceRules.MinPrice(BaseFee);
    public string? MinPriceText => MinPrice is decimal m ? "₱" + m.ToString("N2", CultureInfo.InvariantCulture) : null;

    // the Add dialog: closed normally; open again (with what was typed and the problems) when the server rejected it
    public bool ShowAddDialog { get; set; }
    public AddServiceForm Form { get; set; } = new();
    public IReadOnlyDictionary<string, string> FieldErrors { get; set; } = new Dictionary<string, string>();
    public string? FormError { get; set; }

    // the Edit dialog: closed normally; open again for EditServiceId when the server rejected the changes
    public int? EditServiceId { get; set; }
    public EditServiceForm EditForm { get; set; } = new();
    public IReadOnlyDictionary<string, string> EditErrors { get; set; } = new Dictionary<string, string>();
    public string? EditFormError { get; set; }
    public bool ShowEditDialog => EditServiceId is not null;

    public string? FlashMessage { get; set; }
    public bool FlashIsError { get; set; }

    public string? ErrorFor(string field) => FieldErrors.TryGetValue(field, out var e) ? e : null;
    public string? EditErrorFor(string field) => EditErrors.TryGetValue(field, out var e) ? e : null;
}

public sealed record ServicesPageResult(ProviderDashboardAccess Access, ServicesPageViewModel? Page);

/// Added = true when the service was saved. Otherwise FieldErrors says which boxes need fixing and Message is the general problem.
public sealed record AddServiceResult(ProviderDashboardAccess Access, bool Added, IReadOnlyDictionary<string, string> FieldErrors, string Message);

public enum ServiceStatusOutcome { Success, NotFound, NoChange }

public sealed record ServiceStatusResult(ProviderDashboardAccess Access, ServiceStatusOutcome Outcome, string Message)
{
    public bool Succeeded => Outcome == ServiceStatusOutcome.Success;
}

public enum EditServiceOutcome { Saved, NoChange, Invalid, Locked, NotFound, Failed }

/// Saved / NoChange: done. Invalid: FieldErrors says which boxes need fixing. Locked: the service has an active booking.
public sealed record EditServiceResult(ProviderDashboardAccess Access, EditServiceOutcome Outcome, IReadOnlyDictionary<string, string> FieldErrors, string Message)
{
    public bool Succeeded => Outcome is EditServiceOutcome.Saved or EditServiceOutcome.NoChange;
}
