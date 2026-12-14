using MySqlConnector;

namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// The purchase-order SQL shared by the stock listing (what is still owed on an order line). The phone no longer
/// receives against orders; the desktop still makes and sends them.
/// </summary>
public partial class AuthService
{
    // Good items received on order line i.id, including separately recorded supplier replacement receipts.
    // Worked out every time (never a stored counter), exactly like the desktop's PurchaseOrderRepository.ReceivedSql.
    private const string ReceivedSql =
        "(COALESCE((SELECT SUM(dx.qty - dx.qty_over - dx.qty_damaged - dx.qty_wrong) FROM delivery_items dx " +
        "INNER JOIN deliveries dd ON dd.id = dx.delivery_id AND dd.status = 'sent' WHERE dx.po_item_id = i.id), 0) + " +
        "COALESCE((SELECT SUM(rx.qty) FROM supplier_returns rx INNER JOIN delivery_items dy ON dy.id = rx.delivery_item_id " +
        "WHERE dy.po_item_id = i.id AND (" +
        "(rx.po_treatment IN ('legacy','checking') AND rx.status = 'cancelled') OR " +
        "(rx.po_treatment = 'legacy' AND rx.status = 'replaced' AND rx.replacement_delivery_id IS NULL))), 0))";

    // Damaged / wrong items on order line i.id that the supplier refunded: no longer owed (PurchaseOrderRepository.WrittenOffSql).
    private const string WrittenOffSql =
        "COALESCE((SELECT SUM(rx.qty) FROM supplier_returns rx LEFT JOIN delivery_items dy ON dy.id = rx.delivery_item_id " +
        "WHERE ((rx.po_treatment = 'checking' AND rx.po_item_id = i.id) OR (rx.po_treatment = 'legacy' AND dy.po_item_id = i.id)) " +
        "AND rx.status = 'refunded' AND rx.reason <> 'over'), 0)";
}
