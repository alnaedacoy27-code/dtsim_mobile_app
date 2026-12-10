import 'package:darwin_trading_mobile/services/live_sync.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  test('suppliers', () {
    expect(notifiersFor(['suppliers']), {'suppliers'});
  });
  test('delivery items and categories', () {
    expect(notifiersFor(['delivery_items', 'categories']), {'deliveries', 'products'});
  });
  test('purchase orders refresh the deliveries', () {
    expect(notifiersFor(['purchase_orders']), {'deliveries'});
  });
  test('everything after a restore', () {
    expect(notifiersFor(['*']), {'products', 'deliveries', 'suppliers'});
  });
  test('a table no phone screen shows', () {
    expect(notifiersFor(['sales']), <String>{});
  });
  test('nothing changed', () {
    expect(notifiersFor([]), <String>{});
  });
}
