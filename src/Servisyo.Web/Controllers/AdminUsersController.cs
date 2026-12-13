using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;

namespace Servisyo.Web.Controllers;

/// Admin > Users: the customers (status changes, the "View" pop-up) and, database v2.15, the Admins tab: register a new
/// administrator (only a signed-in administrator can; public sign-up is Customer / Service Provider only) and change
/// another administrator's status (never one's own).
[Authorize(Roles = Roles.Administrator)]
[Route("admin/users")]
public class AdminUsersController : Controller
{
    private readonly IUserManagementService _users;
    private readonly IAdminAccountService _admins;

    public AdminUsersController(IUserManagementService users, IAdminAccountService admins)
    {
        _users = users;
        _admins = admins;
    }

    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, string? status, int page = 1, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var adminId)) return Forbid();

        var vm = await _users.GetCustomersAsync(adminId, new UserListQuery { Q = q, Status = status, Page = page }, ct);
        if (vm is null) return await EndSessionAsync();

        vm.FlashMessage = TempData["Flash"] as string;
        vm.FlashIsError = TempData["FlashKind"] as string == "error";
        return View(vm);
    }

    /// The "View" pop-up (partial=true, fetched by admin-approval.js) or the same content as a normal page.
    [HttpGet("{userId:int}")]
    public async Task<IActionResult> Details(int userId, string? q, string? status, int page = 1, bool partial = false, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var adminId)) return Forbid();

        var lookup = await _users.GetCustomerDetailsAsync(adminId, userId, ct);
        if (lookup.Outcome == CustomerDetailsOutcome.NotAllowed) return await EndSessionAsync();
        if (lookup.Outcome == CustomerDetailsOutcome.NotFound) return NotFound();

        var vm = lookup.Details!;
        vm.ReturnQ = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        vm.ReturnStatus = status is "Active" or "Suspended" or "Deactivated" ? status : "All";
        vm.ReturnPage = Math.Max(1, page);
        return partial ? PartialView("_CustomerDetails", vm) : View("Details", vm);
    }

    [HttpPost("status")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeStatus(ChangeStatusForm form, CancellationToken ct)
    {
        if (!TryGetUserId(out var adminId)) return Forbid();

        if (!ModelState.IsValid)
            return Flash("error", "Please check the form and try again.", form);

        if (!Enum.TryParse<AccountAction>(form.Action, ignoreCase: true, out var action) || !Enum.IsDefined(action))
            return Flash("error", "That action is not recognised.", form);

        // The admin id comes from the sign-in cookie; the browser only says WHICH customer and WHAT to do.
        var result = await _users.ChangeStatusAsync(adminId, form.UserId, action, form.Reason, ct);

        if (result.Outcome == ChangeStatusOutcome.NotAllowed)
            return await EndSessionAsync();     // this admin account is no longer active

        return Flash(result.Outcome == ChangeStatusOutcome.Success ? "ok" : "error", result.Message, form);
    }

    // ------------------------------------------------------------------ administrators (database v2.15)

    [HttpGet("admins")]
    public async Task<IActionResult> Admins(CancellationToken ct)
    {
        if (!TryGetUserId(out var adminId)) return Forbid();

        var vm = await _admins.GetAdminsAsync(adminId, ct);
        if (vm is null) return await EndSessionAsync();

        vm.FlashMessage = TempData["Flash"] as string;
        vm.FlashIsError = TempData["FlashKind"] as string == "error";
        return View(vm);
    }

    [HttpGet("admins/register")]
    public async Task<IActionResult> RegisterAdmin(CancellationToken ct)
    {
        if (!TryGetUserId(out var adminId)) return Forbid();

        var vm = await _admins.GetRegistrationPageAsync(adminId, null, ct);
        if (vm is null) return await EndSessionAsync();
        return View(vm);
    }

    [HttpPost("admins/register")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegisterAdmin([Bind(Prefix = "Form")] AdminRegistrationViewModel form, CancellationToken ct)
    {
        if (!TryGetUserId(out var adminId)) return Forbid();

        // the service checks everything again (a request can skip the page) and saves nothing when something is wrong
        var result = await _admins.RegisterAsync(adminId, form, ct);
        if (result.Outcome == AdminRegistrationOutcome.NotAllowed) return await EndSessionAsync();
        if (result.Outcome == AdminRegistrationOutcome.Success)
        {
            TempData["Flash"] = result.Message;
            TempData["FlashKind"] = "ok";
            return RedirectToAction(nameof(Admins));
        }

        // the page again with what was typed (never the passwords) and each problem under its box
        ModelState.Clear();
        foreach (var (field, message) in result.FieldErrors)
            ModelState.AddModelError("Form." + field, message);
        var vm = await _admins.GetRegistrationPageAsync(adminId, form, ct);
        if (vm is null) return await EndSessionAsync();
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return View(vm);
    }

    /// The live "already registered?" check of the email box (jQuery validation [Remote]): true, or the message.
    [HttpGet("email-available")]
    public async Task<IActionResult> EmailAvailable([FromQuery(Name = "Form.Email")] string? formEmail, [FromQuery] string? email, CancellationToken ct)
    {
        var available = await _admins.IsEmailAvailableAsync(formEmail ?? email, ct);
        return Json(available ? (object)true : AdminAccountRules.EmailTaken);
    }

    [HttpPost("admins/status")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeAdminStatus(ChangeStatusForm form, CancellationToken ct)
    {
        if (!TryGetUserId(out var adminId)) return Forbid();

        if (!ModelState.IsValid || !Enum.TryParse<AccountAction>(form.Action, ignoreCase: true, out var action) || !Enum.IsDefined(action))
            return AdminsFlash("error", "Please check the form and try again.");

        // the admin id comes from the sign-in cookie; the service refuses the own account and anything not an administrator
        var result = await _admins.ChangeStatusAsync(adminId, form.UserId, action, form.Reason, ct);
        if (result.Outcome == ChangeStatusOutcome.NotAllowed) return await EndSessionAsync();
        return AdminsFlash(result.Outcome == ChangeStatusOutcome.Success ? "ok" : "error", result.Message);
    }

    private IActionResult AdminsFlash(string kind, string message)
    {
        TempData["Flash"] = message;
        TempData["FlashKind"] = kind;
        return RedirectToAction(nameof(Admins));
    }

    private IActionResult Flash(string kind, string message, ChangeStatusForm form)
    {
        TempData["Flash"] = message;
        TempData["FlashKind"] = kind;
        return RedirectToAction(nameof(Index), new { q = form.Q, status = form.Status, page = form.Page });
    }

    private bool TryGetUserId(out int userId) =>
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private async Task<IActionResult> EndSessionAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction("Login", "Account");
    }
}
