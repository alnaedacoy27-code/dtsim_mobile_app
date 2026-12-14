// A line bought by weight, as the server sends it (saved on the phone or the PC).
import 'package:darwin_trading_mobile/models/delivery_models.dart';
import 'package:darwin_trading_mobile/services/units.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  Map<String, dynamic> line(String mode, double? weightKg) => {
        'id': 7,
        'productId': 3,
        'name': 'Tubular',
        'measurement': '1 x 1',
        'barcode': '',
        'category': 'Steel',
        'qty': 10,
        'costPrice': 432,
        'costMode': mode,
        'packSize': 1,
        'enteredCost': 60,
        'sellingPrice': 500,
        'lineCost': 4320,
        'expectedProfit': 680,
        'unit': 'piece',
        'weightKg': weightKg,
      };

  test('reads the kilos of a by-weight line', () {
    final i = DeliveryItem.fromJson(line('kilo', 72));
    expect(i.byWeight, isTrue);
    expect(i.byPack, isFalse);
    expect(i.weightKg, 72);
    expect(i.enteredQty, 10);
    expect(weightCostText(i.enteredCost, i.weightKg!, i.lineCost, i.costPrice),
        '₱60.00 per kg × 72 kg = ₱4,320.00 → ₱432.0000 per piece');
  });

  test('an old piece line has no kilos and is not by weight', () {
    final i = DeliveryItem.fromJson(line('piece', null));
    expect(i.byWeight, isFalse);
    expect(i.weightKg, isNull);
  });

  test('the last price by weight is locked on its price per kilo', () {
    final l = LastPrice.fromJson({
      'costPrice': 432,
      'costMode': 'kilo',
      'packSize': 1,
      'enteredCost': 60,
      'sellingPrice': 500,
      'batchNo': 'B-1',
      'weightKg': 72,
    });
    expect(l.lockValue, 60);
    expect(l.weightKg, 72);
    final each = LastPrice.fromJson({
      'costPrice': 17,
      'costMode': 'pack',
      'packSize': 50,
      'enteredCost': 850,
      'sellingPrice': 25,
      'batchNo': 'B-2',
    });
    expect(each.lockValue, 17);
    expect(each.weightKg, isNull);
  });
}
