using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;

namespace Servisyo.Web.Controllers;

/// "My Services": a provider's own offerings. Provider accounts only; the provider is always taken from the sign-in cookie.
[Authorize(Roles = Roles.ServiceProvider)]
[Route("provider/services")]
public class ProviderServicesController : Controller
{
    private readonly IProviderOfferingsService _offerings;

    private readonly IProviderLiveUpdates _providerLive;     // customers' pages follow provider changes live

    public ProviderServicesController(IProviderOfferingsService offerings, IProviderLiveUpdates providerLive)
    {
        _offerings = offerings;
        _providerLive = providerLive;
    }

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Forbid();

        var result = await _offerings.GetAsync(userId, null, null, ct);
        var denied = Denied(result.Access);
        if (denied is not null) return await denied;

        var page = result.Page!;
        page.FlashMessage = TempData["Flash"] as string;
        page.FlashIsError = TempData["FlashKind"] as string == "error";
        return View(page);
    }

    [HttpPost("")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(AddServiceForm form, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Forbid();

        var result = await _offerings.AddAsync(userId, form, ct);
        var denied = Denied(result.Access);
        if (denied is not null) return await denied;

        if (result.Added)
        {
            await _providerLive.ChangedByUserAsync(userId, ProviderChange.Services);
            TempData["Flash"] = result.Message;
            TempData["FlashKind"] = "ok";
            return RedirectToAction(nameof(Index));          // reload so a refresh does not add the service twice
        }

        // show the page again with the dialog open, what the provider typed, and the problems
        var again = await _offerings.GetAsync(userId, form, result, ct);
        var deniedAgain = Denied(again.Access);
        if (deniedAgain is not null) return await deniedAgain;

        return View(nameof(Index), again.Page!);
    }

    [HttpPost("{serviceId:int}/status")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(int serviceId, ServiceStatusForm form, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Forbid();

        // The provider comes from the sign-in cookie; the browser only says WHICH service and what state it wants.
        var result = await _offerings.SetActiveAsync(userId, serviceId, form.Activate, ct);
        var denied = Denied(result.Access);
        if (denied is not null) return await denied;
        if (result.Succeeded) await _providerLive.ChangedByUserAsync(userId, ProviderChange.Services);

        TempData["Flash"] = result.Message;
        TempData["FlashKind"] = result.Succeeded ? "ok" : "error";
        return RedirectToAction(nameof(Index));
    }

    /// "Edit Service": name, category, description and price. Refused while the service has an active booking.
    [HttpPost("{serviceId:int}/edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int serviceId, EditServiceForm form, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Forbid();

        // The provider comes from the sign-in cookie; the browser only says WHICH service and the new values.
        var result = await _offerings.UpdateAsync(userId, serviceId, form, ct);
        var denied = Denied(result.Access);
        if (denied is not null) return await denied;

        if (result.Outcome == EditServiceOutcome.Invalid)
        {
            // show the page again with the Edit dialog open, what the provider typed, and the problems
            var again = await _offerings.GetWithRejectedEditAsync(userId, serviceId, form, result, ct);
            var deniedAgain = Denied(again.Access);
            if (deniedAgain is not null) return await deniedAgain;

            return View(nameof(Index), again.Page!);
        }

        if (result.Succeeded) await _providerLive.ChangedByUserAsync(userId, ProviderChange.Services);
        TempData["Flash"] = result.Message;
        TempData["FlashKind"] = result.Succeeded ? "ok" : "error";
        return RedirectToAction(nameof(Index));               // reload so a refresh does not send the form twice
    }

    // Pending applicants wait on their own page; rejected providers see the dashboard message; anything else is signed out.
    private Task<IActionResult>? Denied(ProviderDashboardAccess access) => access switch
    {
        ProviderDashboardAccess.Allowed => null,
        ProviderDashboardAccess.Pending => Task.FromResult<IActionResult>(RedirectToAction("PendingApproval", "Account")),
        ProviderDashboardAccess.Rejected => Task.FromResult<IActionResult>(RedirectToAction("Provider", "Dashboard")),
        _ => EndSessionAsync()
    };

    private bool TryGetUserId(out int userId) =>
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private async Task<IActionResult> EndSessionAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction("Login", "Account");
    }
}
