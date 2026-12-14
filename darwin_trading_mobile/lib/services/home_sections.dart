/// Which optional actions the Home screen offers, worked out from the user's mobile permissions.
///
/// Pure logic (no database, no widgets) so it can be tested directly. The server still refuses
/// every request the user is not allowed to make; this only decides what is shown.
/// The figures on Home are not decided here: the server answers, and a refused request shows none.
class HomeSections {
  /// "Create delivery draft" quick action. Needs the "delivery" permission.
  final bool createDelivery;

  const HomeSections({required this.createDelivery});

  factory HomeSections.from(Map<String, bool> permissions) =>
      HomeSections(createDelivery: permissions['delivery'] == true);
}
