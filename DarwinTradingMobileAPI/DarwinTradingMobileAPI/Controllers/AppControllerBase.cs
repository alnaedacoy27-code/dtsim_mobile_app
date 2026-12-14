using DarwinTradingMobileAPI.Services;
using Microsoft.AspNetCore.Mvc;

namespace DarwinTradingMobileAPI.Controllers;

/// <summary>
/// Every phone controller inherits this. The user's role and status come from the database on every
/// request (loaded by the session check in Program.cs), never from the token.
/// </summary>
public abstract class AppControllerBase : ControllerBase
{
    /// <summary>The signed-in user as they are right now; null only on a request that skipped the session check.</summary>
    protected LiveUser? Me => HttpContext.Items["LiveUser"] as LiveUser;

    protected int CurrentUserId() => Me?.Id ?? 0;

    /// <summary>The text shown when the user may not use this part of the app.</summary>
    protected virtual string NoAccessMessage => "You don't have access to this feature.";

    protected IActionResult NoAccess() =>
        StatusCode(StatusCodes.Status403Forbidden, new
        {
            code = "NO_ACCESS",
            message = NoAccessMessage
        });

    /// <summary>
    /// Checked on every request with the live role, so a permission or role change on the desktop
    /// applies at once. The phone app permission itself is checked too.
    /// </summary>
    protected bool HasAccess(string module)
    {
        var me = Me;
        if (me is null || me.Id <= 0) return false;

        var auth = HttpContext.RequestServices.GetRequiredService<AuthService>();
        var permissions = auth.GetPermissions(me.Id, me.Role);
        if (!MobileAccess.CanUseApp(permissions, me.Role)) return false;

        return permissions.TryGetValue(module, out var allowed) && allowed;
    }

    /// <summary>
    /// Who approves a price change: the signed-in user when they are an Admin or the Superadmin (role read live
    /// from the database), otherwise an Admin whose login came with the request. Returns the answer to send when that
    /// login is wrong, otherwise null (approver is null when nobody approved). what names the change in the messages
    /// ("a supplier price change", "a box price change"); module is the audit trail module of a failed try.
    /// </summary>
    protected IActionResult? Approve(bool confirmed, string? username, string? password, out string? approver,
        string what = "a supplier price change", string module = "Delivery")
    {
        approver = null;
        if (!confirmed) return null;
        var auth = HttpContext.RequestServices.GetRequiredService<AuthService>();
        if (PriceApproval.IsApproverRole(Me?.Role))
        {
            approver = auth.GetFullName(CurrentUserId());
            return null;
        }
        if (string.IsNullOrEmpty(username)) return null;
        var check = auth.VerifySupervisor(username, password, CurrentUserId(), what, module);
        if (!check.Approved)
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "APPROVAL_FAILED", message = check.Message });
        approver = check.ApproverName;
        return null;
    }
}
