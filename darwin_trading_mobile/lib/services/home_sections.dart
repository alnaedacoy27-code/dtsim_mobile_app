/// Which sections of the Home screen a user may see, worked out from their mobile permissions.
///
/// Pure logic (no database, no widgets) so it can be tested directly. The server still
/// refuses every request the user is not allowed to make; this only decides what is shown.
class HomeSections {
  /// The figures from /api/Dashboard/summary. The server requires the "dashboard" permission.
  final bool overview;

  /// "Create delivery draft" quick action. Needs the "delivery" permission.
  final bool createDelivery;

  /// "Scan a barcode" hint. Needs the "products" permission.
  final bool scanBarcode;

  const HomeSections({
    required this.overview,
    required this.createDelivery,
    required this.scanBarcode,
  });

  factory HomeSections.from(Map<String, bool> permissions) => HomeSections(
        overview: permissions['dashboard'] == true,
        createDelivery: permissions['delivery'] == true,
        scanBarcode: permissions['products'] == true,
      );

  /// The quick-actions group is shown only when at least one action is allowed.
  bool get hasQuickActions => createDelivery || scanBarcode;
}
