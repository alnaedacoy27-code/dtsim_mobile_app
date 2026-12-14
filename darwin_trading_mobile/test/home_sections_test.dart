import 'package:darwin_trading_mobile/services/home_sections.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  test('nothing allowed shows no overview and no actions', () {
    final s = HomeSections.from({});
    expect(s.overview, isFalse);
    expect(s.createDelivery, isFalse);
    expect(s.scanBarcode, isFalse);
    expect(s.hasQuickActions, isFalse);
  });

  test('a cashier with only delivery sees just the delivery action', () {
    final s = HomeSections.from({'delivery': true, 'dashboard': false});
    expect(s.overview, isFalse);
    expect(s.createDelivery, isTrue);
    expect(s.scanBarcode, isFalse);
    expect(s.hasQuickActions, isTrue);
  });

  test('products alone gives the barcode hint, not delivery', () {
    final s = HomeSections.from({'products': true});
    expect(s.createDelivery, isFalse);
    expect(s.scanBarcode, isTrue);
    expect(s.hasQuickActions, isTrue);
  });

  test('admin with everything sees the overview and every action', () {
    final s = HomeSections.from({'dashboard': true, 'delivery': true, 'products': true, 'suppliers': true});
    expect(s.overview, isTrue);
    expect(s.createDelivery, isTrue);
    expect(s.scanBarcode, isTrue);
  });
}
